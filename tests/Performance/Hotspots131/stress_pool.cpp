#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

#include "tw_native.h"
#include "tw_native_internal.h"

static void require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "STRESS_FAIL: %s\n", msg);
        std::fflush(stderr);
        ExitProcess(2);
    }
}

static DWORD WINAPI watchdog_proc(LPVOID param) {
    DWORD timeout_ms = *reinterpret_cast<DWORD*>(param);
    Sleep(timeout_ms);
    std::fprintf(stderr, "STRESS_TIMEOUT: watchdog killed process after %lu ms\n", static_cast<unsigned long>(timeout_ms));
    std::fflush(stderr);
    TerminateProcess(GetCurrentProcess(), 99);
    return 99;
}

static inline std::uint32_t get_mxcsr() noexcept {
    return static_cast<std::uint32_t>(__builtin_ia32_stmxcsr());
}

static inline void set_mxcsr(std::uint32_t val) noexcept {
    __builtin_ia32_ldmxcsr(val);
}

static void fill_tables(std::int32_t* perm, std::int32_t* mod12) {
    for (int i = 0; i < 512; ++i) {
        perm[i] = (i * 73 + 19) & 255;
        mod12[i] = perm[i] % 12;
    }
}

struct MxcsrCtx {
    std::uint32_t expected_ctrl;
    std::atomic<int> worker_saw_match{0};
    std::atomic<int> slices_ran{0};
};

static bool check_mxcsr_chunk(std::uint32_t, std::uint32_t, void* p) noexcept {
    auto* ctx = static_cast<MxcsrCtx*>(p);
    std::uint32_t cur = get_mxcsr() & 0xFFC0u;
    if (cur == ctx->expected_ctrl) {
        ctx->worker_saw_match.fetch_add(1, std::memory_order_relaxed);
    } else {
        return false;
    }
    ctx->slices_ran.fetch_add(1, std::memory_order_relaxed);
    Sleep(1);
    return true;
}

struct FailCtx {
    std::uint32_t fail_start;
    std::atomic<int> active{0};
    std::atomic<int> max_active{0};
    std::atomic<int> ran{0};
    std::atomic<int> completed_after_return{0};
    std::atomic<bool> returned{false};
};

static bool fail_chunk(std::uint32_t start, std::uint32_t, void* p) noexcept {
    auto* ctx = static_cast<FailCtx*>(p);
    int cur = ctx->active.fetch_add(1, std::memory_order_acq_rel) + 1;
    int prev = ctx->max_active.load(std::memory_order_relaxed);
    while (cur > prev && !ctx->max_active.compare_exchange_weak(prev, cur, std::memory_order_relaxed)) {}
    ctx->ran.fetch_add(1, std::memory_order_relaxed);
    if (start == ctx->fail_start) {
        Sleep(10);
        ctx->active.fetch_sub(1, std::memory_order_acq_rel);
        return false;
    }
    Sleep(start == 0u ? 20 : 5);
    if (ctx->returned.load(std::memory_order_acquire)) {
        ctx->completed_after_return.fetch_add(1, std::memory_order_relaxed);
    }
    ctx->active.fetch_sub(1, std::memory_order_acq_rel);
    return true;
}

struct DelayCtx {
    std::atomic<int> active{0};
    std::atomic<bool> returned{false};
    std::atomic<int> late{0};
    std::atomic<int> sum{0};
};

static bool delay_chunk(std::uint32_t start, std::uint32_t count, void* p) noexcept {
    auto* ctx = static_cast<DelayCtx*>(p);
    ctx->active.fetch_add(1, std::memory_order_acq_rel);
    if (start == 0u) Sleep(40);
    else Sleep(2);
    ctx->sum.fetch_add(static_cast<int>(count), std::memory_order_relaxed);
    if (ctx->returned.load(std::memory_order_acquire)) {
        ctx->late.fetch_add(1, std::memory_order_relaxed);
    }
    ctx->active.fetch_sub(1, std::memory_order_acq_rel);
    return true;
}

