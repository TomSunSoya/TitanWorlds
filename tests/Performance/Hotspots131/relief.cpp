// Experiment only. No game structures, callbacks, allocation or global buffers.
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <immintrin.h>

#if defined(_WIN32)
#define TW_EXPORT extern "C" __declspec(dllexport)
#else
#define TW_EXPORT extern "C" __attribute__((visibility("default")))
#endif

TW_EXPORT std::uint32_t tw_relief_abi() noexcept { return 1; }
TW_EXPORT int tw_has_avx2() noexcept { return __builtin_cpu_supports("avx2") != 0; }

static std::uint16_t adjust(std::uint16_t raw, double anchor, double high, double low) noexcept {
    const double delta = raw - anchor;
    const double value = std::round(anchor + delta * (delta >= 0 ? high : low));
    const double border = std::ceil(anchor);
    const double result = delta >= 0 ? std::max(value, border) : std::min(value, border - 1.0);
    return static_cast<std::uint16_t>(std::clamp(result, 0.0, 65535.0));
}

// SIMD rounds without adding 0.5 before truncation. Adding it would round
// representable values just below a half to the wrong integer. Negative results
// saturate at zero. The four-wide body never reads beyond the supplied count.
__attribute__((target("avx2,no-fma")))
static std::uint32_t vector_body(std::uint16_t* data, std::uint32_t count,
                                 double anchor, double high, double low) noexcept {
    const auto a = _mm256_set1_pd(anchor);
    const auto b = _mm256_set1_pd(std::ceil(anchor));
    const auto one = _mm256_set1_pd(1.0);
    const auto hi = _mm256_set1_pd(high);
    const auto lo = _mm256_set1_pd(low);
    const auto half = _mm256_set1_pd(0.5);
    std::uint32_t i = 0;
    for (; count - i >= 4; i += 4) {
        const auto input = _mm_loadl_epi64(reinterpret_cast<const __m128i*>(data + i));
        const auto raw = _mm256_cvtepi32_pd(_mm_cvtepu16_epi32(input));
        const auto land = _mm256_cmp_pd(raw, a, _CMP_GE_OQ);
        const auto factor = _mm256_blendv_pd(lo, hi, land);
        const auto val = _mm256_add_pd(a, _mm256_mul_pd(_mm256_sub_pd(raw, a), factor));
        const auto integral = _mm256_floor_pd(val);
        const auto up = _mm256_cmp_pd(_mm256_sub_pd(val, integral), half, _CMP_GE_OQ);
        const auto rounded = _mm256_add_pd(integral, _mm256_and_pd(up, one));
        const auto same = _mm256_blendv_pd(_mm256_min_pd(rounded, _mm256_sub_pd(b, one)),
                                           _mm256_max_pd(rounded, b), land);
        const auto ints = _mm256_cvttpd_epi32(same);
        _mm_storel_epi64(reinterpret_cast<__m128i*>(data + i), _mm_packus_epi32(ints, ints));
    }
    return i;
}

TW_EXPORT int tw_relief(std::uint32_t abi, std::uint16_t* data, std::uint32_t count,
                        double anchor, double high, double low, int use_simd) noexcept {
    if (abi != 1 || (!data && count) || !(anchor >= 0 && anchor <= 65535) ||
        !(high > 0 && high <= 1) || !(low > 0 && low <= 1)) return 0;
    std::uint32_t i = 0;
    if (use_simd && tw_has_avx2()) i = vector_body(data, count, anchor, high, low);
    for (; i < count; ++i) data[i] = adjust(data[i], anchor, high, low);
    return 1;
}

// Mirrors a naturally aligned float4 (direction plus radius) array. No
// type from Unity or the game crosses this boundary.
struct Site { float x, y, z, extent; };
static_assert(sizeof(Site) == 16);
static constexpr float spacing = 2.1f * 14.f;

static float scalar_distance(const Site* p, std::uint32_t count, float x, float y, float z,
                             float extent, float radius, float minimum) noexcept {
    for (std::uint32_t i = 0; i < count; ++i) {
        const auto& site = p[i];
        float dx = x - site.x, dy = y - site.y, dz = z - site.z;
        float d = dx * dx + dy * dy + dz * dz;
        float limit = std::max(spacing, extent + site.extent + 2.1f) / radius;
        if (d < limit * limit) return 0;
        minimum = std::min(minimum, d);
    }
    return minimum;
}

