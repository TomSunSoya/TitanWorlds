#include "tw_native.h"
#include "tw_native_internal.h"

// Pure single-threaded stub for C0 baseline (zero thread creation, zero mutexes, zero pool code).

TW_NATIVE_EXPORT std::int32_t tw_native_set_threads(std::int32_t requested) noexcept {
    (void)requested;
    return 1;
}

TW_NATIVE_EXPORT std::int32_t tw_native_get_threads() noexcept {
    return 1;
}

TW_NATIVE_EXPORT void tw_native_shutdown() noexcept {
}

TW_NATIVE_EXPORT void tw_native_get_pool_stats(std::uint64_t* out6) noexcept {
    if (!out6) {
        return;
    }
    for (int i = 0; i < 6; ++i) {
        out6[i] = 0u;
    }
}

bool tw_parallel_for_chunks(
    std::uint32_t total,
    std::uint32_t min_parallel_total,
    std::uint32_t chunk_align,
    tw_chunk_fn fn,
    void* ctx) noexcept {
    (void)min_parallel_total;
    (void)chunk_align;
    if (total == 0u) {
        return true;
    }
    return fn(0u, total, ctx);
}
