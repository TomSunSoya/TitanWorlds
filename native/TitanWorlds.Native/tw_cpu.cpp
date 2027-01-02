#include "tw_native.h"

#include <cstdint>

namespace {

#if defined(__x86_64__) || defined(_M_X64) || defined(__i386__) || defined(_M_IX86)
static inline void cpuid_leaf(std::uint32_t leaf, std::uint32_t subleaf,
                              std::uint32_t& eax, std::uint32_t& ebx,
                              std::uint32_t& ecx, std::uint32_t& edx) noexcept {
    __asm__ __volatile__(
        "cpuid"
        : "=a"(eax), "=b"(ebx), "=c"(ecx), "=d"(edx)
        : "a"(leaf), "c"(subleaf));
}

// Executed ONLY after cpuid(1) reports OSXSAVE (ECX bit 27) and AVX (ECX bit 28).
static inline std::uint64_t read_xcr0() noexcept {
    std::uint32_t eax = 0u, edx = 0u;
    __asm__ __volatile__(
        ".byte 0x0f, 0x01, 0xd0"
        : "=a"(eax), "=d"(edx)
        : "c"(0u));
    return (static_cast<std::uint64_t>(edx) << 32) | static_cast<std::uint64_t>(eax);
}

static std::uint32_t detect_caps_uncached() noexcept {
    std::uint32_t eax = 0u, ebx = 0u, ecx = 0u, edx = 0u;
    cpuid_leaf(0u, 0u, eax, ebx, ecx, edx);
    const std::uint32_t max_leaf = eax;
    if (max_leaf < 1u) {
        return 0u;
    }

    cpuid_leaf(1u, 0u, eax, ebx, ecx, edx);
    std::uint32_t caps = 0u;
    if ((edx & (1u << 26)) != 0u) {
        caps |= TW_NATIVE_CAP_SSE2;
    }
    const bool osxsave = (ecx & (1u << 27)) != 0u;
    const bool avx = (ecx & (1u << 28)) != 0u;
    if (!osxsave || !avx || max_leaf < 7u) {
        return caps;
    }

    const std::uint64_t xcr0 = read_xcr0();
    const bool os_avx = (xcr0 & 0x06ull) == 0x06ull;
    if (!os_avx) {
        return caps;
    }

    cpuid_leaf(7u, 0u, eax, ebx, ecx, edx);
    if ((ebx & (1u << 5)) != 0u) {
        caps |= TW_NATIVE_CAP_AVX2;
    }
    // Check XCR0 bits for XMM(1), YMM(2), opmask(5), ZMM_Hi256(6), Hi16_ZMM(7) => 0xE6.
    const bool os_avx512 = (xcr0 & 0xE6ull) == 0xE6ull;
    // Match exact ISA flags used in *_avx512.cpp: -mavx512f -mavx512dq -mavx512vl.
    const std::uint32_t avx512_mask = (1u << 16) | (1u << 17) | (1u << 31);
    if (os_avx512 && (caps & TW_NATIVE_CAP_AVX2) != 0u && (ebx & avx512_mask) == avx512_mask) {
        caps |= TW_NATIVE_CAP_AVX512;
    }
    return caps;
}
#endif

}  // namespace

TW_NATIVE_EXPORT std::uint32_t tw_native_abi() noexcept {
    return TW_NATIVE_ABI_VERSION;
}

TW_NATIVE_EXPORT std::uint32_t tw_native_caps() noexcept {
#if defined(__x86_64__) || defined(_M_X64) || defined(__i386__) || defined(_M_IX86)
    // Lock-free atomic cache avoids __cxa_guard_acquire / libstdc++ linkage.
    static std::uint32_t cached = 0xFFFFFFFFu;
    std::uint32_t val = __atomic_load_n(&cached, __ATOMIC_ACQUIRE);
    if (val == 0xFFFFFFFFu) {
        val = detect_caps_uncached();
        __atomic_store_n(&cached, val, __ATOMIC_RELEASE);
    }
    return val;
#else
    return 0u;
#endif
}
