#include "tw_native.h"
#include "tw_native_internal.h"

#include <cmath>
#include <cstdint>
#include <immintrin.h>
#include <limits>

// Compiled strictly with: -mavx512f -mavx512dq -mavx512vl -mno-fma -ffp-contract=off -fno-fast-math -fno-associative-math -Wa,-muse-unaligned-vector-move

namespace {

constexpr double kF3 = 0.3333333333333333;
constexpr double kG3 = 0.16666666666666666;
constexpr double kTwoG3 = 2.0 * kG3;
constexpr double kThreeG3 = 3.0 * kG3;
constexpr double kCornerRadius = 0.6;
constexpr double kNoiseScale3D = 32.696434;
constexpr double kFastFloorSafeLimit = 2147483648.0;
constexpr std::int64_t kInt32Min = std::numeric_limits<std::int32_t>::min();
constexpr std::int64_t kInt32Max = std::numeric_limits<std::int32_t>::max();

alignas(32) constexpr double kGradX[12] = {
    1.0, -1.0, 1.0, -1.0, 1.0, -1.0, 1.0, -1.0, 0.0, 0.0, 0.0, 0.0
};
alignas(32) constexpr double kGradY[12] = {
    1.0, 1.0, -1.0, -1.0, 0.0, 0.0, 0.0, 0.0, 1.0, -1.0, 1.0, -1.0
};
alignas(32) constexpr double kGradZ[12] = {
    0.0, 0.0, 0.0, 0.0, 1.0, 1.0, -1.0, -1.0, 1.0, 1.0, -1.0, -1.0
};

static inline bool fastfloor_safe_s(double x, std::int32_t& out_i) noexcept {
    if (!(x >= -kFastFloorSafeLimit && x < kFastFloorSafeLimit)) return false;
    const std::int32_t xi = static_cast<std::int32_t>(x);
    out_i = (x < static_cast<double>(xi)) ? (xi - 1) : xi;
    return true;
}

static inline bool ijk_sum_safe_s(std::int32_t i, std::int32_t j, std::int32_t k, std::int32_t& out_sum) noexcept {
    const std::int64_t ij = static_cast<std::int64_t>(i) + static_cast<std::int64_t>(j);
    if (ij < kInt32Min || ij > kInt32Max) return false;
    const std::int64_t ijk = ij + static_cast<std::int64_t>(k);
    if (ijk < kInt32Min || ijk > kInt32Max) return false;
    out_sum = static_cast<std::int32_t>(ijk);
    return true;
}

static inline double corner_s(std::int32_t gi, double x, double y, double z) noexcept {
    double t = ((kCornerRadius - (x * x)) - (y * y)) - (z * z);
    if (t < 0.0) return 0.0;
    t = t * t;
    return (t * t) * (((kGradX[gi] * x) + (kGradY[gi] * y)) + (kGradZ[gi] * z));
}

static inline bool noise3_s(const std::int32_t* perm32, const std::int32_t* mod12,
                            double xin, double yin, double zin, double& out) noexcept {
    if (!std::isfinite(xin) || !std::isfinite(yin) || !std::isfinite(zin)) return false;
    const double s = ((xin + yin) + zin) * kF3;
    std::int32_t i = 0, j = 0, k = 0, ijk = 0;
    if (!fastfloor_safe_s(xin + s, i) || !fastfloor_safe_s(yin + s, j) || !fastfloor_safe_s(zin + s, k)) return false;
    if (!ijk_sum_safe_s(i, j, k, ijk)) return false;
    const double t = static_cast<double>(ijk) * kG3;
    const double x0 = xin - (static_cast<double>(i) - t);
    const double y0 = yin - (static_cast<double>(j) - t);
    const double z0 = zin - (static_cast<double>(k) - t);
    std::int32_t i1, j1, k1, i2, j2, k2;
    if (x0 >= y0) {
        if (y0 >= z0)      { i1=1; j1=0; k1=0; i2=1; j2=1; k2=0; }
        else if (x0 >= z0) { i1=1; j1=0; k1=0; i2=1; j2=0; k2=1; }
        else               { i1=0; j1=0; k1=1; i2=1; j2=0; k2=1; }
    } else {
        if (y0 < z0)       { i1=0; j1=0; k1=1; i2=0; j2=1; k2=1; }
        else if (x0 < z0)  { i1=0; j1=1; k1=0; i2=0; j2=1; k2=1; }
        else               { i1=0; j1=1; k1=0; i2=1; j2=1; k2=0; }
    }
    const std::int32_t ii = i & 255, jj = j & 255, kk = k & 255;
    const double n0 = corner_s(mod12[ii + perm32[jj + perm32[kk]]], x0, y0, z0);
    const double n1 = corner_s(mod12[ii + i1 + perm32[jj + j1 + perm32[kk + k1]]], (x0 - i1) + kG3, (y0 - j1) + kG3, (z0 - k1) + kG3);
    const double n2 = corner_s(mod12[ii + i2 + perm32[jj + j2 + perm32[kk + k2]]], (x0 - i2) + kTwoG3, (y0 - j2) + kTwoG3, (z0 - k2) + kTwoG3);
    const double n3 = corner_s(mod12[ii + 1 + perm32[jj + 1 + perm32[kk + 1]]], (x0 - 1.0) + kThreeG3, (y0 - 1.0) + kThreeG3, (z0 - 1.0) + kThreeG3);
    out = kNoiseScale3D * (((n0 + n1) + n2) + n3);
    return true;
}

static bool eval_op_s(const std::int32_t* perm32, const std::int32_t* mod12,
                      double x, double y, double z, std::int32_t op, std::int32_t octaves,
                      double init_amp, double delta_amp, double delta_wlen, double& out) noexcept {
    if (op == TW_SIMPLEX_OP_NOISE3) return noise3_s(perm32, mod12, x, y, z, out);
    double sum = 0.0;
    double amp = (op == TW_SIMPLEX_OP_FBM3) ? 0.5 : init_amp;
    for (std::int32_t o = 0; o < octaves; ++o) {
        double n = 0.0;
        if (!noise3_s(perm32, mod12, x, y, z, n)) return false;
        double term = n * amp;
        if (op == TW_SIMPLEX_OP_RIDGED3) term = std::fabs(term);
        sum += term;
        amp *= delta_amp;
        x *= delta_wlen; y *= delta_wlen; z *= delta_wlen;
    }
    out = sum;
    return true;
}

static inline bool in_safe_range_avx512(__m512d x) noexcept {
    const __m512d lo = _mm512_set1_pd(-kFastFloorSafeLimit);
    const __m512d hi = _mm512_set1_pd(kFastFloorSafeLimit);
    const __mmask8 ok = _mm512_cmp_pd_mask(x, lo, _CMP_GE_OQ) & _mm512_cmp_pd_mask(x, hi, _CMP_LT_OQ);
    return ok == 0xFFu;
}

static inline __m256i fastfloor_avx512(__m512d x) noexcept {
    const __m256i xi = _mm512_cvttpd_epi32(x);
    const __m512d xid = _mm512_cvtepi32_pd(xi);
    const __mmask8 lt = _mm512_cmp_pd_mask(x, xid, _CMP_LT_OQ);
    return _mm256_mask_sub_epi32(xi, lt, xi, _mm256_set1_epi32(1));
}

static inline __m512d corner_avx512(const std::int32_t* gi, __m512d x, __m512d y, __m512d z) noexcept {
    const __m512d radius = _mm512_set1_pd(kCornerRadius);
    const __m512d zero = _mm512_setzero_pd();
    __m512d t = _mm512_sub_pd(_mm512_sub_pd(_mm512_sub_pd(radius, _mm512_mul_pd(x, x)), _mm512_mul_pd(y, y)), _mm512_mul_pd(z, z));
    const __mmask8 active = _mm512_cmp_pd_mask(t, zero, _CMP_NLT_UQ);
    const __m512d t2 = _mm512_mul_pd(t, t);
    const __m512d t4 = _mm512_mul_pd(t2, t2);
    const __m512d gx = _mm512_set_pd(kGradX[gi[7]], kGradX[gi[6]], kGradX[gi[5]], kGradX[gi[4]],
                                     kGradX[gi[3]], kGradX[gi[2]], kGradX[gi[1]], kGradX[gi[0]]);
    const __m512d gy = _mm512_set_pd(kGradY[gi[7]], kGradY[gi[6]], kGradY[gi[5]], kGradY[gi[4]],
                                     kGradY[gi[3]], kGradY[gi[2]], kGradY[gi[1]], kGradY[gi[0]]);
    const __m512d gz = _mm512_set_pd(kGradZ[gi[7]], kGradZ[gi[6]], kGradZ[gi[5]], kGradZ[gi[4]],
                                     kGradZ[gi[3]], kGradZ[gi[2]], kGradZ[gi[1]], kGradZ[gi[0]]);
    const __m512d dot = _mm512_add_pd(_mm512_add_pd(_mm512_mul_pd(gx, x), _mm512_mul_pd(gy, y)), _mm512_mul_pd(gz, z));
    return _mm512_maskz_mul_pd(active, t4, dot);
}

static inline bool noise3_avx512(
    const std::int32_t* perm32,
    const std::int32_t* mod12,
    __m512d xin, __m512d yin, __m512d zin,
    __m512d& out) noexcept {
    // Reject non-finite inputs across all 8 lanes before arithmetic.
    const __m512d inf = _mm512_set1_pd(INFINITY);
    const __m512d abs_mask = _mm512_castsi512_pd(_mm512_set1_epi64(0x7FFFFFFFFFFFFFFFLL));
    if ((_mm512_cmp_pd_mask(_mm512_and_pd(xin, abs_mask), inf, _CMP_LT_OQ) &
         _mm512_cmp_pd_mask(_mm512_and_pd(yin, abs_mask), inf, _CMP_LT_OQ) &
         _mm512_cmp_pd_mask(_mm512_and_pd(zin, abs_mask), inf, _CMP_LT_OQ)) != 0xFFu) {
        return false;
    }

    const __m512d f3 = _mm512_set1_pd(kF3);
    const __m512d g3 = _mm512_set1_pd(kG3);
    const __m512d two_g3 = _mm512_set1_pd(kTwoG3);
    const __m512d three_g3 = _mm512_set1_pd(kThreeG3);
    const __m512d one = _mm512_set1_pd(1.0);

    const __m512d s = _mm512_mul_pd(_mm512_add_pd(_mm512_add_pd(xin, yin), zin), f3);
    const __m512d xs = _mm512_add_pd(xin, s);
    const __m512d ys = _mm512_add_pd(yin, s);
    const __m512d zs = _mm512_add_pd(zin, s);
    if (!in_safe_range_avx512(xs) || !in_safe_range_avx512(ys) || !in_safe_range_avx512(zs)) {
        return false;
    }

    const __m256i i_v = fastfloor_avx512(xs);
    const __m256i j_v = fastfloor_avx512(ys);
    const __m256i k_v = fastfloor_avx512(zs);

    std::int32_t ia[8], ja[8], ka[8], ijka[8];
    _mm256_storeu_si256(reinterpret_cast<__m256i*>(ia), i_v);
    _mm256_storeu_si256(reinterpret_cast<__m256i*>(ja), j_v);
    _mm256_storeu_si256(reinterpret_cast<__m256i*>(ka), k_v);
    for (int lane = 0; lane < 8; ++lane) {
        if (!ijk_sum_safe_s(ia[lane], ja[lane], ka[lane], ijka[lane])) {
            return false;
        }
    }
    const __m256i ijk_v = _mm256_loadu_si256(reinterpret_cast<const __m256i*>(ijka));
    const __m512d t = _mm512_mul_pd(_mm512_cvtepi32_pd(ijk_v), g3);
    const __m512d x0 = _mm512_sub_pd(xin, _mm512_sub_pd(_mm512_cvtepi32_pd(i_v), t));
    const __m512d y0 = _mm512_sub_pd(yin, _mm512_sub_pd(_mm512_cvtepi32_pd(j_v), t));
    const __m512d z0 = _mm512_sub_pd(zin, _mm512_sub_pd(_mm512_cvtepi32_pd(k_v), t));

    const __mmask8 x_ge_y = _mm512_cmp_pd_mask(x0, y0, _CMP_GE_OQ);
    const __mmask8 y_ge_z = _mm512_cmp_pd_mask(y0, z0, _CMP_GE_OQ);
    const __mmask8 x_ge_z = _mm512_cmp_pd_mask(x0, z0, _CMP_GE_OQ);
    const __mmask8 y_lt_z = _mm512_cmp_pd_mask(y0, z0, _CMP_LT_OQ);
    const __mmask8 x_lt_z = _mm512_cmp_pd_mask(x0, z0, _CMP_LT_OQ);

    // Exact branch masks matching DSP SimplexNoise.Noise(x, y, z)
    const __mmask8 m_i1 = (x_ge_y & (y_ge_z | x_ge_z));
    const __mmask8 m_j1 = ((~x_ge_y) & (~y_lt_z));
    const __mmask8 m_k1 = (x_ge_y & (~y_ge_z) & (~x_ge_z)) | ((~x_ge_y) & y_lt_z);
    const __mmask8 m_i2 = x_ge_y | ((~x_ge_y) & (~y_lt_z) & (~x_lt_z));
    const __mmask8 m_j2 = (x_ge_y & y_ge_z) | (~x_ge_y);
    const __mmask8 m_k2 = (x_ge_y & (~y_ge_z)) | ((~x_ge_y) & (y_lt_z | x_lt_z));

    const __m256i ones_i = _mm256_set1_epi32(1);
    const __m256i i1_v = _mm256_maskz_set1_epi32(m_i1, 1);
    const __m256i j1_v = _mm256_maskz_set1_epi32(m_j1, 1);
    const __m256i k1_v = _mm256_maskz_set1_epi32(m_k1, 1);
    const __m256i i2_v = _mm256_maskz_set1_epi32(m_i2, 1);
    const __m256i j2_v = _mm256_maskz_set1_epi32(m_j2, 1);
    const __m256i k2_v = _mm256_maskz_set1_epi32(m_k2, 1);

    const __m256i mask255 = _mm256_set1_epi32(255);
    const __m256i ii_v = _mm256_and_si256(i_v, mask255);
    const __m256i jj_v = _mm256_and_si256(j_v, mask255);
    const __m256i kk_v = _mm256_and_si256(k_v, mask255);

    const __m256i pk0 = _mm256_i32gather_epi32(perm32, kk_v, 4);
    const __m256i pj0 = _mm256_i32gather_epi32(perm32, _mm256_add_epi32(jj_v, pk0), 4);
    const __m256i gi0_v = _mm256_i32gather_epi32(mod12, _mm256_add_epi32(ii_v, pj0), 4);

    const __m256i pk1 = _mm256_i32gather_epi32(perm32, _mm256_add_epi32(kk_v, k1_v), 4);
    const __m256i pj1 = _mm256_i32gather_epi32(perm32, _mm256_add_epi32(_mm256_add_epi32(jj_v, j1_v), pk1), 4);
    const __m256i gi1_v = _mm256_i32gather_epi32(mod12, _mm256_add_epi32(_mm256_add_epi32(ii_v, i1_v), pj1), 4);

    const __m256i pk2 = _mm256_i32gather_epi32(perm32, _mm256_add_epi32(kk_v, k2_v), 4);
    const __m256i pj2 = _mm256_i32gather_epi32(perm32, _mm256_add_epi32(_mm256_add_epi32(jj_v, j2_v), pk2), 4);
    const __m256i gi2_v = _mm256_i32gather_epi32(mod12, _mm256_add_epi32(_mm256_add_epi32(ii_v, i2_v), pj2), 4);

    const __m256i pk3 = _mm256_i32gather_epi32(perm32, _mm256_add_epi32(kk_v, ones_i), 4);
    const __m256i pj3 = _mm256_i32gather_epi32(perm32, _mm256_add_epi32(_mm256_add_epi32(jj_v, ones_i), pk3), 4);
    const __m256i gi3_v = _mm256_i32gather_epi32(mod12, _mm256_add_epi32(_mm256_add_epi32(ii_v, ones_i), pj3), 4);

    std::int32_t gi0[8], gi1[8], gi2[8], gi3[8];
    _mm256_storeu_si256(reinterpret_cast<__m256i*>(gi0), gi0_v);
    _mm256_storeu_si256(reinterpret_cast<__m256i*>(gi1), gi1_v);
    _mm256_storeu_si256(reinterpret_cast<__m256i*>(gi2), gi2_v);
    _mm256_storeu_si256(reinterpret_cast<__m256i*>(gi3), gi3_v);

    const __m512d x1 = _mm512_add_pd(_mm512_mask_sub_pd(x0, m_i1, x0, one), g3);
    const __m512d y1 = _mm512_add_pd(_mm512_mask_sub_pd(y0, m_j1, y0, one), g3);
    const __m512d z1 = _mm512_add_pd(_mm512_mask_sub_pd(z0, m_k1, z0, one), g3);
    const __m512d x2 = _mm512_add_pd(_mm512_mask_sub_pd(x0, m_i2, x0, one), two_g3);
    const __m512d y2 = _mm512_add_pd(_mm512_mask_sub_pd(y0, m_j2, y0, one), two_g3);
    const __m512d z2 = _mm512_add_pd(_mm512_mask_sub_pd(z0, m_k2, z0, one), two_g3);
    const __m512d x3 = _mm512_add_pd(_mm512_sub_pd(x0, one), three_g3);
    const __m512d y3 = _mm512_add_pd(_mm512_sub_pd(y0, one), three_g3);
    const __m512d z3 = _mm512_add_pd(_mm512_sub_pd(z0, one), three_g3);

    const __m512d n0 = corner_avx512(gi0, x0, y0, z0);
    const __m512d n1 = corner_avx512(gi1, x1, y1, z1);
    const __m512d n2 = corner_avx512(gi2, x2, y2, z2);
    const __m512d n3 = corner_avx512(gi3, x3, y3, z3);
    out = _mm512_mul_pd(_mm512_set1_pd(kNoiseScale3D),
                        _mm512_add_pd(_mm512_add_pd(_mm512_add_pd(n0, n1), n2), n3));
    return true;
}

static inline bool eval_op_avx512_8(
    const std::int32_t* perm32, const std::int32_t* mod12,
    __m512d x, __m512d y, __m512d z,
    std::int32_t op, std::int32_t octaves,
    double init_amp, double delta_amp, double delta_wlen,
    double* out8) noexcept {
    if (op == TW_SIMPLEX_OP_NOISE3) {
        __m512d val;
        if (!noise3_avx512(perm32, mod12, x, y, z, val)) return false;
        _mm512_storeu_pd(out8, val);
        return true;
    }
    const __m512d abs_mask = _mm512_castsi512_pd(_mm512_set1_epi64(0x7FFFFFFFFFFFFFFFLL));
    const __m512d d_wlen = _mm512_set1_pd(delta_wlen);
    __m512d sum = _mm512_setzero_pd();
    double amp = (op == TW_SIMPLEX_OP_FBM3) ? 0.5 : init_amp;
    for (std::int32_t o = 0; o < octaves; ++o) {
        __m512d n;
        if (!noise3_avx512(perm32, mod12, x, y, z, n)) return false;
        __m512d term = _mm512_mul_pd(n, _mm512_set1_pd(amp));
        if (op == TW_SIMPLEX_OP_RIDGED3) term = _mm512_and_pd(term, abs_mask);
        sum = _mm512_add_pd(sum, term);
        amp *= delta_amp;
        x = _mm512_mul_pd(x, d_wlen);
        y = _mm512_mul_pd(y, d_wlen);
        z = _mm512_mul_pd(z, d_wlen);
    }
    _mm512_storeu_pd(out8, sum);
    return true;
}

template <bool WidenFirst>
static bool eval_vec3_avx512_impl(
    const std::int32_t* perm32, const std::int32_t* mod12,
    const float* verts, std::uint32_t count, float radius,
    double m1x_s, double m1y_s, double m1z_s, std::int32_t has_mul2,
    double m2x_s, double m2y_s, double m2z_s, std::int32_t has_freq, double fq_s,
    std::int32_t op, std::int32_t octaves,
    double init_amp, double delta_amp, double delta_wlen,
    double* out_values) noexcept {
    const __m512d rad_d = _mm512_set1_pd(static_cast<double>(radius));
    const __m512d m1x = _mm512_set1_pd(m1x_s);
    const __m512d m1y = _mm512_set1_pd(m1y_s);
    const __m512d m1z = _mm512_set1_pd(m1z_s);
    const __m512d m2x = _mm512_set1_pd(m2x_s);
    const __m512d m2y = _mm512_set1_pd(m2y_s);
    const __m512d m2z = _mm512_set1_pd(m2z_s);
    const __m512d fq = _mm512_set1_pd(fq_s);

    std::uint32_t i = 0u;
    for (; count - i >= 8u; i += 8u) {
        const std::size_t b = static_cast<std::size_t>(i) * 3u;
        __m512d vx, vy, vz;
        if constexpr (WidenFirst) {
            vx = _mm512_mul_pd(_mm512_set_pd(verts[b+21], verts[b+18], verts[b+15], verts[b+12], verts[b+9], verts[b+6], verts[b+3], verts[b+0]), rad_d);
            vy = _mm512_mul_pd(_mm512_set_pd(verts[b+22], verts[b+19], verts[b+16], verts[b+13], verts[b+10], verts[b+7], verts[b+4], verts[b+1]), rad_d);
            vz = _mm512_mul_pd(_mm512_set_pd(verts[b+23], verts[b+20], verts[b+17], verts[b+14], verts[b+11], verts[b+8], verts[b+5], verts[b+2]), rad_d);
        } else {
            vx = _mm512_set_pd(verts[b+21]*radius, verts[b+18]*radius, verts[b+15]*radius, verts[b+12]*radius, verts[b+9]*radius, verts[b+6]*radius, verts[b+3]*radius, verts[b+0]*radius);
            vy = _mm512_set_pd(verts[b+22]*radius, verts[b+19]*radius, verts[b+16]*radius, verts[b+13]*radius, verts[b+10]*radius, verts[b+7]*radius, verts[b+4]*radius, verts[b+1]*radius);
            vz = _mm512_set_pd(verts[b+23]*radius, verts[b+20]*radius, verts[b+17]*radius, verts[b+14]*radius, verts[b+11]*radius, verts[b+8]*radius, verts[b+5]*radius, verts[b+2]*radius);
        }
        vx = _mm512_mul_pd(vx, m1x); vy = _mm512_mul_pd(vy, m1y); vz = _mm512_mul_pd(vz, m1z);
        if (has_mul2 != 0) { vx = _mm512_mul_pd(vx, m2x); vy = _mm512_mul_pd(vy, m2y); vz = _mm512_mul_pd(vz, m2z); }
        if (has_freq != 0) { vx = _mm512_mul_pd(vx, fq); vy = _mm512_mul_pd(vy, fq); vz = _mm512_mul_pd(vz, fq); }
        if (!eval_op_avx512_8(perm32, mod12, vx, vy, vz, op, octaves, init_amp, delta_amp, delta_wlen, out_values + i)) {
            return false;
        }
    }
    for (; i < count; ++i) {
        const std::size_t b = static_cast<std::size_t>(i) * 3u;
        double vx, vy, vz, v = 0.0;
        if constexpr (WidenFirst) {
            const double rd = static_cast<double>(radius);
            vx = static_cast<double>(verts[b+0]) * rd;
            vy = static_cast<double>(verts[b+1]) * rd;
            vz = static_cast<double>(verts[b+2]) * rd;
        } else {
            vx = static_cast<double>(verts[b+0] * radius);
            vy = static_cast<double>(verts[b+1] * radius);
            vz = static_cast<double>(verts[b+2] * radius);
        }
        vx *= m1x_s; vy *= m1y_s; vz *= m1z_s;
        if (has_mul2 != 0) { vx *= m2x_s; vy *= m2y_s; vz *= m2z_s; }
        if (has_freq != 0) { vx *= fq_s; vy *= fq_s; vz *= fq_s; }
        if (!eval_op_s(perm32, mod12, vx, vy, vz, op, octaves, init_amp, delta_amp, delta_wlen, v)) return false;
        out_values[i] = v;
    }
    return true;
}

}  // namespace

