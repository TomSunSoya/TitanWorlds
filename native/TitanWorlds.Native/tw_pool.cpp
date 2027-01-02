#include "tw_native.h"
#include "tw_native_internal.h"

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <cstdint>

// Pure Win32 deterministic thread pool (KERNEL32.dll only; zero libstdc++, zero libwinpthread,
// zero DllMain thread creation/join, zero locks held while executing or waiting on chunks).

namespace {

static constexpr std::int32_t kMaxTotalThreads = 8;
static constexpr std::int32_t kMaxWorkers = kMaxTotalThreads - 1;
static constexpr std::int32_t kMaxJobs = 8;

struct JobSlot {
    bool in_use;
    bool closing;
    std::int32_t active_workers;
    std::int32_t failed;
    std::uint32_t next_chunk;
    std::uint32_t total;
    std::uint32_t slice_size;
    std::uint32_t num_chunks;
    std::uint32_t caller_mxcsr;
    tw_chunk_fn fn;
    void* ctx;
};

static SRWLOCK g_lifecycle_lock = SRWLOCK_INIT;
static SRWLOCK g_lock = SRWLOCK_INIT;
static CONDITION_VARIABLE g_work_cv = CONDITION_VARIABLE_INIT;
static CONDITION_VARIABLE g_done_cv = CONDITION_VARIABLE_INIT;
static CONDITION_VARIABLE g_drain_cv = CONDITION_VARIABLE_INIT;

static INIT_ONCE g_tls_once = INIT_ONCE_STATIC_INIT;
static DWORD g_tls_worker = TLS_OUT_OF_INDEXES;

static HANDLE g_workers[kMaxWorkers]{};
static std::int32_t g_worker_count = 0;
static std::int32_t g_target_threads = 1;
static std::int32_t g_requested_threads = 1;
static std::int32_t g_in_flight = 0;
static std::int32_t g_active_calls = 0;
static std::int32_t g_peak_concurrent = 0;
static bool g_shutting_down = false;
static bool g_exit_workers = false;
static std::int32_t g_rr_cursor = 0;

static JobSlot g_jobs[kMaxJobs]{};

// Stats (atomic 64-bit relaxed/acq-rel).
static std::uint64_t g_stat_dispatches = 0u;
static std::uint64_t g_stat_parallel_slices = 0u;
static std::uint64_t g_stat_caller_slices = 0u;
static std::uint64_t g_stat_fallbacks = 0u;

static BOOL CALLBACK init_tls_cb(PINIT_ONCE, PVOID, PVOID*) noexcept {
    g_tls_worker = TlsAlloc();
    return TRUE;
}

static inline void ensure_tls() noexcept {
    InitOnceExecuteOnce(&g_tls_once, init_tls_cb, nullptr, nullptr);
}

static inline std::uint32_t get_mxcsr() noexcept {
    return static_cast<std::uint32_t>(__builtin_ia32_stmxcsr());
}

static inline void set_mxcsr(std::uint32_t val) noexcept {
    __builtin_ia32_ldmxcsr(val);
}

static std::int32_t compute_auto_threads() noexcept {
    SYSTEM_INFO si{};
    GetSystemInfo(&si);
    std::int32_t procs = static_cast<std::int32_t>(si.dwNumberOfProcessors);
    std::int32_t pick = procs / 2;
    if (pick < 1) pick = 1;
    if (pick > 4) pick = 4;
    return pick;
}

static std::int32_t resolve_threads(std::int32_t requested) noexcept {
    if (requested == 0) return compute_auto_threads();
    if (requested == 1 || requested == 2 || requested == 4 || requested == 8) return requested;
    return 1;
}

static bool run_job_chunks(JobSlot* job, bool is_worker) noexcept {
    const std::uint32_t total = job->total;
    const std::uint32_t slice = job->slice_size;
    const std::uint32_t num_chunks = job->num_chunks;
    const tw_chunk_fn fn = job->fn;
    void* const ctx = job->ctx;
    const std::uint32_t saved_mxcsr = is_worker ? get_mxcsr() : 0u;
    if (is_worker) {
        set_mxcsr((saved_mxcsr & ~0xFFC0u) | (job->caller_mxcsr & 0xFFC0u));
    }
    std::uint64_t ran = 0u;
    for (;;) {
        if (__atomic_load_n(&job->failed, __ATOMIC_ACQUIRE) != 0) {
            break;
        }
        const std::uint32_t idx = __atomic_fetch_add(&job->next_chunk, 1u, __ATOMIC_ACQ_REL);
        if (idx >= num_chunks) {
            break;
        }
        const std::uint64_t start64 = static_cast<std::uint64_t>(idx) * static_cast<std::uint64_t>(slice);
        if (start64 >= total) {
            break;
        }
        const std::uint32_t start = static_cast<std::uint32_t>(start64);
        const std::uint32_t len = (total - start) < slice ? (total - start) : slice;
        if (!fn(start, len, ctx)) {
            __atomic_store_n(&job->failed, 1, __ATOMIC_RELEASE);
            break;
        }
        ++ran;
    }
    if (is_worker) {
        set_mxcsr(saved_mxcsr);
        if (ran > 0u) __atomic_add_fetch(&g_stat_parallel_slices, ran, __ATOMIC_RELAXED);
    } else {
        if (ran > 0u) __atomic_add_fetch(&g_stat_caller_slices, ran, __ATOMIC_RELAXED);
    }
    return ran > 0u;
}

static DWORD WINAPI worker_proc(LPVOID) noexcept {
    ensure_tls();
    if (g_tls_worker != TLS_OUT_OF_INDEXES) {
        TlsSetValue(g_tls_worker, reinterpret_cast<LPVOID>(1));
    }
    for (;;) {
        JobSlot* picked = nullptr;
        AcquireSRWLockExclusive(&g_lock);
        for (;;) {
            if (g_exit_workers) {
                ReleaseSRWLockExclusive(&g_lock);
                return 0;
            }
            for (std::int32_t n = 0; n < kMaxJobs; ++n) {
                const std::int32_t idx = (g_rr_cursor + n) % kMaxJobs;
                JobSlot* slot = &g_jobs[idx];
                if (slot->in_use && !slot->closing &&
                    __atomic_load_n(&slot->failed, __ATOMIC_ACQUIRE) == 0 &&
                    __atomic_load_n(&slot->next_chunk, __ATOMIC_ACQUIRE) < slot->num_chunks) {
                    slot->active_workers++;
                    g_rr_cursor = (idx + 1) % kMaxJobs;
                    picked = slot;
                    break;
                }
            }
            if (picked != nullptr) break;
            SleepConditionVariableSRW(&g_work_cv, &g_lock, INFINITE, 0);
        }
        ReleaseSRWLockExclusive(&g_lock);

        run_job_chunks(picked, /*is_worker=*/true);

        AcquireSRWLockExclusive(&g_lock);
        picked->active_workers--;
        if (picked->active_workers == 0) {
            WakeAllConditionVariable(&g_done_cv);
        }
        ReleaseSRWLockExclusive(&g_lock);
    }
}

static void stop_workers_locked_out() noexcept {
    HANDLE handles[kMaxWorkers]{};
    std::int32_t count = 0;
    AcquireSRWLockExclusive(&g_lock);
    g_shutting_down = true;
    __atomic_store_n(&g_target_threads, 1, __ATOMIC_RELEASE);
    g_exit_workers = true;
    WakeAllConditionVariable(&g_work_cv);
    while (g_in_flight > 0) {
        SleepConditionVariableSRW(&g_drain_cv, &g_lock, INFINITE, 0);
    }
    count = g_worker_count;
    for (std::int32_t i = 0; i < count; ++i) {
        handles[i] = g_workers[i];
        g_workers[i] = nullptr;
    }
    g_worker_count = 0;
    ReleaseSRWLockExclusive(&g_lock);

    if (count > 0) {
        WaitForMultipleObjects(static_cast<DWORD>(count), handles, TRUE, INFINITE);
        for (std::int32_t i = 0; i < count; ++i) {
            if (handles[i]) CloseHandle(handles[i]);
        }
    }

    AcquireSRWLockExclusive(&g_lock);
    g_exit_workers = false;
    g_shutting_down = false;
    ReleaseSRWLockExclusive(&g_lock);
}

static void ensure_workers_locked(std::int32_t target_total) noexcept {
    const std::int32_t desired = target_total > 1 ? (target_total - 1) : 0;
    while (g_worker_count < desired && g_worker_count < kMaxWorkers) {
        HANDLE h = CreateThread(nullptr, 0, worker_proc, nullptr, 0, nullptr);
        if (!h) {
            break;  // Safely run with fewer workers + caller participation.
        }
        g_workers[g_worker_count++] = h;
    }
}

}  // namespace

