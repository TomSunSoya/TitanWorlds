#include "tw_native.h"
#include "tw_native_internal.h"

#include <algorithm>
#include <cmath>
#include <immintrin.h>

namespace {

static float vein_scalar(
    const float* sx,
    const float* sy,
    const float* sz,
    const float* limit_sq,
    std::uint32_t count,
    float x,
    float y,
    float z,
    float uniform_limit_sq,
    float minimum) noexcept {
    if (!limit_sq) {
        for (std::uint32_t i = 0; i < count; ++i) {
            const float dx = x - sx[i];
            const float dy = y - sy[i];
            const float dz = z - sz[i];
            const float d = ((dx * dx) + (dy * dy)) + (dz * dz);
            if (std::isnan(d)) {
                return -1.0f;
            }
            if (d < uniform_limit_sq) {
                return 0.0f;
            }
            if (d < minimum) {
                minimum = d;
            }
        }
        return minimum;
    }

    for (std::uint32_t i = 0; i < count; ++i) {
        const float dx = x - sx[i];
        const float dy = y - sy[i];
        const float dz = z - sz[i];
        const float d = ((dx * dx) + (dy * dy)) + (dz * dz);
        if (std::isnan(d)) {
            return -1.0f;
        }
        if (d < limit_sq[i]) {
            return 0.0f;
        }
        if (d < minimum) {
            minimum = d;
        }
    }
    return minimum;
}

__attribute__((target("sse2,no-fma")))
static float vein_sse2(
    const float* sx,
    const float* sy,
    const float* sz,
    const float* limit_sq,
    std::uint32_t count,
    float x,
    float y,
    float z,
    float uniform_limit_sq,
    float minimum) noexcept {
    const __m128 vx = _mm_set1_ps(x);
    const __m128 vy = _mm_set1_ps(y);
    const __m128 vz = _mm_set1_ps(z);
    const __m128 def_lim = _mm_set1_ps(uniform_limit_sq);
    __m128 best = _mm_set1_ps(minimum);

    std::uint32_t i = 0;
    for (; count - i >= 4u; i += 4u) {
        const __m128 dx = _mm_sub_ps(vx, _mm_loadu_ps(sx + i));
        const __m128 dy = _mm_sub_ps(vy, _mm_loadu_ps(sy + i));
        const __m128 dz = _mm_sub_ps(vz, _mm_loadu_ps(sz + i));
        const __m128 d = _mm_add_ps(_mm_add_ps(_mm_mul_ps(dx, dx), _mm_mul_ps(dy, dy)), _mm_mul_ps(dz, dz));
        if (_mm_movemask_ps(_mm_cmpunord_ps(d, d)) != 0) {
            return -1.0f;
        }
        const __m128 lim = limit_sq ? _mm_loadu_ps(limit_sq + i) : def_lim;
        if (_mm_movemask_ps(_mm_cmplt_ps(d, lim)) != 0) {
            return 0.0f;
        }
        best = _mm_min_ps(best, d);
    }

    float lanes[4];
    _mm_storeu_ps(lanes, best);
    const float reduced = std::min(std::min(lanes[0], lanes[1]), std::min(lanes[2], lanes[3]));
    return vein_scalar(sx + i, sy + i, sz + i, limit_sq ? (limit_sq + i) : nullptr,
                       count - i, x, y, z, uniform_limit_sq, reduced);
}

__attribute__((target("avx2,no-fma"), force_align_arg_pointer))
static float vein_avx2(
    const float* sx,
    const float* sy,
    const float* sz,
    const float* limit_sq,
    std::uint32_t count,
    float x,
    float y,
    float z,
    float uniform_limit_sq) noexcept {
    const __m256 vx = _mm256_set1_ps(x);
    const __m256 vy = _mm256_set1_ps(y);
    const __m256 vz = _mm256_set1_ps(z);
    const __m256 def_lim = _mm256_set1_ps(uniform_limit_sq);
    __m256 best = _mm256_set1_ps(INFINITY);

    std::uint32_t i = 0;
    for (; count - i >= 8u; i += 8u) {
        const __m256 dx = _mm256_sub_ps(vx, _mm256_loadu_ps(sx + i));
        const __m256 dy = _mm256_sub_ps(vy, _mm256_loadu_ps(sy + i));
        const __m256 dz = _mm256_sub_ps(vz, _mm256_loadu_ps(sz + i));
        const __m256 d = _mm256_add_ps(_mm256_add_ps(_mm256_mul_ps(dx, dx), _mm256_mul_ps(dy, dy)),
                                       _mm256_mul_ps(dz, dz));
        // On any NaN lane, return fallback signal so the caller executes the exact
        // managed scalar loop (preserving NaN-then-reject-0 semantics and RNG stream).
        if (_mm256_movemask_ps(_mm256_cmp_ps(d, d, _CMP_UNORD_Q)) != 0) {
            return -1.0f;
        }
        const __m256 lim = limit_sq ? _mm256_loadu_ps(limit_sq + i) : def_lim;
        if (_mm256_movemask_ps(_mm256_cmp_ps(d, lim, _CMP_LT_OQ)) != 0) {
            return 0.0f;
        }
        best = _mm256_min_ps(best, d);
    }

    float lanes[8];
    _mm256_storeu_ps(lanes, best);
    float reduced = INFINITY;
    for (int k = 0; k < 8; ++k) {
        reduced = std::min(reduced, lanes[k]);
    }
    const std::uint32_t rem = count - i;
    if (rem >= 4u) {
        return vein_sse2(sx + i, sy + i, sz + i, limit_sq ? (limit_sq + i) : nullptr,
                         rem, x, y, z, uniform_limit_sq, reduced);
    }
    return vein_scalar(sx + i, sy + i, sz + i, limit_sq ? (limit_sq + i) : nullptr,
                       rem, x, y, z, uniform_limit_sq, reduced);
}

}  // namespace