struct RecurseCtx {
    DWORD caller_tid{0};
    std::atomic<int> outer_ran{0};
    std::atomic<int> inner_ran{0};
    std::atomic<int> inner_sum{0};
    std::atomic<int> worker_outer{0};
    std::atomic<bool> worker_inner_wrong_thread{false};
};

struct InnerArg {
    RecurseCtx* r;
    DWORD outer_tid;
};

static bool inner_chunk(std::uint32_t, std::uint32_t count, void* p) noexcept {
    auto* a = static_cast<InnerArg*>(p);
    a->r->inner_ran.fetch_add(1, std::memory_order_relaxed);
    a->r->inner_sum.fetch_add(static_cast<int>(count), std::memory_order_relaxed);
    if (a->outer_tid != a->r->caller_tid && GetCurrentThreadId() != a->outer_tid) {
        a->r->worker_inner_wrong_thread.store(true, std::memory_order_relaxed);
    }
    return true;
}

static bool outer_chunk(std::uint32_t, std::uint32_t count, void* p) noexcept {
    auto* ctx = static_cast<RecurseCtx*>(p);
    DWORD tid = GetCurrentThreadId();
    ctx->outer_ran.fetch_add(1, std::memory_order_relaxed);
    if (tid != ctx->caller_tid) ctx->worker_outer.fetch_add(1, std::memory_order_relaxed);
    InnerArg a{ ctx, tid };
    return tw_parallel_for_chunks(count, 4096u, 8u, inner_chunk, &a);
}

struct ConcurrentArg {
    int tid;
    const std::int32_t* perm;
    const std::int32_t* mod12;
    const double* px;
    const double* py;
    const double* pz;
    const double* ref_avx2;
    std::uint32_t n;
    std::atomic<bool>* stop;
    std::atomic<int>* errors;
    std::atomic<int>* iters;
};

static DWORD WINAPI caller_worker(LPVOID param) {
    auto* a = static_cast<ConcurrentArg*>(param);
    std::vector<double> out(a->n);
    for (int i = 0; i < 12 && !a->stop->load(std::memory_order_relaxed); ++i) {
        int mode = (i % 2 == 0) ? TW_NATIVE_MODE_AVX2 : TW_NATIVE_MODE_AVX512;
        if (tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, a->perm, a->mod12, a->px, a->py, a->pz,
                a->n, TW_SIMPLEX_OP_FBM3, 3, 0.5, 0.5, 2.0, out.data(), mode) != 1) {
            a->errors->fetch_add(1, std::memory_order_relaxed);
            return 1;
        }
        if (std::memcmp(out.data(), a->ref_avx2, a->n * sizeof(double)) != 0) {
            a->errors->fetch_add(1, std::memory_order_relaxed);
            return 2;
        }
        a->iters->fetch_add(1, std::memory_order_relaxed);
    }
    return 0;
}

struct RaceLifecycleArg {
    std::atomic<bool>* stop;
    std::atomic<int>* errors;
};

static DWORD WINAPI lifecycle_racer(LPVOID param) {
    auto* a = static_cast<RaceLifecycleArg*>(param);
    const int seq[] = { 8, 2, 4, 1, 0, 4, 8, 1 };
    for (int i = 0; i < 24 && !a->stop->load(std::memory_order_relaxed); ++i) {
        int req = seq[i % 8];
        int got = tw_native_set_threads(req);
        if (req == 0) {
            if (got < 1 || got > 4) a->errors->fetch_add(1, std::memory_order_relaxed);
        } else if (got != req && got < 1) {
            a->errors->fetch_add(1, std::memory_order_relaxed);
        }
        if (i % 5 == 4) {
            tw_native_shutdown();
        }
    }
    return 0;
}

