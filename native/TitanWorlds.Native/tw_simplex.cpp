#include "tw_native.h"
#include "tw_native_internal.h"

#include <cmath>
#include <cstdint>
#include <immintrin.h>
#include <limits>

namespace {

// Exact constants verified from DSP 0.10.35.29659 Assembly-CSharp.SimplexNoise..cctor & Noise(3D).
constexpr double kF3 = 0.3333333333333333;
constexpr double kG3 = 0.16666666666666666;
constexpr double kTwoG3 = 2.0 * kG3;
constexpr double kThreeG3 = 3.0 * kG3;
constexpr double kCornerRadius = 0.6;
constexpr double kNoiseScale3D = 32.696434;
// Check skewed coordinates only. INT_MIN is representable, and cannot
// require the negative-fraction correction. +2^31 is exclusive.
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

static bool validate_tables(const std::int32_t* perm32, const std::int32_t* perm_mod12_32) noexcept {
    if (!perm32 || !perm_mod12_32) {
        return false;
    }
    for (int i = 0; i < 512; ++i) {
        if (static_cast<std::uint32_t>(perm32[i]) > 255u ||
            static_cast<std::uint32_t>(perm_mod12_32[i]) > 11u) {
            return false;
        }
    }
    return true;
}

static bool validate_args(
    std::uint32_t abi,
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    std::uint32_t count,
    std::int32_t op,
    std::int32_t octaves,
    double* out_values,
    std::int32_t mode) noexcept {
    if (abi != TW_NATIVE_ABI_VERSION) {
        return false;
    }
    if (op < TW_SIMPLEX_OP_NOISE3 || op > TW_SIMPLEX_OP_RIDGED3) {
        return false;
    }
    if (mode != TW_NATIVE_MODE_SCALAR && mode != TW_NATIVE_MODE_SSE2 &&
        mode != TW_NATIVE_MODE_AVX2 && mode != TW_NATIVE_MODE_AVX512) {
        return false;
    }
    if (op != TW_SIMPLEX_OP_NOISE3 && octaves < 0) {
        return false;
    }
    if (count > 0u && !out_values) {
        return false;
    }
    if (count > 0u && !validate_tables(perm32, perm_mod12_32)) {
        return false;
    }
    return true;
}

static inline bool fastfloor_safe(double x, std::int32_t& out_i) noexcept {
    // Reject NaN, +/-Inf, and values outside [-kFastFloorSafeLimit, +kFastFloorSafeLimit)
    // before converting to int32_t so neither the cast nor (xi - 1) can invoke UB.
    if (!(x >= -kFastFloorSafeLimit && x < kFastFloorSafeLimit)) {
        return false;
    }
    const std::int32_t xi = static_cast<std::int32_t>(x);
    out_i = (x < static_cast<double>(xi)) ? (xi - 1) : xi;
    return true;
}

static inline bool ijk_sum_safe(std::int32_t i, std::int32_t j, std::int32_t k, std::int32_t& out_sum) noexcept {
    // Match C# left-to-right (i + j) + k only when neither intermediate addition overflows int32_t.
    const std::int64_t ij = static_cast<std::int64_t>(i) + static_cast<std::int64_t>(j);
    if (ij < kInt32Min || ij > kInt32Max) {
        return false;
    }
    const std::int64_t ijk = ij + static_cast<std::int64_t>(k);
    if (ijk < kInt32Min || ijk > kInt32Max) {
        return false;
    }
    out_sum = static_cast<std::int32_t>(ijk);
    return true;
}

static inline double corner_scalar(std::int32_t gi, double x, double y, double z) noexcept {
    double t = ((kCornerRadius - (x * x)) - (y * y)) - (z * z);
    if (t < 0.0) {
        return 0.0;
    }
    t = t * t;
    const double dot = ((kGradX[gi] * x) + (kGradY[gi] * y)) + (kGradZ[gi] * z);
    return (t * t) * dot;
}

static inline bool noise3_scalar(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    double xin,
    double yin,
    double zin,
    double& out) noexcept {
    if (!std::isfinite(xin) || !std::isfinite(yin) || !std::isfinite(zin)) {
        return false;
    }
    const double s = ((xin + yin) + zin) * kF3;
    std::int32_t i = 0, j = 0, k = 0;
    if (!fastfloor_safe(xin + s, i) || !fastfloor_safe(yin + s, j) || !fastfloor_safe(zin + s, k)) {
        return false;
    }
    std::int32_t ijk = 0;
    if (!ijk_sum_safe(i, j, k, ijk)) {
        return false;
    }
    const double t = static_cast<double>(ijk) * kG3;
    const double X0 = static_cast<double>(i) - t;
    const double Y0 = static_cast<double>(j) - t;
    const double Z0 = static_cast<double>(k) - t;
    const double x0 = xin - X0;
    const double y0 = yin - Y0;
    const double z0 = zin - Z0;

    std::int32_t i1, j1, k1, i2, j2, k2;
    if (x0 >= y0) {
        if (y0 >= z0) {
            i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 1; k2 = 0;
        } else if (x0 >= z0) {
            i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 0; k2 = 1;
        } else {
            i1 = 0; j1 = 0; k1 = 1; i2 = 1; j2 = 0; k2 = 1;
        }
    } else {
        if (y0 < z0) {
            i1 = 0; j1 = 0; k1 = 1; i2 = 0; j2 = 1; k2 = 1;
        } else if (x0 < z0) {
            i1 = 0; j1 = 1; k1 = 0; i2 = 0; j2 = 1; k2 = 1;
        } else {
            i1 = 0; j1 = 1; k1 = 0; i2 = 1; j2 = 1; k2 = 0;
        }
    }

    const double x1 = (x0 - static_cast<double>(i1)) + kG3;
    const double y1 = (y0 - static_cast<double>(j1)) + kG3;
    const double z1 = (z0 - static_cast<double>(k1)) + kG3;
    const double x2 = (x0 - static_cast<double>(i2)) + kTwoG3;
    const double y2 = (y0 - static_cast<double>(j2)) + kTwoG3;
    const double z2 = (z0 - static_cast<double>(k2)) + kTwoG3;
    const double x3 = (x0 - 1.0) + kThreeG3;
    const double y3 = (y0 - 1.0) + kThreeG3;
    const double z3 = (z0 - 1.0) + kThreeG3;

    const std::int32_t ii = i & 255;
    const std::int32_t jj = j & 255;
    const std::int32_t kk = k & 255;

    const std::int32_t gi0 = perm_mod12_32[ii + perm32[jj + perm32[kk]]];
    const std::int32_t gi1 = perm_mod12_32[ii + i1 + perm32[jj + j1 + perm32[kk + k1]]];
    const std::int32_t gi2 = perm_mod12_32[ii + i2 + perm32[jj + j2 + perm32[kk + k2]]];
    const std::int32_t gi3 = perm_mod12_32[ii + 1 + perm32[jj + 1 + perm32[kk + 1]]];

    const double n0 = corner_scalar(gi0, x0, y0, z0);
    const double n1 = corner_scalar(gi1, x1, y1, z1);
    const double n2 = corner_scalar(gi2, x2, y2, z2);
    const double n3 = corner_scalar(gi3, x3, y3, z3);
    out = kNoiseScale3D * (((n0 + n1) + n2) + n3);
    return true;
}

static bool eval_op_scalar(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    double x,
    double y,
    double z,
    std::int32_t op,
    std::int32_t octaves,
    double initial_amp,
    double delta_amp,
    double delta_wlen,
    double& out) noexcept {
    if (op == TW_SIMPLEX_OP_NOISE3) {
        return noise3_scalar(perm32, perm_mod12_32, x, y, z, out);
    }
    double sum = 0.0;
    double amp = (op == TW_SIMPLEX_OP_FBM3) ? 0.5 : initial_amp;
    if (op == TW_SIMPLEX_OP_RIDGED3) {
        for (std::int32_t o = 0; o < octaves; ++o) {
            double n = 0.0;
            if (!noise3_scalar(perm32, perm_mod12_32, x, y, z, n)) {
                return false;
            }
            sum += std::fabs(n * amp);
            amp *= delta_amp;
            x *= delta_wlen;
            y *= delta_wlen;
            z *= delta_wlen;
        }
    } else {
        for (std::int32_t o = 0; o < octaves; ++o) {
            double n = 0.0;
            if (!noise3_scalar(perm32, perm_mod12_32, x, y, z, n)) {
                return false;
            }
            sum += n * amp;
            amp *= delta_amp;
            x *= delta_wlen;
            y *= delta_wlen;
            z *= delta_wlen;
        }
    }
    out = sum;
    return true;
}

template <bool WidenFirst>
static inline void transform_vertex_scalar(
    const float* vertices_xyz,
    std::uint32_t idx,
    float radius,
    double mul1_x, double mul1_y, double mul1_z,
    std::int32_t has_mul2,
    double mul2_x, double mul2_y, double mul2_z,
    std::int32_t has_freq,
    double freq,
    double& ox, double& oy, double& oz) noexcept {
    const std::size_t base = static_cast<std::size_t>(idx) * 3u;
    double vx, vy, vz;
    if constexpr (WidenFirst) {
        const double rd = static_cast<double>(radius);
        vx = static_cast<double>(vertices_xyz[base + 0u]) * rd;
        vy = static_cast<double>(vertices_xyz[base + 1u]) * rd;
        vz = static_cast<double>(vertices_xyz[base + 2u]) * rd;
    } else {
        vx = static_cast<double>(vertices_xyz[base + 0u] * radius);
        vy = static_cast<double>(vertices_xyz[base + 1u] * radius);
        vz = static_cast<double>(vertices_xyz[base + 2u] * radius);
    }
    vx *= mul1_x;
    vy *= mul1_y;
    vz *= mul1_z;
    if (has_mul2 != 0) {
        vx *= mul2_x;
        vy *= mul2_y;
        vz *= mul2_z;
    }
    if (has_freq != 0) {
        vx *= freq;
        vy *= freq;
        vz *= freq;
    }
    ox = vx;
    oy = vy;
    oz = vz;
}

__attribute__((target("sse2,no-fma")))
static inline __m128i fastfloor_sse2(__m128d x) noexcept {
    // Matches SimplexNoise.fastfloor IL exactly without SSE4.1.
    const __m128i xi = _mm_cvttpd_epi32(x);
    const __m128d xid = _mm_cvtepi32_pd(xi);
    const __m128d lt = _mm_cmplt_pd(x, xid);
    // Double-to-int mask for lower 2 lanes: shuffle cmp result into 32-bit lanes.
    const int mask = _mm_movemask_pd(lt);
    const std::int32_t l0 = _mm_cvtsi128_si32(xi) - (mask & 1);
    const std::int32_t l1 = _mm_cvtsi128_si32(_mm_srli_si128(xi, 4)) - ((mask >> 1) & 1);
    return _mm_set_epi32(0, 0, l1, l0);
}

__attribute__((target("sse2,no-fma")))
static inline __m128d corner_sse2(
    std::int32_t gi0, std::int32_t gi1, __m128d x, __m128d y, __m128d z) noexcept {
    const __m128d radius = _mm_set1_pd(kCornerRadius);
    const __m128d zero = _mm_setzero_pd();
    __m128d t = _mm_sub_pd(_mm_sub_pd(_mm_sub_pd(radius, _mm_mul_pd(x, x)), _mm_mul_pd(y, y)), _mm_mul_pd(z, z));
    const __m128d active = _mm_cmpnlt_pd(t, zero);  // matches bge.un (includes NaN propagation)
    const __m128d t2 = _mm_mul_pd(t, t);
    const __m128d t4 = _mm_mul_pd(t2, t2);
    const __m128d gx = _mm_set_pd(kGradX[gi1], kGradX[gi0]);
    const __m128d gy = _mm_set_pd(kGradY[gi1], kGradY[gi0]);
    const __m128d gz = _mm_set_pd(kGradZ[gi1], kGradZ[gi0]);
    const __m128d dot = _mm_add_pd(_mm_add_pd(_mm_mul_pd(gx, x), _mm_mul_pd(gy, y)), _mm_mul_pd(gz, z));
    return _mm_and_pd(active, _mm_mul_pd(t4, dot));
}

__attribute__((target("sse2,no-fma")))
static inline bool in_safe_range_sse2(__m128d x) noexcept {
    const __m128d lo = _mm_set1_pd(-kFastFloorSafeLimit);
    const __m128d hi = _mm_set1_pd(kFastFloorSafeLimit);
    // Ordered comparisons reject NaN, +/-Inf, and values outside [-kFastFloorSafeLimit, +kFastFloorSafeLimit).
    const __m128d ok = _mm_and_pd(_mm_cmpge_pd(x, lo), _mm_cmplt_pd(x, hi));
    return _mm_movemask_pd(ok) == 3;
}

__attribute__((target("sse2,no-fma"), always_inline))
static inline bool noise3_sse2(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    __m128d xin, __m128d yin, __m128d zin,
    __m128d& out) noexcept {
    const __m128d f3 = _mm_set1_pd(kF3);
    const __m128d g3 = _mm_set1_pd(kG3);
    const __m128d two_g3 = _mm_set1_pd(kTwoG3);
    const __m128d three_g3 = _mm_set1_pd(kThreeG3);
    const __m128d one = _mm_set1_pd(1.0);
    const __m128d zero = _mm_setzero_pd();

    const __m128d s = _mm_mul_pd(_mm_add_pd(_mm_add_pd(xin, yin), zin), f3);
    const __m128d xs = _mm_add_pd(xin, s);
    const __m128d ys = _mm_add_pd(yin, s);
    const __m128d zs = _mm_add_pd(zin, s);
    if (!in_safe_range_sse2(xs) || !in_safe_range_sse2(ys) || !in_safe_range_sse2(zs)) {
        return false;
    }

    const __m128i iv = fastfloor_sse2(xs);
    const __m128i jv = fastfloor_sse2(ys);
    const __m128i kv = fastfloor_sse2(zs);
    std::int32_t ia[4], ja[4], ka[4], ijka[4];
    _mm_storeu_si128(reinterpret_cast<__m128i*>(ia), iv);
    _mm_storeu_si128(reinterpret_cast<__m128i*>(ja), jv);
    _mm_storeu_si128(reinterpret_cast<__m128i*>(ka), kv);
    if (!ijk_sum_safe(ia[0], ja[0], ka[0], ijka[0]) ||
        !ijk_sum_safe(ia[1], ja[1], ka[1], ijka[1])) {
        return false;
    }

    const __m128d id = _mm_cvtepi32_pd(iv);
    const __m128d jd = _mm_cvtepi32_pd(jv);
    const __m128d kd = _mm_cvtepi32_pd(kv);
    const __m128d t = _mm_mul_pd(_mm_cvtepi32_pd(_mm_set_epi32(0, 0, ijka[1], ijka[0])), g3);

    const __m128d x0 = _mm_sub_pd(xin, _mm_sub_pd(id, t));
    const __m128d y0 = _mm_sub_pd(yin, _mm_sub_pd(jd, t));
    const __m128d z0 = _mm_sub_pd(zin, _mm_sub_pd(kd, t));

    // Exact 6-way simplex classification using ordered >= / < matching IL blt.un / bge.un.
    double x0a[2], y0a[2], z0a[2];
    _mm_storeu_pd(x0a, x0);
    _mm_storeu_pd(y0a, y0);
    _mm_storeu_pd(z0a, z0);

    std::int32_t i1[2], j1[2], k1[2], i2[2], j2[2], k2[2];
    std::int32_t gi0[2], gi1[2], gi2[2], gi3[2];
    for (int lane = 0; lane < 2; ++lane) {
        if (x0a[lane] >= y0a[lane]) {
            if (y0a[lane] >= z0a[lane]) {
                i1[lane] = 1; j1[lane] = 0; k1[lane] = 0; i2[lane] = 1; j2[lane] = 1; k2[lane] = 0;
            } else if (x0a[lane] >= z0a[lane]) {
                i1[lane] = 1; j1[lane] = 0; k1[lane] = 0; i2[lane] = 1; j2[lane] = 0; k2[lane] = 1;
            } else {
                i1[lane] = 0; j1[lane] = 0; k1[lane] = 1; i2[lane] = 1; j2[lane] = 0; k2[lane] = 1;
            }
        } else {
            if (y0a[lane] < z0a[lane]) {
                i1[lane] = 0; j1[lane] = 0; k1[lane] = 1; i2[lane] = 0; j2[lane] = 1; k2[lane] = 1;
            } else if (x0a[lane] < z0a[lane]) {
                i1[lane] = 0; j1[lane] = 1; k1[lane] = 0; i2[lane] = 0; j2[lane] = 1; k2[lane] = 1;
            } else {
                i1[lane] = 0; j1[lane] = 1; k1[lane] = 0; i2[lane] = 1; j2[lane] = 1; k2[lane] = 0;
            }
        }
        const std::int32_t ii = ia[lane] & 255;
        const std::int32_t jj = ja[lane] & 255;
        const std::int32_t kk = ka[lane] & 255;
        gi0[lane] = perm_mod12_32[ii + perm32[jj + perm32[kk]]];
        gi1[lane] = perm_mod12_32[ii + i1[lane] + perm32[jj + j1[lane] + perm32[kk + k1[lane]]]];
        gi2[lane] = perm_mod12_32[ii + i2[lane] + perm32[jj + j2[lane] + perm32[kk + k2[lane]]]];
        gi3[lane] = perm_mod12_32[ii + 1 + perm32[jj + 1 + perm32[kk + 1]]];
    }

    const __m128d i1d = _mm_set_pd(static_cast<double>(i1[1]), static_cast<double>(i1[0]));
    const __m128d j1d = _mm_set_pd(static_cast<double>(j1[1]), static_cast<double>(j1[0]));
    const __m128d k1d = _mm_set_pd(static_cast<double>(k1[1]), static_cast<double>(k1[0]));
    const __m128d i2d = _mm_set_pd(static_cast<double>(i2[1]), static_cast<double>(i2[0]));
    const __m128d j2d = _mm_set_pd(static_cast<double>(j2[1]), static_cast<double>(j2[0]));
    const __m128d k2d = _mm_set_pd(static_cast<double>(k2[1]), static_cast<double>(k2[0]));
    (void)zero;

    const __m128d x1 = _mm_add_pd(_mm_sub_pd(x0, i1d), g3);
    const __m128d y1 = _mm_add_pd(_mm_sub_pd(y0, j1d), g3);
    const __m128d z1 = _mm_add_pd(_mm_sub_pd(z0, k1d), g3);
    const __m128d x2 = _mm_add_pd(_mm_sub_pd(x0, i2d), two_g3);
    const __m128d y2 = _mm_add_pd(_mm_sub_pd(y0, j2d), two_g3);
    const __m128d z2 = _mm_add_pd(_mm_sub_pd(z0, k2d), two_g3);
    const __m128d x3 = _mm_add_pd(_mm_sub_pd(x0, one), three_g3);
    const __m128d y3 = _mm_add_pd(_mm_sub_pd(y0, one), three_g3);
    const __m128d z3 = _mm_add_pd(_mm_sub_pd(z0, one), three_g3);

    const __m128d n0 = corner_sse2(gi0[0], gi0[1], x0, y0, z0);
    const __m128d n1 = corner_sse2(gi1[0], gi1[1], x1, y1, z1);
    const __m128d n2 = corner_sse2(gi2[0], gi2[1], x2, y2, z2);
    const __m128d n3 = corner_sse2(gi3[0], gi3[1], x3, y3, z3);
    out = _mm_mul_pd(_mm_set1_pd(kNoiseScale3D), _mm_add_pd(_mm_add_pd(_mm_add_pd(n0, n1), n2), n3));
    return true;
}

__attribute__((target("sse2,no-fma"), always_inline))
static inline bool eval_op_sse2_2(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    __m128d x, __m128d y, __m128d z,
    std::int32_t op,
    std::int32_t octaves,
    double initial_amp,
    double delta_amp,
    double delta_wlen,
    double* out_pair) noexcept {
    if (op == TW_SIMPLEX_OP_NOISE3) {
        __m128d val;
        if (!noise3_sse2(perm32, perm_mod12_32, x, y, z, val)) {
            return false;
        }
        _mm_storeu_pd(out_pair, val);
        return true;
    }

    const __m128d abs_mask = _mm_castsi128_pd(_mm_set1_epi64x(0x7FFFFFFFFFFFFFFFLL));
    const __m128d d_wlen = _mm_set1_pd(delta_wlen);
    __m128d sum = _mm_setzero_pd();
    double amp = (op == TW_SIMPLEX_OP_FBM3) ? 0.5 : initial_amp;
    for (std::int32_t o = 0; o < octaves; ++o) {
        __m128d n;
        if (!noise3_sse2(perm32, perm_mod12_32, x, y, z, n)) {
            return false;
        }
        __m128d term = _mm_mul_pd(n, _mm_set1_pd(amp));
        if (op == TW_SIMPLEX_OP_RIDGED3) {
            term = _mm_and_pd(term, abs_mask);
        }
        sum = _mm_add_pd(sum, term);
        amp *= delta_amp;
        x = _mm_mul_pd(x, d_wlen);
        y = _mm_mul_pd(y, d_wlen);
        z = _mm_mul_pd(z, d_wlen);
    }
    _mm_storeu_pd(out_pair, sum);
    return true;
}

__attribute__((target("avx2,no-fma")))
static inline bool in_safe_range_avx2(__m256d x) noexcept {
    const __m256d lo = _mm256_set1_pd(-kFastFloorSafeLimit);
    const __m256d hi = _mm256_set1_pd(kFastFloorSafeLimit);
    const __m256d ok = _mm256_and_pd(_mm256_cmp_pd(x, lo, _CMP_GE_OQ), _mm256_cmp_pd(x, hi, _CMP_LT_OQ));
    return _mm256_movemask_pd(ok) == 15;
}

__attribute__((target("avx2,no-fma")))
static inline __m256d corner_avx2(
    const std::int32_t gi[4], __m256d x, __m256d y, __m256d z) noexcept {
    const __m256d radius = _mm256_set1_pd(kCornerRadius);
    const __m256d zero = _mm256_setzero_pd();
    __m256d t = _mm256_sub_pd(_mm256_sub_pd(_mm256_sub_pd(radius, _mm256_mul_pd(x, x)), _mm256_mul_pd(y, y)),
                              _mm256_mul_pd(z, z));
    // _CMP_NLT_UQ matches IL bge.un: true when t >= 0 OR t is NaN.
    const __m256d active = _mm256_cmp_pd(t, zero, _CMP_NLT_UQ);
    const __m256d t2 = _mm256_mul_pd(t, t);
    const __m256d t4 = _mm256_mul_pd(t2, t2);
    const __m256d gx = _mm256_set_pd(kGradX[gi[3]], kGradX[gi[2]], kGradX[gi[1]], kGradX[gi[0]]);
    const __m256d gy = _mm256_set_pd(kGradY[gi[3]], kGradY[gi[2]], kGradY[gi[1]], kGradY[gi[0]]);
    const __m256d gz = _mm256_set_pd(kGradZ[gi[3]], kGradZ[gi[2]], kGradZ[gi[1]], kGradZ[gi[0]]);
    const __m256d dot = _mm256_add_pd(_mm256_add_pd(_mm256_mul_pd(gx, x), _mm256_mul_pd(gy, y)),
                                      _mm256_mul_pd(gz, z));
    return _mm256_and_pd(active, _mm256_mul_pd(t4, dot));
}

__attribute__((target("avx2,no-fma"), always_inline))
static inline bool noise3_avx2(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    __m256d xin, __m256d yin, __m256d zin,
    __m256d& out) noexcept {
    const __m256d f3 = _mm256_set1_pd(kF3);
    const __m256d g3 = _mm256_set1_pd(kG3);
    const __m256d two_g3 = _mm256_set1_pd(kTwoG3);
    const __m256d three_g3 = _mm256_set1_pd(kThreeG3);
    const __m256d one = _mm256_set1_pd(1.0);
    const __m256d zero = _mm256_setzero_pd();

    const __m256d s = _mm256_mul_pd(_mm256_add_pd(_mm256_add_pd(xin, yin), zin), f3);
    const __m256d xs = _mm256_add_pd(xin, s);
    const __m256d ys = _mm256_add_pd(yin, s);
    const __m256d zs = _mm256_add_pd(zin, s);
    if (!in_safe_range_avx2(xs) || !in_safe_range_avx2(ys) || !in_safe_range_avx2(zs)) {
        return false;
    }

    const __m256d id = _mm256_floor_pd(xs);
    const __m256d jd = _mm256_floor_pd(ys);
    const __m256d kd = _mm256_floor_pd(zs);
    const __m128i iv = _mm256_cvttpd_epi32(id);
    const __m128i jv = _mm256_cvttpd_epi32(jd);
    const __m128i kv = _mm256_cvttpd_epi32(kd);
    std::int32_t ia[4], ja[4], ka[4], ijka[4];
    _mm_storeu_si128(reinterpret_cast<__m128i*>(ia), iv);
    _mm_storeu_si128(reinterpret_cast<__m128i*>(ja), jv);
    _mm_storeu_si128(reinterpret_cast<__m128i*>(ka), kv);
    for (int lane = 0; lane < 4; ++lane) {
        if (!ijk_sum_safe(ia[lane], ja[lane], ka[lane], ijka[lane])) {
            return false;
        }
    }
    const __m128i ijk = _mm_loadu_si128(reinterpret_cast<const __m128i*>(ijka));
    const __m256d t = _mm256_mul_pd(_mm256_cvtepi32_pd(ijk), g3);

    const __m256d x0 = _mm256_sub_pd(xin, _mm256_sub_pd(id, t));
    const __m256d y0 = _mm256_sub_pd(yin, _mm256_sub_pd(jd, t));
    const __m256d z0 = _mm256_sub_pd(zin, _mm256_sub_pd(kd, t));

    // Branchless 6-way simplex selection matching exact ordered comparisons.
    const __m256d xy = _mm256_cmp_pd(x0, y0, _CMP_GE_OQ);  // x0 >= y0
    const __m256d yz = _mm256_cmp_pd(y0, z0, _CMP_GE_OQ);  // y0 >= z0
    const __m256d xz = _mm256_cmp_pd(x0, z0, _CMP_GE_OQ);  // x0 >= z0
    const __m256d y_lt_z = _mm256_cmp_pd(y0, z0, _CMP_LT_OQ);  // y0 < z0
    const __m256d x_lt_z = _mm256_cmp_pd(x0, z0, _CMP_LT_OQ);  // x0 < z0

    // Case table (matching SimplexNoise.Noise IL):
    // xy:
    //   yz:          i1=1,j1=0,k1=0  i2=1,j2=1,k2=0
    //   !yz && xz:   i1=1,j1=0,k1=0  i2=1,j2=0,k2=1
    //   !yz && !xz:  i1=0,j1=0,k1=1  i2=1,j2=0,k2=1
    // !xy:
    //   y_lt_z:           i1=0,j1=0,k1=1  i2=0,j2=1,k2=1
    //   !y_lt_z && x_lt_z: i1=0,j1=1,k1=0  i2=0,j2=1,k2=1
    //   !y_lt_z && !x_lt_z:i1=0,j1=1,k1=0  i2=1,j2=1,k2=0
    const __m256d m_i1 = _mm256_and_pd(xy, _mm256_or_pd(yz, xz));
    const __m256d m_j1 = _mm256_andnot_pd(xy, _mm256_andnot_pd(y_lt_z, _mm256_cmp_pd(x0, x0, _CMP_EQ_OQ)));
    const __m256d m_k1 = _mm256_or_pd(_mm256_and_pd(xy, _mm256_andnot_pd(yz, _mm256_andnot_pd(xz, _mm256_cmp_pd(x0, x0, _CMP_EQ_OQ)))),
                                      _mm256_andnot_pd(xy, y_lt_z));
    const __m256d m_i2 = _mm256_or_pd(xy, _mm256_andnot_pd(y_lt_z, _mm256_andnot_pd(x_lt_z, _mm256_cmp_pd(x0, x0, _CMP_EQ_OQ))));
    const __m256d m_j2 = _mm256_or_pd(_mm256_and_pd(xy, yz), _mm256_andnot_pd(xy, _mm256_cmp_pd(x0, x0, _CMP_EQ_OQ)));
    const __m256d m_k2 = _mm256_or_pd(_mm256_and_pd(xy, _mm256_andnot_pd(yz, _mm256_cmp_pd(x0, x0, _CMP_EQ_OQ))),
                                      _mm256_andnot_pd(xy, _mm256_or_pd(y_lt_z, x_lt_z)));

    const __m256d i1d = _mm256_blendv_pd(zero, one, m_i1);
    const __m256d j1d = _mm256_blendv_pd(zero, one, m_j1);
    const __m256d k1d = _mm256_blendv_pd(zero, one, m_k1);
    const __m256d i2d = _mm256_blendv_pd(zero, one, m_i2);
    const __m256d j2d = _mm256_blendv_pd(zero, one, m_j2);
    const __m256d k2d = _mm256_blendv_pd(zero, one, m_k2);

    const __m128i mask255 = _mm_set1_epi32(255);
    const __m128i ones_i = _mm_set1_epi32(1);
    const __m128i ii_v = _mm_and_si128(iv, mask255);
    const __m128i jj_v = _mm_and_si128(jv, mask255);
    const __m128i kk_v = _mm_and_si128(kv, mask255);
    const __m128i i1_v = _mm256_cvttpd_epi32(i1d);
    const __m128i j1_v = _mm256_cvttpd_epi32(j1d);
    const __m128i k1_v = _mm256_cvttpd_epi32(k1d);
    const __m128i i2_v = _mm256_cvttpd_epi32(i2d);
    const __m128i j2_v = _mm256_cvttpd_epi32(j2d);
    const __m128i k2_v = _mm256_cvttpd_epi32(k2d);

    // Safe 32-bit gathers strictly over validated int32_t[512] tables (max index = 256 + 255 = 511).
    const __m128i pk0 = _mm_i32gather_epi32(perm32, kk_v, 4);
    const __m128i pj0 = _mm_i32gather_epi32(perm32, _mm_add_epi32(jj_v, pk0), 4);
    const __m128i gi0_v = _mm_i32gather_epi32(perm_mod12_32, _mm_add_epi32(ii_v, pj0), 4);

    const __m128i pk1 = _mm_i32gather_epi32(perm32, _mm_add_epi32(kk_v, k1_v), 4);
    const __m128i pj1 = _mm_i32gather_epi32(perm32, _mm_add_epi32(_mm_add_epi32(jj_v, j1_v), pk1), 4);
    const __m128i gi1_v = _mm_i32gather_epi32(perm_mod12_32, _mm_add_epi32(_mm_add_epi32(ii_v, i1_v), pj1), 4);

    const __m128i pk2 = _mm_i32gather_epi32(perm32, _mm_add_epi32(kk_v, k2_v), 4);
    const __m128i pj2 = _mm_i32gather_epi32(perm32, _mm_add_epi32(_mm_add_epi32(jj_v, j2_v), pk2), 4);
    const __m128i gi2_v = _mm_i32gather_epi32(perm_mod12_32, _mm_add_epi32(_mm_add_epi32(ii_v, i2_v), pj2), 4);

    const __m128i pk3 = _mm_i32gather_epi32(perm32, _mm_add_epi32(kk_v, ones_i), 4);
    const __m128i pj3 = _mm_i32gather_epi32(perm32, _mm_add_epi32(_mm_add_epi32(jj_v, ones_i), pk3), 4);
    const __m128i gi3_v = _mm_i32gather_epi32(perm_mod12_32, _mm_add_epi32(_mm_add_epi32(ii_v, ones_i), pj3), 4);

    std::int32_t gi0[4], gi1[4], gi2[4], gi3[4];
    _mm_storeu_si128(reinterpret_cast<__m128i*>(gi0), gi0_v);
    _mm_storeu_si128(reinterpret_cast<__m128i*>(gi1), gi1_v);
    _mm_storeu_si128(reinterpret_cast<__m128i*>(gi2), gi2_v);
    _mm_storeu_si128(reinterpret_cast<__m128i*>(gi3), gi3_v);

    const __m256d x1 = _mm256_add_pd(_mm256_sub_pd(x0, i1d), g3);
    const __m256d y1 = _mm256_add_pd(_mm256_sub_pd(y0, j1d), g3);
    const __m256d z1 = _mm256_add_pd(_mm256_sub_pd(z0, k1d), g3);
    const __m256d x2 = _mm256_add_pd(_mm256_sub_pd(x0, i2d), two_g3);
    const __m256d y2 = _mm256_add_pd(_mm256_sub_pd(y0, j2d), two_g3);
    const __m256d z2 = _mm256_add_pd(_mm256_sub_pd(z0, k2d), two_g3);
    const __m256d x3 = _mm256_add_pd(_mm256_sub_pd(x0, one), three_g3);
    const __m256d y3 = _mm256_add_pd(_mm256_sub_pd(y0, one), three_g3);
    const __m256d z3 = _mm256_add_pd(_mm256_sub_pd(z0, one), three_g3);

    const __m256d n0 = corner_avx2(gi0, x0, y0, z0);
    const __m256d n1 = corner_avx2(gi1, x1, y1, z1);
    const __m256d n2 = corner_avx2(gi2, x2, y2, z2);
    const __m256d n3 = corner_avx2(gi3, x3, y3, z3);
    out = _mm256_mul_pd(_mm256_set1_pd(kNoiseScale3D),
                        _mm256_add_pd(_mm256_add_pd(_mm256_add_pd(n0, n1), n2), n3));
    return true;
}

__attribute__((target("avx2,no-fma"), always_inline))
static inline bool eval_op_avx2_4(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    __m256d x, __m256d y, __m256d z,
    std::int32_t op,
    std::int32_t octaves,
    double initial_amp,
    double delta_amp,
    double delta_wlen,
    double* out_quad) noexcept {
    if (op == TW_SIMPLEX_OP_NOISE3) {
        __m256d val;
        if (!noise3_avx2(perm32, perm_mod12_32, x, y, z, val)) {
            return false;
        }
        _mm256_storeu_pd(out_quad, val);
        return true;
    }

    const __m256d abs_mask = _mm256_castsi256_pd(_mm256_set1_epi64x(0x7FFFFFFFFFFFFFFFLL));
    const __m256d d_wlen = _mm256_set1_pd(delta_wlen);
    __m256d sum = _mm256_setzero_pd();
    double amp = (op == TW_SIMPLEX_OP_FBM3) ? 0.5 : initial_amp;
    for (std::int32_t o = 0; o < octaves; ++o) {
        __m256d n;
        if (!noise3_avx2(perm32, perm_mod12_32, x, y, z, n)) {
            return false;
        }
        __m256d term = _mm256_mul_pd(n, _mm256_set1_pd(amp));
        if (op == TW_SIMPLEX_OP_RIDGED3) {
            term = _mm256_and_pd(term, abs_mask);
        }
        sum = _mm256_add_pd(sum, term);
        amp *= delta_amp;
        x = _mm256_mul_pd(x, d_wlen);
        y = _mm256_mul_pd(y, d_wlen);
        z = _mm256_mul_pd(z, d_wlen);
    }
    _mm256_storeu_pd(out_quad, sum);
    return true;
}

__attribute__((target("sse2,no-fma")))
static bool eval_soa_sse2(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    const double* px, const double* py, const double* pz,
    std::uint32_t count,
    std::int32_t op, std::int32_t octaves,
    double initial_amp, double delta_amp, double delta_wlen,
    double* out_values) noexcept {
    std::uint32_t i = 0;
    for (; count - i >= 2u; i += 2u) {
        if (!eval_op_sse2_2(perm32, perm_mod12_32,
                            _mm_loadu_pd(px + i), _mm_loadu_pd(py + i), _mm_loadu_pd(pz + i),
                            op, octaves, initial_amp, delta_amp, delta_wlen, out_values + i)) {
            return false;
        }
    }
    for (; i < count; ++i) {
        double v = 0.0;
        if (!eval_op_scalar(perm32, perm_mod12_32, px[i], py[i], pz[i],
                            op, octaves, initial_amp, delta_amp, delta_wlen, v)) {
            return false;
        }
        out_values[i] = v;
    }
    return true;
}

__attribute__((target("avx2,no-fma"), force_align_arg_pointer))
static bool eval_soa_avx2(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    const double* px, const double* py, const double* pz,
    std::uint32_t count,
    std::int32_t op, std::int32_t octaves,
    double initial_amp, double delta_amp, double delta_wlen,
    double* out_values) noexcept {
    std::uint32_t i = 0;
    for (; count - i >= 4u; i += 4u) {
        if (!eval_op_avx2_4(perm32, perm_mod12_32,
                            _mm256_loadu_pd(px + i), _mm256_loadu_pd(py + i), _mm256_loadu_pd(pz + i),
                            op, octaves, initial_amp, delta_amp, delta_wlen, out_values + i)) {
            return false;
        }
    }
    const std::uint32_t rem = count - i;
    if (rem >= 2u) {
        return eval_soa_sse2(perm32, perm_mod12_32, px + i, py + i, pz + i, rem,
                             op, octaves, initial_amp, delta_amp, delta_wlen, out_values + i);
    }
    for (; i < count; ++i) {
        double v = 0.0;
        if (!eval_op_scalar(perm32, perm_mod12_32, px[i], py[i], pz[i],
                            op, octaves, initial_amp, delta_amp, delta_wlen, v)) {
            return false;
        }
        out_values[i] = v;
    }
    return true;
}

template <bool WidenFirst>
__attribute__((target("sse2,no-fma")))
static bool eval_vec3_sse2(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    const float* vertices_xyz,
    std::uint32_t count,
    float radius,
    double mul1_x, double mul1_y, double mul1_z,
    std::int32_t has_mul2,
    double mul2_x, double mul2_y, double mul2_z,
    std::int32_t has_freq,
    double freq,
    std::int32_t op, std::int32_t octaves,
    double initial_amp, double delta_amp, double delta_wlen,
    double* out_values) noexcept {
    const __m128d rad_d = _mm_set1_pd(static_cast<double>(radius));
    const __m128d m1x = _mm_set1_pd(mul1_x);
    const __m128d m1y = _mm_set1_pd(mul1_y);
    const __m128d m1z = _mm_set1_pd(mul1_z);
    const __m128d m2x = _mm_set1_pd(mul2_x);
    const __m128d m2y = _mm_set1_pd(mul2_y);
    const __m128d m2z = _mm_set1_pd(mul2_z);
    const __m128d fq = _mm_set1_pd(freq);

    std::uint32_t i = 0;
    for (; count - i >= 2u; i += 2u) {
        const std::size_t b0 = static_cast<std::size_t>(i) * 3u;
        const std::size_t b1 = b0 + 3u;
        __m128d vx, vy, vz;
        if constexpr (WidenFirst) {
            vx = _mm_mul_pd(_mm_set_pd(static_cast<double>(vertices_xyz[b1 + 0u]),
                                       static_cast<double>(vertices_xyz[b0 + 0u])), rad_d);
            vy = _mm_mul_pd(_mm_set_pd(static_cast<double>(vertices_xyz[b1 + 1u]),
                                       static_cast<double>(vertices_xyz[b0 + 1u])), rad_d);
            vz = _mm_mul_pd(_mm_set_pd(static_cast<double>(vertices_xyz[b1 + 2u]),
                                       static_cast<double>(vertices_xyz[b0 + 2u])), rad_d);
        } else {
            vx = _mm_set_pd(static_cast<double>(vertices_xyz[b1 + 0u] * radius),
                            static_cast<double>(vertices_xyz[b0 + 0u] * radius));
            vy = _mm_set_pd(static_cast<double>(vertices_xyz[b1 + 1u] * radius),
                            static_cast<double>(vertices_xyz[b0 + 1u] * radius));
            vz = _mm_set_pd(static_cast<double>(vertices_xyz[b1 + 2u] * radius),
                            static_cast<double>(vertices_xyz[b0 + 2u] * radius));
        }
        vx = _mm_mul_pd(vx, m1x);
        vy = _mm_mul_pd(vy, m1y);
        vz = _mm_mul_pd(vz, m1z);
        if (has_mul2 != 0) {
            vx = _mm_mul_pd(vx, m2x);
            vy = _mm_mul_pd(vy, m2y);
            vz = _mm_mul_pd(vz, m2z);
        }
        if (has_freq != 0) {
            vx = _mm_mul_pd(vx, fq);
            vy = _mm_mul_pd(vy, fq);
            vz = _mm_mul_pd(vz, fq);
        }
        if (!eval_op_sse2_2(perm32, perm_mod12_32, vx, vy, vz,
                            op, octaves, initial_amp, delta_amp, delta_wlen, out_values + i)) {
            return false;
        }
    }
    for (; i < count; ++i) {
        double vx, vy, vz, v = 0.0;
        transform_vertex_scalar<WidenFirst>(vertices_xyz, i, radius, mul1_x, mul1_y, mul1_z,
                                            has_mul2, mul2_x, mul2_y, mul2_z, has_freq, freq, vx, vy, vz);
        if (!eval_op_scalar(perm32, perm_mod12_32, vx, vy, vz,
                            op, octaves, initial_amp, delta_amp, delta_wlen, v)) {
            return false;
        }
        out_values[i] = v;
    }
    return true;
}

template <bool WidenFirst>
__attribute__((target("avx2,no-fma"), force_align_arg_pointer))
static bool eval_vec3_avx2(
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    const float* vertices_xyz,
    std::uint32_t count,
    float radius,
    double mul1_x, double mul1_y, double mul1_z,
    std::int32_t has_mul2,
    double mul2_x, double mul2_y, double mul2_z,
    std::int32_t has_freq,
    double freq,
    std::int32_t op, std::int32_t octaves,
    double initial_amp, double delta_amp, double delta_wlen,
    double* out_values) noexcept {
    const __m256d rad_d = _mm256_set1_pd(static_cast<double>(radius));
    const __m256d m1x = _mm256_set1_pd(mul1_x);
    const __m256d m1y = _mm256_set1_pd(mul1_y);
    const __m256d m1z = _mm256_set1_pd(mul1_z);
    const __m256d m2x = _mm256_set1_pd(mul2_x);
    const __m256d m2y = _mm256_set1_pd(mul2_y);
    const __m256d m2z = _mm256_set1_pd(mul2_z);
    const __m256d fq = _mm256_set1_pd(freq);

    std::uint32_t i = 0;
    for (; count - i >= 4u; i += 4u) {
        const std::size_t b0 = static_cast<std::size_t>(i) * 3u;
        const std::size_t b1 = b0 + 3u;
        const std::size_t b2 = b0 + 6u;
        const std::size_t b3 = b0 + 9u;
        __m256d vx, vy, vz;
        if constexpr (WidenFirst) {
            vx = _mm256_mul_pd(_mm256_set_pd(static_cast<double>(vertices_xyz[b3 + 0u]),
                                              static_cast<double>(vertices_xyz[b2 + 0u]),
                                              static_cast<double>(vertices_xyz[b1 + 0u]),
                                              static_cast<double>(vertices_xyz[b0 + 0u])), rad_d);
            vy = _mm256_mul_pd(_mm256_set_pd(static_cast<double>(vertices_xyz[b3 + 1u]),
                                              static_cast<double>(vertices_xyz[b2 + 1u]),
                                              static_cast<double>(vertices_xyz[b1 + 1u]),
                                              static_cast<double>(vertices_xyz[b0 + 1u])), rad_d);
            vz = _mm256_mul_pd(_mm256_set_pd(static_cast<double>(vertices_xyz[b3 + 2u]),
                                              static_cast<double>(vertices_xyz[b2 + 2u]),
                                              static_cast<double>(vertices_xyz[b1 + 2u]),
                                              static_cast<double>(vertices_xyz[b0 + 2u])), rad_d);
        } else {
            vx = _mm256_set_pd(static_cast<double>(vertices_xyz[b3 + 0u] * radius),
                               static_cast<double>(vertices_xyz[b2 + 0u] * radius),
                               static_cast<double>(vertices_xyz[b1 + 0u] * radius),
                               static_cast<double>(vertices_xyz[b0 + 0u] * radius));
            vy = _mm256_set_pd(static_cast<double>(vertices_xyz[b3 + 1u] * radius),
                               static_cast<double>(vertices_xyz[b2 + 1u] * radius),
                               static_cast<double>(vertices_xyz[b1 + 1u] * radius),
                               static_cast<double>(vertices_xyz[b0 + 1u] * radius));
            vz = _mm256_set_pd(static_cast<double>(vertices_xyz[b3 + 2u] * radius),
                               static_cast<double>(vertices_xyz[b2 + 2u] * radius),
                               static_cast<double>(vertices_xyz[b1 + 2u] * radius),
                               static_cast<double>(vertices_xyz[b0 + 2u] * radius));
        }
        vx = _mm256_mul_pd(vx, m1x);
        vy = _mm256_mul_pd(vy, m1y);
        vz = _mm256_mul_pd(vz, m1z);
        if (has_mul2 != 0) {
            vx = _mm256_mul_pd(vx, m2x);
            vy = _mm256_mul_pd(vy, m2y);
            vz = _mm256_mul_pd(vz, m2z);
        }
        if (has_freq != 0) {
            vx = _mm256_mul_pd(vx, fq);
            vy = _mm256_mul_pd(vy, fq);
            vz = _mm256_mul_pd(vz, fq);
        }
        if (!eval_op_avx2_4(perm32, perm_mod12_32, vx, vy, vz,
                            op, octaves, initial_amp, delta_amp, delta_wlen, out_values + i)) {
            return false;
        }
    }
    const std::uint32_t rem = count - i;
    if (rem > 0u) {
        return eval_vec3_sse2<WidenFirst>(perm32, perm_mod12_32, vertices_xyz + static_cast<std::size_t>(i) * 3u, rem,
                                          radius, mul1_x, mul1_y, mul1_z, has_mul2, mul2_x, mul2_y, mul2_z,
                                          has_freq, freq, op, octaves, initial_amp, delta_amp, delta_wlen, out_values + i);
    }
    return true;
}

}  // namespace