TW_NATIVE_EXPORT float tw_vein_min_dist_sq_pre(
    std::uint32_t abi,
    const float* sx,
    const float* sy,
    const float* sz,
    const float* limit_sq,
    std::uint32_t count,
    float x,
    float y,
    float z,
    float uniform_limit_sq,
    std::int32_t mode) noexcept {
    if (abi != TW_NATIVE_ABI_VERSION) {
        return -1.0f;
    }
    if (count > 0u && (!sx || !sy || !sz)) {
        return -1.0f;
    }
    if (!limit_sq && !(uniform_limit_sq >= 0.0f)) {
        return -1.0f;
    }
    if (std::isnan(x) || std::isnan(y) || std::isnan(z)) {
        return -1.0f;
    }
    if (mode != TW_NATIVE_MODE_SCALAR && mode != TW_NATIVE_MODE_SSE2 &&
        mode != TW_NATIVE_MODE_AVX2 && mode != TW_NATIVE_MODE_AVX512) {
        return -1.0f;
    }
    if (count == 0u) {
        return INFINITY;
    }

    const std::uint32_t caps = tw_native_caps();
    if (mode == TW_NATIVE_MODE_AVX512 && (caps & TW_NATIVE_CAP_AVX512) != 0u) {
        return tw_vein_min_dist_sq_pre_avx512(sx, sy, sz, limit_sq, count, x, y, z, uniform_limit_sq);
    }
    if (mode == TW_NATIVE_MODE_AVX2 && (caps & TW_NATIVE_CAP_AVX2) != 0u) {
        return vein_avx2(sx, sy, sz, limit_sq, count, x, y, z, uniform_limit_sq);
    }
    if (mode == TW_NATIVE_MODE_SSE2 && (caps & TW_NATIVE_CAP_SSE2) != 0u) {
        return vein_sse2(sx, sy, sz, limit_sq, count, x, y, z, uniform_limit_sq, INFINITY);
    }
    if (mode == TW_NATIVE_MODE_SCALAR) {
        return vein_scalar(sx, sy, sz, limit_sq, count, x, y, z, uniform_limit_sq, INFINITY);
    }
    // Requested ISA unsupported on this CPU: refuse rather than silently spoofing.
    return -1.0f;
}