TW_NATIVE_EXPORT std::int32_t tw_native_set_threads(std::int32_t requested) noexcept {
    ensure_tls();
    const std::int32_t resolved = resolve_threads(requested);
    AcquireSRWLockExclusive(&g_lifecycle_lock);
    if (resolved <= 1) {
        stop_workers_locked_out();
        AcquireSRWLockExclusive(&g_lock);
        g_requested_threads = requested;
        __atomic_store_n(&g_target_threads, 1, __ATOMIC_RELEASE);
        ReleaseSRWLockExclusive(&g_lock);
        ReleaseSRWLockExclusive(&g_lifecycle_lock);
        return 1;
    }
    AcquireSRWLockExclusive(&g_lock);
    const std::int32_t cur_workers = g_worker_count;
    ReleaseSRWLockExclusive(&g_lock);
    if (resolved < 1 + cur_workers) {
        stop_workers_locked_out();
    }
    AcquireSRWLockExclusive(&g_lock);
    if (g_shutting_down) {
        ReleaseSRWLockExclusive(&g_lock);
        ReleaseSRWLockExclusive(&g_lifecycle_lock);
        return 1;
    }
    g_requested_threads = requested;
    g_exit_workers = false;
    ensure_workers_locked(resolved);
    const std::int32_t effective = 1 + g_worker_count;
    __atomic_store_n(&g_target_threads, effective > 1 ? effective : 1, __ATOMIC_RELEASE);
    ReleaseSRWLockExclusive(&g_lock);
    ReleaseSRWLockExclusive(&g_lifecycle_lock);
    return effective > 1 ? effective : 1;
}