TW_NATIVE_EXPORT std::int32_t tw_simplex3_eval_soa(
    std::uint32_t abi,
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    const double* px,
    const double* py,
    const double* pz,
    std::uint32_t count,
    std::int32_t op,
    std::int32_t octaves,
    double initial_amp,
    double delta_amp,
    double delta_wlen,
    double* out_values,
    std::int32_t mode) noexcept {
    if (!validate_args(abi, perm32, perm_mod12_32, count, op, octaves, out_values, mode)) {
        return 0;
    }
    if (count > 0u && (!px || !py || !pz)) {
        return 0;
    }
    if (count == 0u) {
        return 1;
    }
    const std::uint32_t caps = tw_native_caps();
    struct SoaCtx {
        const std::int32_t* perm32;
        const std::int32_t* mod12;
        const double* px;
        const double* py;
        const double* pz;
        std::int32_t op;
        std::int32_t octaves;
        double initial_amp;
        double delta_amp;
        double delta_wlen;
        double* out_values;
        std::int32_t mode;
    };
    SoaCtx ctx{ perm32, perm_mod12_32, px, py, pz, op, octaves, initial_amp, delta_amp, delta_wlen, out_values, mode };
    auto worker = [](std::uint32_t start, std::uint32_t len, void* raw) noexcept -> bool {
        auto* c = static_cast<SoaCtx*>(raw);
        if (c->mode == TW_NATIVE_MODE_AVX512) {
            return tw_simplex3_eval_soa_avx512(c->perm32, c->mod12, c->px + start, c->py + start, c->pz + start,
                                               len, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen,
                                               c->out_values + start);
        }
        if (c->mode == TW_NATIVE_MODE_AVX2) {
            return eval_soa_avx2(c->perm32, c->mod12, c->px + start, c->py + start, c->pz + start,
                                 len, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen,
                                 c->out_values + start);
        }
        if (c->mode == TW_NATIVE_MODE_SSE2) {
            return eval_soa_sse2(c->perm32, c->mod12, c->px + start, c->py + start, c->pz + start,
                                 len, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen,
                                 c->out_values + start);
        }
        for (std::uint32_t i = 0u; i < len; ++i) {
            double v = 0.0;
            if (!eval_op_scalar(c->perm32, c->mod12, c->px[start + i], c->py[start + i], c->pz[start + i],
                                c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen, v)) {
                return false;
            }
            c->out_values[start + i] = v;
        }
        return true;
    };
    if (mode == TW_NATIVE_MODE_AVX512) {
        if ((caps & TW_NATIVE_CAP_AVX512) == 0u) return 0;
        return tw_parallel_for_chunks(count, 4096u, 8u, worker, &ctx) ? 1 : 0;
    }
    if (mode == TW_NATIVE_MODE_AVX2) {
        if ((caps & TW_NATIVE_CAP_AVX2) == 0u) return 0;
        return tw_parallel_for_chunks(count, 4096u, 4u, worker, &ctx) ? 1 : 0;
    }
    if (mode == TW_NATIVE_MODE_SSE2) {
        if ((caps & TW_NATIVE_CAP_SSE2) == 0u) return 0;
        return tw_parallel_for_chunks(count, 4096u, 2u, worker, &ctx) ? 1 : 0;
    }
    return tw_parallel_for_chunks(count, 4096u, 1u, worker, &ctx) ? 1 : 0;
}

