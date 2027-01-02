#include "tw_native_internal.h"

#include <algorithm>
#include <cmath>
#include <immintrin.h>

// Compiled strictly with: -mavx512f -mavx512dq -mavx512vl -mno-fma -ffp-contract=off -fno-fast-math -fno-associative-math -Wa,-muse-unaligned-vector-move

namespace {

static float vein_tail_scalar(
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
            if (std::isnan(d)) return -1.0f;
            if (d < uniform_limit_sq) return 0.0f;
            if (d < minimum) minimum = d;
        }
        return minimum;
    }
    for (std::uint32_t i = 0; i < count; ++i) {
        const float dx = x - sx[i];
        const float dy = y - sy[i];
        const float dz = z - sz[i];
        const float d = ((dx * dx) + (dy * dy)) + (dz * dz);
        if (std::isnan(d)) return -1.0f;
        if (d < limit_sq[i]) return 0.0f;
        if (d < minimum) minimum = d;
    }
    return minimum;
}

}  // namespace

float tw_vein_min_dist_sq_pre_avx512(
    const float* sx,
    const float* sy,
    const float* sz,
    const float* limit_sq,
    std::uint32_t count,
    float x,
    float y,
    float z,
    float uniform_limit_sq) noexcept {
    const __m512 vx = _mm512_set1_ps(x);
    const __m512 vy = _mm512_set1_ps(y);
    const __m512 vz = _mm512_set1_ps(z);
    const __m512 def_lim = _mm512_set1_ps(uniform_limit_sq);
    __m512 best = _mm512_set1_ps(INFINITY);

    std::uint32_t i = 0;
    for (; count - i >= 16u; i += 16u) {
        const __m512 dx = _mm512_sub_ps(vx, _mm512_loadu_ps(sx + i));
        const __m512 dy = _mm512_sub_ps(vy, _mm512_loadu_ps(sy + i));
        const __m512 dz = _mm512_sub_ps(vz, _mm512_loadu_ps(sz + i));
        const __m512 d = _mm512_add_ps(_mm512_add_ps(_mm512_mul_ps(dx, dx), _mm512_mul_ps(dy, dy)),
                                       _mm512_mul_ps(dz, dz));
        if (_mm512_cmp_ps_mask(d, d, _CMP_UNORD_Q) != 0u) {
            return -1.0f;
        }
        const __m512 lim = limit_sq ? _mm512_loadu_ps(limit_sq + i) : def_lim;
        if (_mm512_cmp_ps_mask(d, lim, _CMP_LT_OQ) != 0u) {
            return 0.0f;
        }
        best = _mm512_min_ps(best, d);
    }

    float reduced = _mm512_reduce_min_ps(best);
    const std::uint32_t rem = count - i;
    if (rem >= 8u) {
        const __m256 vx8 = _mm256_set1_ps(x);
        const __m256 vy8 = _mm256_set1_ps(y);
        const __m256 vz8 = _mm256_set1_ps(z);
        const __m256 dx = _mm256_sub_ps(vx8, _mm256_loadu_ps(sx + i));
        const __m256 dy = _mm256_sub_ps(vy8, _mm256_loadu_ps(sy + i));
        const __m256 dz = _mm256_sub_ps(vz8, _mm256_loadu_ps(sz + i));
        const __m256 d = _mm256_add_ps(_mm256_add_ps(_mm256_mul_ps(dx, dx), _mm256_mul_ps(dy, dy)),
                                       _mm256_mul_ps(dz, dz));
        if (_mm256_movemask_ps(_mm256_cmp_ps(d, d, _CMP_UNORD_Q)) != 0) return -1.0f;
        const __m256 lim = limit_sq ? _mm256_loadu_ps(limit_sq + i) : _mm256_set1_ps(uniform_limit_sq);
        if (_mm256_movemask_ps(_mm256_cmp_ps(d, lim, _CMP_LT_OQ)) != 0) return 0.0f;
        float lanes[8];
        _mm256_storeu_ps(lanes, d);
        for (int k = 0; k < 8; ++k) reduced = std::min(reduced, lanes[k]);
        i += 8u;
    }
    return vein_tail_scalar(sx + i, sy + i, sz + i, limit_sq ? (limit_sq + i) : nullptr,
                            count - i, x, y, z, uniform_limit_sq, reduced);
}
