#include "tw_native.h"

TW_NATIVE_EXPORT std::uint32_t tw_native_abi() noexcept {
    return TW_NATIVE_ABI_VERSION;
}

TW_NATIVE_EXPORT std::uint32_t tw_native_caps() noexcept {
    std::uint32_t caps = 0u;
#if defined(__x86_64__) || defined(_M_X64) || defined(__i386__) || defined(_M_IX86)
    if (__builtin_cpu_supports("sse2") != 0) {
        caps |= TW_NATIVE_CAP_SSE2;
    }
    if (__builtin_cpu_supports("avx2") != 0) {
        caps |= TW_NATIVE_CAP_AVX2;
    }
#endif
    return caps;
}