TW_NATIVE_EXPORT std::int32_t tw_simplex3_eval_vec3_exact(
    std::uint32_t abi,
    const std::int32_t* perm32,
    const std::int32_t* perm_mod12_32,
    const float* vertices_xyz,
    std::uint32_t count,
    float planet_radius,
    std::int32_t widen_before_radius_mul,
    double mul1_x,
    double mul1_y,
    double mul1_z,
    std::int32_t has_mul2,
    double mul2_x,
    double mul2_y,
    double mul2_z,
    std::int32_t has_freq,
    double freq,
    std::int32_t op,
    std::int32_t octaves,
    double initial_amp,
    double delta_amp,
    double delta_wlen,
    double* out_values,
    std::int32_t mode) noexcept {
    if (!validate_args(abi, perm32, perm_mod12_32, count, op, octaves, out_values, mode)) {
        return 0;
    }
    if (count > 0u && !vertices_xyz) {
        return 0;
    }
    if (count == 0u) {
        return 1;
    }
    const std::uint32_t caps = tw_native_caps();
    struct Vec3Ctx {
        const std::int32_t* perm32;
        const std::int32_t* mod12;
        const float* vertices_xyz;
        float radius;
        std::int32_t widen;
        double m1x, m1y, m1z;
        std::int32_t has_mul2;
        double m2x, m2y, m2z;
        std::int32_t has_freq;
        double freq;
        std::int32_t op;
        std::int32_t octaves;
        double initial_amp;
        double delta_amp;
        double delta_wlen;
        double* out_values;
        std::int32_t mode;
    };
    Vec3Ctx ctx{ perm32, perm_mod12_32, vertices_xyz, planet_radius, widen_before_radius_mul,
                 mul1_x, mul1_y, mul1_z, has_mul2, mul2_x, mul2_y, mul2_z, has_freq, freq,
                 op, octaves, initial_amp, delta_amp, delta_wlen, out_values, mode };
    auto worker = [](std::uint32_t start, std::uint32_t len, void* raw) noexcept -> bool {
        auto* c = static_cast<Vec3Ctx*>(raw);
        const float* vp = c->vertices_xyz + static_cast<std::size_t>(start) * 3u;
        double* op_ptr = c->out_values + start;
        const bool widen = (c->widen != 0);
        if (c->mode == TW_NATIVE_MODE_AVX512) {
            return tw_simplex3_eval_vec3_exact_avx512(
                c->perm32, c->mod12, vp, len, c->radius, c->widen,
                c->m1x, c->m1y, c->m1z, c->has_mul2, c->m2x, c->m2y, c->m2z,
                c->has_freq, c->freq, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen, op_ptr);
        }
        if (c->mode == TW_NATIVE_MODE_AVX2) {
            return widen
                ? eval_vec3_avx2<true>(c->perm32, c->mod12, vp, len, c->radius,
                    c->m1x, c->m1y, c->m1z, c->has_mul2, c->m2x, c->m2y, c->m2z,
                    c->has_freq, c->freq, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen, op_ptr)
                : eval_vec3_avx2<false>(c->perm32, c->mod12, vp, len, c->radius,
                    c->m1x, c->m1y, c->m1z, c->has_mul2, c->m2x, c->m2y, c->m2z,
                    c->has_freq, c->freq, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen, op_ptr);
        }
        if (c->mode == TW_NATIVE_MODE_SSE2) {
            return widen
                ? eval_vec3_sse2<true>(c->perm32, c->mod12, vp, len, c->radius,
                    c->m1x, c->m1y, c->m1z, c->has_mul2, c->m2x, c->m2y, c->m2z,
                    c->has_freq, c->freq, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen, op_ptr)
                : eval_vec3_sse2<false>(c->perm32, c->mod12, vp, len, c->radius,
                    c->m1x, c->m1y, c->m1z, c->has_mul2, c->m2x, c->m2y, c->m2z,
                    c->has_freq, c->freq, c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen, op_ptr);
        }
        for (std::uint32_t i = 0u; i < len; ++i) {
            double vx, vy, vz, v = 0.0;
            if (widen) {
                transform_vertex_scalar<true>(vp, i, c->radius, c->m1x, c->m1y, c->m1z,
                    c->has_mul2, c->m2x, c->m2y, c->m2z, c->has_freq, c->freq, vx, vy, vz);
            } else {
                transform_vertex_scalar<false>(vp, i, c->radius, c->m1x, c->m1y, c->m1z,
                    c->has_mul2, c->m2x, c->m2y, c->m2z, c->has_freq, c->freq, vx, vy, vz);
            }
            if (!eval_op_scalar(c->perm32, c->mod12, vx, vy, vz,
                                c->op, c->octaves, c->initial_amp, c->delta_amp, c->delta_wlen, v)) {
                return false;
            }
            op_ptr[i] = v;
        }
        return true;
    };
    if (mode == TW_NATIVE_MODE_AVX512) {
        if ((caps & TW_NATIVE_CAP_AVX512) == 0u) return 0;
        return tw_parallel_for_chunks(count, 4096u, 8u, worker, &ctx) ? 1 : 0;
    }
    if (mode == TW_NATIVE_MODE_AVX2) {
        if ((caps & TW_NATIVE_CAP_AVX2) == 0u) return 0;
        return tw_parallel_for_chunks(count, 4096u, 4u, worker, &ctx) ? 1 : 0;
    }
    if (mode == TW_NATIVE_MODE_SSE2) {
        if ((caps & TW_NATIVE_CAP_SSE2) == 0u) return 0;
        return tw_parallel_for_chunks(count, 4096u, 2u, worker, &ctx) ? 1 : 0;
    }
    return tw_parallel_for_chunks(count, 4096u, 1u, worker, &ctx) ? 1 : 0;
}