TW_NATIVE_EXPORT std::int32_t tw_native_get_threads() noexcept {
    return __atomic_load_n(&g_target_threads, __ATOMIC_ACQUIRE);
}

TW_NATIVE_EXPORT void tw_native_shutdown() noexcept {
    AcquireSRWLockExclusive(&g_lifecycle_lock);
    stop_workers_locked_out();
    AcquireSRWLockExclusive(&g_lock);
    g_requested_threads = 1;
    ReleaseSRWLockExclusive(&g_lock);
    ReleaseSRWLockExclusive(&g_lifecycle_lock);
}

TW_NATIVE_EXPORT void tw_native_get_pool_stats(std::uint64_t* out6) noexcept {
    if (!out6) return;
    out6[0] = __atomic_load_n(&g_stat_dispatches, __ATOMIC_RELAXED);
    out6[1] = __atomic_load_n(&g_stat_parallel_slices, __ATOMIC_RELAXED);
    out6[2] = __atomic_load_n(&g_stat_caller_slices, __ATOMIC_RELAXED);
    out6[3] = __atomic_load_n(&g_stat_fallbacks, __ATOMIC_RELAXED);
    AcquireSRWLockShared(&g_lock);
    out6[4] = static_cast<std::uint64_t>(g_worker_count);
    out6[5] = static_cast<std::uint64_t>(__atomic_load_n(&g_peak_concurrent, __ATOMIC_RELAXED));
    ReleaseSRWLockShared(&g_lock);
}

