#include "tw_native_internal.h"

#include <cmath>
#include <cstdint>
#include <immintrin.h>

// Compiled strictly with: -mavx512f -mavx512dq -mavx512vl -mno-fma -ffp-contract=off -fno-fast-math -fno-associative-math -Wa,-muse-unaligned-vector-move

namespace {

static constexpr float kPiF = 3.1415927f;
static constexpr float kRadiusFactorF = 1.2f;
static constexpr float kHeightScaleF = 0.01f;
static constexpr float kTransOffsetF = 0.23f;
static constexpr float kTransSubF = 0.4795832f;
static constexpr float kTransDivF = 0.6294705f;

static inline bool trans_safe_512(float x, std::int32_t p, bool widen_fp, std::int32_t& out) noexcept {
    const float arg = widen_fp
        ? static_cast<float>(static_cast<double>(x) + static_cast<double>(kTransOffsetF))
        : (x + kTransOffsetF);
    if (!(arg >= 0.0f) || !std::isfinite(arg) || p <= 0) return false;
    const float sq = std::sqrt(arg);
    const float val = widen_fp
        ? static_cast<float>(((static_cast<double>(sq) - static_cast<double>(kTransSubF))
                              / static_cast<double>(kTransDivF)) * static_cast<double>(static_cast<float>(p)))
        : ((sq - kTransSubF) / kTransDivF) * static_cast<float>(p);
    if (!std::isfinite(val) || val < -2147483648.0f || val >= 2147483648.0f) return false;
    std::int32_t k = static_cast<std::int32_t>(val);
    if (k >= p) k = p - 1;
    if (k < 0) return false;
    out = k;
    return true;
}

static inline float div_arg_512(float a, float b, bool widen_fp) noexcept {
    return widen_fp ? static_cast<float>(static_cast<double>(a) / static_cast<double>(b)) : (a / b);
}

static inline bool position_hash_safe_512(
    float vx, float vy, float vz,
    std::int32_t imp, std::int32_t face_stride, std::int32_t corner_stride,
    std::int32_t index_map_len, bool widen_fp, std::int32_t& out_hash) noexcept {
    const std::int32_t corner = (vx > 0.0f ? 1 : 0) + (vy > 0.0f ? 2 : 0) + (vz > 0.0f ? 4 : 0);
    if (vx < 0.0f) vx = -vx;
    if (vy < 0.0f) vy = -vy;
    if (vz < 0.0f) vz = -vz;
    if (static_cast<double>(vx) < 1e-6 && static_cast<double>(vy) < 1e-6 && static_cast<double>(vz) < 1e-6) {
        out_hash = 0;
        return index_map_len > 0;
    }
    std::int32_t face = 0, ix = 0, iy = 0;
    if (!(vx < vy) && !(vx < vz)) {
        face = 0;
        if (vx == 0.0f || !trans_safe_512(div_arg_512(vz, vx, widen_fp), imp, widen_fp, ix) ||
            !trans_safe_512(div_arg_512(vy, vx, widen_fp), imp, widen_fp, iy)) return false;
    } else if (!(vy < vx) && !(vy < vz)) {
        face = 1;
        if (vy == 0.0f || !trans_safe_512(div_arg_512(vx, vy, widen_fp), imp, widen_fp, ix) ||
            !trans_safe_512(div_arg_512(vz, vy, widen_fp), imp, widen_fp, iy)) return false;
    } else {
        face = 2;
        if (vz == 0.0f || !trans_safe_512(div_arg_512(vx, vz, widen_fp), imp, widen_fp, ix) ||
            !trans_safe_512(div_arg_512(vy, vz, widen_fp), imp, widen_fp, iy)) return false;
    }
    const std::int64_t h = static_cast<std::int64_t>(ix)
        + static_cast<std::int64_t>(iy) * static_cast<std::int64_t>(imp)
        + static_cast<std::int64_t>(face) * static_cast<std::int64_t>(face_stride)
        + static_cast<std::int64_t>(corner) * static_cast<std::int64_t>(corner_stride);
    if (h < 0 || h >= static_cast<std::int64_t>(index_map_len)) return false;
    out_hash = static_cast<std::int32_t>(h);
    return true;
}

template <bool WidenFp>
static void run_avx512(
    const float* vertices_xyz,
    const std::uint16_t* height_data,
    const std::int32_t* index_map,
    std::int32_t index_map_len,
    std::int32_t precision,
    std::int32_t index_map_precision,
    std::int32_t index_map_face_stride,
    std::int32_t index_map_corner_stride,
    const float* qx,
    const float* qy,
    const float* qz,
    std::uint32_t count,
    float result_scale,
    float* out_heights) noexcept {
    const std::int32_t p1 = precision + 1;
    const std::int32_t stride = p1 * 2;
    const std::int32_t data_length = p1 * p1 * 4;
    const float radius_limit = WidenFp
        ? static_cast<float>((static_cast<double>(kPiF) / static_cast<double>(static_cast<float>(precision * 2))) * static_cast<double>(kRadiusFactorF))
        : (kPiF / static_cast<float>(precision * 2)) * kRadiusFactorF;
    const float radius_limit_sq = WidenFp
        ? static_cast<float>(static_cast<double>(radius_limit) * static_cast<double>(radius_limit))
        : radius_limit * radius_limit;
    const __m512 v_lim = _mm512_set1_ps(radius_limit);
    const __m512 v_lim_sq = _mm512_set1_ps(radius_limit_sq);
    const __m512 v_one = _mm512_set1_ps(1.0f);
    const __m512d vd_lim = _mm512_set1_pd(static_cast<double>(radius_limit));
    const __m512d vd_one = _mm512_set1_pd(1.0);

    for (std::uint32_t q = 0u; q < count; ++q) {
        float vx = qx[q], vy = qy[q], vz = qz[q];
        if (!std::isfinite(vx) || !std::isfinite(vy) || !std::isfinite(vz)) {
            out_heights[q] = -1.0f;
            continue;
        }
        const float mag = WidenFp
            ? static_cast<float>(std::sqrt(((static_cast<double>(vx) * static_cast<double>(vx)) +
                                              (static_cast<double>(vy) * static_cast<double>(vy))) +
                                             (static_cast<double>(vz) * static_cast<double>(vz))))
            : std::sqrt((vx * vx + vy * vy) + vz * vz);
        if (mag > 1e-5f) {
            if constexpr (WidenFp) {
                vx = static_cast<float>(static_cast<double>(vx) / static_cast<double>(mag));
                vy = static_cast<float>(static_cast<double>(vy) / static_cast<double>(mag));
                vz = static_cast<float>(static_cast<double>(vz) / static_cast<double>(mag));
            } else {
                vx /= mag; vy /= mag; vz /= mag;
            }
        } else {
            vx = 0.0f; vy = 0.0f; vz = 0.0f;
        }
        std::int32_t hash = 0;
        if (!position_hash_safe_512(vx, vy, vz, index_map_precision, index_map_face_stride,
                                    index_map_corner_stride, index_map_len, WidenFp, hash)) {
            out_heights[q] = -1.0f;
            continue;
        }
        const std::int32_t idx = index_map[hash];
        std::int32_t valid_idx[25];
        int vn = 0;
        for (std::int32_t i = -1; i <= 3; ++i) {
            const std::int64_t base = static_cast<std::int64_t>(idx) + i;
            for (std::int32_t j = -1; j <= 3; ++j) {
                const std::int64_t n64 = base + static_cast<std::int64_t>(j) * stride;
                if (n64 >= 0 && n64 < static_cast<std::int64_t>(data_length)) {
                    valid_idx[vn++] = static_cast<std::int32_t>(n64);
                }
            }
        }
        const __m512 qxv = _mm512_set1_ps(vx);
        const __m512 qyv = _mm512_set1_ps(vy);
        const __m512 qzv = _mm512_set1_ps(vz);
        float w_sum = 0.0f;
        float h_sum = 0.0f;
        bool bad = false;
        for (int base = 0; base < vn; base += 16) {
            const int take = (vn - base) < 16 ? (vn - base) : 16;
            const __mmask16 active = static_cast<__mmask16>((1u << take) - 1u);
            float tx[16]{}, ty[16]{}, tz[16]{};
            for (int lane = 0; lane < take; ++lane) {
                const std::size_t off = static_cast<std::size_t>(valid_idx[base + lane]) * 3u;
                tx[lane] = vertices_xyz[off + 0u];
                ty[lane] = vertices_xyz[off + 1u];
                tz[lane] = vertices_xyz[off + 2u];
            }
            const __m512 dx = _mm512_sub_ps(_mm512_loadu_ps(tx), qxv);
            const __m512 dy = _mm512_sub_ps(_mm512_loadu_ps(ty), qyv);
            const __m512 dz = _mm512_sub_ps(_mm512_loadu_ps(tz), qzv);
            __m512 sq;
            if constexpr (WidenFp) {
                const __m512d dxlo = _mm512_cvtps_pd(_mm512_castps512_ps256(dx));
                const __m512d dylo = _mm512_cvtps_pd(_mm512_castps512_ps256(dy));
                const __m512d dzlo = _mm512_cvtps_pd(_mm512_castps512_ps256(dz));
                const __m512d sqlo = _mm512_add_pd(_mm512_add_pd(_mm512_mul_pd(dxlo, dxlo), _mm512_mul_pd(dylo, dylo)), _mm512_mul_pd(dzlo, dzlo));
                const __m512d dxhi = _mm512_cvtps_pd(_mm512_extractf32x8_ps(dx, 1));
                const __m512d dyhi = _mm512_cvtps_pd(_mm512_extractf32x8_ps(dy, 1));
                const __m512d dzhi = _mm512_cvtps_pd(_mm512_extractf32x8_ps(dz, 1));
                const __m512d sqhi = _mm512_add_pd(_mm512_add_pd(_mm512_mul_pd(dxhi, dxhi), _mm512_mul_pd(dyhi, dyhi)), _mm512_mul_pd(dzhi, dzhi));
                sq = _mm512_insertf32x8(_mm512_castps256_ps512(_mm512_cvtpd_ps(sqlo)), _mm512_cvtpd_ps(sqhi), 1);
            } else {
                sq = _mm512_add_ps(_mm512_add_ps(_mm512_mul_ps(dx, dx), _mm512_mul_ps(dy, dy)), _mm512_mul_ps(dz, dz));
            }
            if (_mm512_mask_cmp_ps_mask(active, sq, sq, _CMP_UNORD_Q) != 0u) {
                bad = true;
                break;
            }
            const __mmask16 hit = _mm512_mask_cmp_ps_mask(active, sq, v_lim_sq, _CMP_LE_OQ);
            if (hit == 0u) continue;
            const __m512 sqr = _mm512_sqrt_ps(sq);
            float wl[16];
            if constexpr (WidenFp) {
                const __m512d wlo = _mm512_sub_pd(vd_one, _mm512_div_pd(_mm512_cvtps_pd(_mm512_castps512_ps256(sqr)), vd_lim));
                const __m512d whi = _mm512_sub_pd(vd_one, _mm512_div_pd(_mm512_cvtps_pd(_mm512_extractf32x8_ps(sqr, 1)), vd_lim));
                _mm256_storeu_ps(wl, _mm512_cvtpd_ps(wlo));
                _mm256_storeu_ps(wl + 8, _mm512_cvtpd_ps(whi));
            } else {
                const __m512 wv = _mm512_sub_ps(v_one, _mm512_div_ps(sqr, v_lim));
                _mm512_storeu_ps(wl, wv);
            }
            std::uint32_t m = static_cast<std::uint32_t>(hit);
            while (m != 0u) {
                const int lane = __builtin_ctz(m);
                m &= m - 1u;
                const float w = wl[lane];
                const float h = static_cast<float>(height_data[valid_idx[base + lane]]);
                if constexpr (WidenFp) {
                    w_sum = static_cast<float>(static_cast<double>(w_sum) + static_cast<double>(w));
                    h_sum = static_cast<float>(static_cast<double>(h_sum) + (static_cast<double>(h) * static_cast<double>(w)));
                } else {
                    w_sum += w;
                    h_sum += h * w;
                }
            }
        }
        if (bad || w_sum == 0.0f || !std::isfinite(w_sum) || !std::isfinite(h_sum)) {
            out_heights[q] = -1.0f;
        } else {
            const float base_h = WidenFp
                ? static_cast<float>((static_cast<double>(h_sum) / static_cast<double>(w_sum)) * static_cast<double>(kHeightScaleF))
                : (h_sum / w_sum) * kHeightScaleF;
            if (result_scale == 1.0f) {
                out_heights[q] = base_h;
            } else {
                out_heights[q] = WidenFp
                    ? static_cast<float>(static_cast<double>(base_h) * static_cast<double>(result_scale))
                    : base_h * result_scale;
            }
        }
    }
}

}  // namespace

void tw_query_height_batch_avx512(
    const float* vertices_xyz,
    const std::uint16_t* height_data,
    const std::int32_t* index_map,
    std::int32_t index_map_len,
    std::int32_t precision,
    std::int32_t index_map_precision,
    std::int32_t index_map_face_stride,
    std::int32_t index_map_corner_stride,
    const float* qx,
    const float* qy,
    const float* qz,
    std::uint32_t count,
    float result_scale,
    std::int32_t widen_fp,
    float* out_heights) noexcept {
    if (widen_fp) {
        run_avx512<true>(vertices_xyz, height_data, index_map, index_map_len,
                         precision, index_map_precision, index_map_face_stride, index_map_corner_stride,
                         qx, qy, qz, count, result_scale, out_heights);
    } else {
        run_avx512<false>(vertices_xyz, height_data, index_map, index_map_len,
                          precision, index_map_precision, index_map_face_stride, index_map_corner_stride,
                          qx, qy, qz, count, result_scale, out_heights);
    }
}
