#pragma once

#include <cstdint>

#if defined(_WIN32)
#define TW_NATIVE_EXPORT extern "C" __declspec(dllexport)
#else
#define TW_NATIVE_EXPORT extern "C" __attribute__((visibility("default")))
#endif

#define TW_NATIVE_ABI_VERSION 4u

// CPU capability bits returned by tw_native_caps().
#define TW_NATIVE_CAP_SSE2 1u
#define TW_NATIVE_CAP_AVX2 2u
#define TW_NATIVE_CAP_AVX512 4u

// Kernel backend modes passed to vein, simplex, and height entry points.
#define TW_NATIVE_MODE_SCALAR 0
#define TW_NATIVE_MODE_SSE2 1
#define TW_NATIVE_MODE_AVX2 2
#define TW_NATIVE_MODE_AVX512 3

// Simplex3D operation identifiers matching Assembly-CSharp.SimplexNoise.
#define TW_SIMPLEX_OP_NOISE3 0
#define TW_SIMPLEX_OP_FBM3 1
#define TW_SIMPLEX_OP_FBM3_INIT_AMP 2
#define TW_SIMPLEX_OP_RIDGED3 3

TW_NATIVE_EXPORT std::uint32_t tw_native_abi() noexcept;
TW_NATIVE_EXPORT std::uint32_t tw_native_caps() noexcept;

// Optional deterministic thread-pool controls (M4).
// In single-thread C0 builds these are pure no-ops reporting 1 thread and zero dispatches.
TW_NATIVE_EXPORT std::int32_t tw_native_set_threads(std::int32_t requested) noexcept;
TW_NATIVE_EXPORT std::int32_t tw_native_get_threads() noexcept;
TW_NATIVE_EXPORT void tw_native_shutdown() noexcept;
// out6: [dispatches, parallel_slices, caller_slices, fallbacks, active_workers, peak_concurrent]
TW_NATIVE_EXPORT void tw_native_get_pool_stats(std::uint64_t* out6) noexcept;

// SoA vein spacing check with precomputed squared limits.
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
    std::int32_t mode) noexcept;

// Batch 3D SimplexNoise evaluation on precomputed SoA double coordinates.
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
    std::int32_t mode) noexcept;

// Batch 3D SimplexNoise evaluation directly from contiguous float3 vertices.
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
    std::int32_t mode) noexcept;

// Exact 0-ULP batch replica of DSP 29659 PlanetRawData::QueryHeight (M3b).
// Writes out_heights[q] = baseHeight * result_scale (or -1.0f sentinel for fallback on wSum==0 / NaN / OOB).
// Returns 1 if inputs are valid and every entry was computed (caller checks out_heights[q] >= 0f),
// or 0 on invalid arguments (caller falls back without relying on out_heights).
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
    std::int32_t mode) noexcept;