bool tw_parallel_for_chunks(
    std::uint32_t total,
    std::uint32_t min_parallel_total,
    std::uint32_t chunk_align,
    tw_chunk_fn fn,
    void* ctx) noexcept {
    if (total == 0u) return true;
    // Ultra-cheap serial fast path: zero locks, zero TLS, zero pool overhead when threads == 1.
    const std::int32_t target = __atomic_load_n(&g_target_threads, __ATOMIC_ACQUIRE);
    if (target <= 1 || total < min_parallel_total) {
        return fn(0u, total, ctx);
    }

    ensure_tls();
    if (g_tls_worker != TLS_OUT_OF_INDEXES && TlsGetValue(g_tls_worker) != nullptr) {
        __atomic_add_fetch(&g_stat_fallbacks, 1u, __ATOMIC_RELAXED);
        return fn(0u, total, ctx);
    }

    const std::uint32_t align = chunk_align > 0u ? chunk_align : 1u;
    const std::uint64_t desired_chunks = static_cast<std::uint64_t>(target) * 4u;
    std::uint64_t slice64 = (static_cast<std::uint64_t>(total) + desired_chunks - 1u) / desired_chunks;
    if (slice64 < 2048u) slice64 = 2048u;
    slice64 = ((slice64 + align - 1u) / align) * align;
    if (slice64 >= total) {
        return fn(0u, total, ctx);
    }
    const std::uint32_t slice = static_cast<std::uint32_t>(slice64);
    const std::uint32_t num_chunks = static_cast<std::uint32_t>((static_cast<std::uint64_t>(total) + slice64 - 1u) / slice64);
    if (num_chunks <= 1u) {
        return fn(0u, total, ctx);
    }

    const std::int32_t conc = __atomic_add_fetch(&g_active_calls, 1, __ATOMIC_ACQ_REL);
    std::int32_t peak = __atomic_load_n(&g_peak_concurrent, __ATOMIC_RELAXED);
    while (conc > peak && !__atomic_compare_exchange_n(&g_peak_concurrent, &peak, conc, true, __ATOMIC_RELAXED, __ATOMIC_RELAXED)) {}

    JobSlot* job = nullptr;
    AcquireSRWLockExclusive(&g_lock);
    if (!g_shutting_down && g_worker_count > 0 && __atomic_load_n(&g_target_threads, __ATOMIC_ACQUIRE) > 1) {
        // Yield gracefully when DSP already has >= target concurrent callers active in auto mode.
        if (!(g_requested_threads == 0 && conc >= target)) {
            for (std::int32_t i = 0; i < kMaxJobs; ++i) {
                if (!g_jobs[i].in_use) {
                    job = &g_jobs[i];
                    job->in_use = true;
                    job->closing = false;
                    job->active_workers = 0;
                    job->failed = 0;
                    job->next_chunk = 0u;
                    job->total = total;
                    job->slice_size = slice;
                    job->num_chunks = num_chunks;
                    job->caller_mxcsr = get_mxcsr();
                    job->fn = fn;
                    job->ctx = ctx;
                    g_in_flight++;
                    __atomic_add_fetch(&g_stat_dispatches, 1u, __ATOMIC_RELAXED);
                    WakeAllConditionVariable(&g_work_cv);
                    break;
                }
            }
        }
    }
    ReleaseSRWLockExclusive(&g_lock);

    if (job == nullptr) {
        __atomic_add_fetch(&g_stat_fallbacks, 1u, __ATOMIC_RELAXED);
        const bool ok = fn(0u, total, ctx);
        __atomic_sub_fetch(&g_active_calls, 1, __ATOMIC_ACQ_REL);
        return ok;
    }

    // Caller participates lock-free until all chunks are claimed or a slice fails.
    run_job_chunks(job, /*is_worker=*/false);

    // Strict join barrier: never return while any worker might still read inputs or write outputs.
    AcquireSRWLockExclusive(&g_lock);
    job->closing = true;
    while (job->active_workers > 0) {
        SleepConditionVariableSRW(&g_done_cv, &g_lock, INFINITE, 0);
    }
    const bool ok = (__atomic_load_n(&job->failed, __ATOMIC_ACQUIRE) == 0);
    job->in_use = false;
    job->fn = nullptr;
    job->ctx = nullptr;
    g_in_flight--;
    if (g_in_flight == 0 && g_shutting_down) {
        WakeAllConditionVariable(&g_drain_cv);
    }
    ReleaseSRWLockExclusive(&g_lock);

    __atomic_sub_fetch(&g_active_calls, 1, __ATOMIC_ACQ_REL);
    return ok;
}
