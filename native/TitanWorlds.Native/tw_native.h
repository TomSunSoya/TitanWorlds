#pragma once

#include <cstdint>

#if defined(_WIN32)
#define TW_NATIVE_EXPORT extern "C" __declspec(dllexport)
#else
#define TW_NATIVE_EXPORT extern "C" __attribute__((visibility("default")))
#endif

#define TW_NATIVE_ABI_VERSION 3u

// CPU capability bits returned by tw_native_caps().
#define TW_NATIVE_CAP_SSE2 1u
#define TW_NATIVE_CAP_AVX2 2u

// Kernel backend modes passed to vein and simplex entry points.
#define TW_NATIVE_MODE_SCALAR 0
#define TW_NATIVE_MODE_SSE2 1
#define TW_NATIVE_MODE_AVX2 2

// Simplex3D operation identifiers matching Assembly-CSharp.SimplexNoise.
#define TW_SIMPLEX_OP_NOISE3 0
#define TW_SIMPLEX_OP_FBM3 1
#define TW_SIMPLEX_OP_FBM3_INIT_AMP 2
#define TW_SIMPLEX_OP_RIDGED3 3

TW_NATIVE_EXPORT std::uint32_t tw_native_abi() noexcept;
TW_NATIVE_EXPORT std::uint32_t tw_native_caps() noexcept;

// SoA vein spacing check with precomputed squared limits.
// When limit_sq == nullptr, uniform_limit_sq is used for every site.
// Returns:
//   < 0.0f : invalid arguments OR NaN detected in any distance lane;
//            caller MUST fall back to the exact managed scalar loop so
//            NaN-then-reject-0 semantics and the RNG stream stay identical.
//     0.0f : at least one site violates d < limit_sq.
//   > 0.0f : minimum squared distance across all sites.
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
// perm32 and perm_mod12_32 must contain 512 entries in [0,255] and [0,11].
// Returns 1 on success, 0 on invalid arguments or malformed tables.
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

// Batch 3D SimplexNoise evaluation directly from contiguous float3 vertices
// (UnityEngine.Vector3[], 3 floats per vertex). Preserves exact IL arithmetic
// order without merging multipliers:
//   When widen_before_radius_mul == 0 (float32-narrowing JIT):
//     vx = (double)(vertices_xyz[3*i + 0] * planet_radius) * mul1_x
//   When widen_before_radius_mul != 0 (Unity Mono double-stack JIT):
//     vx = ((double)vertices_xyz[3*i + 0] * (double)planet_radius) * mul1_x
//   if (has_mul2 != 0) vx *= mul2_x
//   if (has_freq != 0) vx *= freq
// Returns 1 on success, 0 on invalid arguments or malformed tables.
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
