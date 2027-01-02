#pragma once

#include <cstdint>

// Internal cross-TU declarations (never dllexport).
// High-ISA implementations live in dedicated translation units compiled with
// explicit -mavx512f -mavx512dq -mavx512vl -mno-fma flags and NO -march=native.

float tw_vein_min_dist_sq_pre_avx512(
    const float* sx,
    const float* sy,
    const float* sz,
    const float* limit_sq,
    std::uint32_t count,
    float x,
    float y,
    float z,
    float uniform_limit_sq) noexcept;

bool tw_simplex3_eval_soa_avx512(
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
    double* out_values) noexcept;

bool tw_simplex3_eval_vec3_exact_avx512(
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
    double* out_values) noexcept;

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
    float* out_heights) noexcept;

// Internal parallel chunk dispatcher (defined in tw_pool_stub.cpp for C0, tw_pool.cpp for M4/C1).
// Returns true iff every slice returned true; always waits for all slices before returning.
using tw_chunk_fn = bool (*)(std::uint32_t start, std::uint32_t count, void* ctx) noexcept;
bool tw_parallel_for_chunks(
    std::uint32_t total,
    std::uint32_t min_parallel_total,
    std::uint32_t chunk_align,
    tw_chunk_fn fn,
    void* ctx) noexcept;