__attribute__((target("sse2,no-fma")))
static float packed_distance(const Site* p, std::uint32_t count, float x, float y, float z,
                             float extent, float radius) noexcept {
    auto best = _mm_set1_ps(INFINITY);
    std::uint32_t i = 0;
    for (; count - i >= 4; i += 4) {
        auto dx = _mm_loadu_ps(&p[i].x);
        auto dy = _mm_loadu_ps(&p[i + 1].x);
        auto dz = _mm_loadu_ps(&p[i + 2].x);
        auto de = _mm_loadu_ps(&p[i + 3].x);
        _MM_TRANSPOSE4_PS(dx, dy, dz, de);
        dx = _mm_sub_ps(_mm_set1_ps(x), dx);
        dy = _mm_sub_ps(_mm_set1_ps(y), dy);
        dz = _mm_sub_ps(_mm_set1_ps(z), dz);
        const auto d = _mm_add_ps(_mm_add_ps(_mm_mul_ps(dx, dx), _mm_mul_ps(dy, dy)), _mm_mul_ps(dz, dz));
        const auto span = _mm_add_ps(_mm_add_ps(_mm_set1_ps(extent), de), _mm_set1_ps(2.1f));
        const auto limit = _mm_div_ps(_mm_max_ps(_mm_set1_ps(spacing), span), _mm_set1_ps(radius));
        if (_mm_movemask_ps(_mm_cmplt_ps(d, _mm_mul_ps(limit, limit)))) return 0;
        best = _mm_min_ps(best, d);
    }
    float lanes[4];
    _mm_storeu_ps(lanes, best);
    float minimum = std::min(std::min(lanes[0], lanes[1]), std::min(lanes[2], lanes[3]));
    return scalar_distance(p + i, count - i, x, y, z, extent, radius, minimum);
}

TW_EXPORT float tw_distance(const Site* p, std::uint32_t count, float x, float y, float z,
                            float extent, float radius, int vector) noexcept {
    if (!p || !(radius > 0)) return -1;
    if (vector) return packed_distance(p, count, x, y, z, extent, radius);
    return scalar_distance(p, count, x, y, z, extent, radius, INFINITY);
}

static float scalar_distance_pre(const Site* p, std::uint32_t count, float x, float y, float z,
                                 const float* limitSq, float defaultLimitSq, float minimum) noexcept {
    if (!limitSq) {
        for (std::uint32_t i = 0; i < count; ++i) {
            const auto& site = p[i];
            float dx = x - site.x, dy = y - site.y, dz = z - site.z;
            float d = dx * dx + dy * dy + dz * dz;
            if (d < defaultLimitSq) return 0;
            minimum = std::min(minimum, d);
        }
        return minimum;
    }
    for (std::uint32_t i = 0; i < count; ++i) {
        const auto& site = p[i];
        float dx = x - site.x, dy = y - site.y, dz = z - site.z;
        float d = dx * dx + dy * dy + dz * dz;
        if (d < limitSq[i]) return 0;
        minimum = std::min(minimum, d);
    }
    return minimum;
}

__attribute__((target("sse2,no-fma")))
static float packed_distance_pre(const Site* p, std::uint32_t count, float x, float y, float z,
                                 const float* limitSq, float defaultLimitSq) noexcept {
    auto best = _mm_set1_ps(INFINITY);
    const auto vx = _mm_set1_ps(x);
    const auto vy = _mm_set1_ps(y);
    const auto vz = _mm_set1_ps(z);
    const auto defLim = _mm_set1_ps(defaultLimitSq);
    std::uint32_t i = 0;
    for (; count - i >= 4; i += 4) {
        auto dx = _mm_loadu_ps(&p[i].x);
        auto dy = _mm_loadu_ps(&p[i + 1].x);
        auto dz = _mm_loadu_ps(&p[i + 2].x);
        auto de = _mm_loadu_ps(&p[i + 3].x);
        _MM_TRANSPOSE4_PS(dx, dy, dz, de);
        dx = _mm_sub_ps(vx, dx);
        dy = _mm_sub_ps(vy, dy);
        dz = _mm_sub_ps(vz, dz);
        const auto d = _mm_add_ps(_mm_add_ps(_mm_mul_ps(dx, dx), _mm_mul_ps(dy, dy)), _mm_mul_ps(dz, dz));
        const auto lim = limitSq ? _mm_loadu_ps(limitSq + i) : defLim;
        if (_mm_movemask_ps(_mm_cmplt_ps(d, lim))) return 0;
        best = _mm_min_ps(best, d);
    }
    float lanes[4];
    _mm_storeu_ps(lanes, best);
    float minimum = std::min(std::min(lanes[0], lanes[1]), std::min(lanes[2], lanes[3]));
    return scalar_distance_pre(p + i, count - i, x, y, z, limitSq ? limitSq + i : nullptr, defaultLimitSq, minimum);
}

TW_EXPORT float tw_distance_precomputed(const Site* p, std::uint32_t count, float x, float y, float z,
                                        const float* limitSq, float defaultLimitSq, int vector) noexcept {
    if (!p && count) return -1;
    if (!(defaultLimitSq >= 0) && !limitSq) return -1;
    if (vector) return packed_distance_pre(p, count, x, y, z, limitSq, defaultLimitSq);
    return scalar_distance_pre(p, count, x, y, z, limitSq, defaultLimitSq, INFINITY);
}