int main() {
    DWORD watchdog_ms = 15000u;
    HANDLE wd = CreateThread(nullptr, 0, watchdog_proc, &watchdog_ms, 0, nullptr);
    require(wd != nullptr, "create watchdog");

    std::uint32_t caps = tw_native_caps();
    require((caps & TW_NATIVE_CAP_AVX2) != 0u, "AVX2 required for stress test");
    bool has_avx512 = (caps & TW_NATIVE_CAP_AVX512) != 0u;

    std::int32_t perm[512], mod12[512];
    fill_tables(perm, mod12);

    // 1. Thread shrinking and exact worker count verification.
    {
        DWORD h0 = 0, h1 = 0;
        std::uint64_t stats[6]{};
        require(tw_native_set_threads(1) == 1, "set 1");
        tw_native_get_pool_stats(stats);
        require(stats[4] == 0u, "workers==0 for 1");
        GetProcessHandleCount(GetCurrentProcess(), &h0);

        const int seq[] = { 8, 4, 2, 1, 0, 4, 8, 2, 1 };
        for (int req : seq) {
            int eff = tw_native_set_threads(req);
            tw_native_get_pool_stats(stats);
            if (req == 0) {
                require(eff >= 1 && eff <= 4, "auto eff in [1,4]");
            } else {
                require(eff == req, "exact thread shrink/grow");
            }
            require(static_cast<int>(stats[4]) == eff - 1, "worker count matches eff-1");
            require(tw_native_get_threads() == eff, "get_threads matches eff");
        }
        GetProcessHandleCount(GetCurrentProcess(), &h1);
        require(h1 <= h0 + 2, "no handle leak across initial shrink/grow");
    }

    // 2. 0-ULP Simplex across threads {1,2,4,8,0} and lengths on AVX2 & AVX-512.
    {
        const std::uint32_t lengths[] = { 0, 1, 7, 8, 9, 15, 16, 17, 4095, 4096, 4097, 8193, 161604 };
        const int thread_set[] = { 1, 2, 4, 8, 0 };
        const std::uint32_t max_n = 161604u;
        std::vector<double> px(max_n), py(max_n), pz(max_n), ref(max_n), out(max_n);
        for (std::uint32_t i = 0; i < max_n; ++i) {
            px[i] = static_cast<double>(static_cast<int>(i % 997) - 498) * 0.0173;
            py[i] = static_cast<double>(static_cast<int>((i * 7) % 991) - 495) * 0.0131;
            pz[i] = static_cast<double>(static_cast<int>((i * 13) % 983) - 491) * 0.0197;
        }
        std::uint64_t s0[6]{}, s1[6]{};
        tw_native_set_threads(1);
        tw_native_get_pool_stats(s0);
        require(tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, perm, mod12, px.data(), py.data(), pz.data(),
            max_n, TW_SIMPLEX_OP_FBM3, 3, 0.5, 0.5, 2.0, ref.data(), TW_NATIVE_MODE_SCALAR) == 1, "scalar ref 161604");
        tw_native_get_pool_stats(s1);
        require(s1[0] == s0[0] && s1[1] == s0[1] && s1[2] == s0[2], "serial threads=1 zero pool dispatches");

        for (int t : thread_set) {
            int eff = tw_native_set_threads(t);
            require(eff >= 1, "set_threads ok");
            for (std::uint32_t n : lengths) {
                for (int mode : { TW_NATIVE_MODE_AVX2, TW_NATIVE_MODE_AVX512 }) {
                    if (mode == TW_NATIVE_MODE_AVX512 && !has_avx512) continue;
                    std::fill(out.begin(), out.begin() + n, -123.0);
                    require(tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, perm, mod12, px.data(), py.data(), pz.data(),
                        n, TW_SIMPLEX_OP_FBM3, 3, 0.5, 0.5, 2.0, out.data(), mode) == 1, "mt simplex rc");
                    if (n > 0u) {
                        require(std::memcmp(out.data(), ref.data(), n * sizeof(double)) == 0, "mt simplex 0-ULP mismatch");
                    }
                }
            }
        }
        tw_native_get_pool_stats(s1);
        require(s1[0] > s0[0] && s1[1] > s0[1], "parallel slices actually executed");
        std::printf("STRESS_SIMPLEX_OK dispatches=%llu parallel_slices=%llu caller_slices=%llu fallbacks=%llu\n",
            static_cast<unsigned long long>(s1[0] - s0[0]),
            static_cast<unsigned long long>(s1[1] - s0[1]),
            static_cast<unsigned long long>(s1[2] - s0[2]),
            static_cast<unsigned long long>(s1[3] - s0[3]));
    }

    // 3. MXCSR rounding modes & FTZ/DAZ propagation + worker restoration.
    {
        require(tw_native_set_threads(4) == 4, "mxcsr set 4");
        const std::uint32_t orig_mxcsr = get_mxcsr();
        const std::uint32_t rc_modes[] = { 0x0000u, 0x2000u, 0x4000u, 0x6000u, 0x8040u }; // nearest, down, up, zero, FTZ+DAZ
        for (std::uint32_t extra : rc_modes) {
            std::uint32_t desired = (orig_mxcsr & ~0xE040u) | extra;
            set_mxcsr(desired);
            MxcsrCtx mctx{};
            mctx.expected_ctrl = desired & 0xFFC0u;
            bool ok = tw_parallel_for_chunks(65536u, 4096u, 8u, check_mxcsr_chunk, &mctx);
            require(ok, "mxcsr propagation failed");
            require(mctx.slices_ran.load() >= 4, "mxcsr ran multiple slices");
            require(mctx.worker_saw_match.load() == mctx.slices_ran.load(), "mxcsr match count");
            require((get_mxcsr() & 0xFFC0u) == (desired & 0xFFC0u), "caller mxcsr intact");
        }
        // Verify worker baseline MXCSR was restored when caller goes back to original.
        set_mxcsr(orig_mxcsr);
        MxcsrCtx restore_ctx{};
        restore_ctx.expected_ctrl = orig_mxcsr & 0xFFC0u;
        require(tw_parallel_for_chunks(65536u, 4096u, 8u, check_mxcsr_chunk, &restore_ctx), "mxcsr restore check");
    }

    // 4. Mid-batch slice failure (strict join barrier, returns false, zero post-return work).
    {
        require(tw_native_set_threads(4) == 4, "fail set 4");
        FailCtx fctx{};
        fctx.fail_start = 4096u;
        bool ok = tw_parallel_for_chunks(65536u, 4096u, 8u, fail_chunk, &fctx);
        fctx.returned.store(true, std::memory_order_release);
        require(!ok, "fail_chunk must return false");
        require(fctx.active.load() == 0, "fail_chunk must join all workers before return");
        Sleep(30);
        require(fctx.completed_after_return.load() == 0, "no late worker execution after fail return");
    }

    // 5. Delayed slice barrier check.
    {
        DelayCtx dctx{};
        bool ok = tw_parallel_for_chunks(65536u, 4096u, 8u, delay_chunk, &dctx);
        dctx.returned.store(true, std::memory_order_release);
        require(ok, "delay_chunk ok");
        require(dctx.active.load() == 0, "delay_chunk joined all workers");
        require(dctx.sum.load() == 65536, "delay_chunk covered full range");
        Sleep(20);
        require(dctx.late.load() == 0, "no late work after delay return");
    }

    // 6. Recursive worker call fallback (tls_in_worker).
    {
        std::uint64_t s0[6]{}, s1[6]{};
        tw_native_get_pool_stats(s0);
        RecurseCtx rctx{};
        rctx.caller_tid = GetCurrentThreadId();
        bool ok = tw_parallel_for_chunks(65536u, 4096u, 8u, outer_chunk, &rctx);
        tw_native_get_pool_stats(s1);
        require(ok, "recursive call ok");
        require(rctx.outer_ran.load() >= 4 && rctx.inner_ran.load() >= rctx.outer_ran.load(), "recursive counts match");
        require(rctx.inner_sum.load() == 65536, "recursive inner sum == 65536");
        require(!rctx.worker_inner_wrong_thread.load(), "worker nested call must stay inline on same worker");
        if (rctx.worker_outer.load() > 0) {
            require(s1[3] > s0[3], "recursive worker call hit fallback path");
        }
    }

    // 7. 10 concurrent caller threads + 2 concurrent lifecycle racers (set_threads/shutdown).
    {
        const std::uint32_t n = 16384u;
        std::vector<double> px(n), py(n), pz(n), ref(n);
        for (std::uint32_t i = 0; i < n; ++i) {
            px[i] = static_cast<double>(i) * 0.005 - 10.0;
            py[i] = static_cast<double>((i * 3) % 500) * 0.02 - 5.0;
            pz[i] = static_cast<double>((i * 5) % 400) * 0.015 - 3.0;
        }
        tw_native_set_threads(4);
        require(tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, perm, mod12, px.data(), py.data(), pz.data(),
            n, TW_SIMPLEX_OP_FBM3, 3, 0.5, 0.5, 2.0, ref.data(), TW_NATIVE_MODE_SCALAR) == 1, "concurrent ref");

        std::atomic<bool> stop{false};
        std::atomic<int> errors{0};
        std::atomic<int> iters{0};
        ConcurrentArg args[10]{};
        HANDLE threads[12]{};
        for (int i = 0; i < 10; ++i) {
            args[i] = { i, perm, mod12, px.data(), py.data(), pz.data(), ref.data(), n, &stop, &errors, &iters };
            threads[i] = CreateThread(nullptr, 0, caller_worker, &args[i], 0, nullptr);
            require(threads[i] != nullptr, "create caller thread");
        }
        RaceLifecycleArg rarg{ &stop, &errors };
        for (int i = 0; i < 2; ++i) {
            threads[10 + i] = CreateThread(nullptr, 0, lifecycle_racer, &rarg, 0, nullptr);
            require(threads[10 + i] != nullptr, "create lifecycle racer");
        }
        WaitForMultipleObjects(12, threads, TRUE, INFINITE);
        for (HANDLE h : threads) CloseHandle(h);
        require(errors.load() == 0, "concurrent caller + lifecycle errors == 0");
        require(iters.load() == 120, "all 10 callers finished 12 iters");
        std::printf("STRESS_CONCURRENT_OK callers=10 racers=2 iters=%d errors=0\n", iters.load());
    }

    // 8. 100 rapid set_threads(8->2->4->1->0) / shutdown / re-init cycles + handle leak check.
    {
        tw_native_shutdown();
        DWORD h0 = 0, h1 = 0;
        GetProcessHandleCount(GetCurrentProcess(), &h0);
        const int cycle[] = { 8, 2, 4, 1, 0 };
        for (int c = 0; c < 100; ++c) {
            int req = cycle[c % 5];
            int eff = tw_native_set_threads(req);
            if (req == 0) require(eff >= 1 && eff <= 4, "cycle auto range");
            else require(eff == req, "cycle exact count");
            if (c % 3 == 0) tw_native_shutdown();
        }
        tw_native_shutdown();
        std::uint64_t final_stats[6]{};
        tw_native_get_pool_stats(final_stats);
        require(final_stats[4] == 0u, "zero workers after shutdown");
        GetProcessHandleCount(GetCurrentProcess(), &h1);
        require(h1 <= h0 + 2, "zero handle leak after 100 cycles");
        std::printf("STRESS_CYCLES_OK cycles=100 handles_before=%lu handles_after=%lu peak_conc=%llu\n",
            static_cast<unsigned long>(h0), static_cast<unsigned long>(h1),
            static_cast<unsigned long long>(final_stats[5]));
    }

    // Cancel watchdog by exiting cleanly.
    std::printf("PASS stress_pool all checks\n");
    std::fflush(stdout);
    TerminateThread(wd, 0);
    CloseHandle(wd);
    return 0;
}