bool tw_simplex3_eval_soa_avx512(
    const std::int32_t* perm32, const std::int32_t* perm_mod12_32,
    const double* px, const double* py, const double* pz, std::uint32_t count,
    std::int32_t op, std::int32_t octaves,
    double initial_amp, double delta_amp, double delta_wlen, double* out_values) noexcept {
    std::uint32_t i = 0u;
    for (; count - i >= 8u; i += 8u) {
        if (!eval_op_avx512_8(perm32, perm_mod12_32,
                              _mm512_loadu_pd(px + i), _mm512_loadu_pd(py + i), _mm512_loadu_pd(pz + i),
                              op, octaves, initial_amp, delta_amp, delta_wlen, out_values + i)) {
            return false;
        }
    }
    for (; i < count; ++i) {
        double v = 0.0;
        if (!eval_op_s(perm32, perm_mod12_32, px[i], py[i], pz[i], op, octaves, initial_amp, delta_amp, delta_wlen, v)) {
            return false;
        }
        out_values[i] = v;
    }
    return true;
}

bool tw_simplex3_eval_vec3_exact_avx512(
    const std::int32_t* perm32, const std::int32_t* perm_mod12_32,
    const float* vertices_xyz, std::uint32_t count, float planet_radius,
    std::int32_t widen_before_radius_mul,
    double mul1_x, double mul1_y, double mul1_z, std::int32_t has_mul2,
    double mul2_x, double mul2_y, double mul2_z, std::int32_t has_freq, double freq,
    std::int32_t op, std::int32_t octaves,
    double initial_amp, double delta_amp, double delta_wlen, double* out_values) noexcept {
    if (widen_before_radius_mul != 0) {
        return eval_vec3_avx512_impl<true>(perm32, perm_mod12_32, vertices_xyz, count, planet_radius,
            mul1_x, mul1_y, mul1_z, has_mul2, mul2_x, mul2_y, mul2_z, has_freq, freq,
            op, octaves, initial_amp, delta_amp, delta_wlen, out_values);
    }
    return eval_vec3_avx512_impl<false>(perm32, perm_mod12_32, vertices_xyz, count, planet_radius,
        mul1_x, mul1_y, mul1_z, has_mul2, mul2_x, mul2_y, mul2_z, has_freq, freq,
        op, octaves, initial_amp, delta_amp, delta_wlen, out_values);
}
