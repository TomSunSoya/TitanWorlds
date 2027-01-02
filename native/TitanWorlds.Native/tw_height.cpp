#include "tw_native.h"
#include "tw_native_internal.h"

#include <cmath>
#include <cstdint>
#include <immintrin.h>

namespace {

// Exact IEEE-754 float32 constants widened to double when widen_fp == 1
// (matching UnityPlayer Mono ECMA-335 r8 evaluation-stack chaining between stlocs).
static constexpr float kPiF = 3.1415927f;
static constexpr float kRadiusFactorF = 1.2f;
static constexpr float kHeightScaleF = 0.01f;
static constexpr float kTransOffsetF = 0.23f;
static constexpr float kTransSubF = 0.4795832f;
static constexpr float kTransDivF = 0.6294705f;

static inline bool trans_safe(float x, std::int32_t p, bool widen_fp, std::int32_t& out) noexcept {
    const float arg = widen_fp
        ? static_cast<float>(static_cast<double>(x) + static_cast<double>(kTransOffsetF))
        : (x + kTransOffsetF);
    if (!(arg >= 0.0f) || !std::isfinite(arg) || p <= 0) {
        return false;
    }
    const float sq = std::sqrt(arg);
    const float val = widen_fp
        ? static_cast<float>(((static_cast<double>(sq) - static_cast<double>(kTransSubF))
                              / static_cast<double>(kTransDivF)) * static_cast<double>(static_cast<float>(p)))
        : ((sq - kTransSubF) / kTransDivF) * static_cast<float>(p);
    if (!std::isfinite(val) || val < -2147483648.0f || val >= 2147483648.0f) {
        return false;
    }
    std::int32_t k = static_cast<std::int32_t>(val);
    if (k >= p) {
        k = p - 1;
    }
    if (k < 0) {
        return false;
    }
    out = k;
    return true;
}

static inline float div_arg(float a, float b, bool widen_fp) noexcept {
    return widen_fp ? static_cast<float>(static_cast<double>(a) / static_cast<double>(b)) : (a / b);
}

static inline bool position_hash_safe(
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
        if (vx == 0.0f || !trans_safe(div_arg(vz, vx, widen_fp), imp, widen_fp, ix) ||
            !trans_safe(div_arg(vy, vx, widen_fp), imp, widen_fp, iy)) return false;
    } else if (!(vy < vx) && !(vy < vz)) {
        face = 1;
        if (vy == 0.0f || !trans_safe(div_arg(vx, vy, widen_fp), imp, widen_fp, ix) ||
            !trans_safe(div_arg(vz, vy, widen_fp), imp, widen_fp, iy)) return false;
    } else {
        face = 2;
        if (vz == 0.0f || !trans_safe(div_arg(vx, vz, widen_fp), imp, widen_fp, ix) ||
            !trans_safe(div_arg(vy, vz, widen_fp), imp, widen_fp, iy)) return false;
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
static inline float finalize_height(float w_sum, float h_sum, float result_scale) noexcept {
    if (w_sum == 0.0f || !std::isfinite(w_sum) || !std::isfinite(h_sum)) {
        return -1.0f;
    }
    const float base_h = WidenFp
        ? static_cast<float>((static_cast<double>(h_sum) / static_cast<double>(w_sum)) * static_cast<double>(kHeightScaleF))
        : (h_sum / w_sum) * kHeightScaleF;
    if (result_scale == 1.0f) return base_h;
    return WidenFp
        ? static_cast<float>(static_cast<double>(base_h) * static_cast<double>(result_scale))
        : base_h * result_scale;
}

template <bool WidenFp>
static inline float query_one_scalar(
    const float* vertices_xyz,
    const std::uint16_t* height_data,
    const std::int32_t* index_map,
    std::int32_t index_map_len,
    std::int32_t data_length,
    std::int32_t stride,
    std::int32_t imp,
    std::int32_t face_stride,
    std::int32_t corner_stride,
    float radius_limit,
    float radius_limit_sq,
    float qx, float qy, float qz,
    float result_scale) noexcept {
    if (!std::isfinite(qx) || !std::isfinite(qy) || !std::isfinite(qz)) return -1.0f;
    const float mag = WidenFp
        ? static_cast<float>(std::sqrt(((static_cast<double>(qx) * static_cast<double>(qx)) +
                                          (static_cast<double>(qy) * static_cast<double>(qy))) +
                                         (static_cast<double>(qz) * static_cast<double>(qz))))
        : std::sqrt((qx * qx + qy * qy) + qz * qz);
    if (mag > 1e-5f) {
        if constexpr (WidenFp) {
            qx = static_cast<float>(static_cast<double>(qx) / static_cast<double>(mag));
            qy = static_cast<float>(static_cast<double>(qy) / static_cast<double>(mag));
            qz = static_cast<float>(static_cast<double>(qz) / static_cast<double>(mag));
        } else {
            qx /= mag; qy /= mag; qz /= mag;
        }
    } else {
        qx = 0.0f; qy = 0.0f; qz = 0.0f;
    }
    std::int32_t hash = 0;
    if (!position_hash_safe(qx, qy, qz, imp, face_stride, corner_stride, index_map_len, WidenFp, hash)) {
        return -1.0f;
    }
    const std::int32_t idx = index_map[hash];
    const double d_rl = static_cast<double>(radius_limit);
    float w_sum = 0.0f;
    float h_sum = 0.0f;
    for (std::int32_t i = -1; i <= 3; ++i) {
        for (std::int32_t j = -1; j <= 3; ++j) {
            const std::int64_t n64 = static_cast<std::int64_t>(idx) + i + static_cast<std::int64_t>(j) * stride;
            if (n64 < 0 || n64 >= static_cast<std::int64_t>(data_length)) continue;
            const std::size_t off = static_cast<std::size_t>(n64) * 3u;
            const float dx = vertices_xyz[off + 0u] - qx;
            const float dy = vertices_xyz[off + 1u] - qy;
            const float dz = vertices_xyz[off + 2u] - qz;
            const float sq = WidenFp
                ? static_cast<float>(((static_cast<double>(dx) * static_cast<double>(dx)) +
                                      (static_cast<double>(dy) * static_cast<double>(dy))) +
                                     (static_cast<double>(dz) * static_cast<double>(dz)))
                : ((dx * dx) + (dy * dy)) + (dz * dz);
            if (std::isnan(sq)) return -1.0f;
            if (sq > radius_limit_sq) continue;
            const float sqrt_sq = std::sqrt(sq);
            const float h = static_cast<float>(height_data[n64]);
            if constexpr (WidenFp) {
                const float w = static_cast<float>(1.0 - (static_cast<double>(sqrt_sq) / d_rl));
                w_sum = static_cast<float>(static_cast<double>(w_sum) + static_cast<double>(w));
                h_sum = static_cast<float>(static_cast<double>(h_sum) + (static_cast<double>(h) * static_cast<double>(w)));
            } else {
                const float w = 1.0f - (sqrt_sq / radius_limit);
                w_sum += w;
                h_sum += h * w;
            }
        }
    }
    return finalize_height<WidenFp>(w_sum, h_sum, result_scale);
}

template <bool WidenFp>
__attribute__((target("avx2,no-fma"), force_align_arg_pointer))
static void query_height_batch_avx2(
    const float* vertices_xyz,
    const std::uint16_t* height_data,
    const std::int32_t* index_map,
    std::int32_t index_map_len,
    std::int32_t data_length,
    std::int32_t stride,
    std::int32_t imp,
    std::int32_t face_stride,
    std::int32_t corner_stride,
    float radius_limit,
    float radius_limit_sq,
    const float* qx,
    const float* qy,
    const float* qz,
    std::uint32_t count,
    float result_scale,
    float* out_heights) noexcept {
    const __m256 v_lim = _mm256_set1_ps(radius_limit);
    const __m256 v_lim_sq = _mm256_set1_ps(radius_limit_sq);
    const __m256 v_one = _mm256_set1_ps(1.0f);
    const __m256d vd_lim = _mm256_set1_pd(static_cast<double>(radius_limit));
    const __m256d vd_one = _mm256_set1_pd(1.0);
    const double d_rl = static_cast<double>(radius_limit);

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
        if (!position_hash_safe(vx, vy, vz, imp, face_stride, corner_stride, index_map_len, WidenFp, hash)) {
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
        const __m256 qxv = _mm256_set1_ps(vx);
        const __m256 qyv = _mm256_set1_ps(vy);
        const __m256 qzv = _mm256_set1_ps(vz);
        float w_sum = 0.0f;
        float h_sum = 0.0f;
        bool bad = false;
        int k = 0;
        for (; k + 8 <= vn; k += 8) {
            float tx[8], ty[8], tz[8];
            for (int lane = 0; lane < 8; ++lane) {
                const std::size_t off = static_cast<std::size_t>(valid_idx[k + lane]) * 3u;
                tx[lane] = vertices_xyz[off + 0u];
                ty[lane] = vertices_xyz[off + 1u];
                tz[lane] = vertices_xyz[off + 2u];
            }
            const __m256 dx = _mm256_sub_ps(_mm256_loadu_ps(tx), qxv);
            const __m256 dy = _mm256_sub_ps(_mm256_loadu_ps(ty), qyv);
            const __m256 dz = _mm256_sub_ps(_mm256_loadu_ps(tz), qzv);
            __m256 sq;
            if constexpr (WidenFp) {
                const __m256d dxlo = _mm256_cvtps_pd(_mm256_castps256_ps128(dx));
                const __m256d dylo = _mm256_cvtps_pd(_mm256_castps256_ps128(dy));
                const __m256d dzlo = _mm256_cvtps_pd(_mm256_castps256_ps128(dz));
                const __m256d sqlo = _mm256_add_pd(_mm256_add_pd(_mm256_mul_pd(dxlo, dxlo), _mm256_mul_pd(dylo, dylo)), _mm256_mul_pd(dzlo, dzlo));
                const __m256d dxhi = _mm256_cvtps_pd(_mm256_extractf128_ps(dx, 1));
                const __m256d dyhi = _mm256_cvtps_pd(_mm256_extractf128_ps(dy, 1));
                const __m256d dzhi = _mm256_cvtps_pd(_mm256_extractf128_ps(dz, 1));
                const __m256d sqhi = _mm256_add_pd(_mm256_add_pd(_mm256_mul_pd(dxhi, dxhi), _mm256_mul_pd(dyhi, dyhi)), _mm256_mul_pd(dzhi, dzhi));
                sq = _mm256_set_m128(_mm256_cvtpd_ps(sqhi), _mm256_cvtpd_ps(sqlo));
            } else {
                sq = _mm256_add_ps(_mm256_add_ps(_mm256_mul_ps(dx, dx), _mm256_mul_ps(dy, dy)), _mm256_mul_ps(dz, dz));
            }
            if (_mm256_movemask_ps(_mm256_cmp_ps(sq, sq, _CMP_UNORD_Q)) != 0) {
                bad = true;
                break;
            }
            const int mask = _mm256_movemask_ps(_mm256_cmp_ps(sq, v_lim_sq, _CMP_LE_OQ));
            if (mask == 0) continue;
            const __m256 sqr = _mm256_sqrt_ps(sq);
            float wl[8];
            if constexpr (WidenFp) {
                const __m256d wlo = _mm256_sub_pd(vd_one, _mm256_div_pd(_mm256_cvtps_pd(_mm256_castps256_ps128(sqr)), vd_lim));
                const __m256d whi = _mm256_sub_pd(vd_one, _mm256_div_pd(_mm256_cvtps_pd(_mm256_extractf128_ps(sqr, 1)), vd_lim));
                _mm_storeu_ps(wl, _mm256_cvtpd_ps(wlo));
                _mm_storeu_ps(wl + 4, _mm256_cvtpd_ps(whi));
                for (int lane = 0; lane < 8; ++lane) {
                    if ((mask & (1 << lane)) != 0) {
                        const float w = wl[lane];
                        const float h = static_cast<float>(height_data[valid_idx[k + lane]]);
                        w_sum = static_cast<float>(static_cast<double>(w_sum) + static_cast<double>(w));
                        h_sum = static_cast<float>(static_cast<double>(h_sum) + (static_cast<double>(h) * static_cast<double>(w)));
                    }
                }
            } else {
                const __m256 wv = _mm256_sub_ps(v_one, _mm256_div_ps(sqr, v_lim));
                _mm256_storeu_ps(wl, wv);
                for (int lane = 0; lane < 8; ++lane) {
                    if ((mask & (1 << lane)) != 0) {
                        const float w = wl[lane];
                        const float h = static_cast<float>(height_data[valid_idx[k + lane]]);
                        w_sum += w;
                        h_sum += h * w;
                    }
                }
            }
        }
        if (!bad) {
            for (; k < vn; ++k) {
                const std::int32_t ni = valid_idx[k];
                const std::size_t off = static_cast<std::size_t>(ni) * 3u;
                const float dx = vertices_xyz[off + 0u] - vx;
                const float dy = vertices_xyz[off + 1u] - vy;
                const float dz = vertices_xyz[off + 2u] - vz;
                const float sq = WidenFp
                    ? static_cast<float>(((static_cast<double>(dx) * static_cast<double>(dx)) +
                                          (static_cast<double>(dy) * static_cast<double>(dy))) +
                                         (static_cast<double>(dz) * static_cast<double>(dz)))
                    : ((dx * dx) + (dy * dy)) + (dz * dz);
                if (std::isnan(sq)) { bad = true; break; }
                if (sq > radius_limit_sq) continue;
                const float sqr = std::sqrt(sq);
                const float h = static_cast<float>(height_data[ni]);
                if constexpr (WidenFp) {
                    const float w = static_cast<float>(1.0 - (static_cast<double>(sqr) / d_rl));
                    w_sum = static_cast<float>(static_cast<double>(w_sum) + static_cast<double>(w));
                    h_sum = static_cast<float>(static_cast<double>(h_sum) + (static_cast<double>(h) * static_cast<double>(w)));
                } else {
                    const float w = 1.0f - (sqr / radius_limit);
                    w_sum += w;
                    h_sum += h * w;
                }
            }
        }
        out_heights[q] = bad ? -1.0f : finalize_height<WidenFp>(w_sum, h_sum, result_scale);
    }
}

}  // namespace

TW_NATIVE_EXPORT std::int32_t tw_query_height_batch(
    std::uint32_t abi,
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
    float* out_heights,
    std::int32_t mode) noexcept {
    if (abi != TW_NATIVE_ABI_VERSION) return 0;
    if (widen_fp != 0 && widen_fp != 1) return 0;
    if (mode < TW_NATIVE_MODE_SCALAR || mode > TW_NATIVE_MODE_AVX512) return 0;
    if (count == 0u) return 1;
    if (!vertices_xyz || !height_data || !index_map || !qx || !qy || !qz || !out_heights) return 0;
    if (precision <= 0 || index_map_precision <= 0 || index_map_len <= 0 ||
        index_map_face_stride <= 0 || index_map_corner_stride <= 0) return 0;
    if (!std::isfinite(result_scale) || result_scale <= 0.0f) return 0;
    if (precision > 10000) return 0;

    const std::int32_t p1 = precision + 1;
    const std::int32_t stride = p1 * 2;
    const std::int32_t data_length = p1 * p1 * 4;
    const float radius_limit = widen_fp
        ? static_cast<float>((static_cast<double>(kPiF) / static_cast<double>(static_cast<float>(precision * 2))) * static_cast<double>(kRadiusFactorF))
        : (kPiF / static_cast<float>(precision * 2)) * kRadiusFactorF;
    const float radius_limit_sq = widen_fp
        ? static_cast<float>(static_cast<double>(radius_limit) * static_cast<double>(radius_limit))
        : radius_limit * radius_limit;

    const std::uint32_t caps = tw_native_caps();
    if (mode == TW_NATIVE_MODE_AVX512) {
        if ((caps & TW_NATIVE_CAP_AVX512) == 0u) return 0;
        tw_query_height_batch_avx512(
            vertices_xyz, height_data, index_map, index_map_len,
            precision, index_map_precision, index_map_face_stride, index_map_corner_stride,
            qx, qy, qz, count, result_scale, widen_fp, out_heights);
        return 1;
    }
    if (mode == TW_NATIVE_MODE_AVX2) {
        if ((caps & TW_NATIVE_CAP_AVX2) == 0u) return 0;
        if (widen_fp) {
            query_height_batch_avx2<true>(
                vertices_xyz, height_data, index_map, index_map_len, data_length, stride,
                index_map_precision, index_map_face_stride, index_map_corner_stride,
                radius_limit, radius_limit_sq, qx, qy, qz, count, result_scale, out_heights);
        } else {
            query_height_batch_avx2<false>(
                vertices_xyz, height_data, index_map, index_map_len, data_length, stride,
                index_map_precision, index_map_face_stride, index_map_corner_stride,
                radius_limit, radius_limit_sq, qx, qy, qz, count, result_scale, out_heights);
        }
        return 1;
    }
    if (mode == TW_NATIVE_MODE_SSE2 && (caps & TW_NATIVE_CAP_SSE2) == 0u) {
        return 0;
    }
    if (widen_fp) {
        for (std::uint32_t q = 0u; q < count; ++q) {
            out_heights[q] = query_one_scalar<true>(
                vertices_xyz, height_data, index_map, index_map_len, data_length, stride,
                index_map_precision, index_map_face_stride, index_map_corner_stride,
                radius_limit, radius_limit_sq, qx[q], qy[q], qz[q], result_scale);
        }
    } else {
        for (std::uint32_t q = 0u; q < count; ++q) {
            out_heights[q] = query_one_scalar<false>(
                vertices_xyz, height_data, index_map, index_map_len, data_length, stride,
                index_map_precision, index_map_face_stride, index_map_corner_stride,
                radius_limit, radius_limit_sq, qx[q], qy[q], qz[q], result_scale);
        }
    }
    return 1;
}
