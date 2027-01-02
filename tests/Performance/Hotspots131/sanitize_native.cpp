#include <initializer_list>
#ifdef _WIN32
#include <windows.h>
#else
#include <sys/mman.h>
#include <unistd.h>
#endif
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
#include "tw_native.h"

static void require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(2);
    }
}

static void* alloc_guarded_after(std::size_t bytes, void** out_base) {
#ifndef _WIN32
    const size_t page = static_cast<size_t>(sysconf(_SC_PAGESIZE));
    const size_t body = ((bytes + page - 1) / page) * page;
    auto base = static_cast<unsigned char*>(mmap(nullptr, body + page * 2, PROT_NONE,
        MAP_PRIVATE | MAP_ANONYMOUS, -1, 0));
    require(base != MAP_FAILED && mprotect(base + page, body, PROT_READ|PROT_WRITE) == 0, "guard allocation");
    *out_base = base;
    return base + page + body - bytes;
#else
    SYSTEM_INFO si; GetSystemInfo(&si);
    const std::size_t page = si.dwPageSize;
    const std::size_t data_pages = (bytes + page - 1) / page;
    const std::size_t total = (data_pages + 2) * page;
    uint8_t* base = static_cast<uint8_t*>(VirtualAlloc(nullptr, total, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    require(base != nullptr, "VirtualAlloc failed");
    DWORD old = 0;
    require(VirtualProtect(base, page, PAGE_NOACCESS, &old), "guard leading failed");
    require(VirtualProtect(base + (data_pages + 1) * page, page, PAGE_NOACCESS, &old), "guard trailing failed");
    *out_base = base;
    return base + (data_pages + 1) * page - bytes;
#endif
}
static void release(void* base, size_t bytes) {
#ifdef _WIN32
    (void)bytes;
    require(VirtualFree(base, 0, MEM_RELEASE) != 0, "free");
#else
    const size_t page = static_cast<size_t>(sysconf(_SC_PAGESIZE));
    require(munmap(base, (2 + (bytes + page - 1) / page) * page) == 0, "unmap");
#endif
}

int main() {
    int32_t perm[512], mod12[512];
    for (int i = 0; i < 512; ++i) { perm[i] = (i * 73 + 19) & 255; mod12[i] = perm[i] % 12; }

    struct BadCase { const char* name; double x, y, z; int32_t op, octaves; double dwlen; };
    const double nan = std::numeric_limits<double>::quiet_NaN();
    const double inf = std::numeric_limits<double>::infinity();
    const BadCase bad[] = {
        {"neg_skew_overflow", -2147483005.0, -2147483005.0 * 0.77, -2147483005.0 * 1.13, 0, 1, 2.0},
        {"triple_400m_sum_overflow", 400000000.0, 400000000.0, 400000000.0, 0, 1, 2.0},
        {"ij_overflow_cancelled_by_k", 1000000000.0, 1000000000.0, -1100000000.0, 0, 1, 2.0},
        {"correction_underflow", -2147483648.25, 1073741824.125, 1073741824.125, 0, 1, 2.0},
        {"near_int_min", -2147483647.0, 0.0, 0.0, 0, 1, 2.0},
        {"nan_x", nan, 0.5, 0.5, 0, 1, 2.0},
        {"pos_inf", inf, 0.5, 0.5, 0, 1, 2.0},
        {"neg_inf", -inf, 0.5, 0.5, 0, 1, 2.0},
        {"later_octave_overflow", 150000000.0, 150000000.0, 150000000.0, 1, 3, 2.0},
        {"later_octave_neg_overflow", -200000000.0, -200000000.0, -200000000.0, 3, 4, 2.0},
    };
    const int modes[] = { TW_NATIVE_MODE_SCALAR, TW_NATIVE_MODE_SSE2, TW_NATIVE_MODE_AVX2, TW_NATIVE_MODE_AVX512 };
    int rejected = 0, exact_ok = 0;

    // 1. Standalone & mixed vector+tail out-of-domain rejections across all 3 modes.
    for (int mode : modes) {
        for (const auto& bc : bad) {
            double out1 = -999.0;
            int32_t rc1 = tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, perm, mod12, &bc.x, &bc.y, &bc.z, 1u, bc.op, bc.octaves, 0.5, 0.5, bc.dwlen, &out1, mode);
            require(rc1 == 0, bc.name);
            ++rejected;
            for (uint32_t n : { 5u, 7u, 9u }) {
                for (uint32_t pos : { 0u, 3u, n - 1u }) {
                    double px[16]{}, py[16]{}, pz[16]{}, out[16]{};
                    px[pos] = bc.x; py[pos] = bc.y; pz[pos] = bc.z;
                    int32_t rc = tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, perm, mod12, px, py, pz, n, bc.op, bc.octaves, 0.5, 0.5, bc.dwlen, out, mode);
                    require(rc == 0, bc.name);
                    ++rejected;
                }
            }
        }
    }

    // 2. Guard-page boundary checks (exact allocation ending right at PAGE_NOACCESS) across counts 1..19.
    for (uint32_t n : { 1u, 2u, 3u, 4u, 5u, 7u, 8u, 9u, 15u, 16u, 19u }) {
        void *bp1, *bp2, *bp3, *bo, *bsx, *bsy, *bsz, *blim;
        double* px = static_cast<double*>(alloc_guarded_after(n * sizeof(double), &bp1));
        double* py = static_cast<double*>(alloc_guarded_after(n * sizeof(double), &bp2));
        double* pz = static_cast<double*>(alloc_guarded_after(n * sizeof(double), &bp3));
        double* out = static_cast<double*>(alloc_guarded_after(n * sizeof(double), &bo));
        for (uint32_t i = 0; i < n; ++i) { px[i] = 0.125 * i - 1.0; py[i] = 0.25 * i; pz[i] = -0.375 * i; }
        double ref[32]{};
        require(tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, perm, mod12, px, py, pz, n, 1, 3, 0.5, 0.5, 2.0, ref, 0) == 1, "scalar ref failed");
        for (int mode : modes) {
            require(tw_simplex3_eval_soa(TW_NATIVE_ABI_VERSION, perm, mod12, px, py, pz, n, 1, 3, 0.5, 0.5, 2.0, out, mode) == 1, "guarded soa failed");
            for (uint32_t i = 0; i < n; ++i) {
                uint64_t a, b; std::memcpy(&a, &out[i], 8); std::memcpy(&b, &ref[i], 8);
                require(a == b, "bit mismatch in guarded soa");
                ++exact_ok;
            }
        }
        float* sx = static_cast<float*>(alloc_guarded_after(n * sizeof(float), &bsx));
        float* sy = static_cast<float*>(alloc_guarded_after(n * sizeof(float), &bsy));
        float* sz = static_cast<float*>(alloc_guarded_after(n * sizeof(float), &bsz));
        float* lim = static_cast<float*>(alloc_guarded_after(n * sizeof(float), &blim));
        for (uint32_t i = 0; i < n; ++i) { sx[i] = 1.0f + i; sy[i] = 0.0f; sz[i] = 0.0f; lim[i] = 0.01f; }
        float vr = tw_vein_min_dist_sq_pre(TW_NATIVE_ABI_VERSION, sx, sy, sz, lim, n, 0.0f, 0.0f, 0.0f, 0.0f, 0);
        for (int mode : modes) {
            float v = tw_vein_min_dist_sq_pre(TW_NATIVE_ABI_VERSION, sx, sy, sz, lim, n, 0.0f, 0.0f, 0.0f, 0.0f, mode);
            uint32_t a, b; std::memcpy(&a, &v, 4); std::memcpy(&b, &vr, 4);
            require(a == b, "bit mismatch in guarded vein");
            ++exact_ok;
        }
        release(bp1, n*sizeof(double)); release(bp2, n*sizeof(double)); release(bp3, n*sizeof(double)); release(bo, n*sizeof(double));
        release(bsx, n*sizeof(float)); release(bsy, n*sizeof(float)); release(bsz, n*sizeof(float)); release(blim, n*sizeof(float));
    }

    // 3. Guard-page boundary check for tw_query_height_batch (M3b) across counts 1..19.
    {
        const int32_t prec = 2;
        const int32_t p1 = prec + 1;
        const int32_t data_len = p1 * p1 * 4;
        const int32_t imp = 2;
        const int32_t imap_len = 8 * 3 * imp * imp;
        float verts[36 * 3]{};
        uint16_t hdata[36]{};
        int32_t imap[96]{};
        for (int i = 0; i < data_len; ++i) {
            verts[i * 3 + 0] = 0.6f; verts[i * 3 + 1] = 0.5f; verts[i * 3 + 2] = 0.62f;
            hdata[i] = static_cast<uint16_t>(20000 + i * 17);
        }
        for (int i = 0; i < imap_len; ++i) imap[i] = i % data_len;
        float qx[19]{}, qy[19]{}, qz[19]{}, refh[19]{}, outh[19]{};
        for (int i = 0; i < 19; ++i) { qx[i] = 0.5f + 0.01f * i; qy[i] = 0.4f; qz[i] = 0.6f; }
        for (int wf = 0; wf <= 1; ++wf) {
            require(tw_query_height_batch(TW_NATIVE_ABI_VERSION, verts, hdata, imap, imap_len, prec, imp, imp * imp, 3 * imp * imp, qx, qy, qz, 19u, 1.0f, wf, refh, 0) == 1, "height scalar ref failed");
            for (int mode : modes) {
                require(tw_query_height_batch(TW_NATIVE_ABI_VERSION, verts, hdata, imap, imap_len, prec, imp, imp * imp, 3 * imp * imp, qx, qy, qz, 19u, 1.0f, wf, outh, mode) == 1, "height mode failed");
                for (int i = 0; i < 19; ++i) {
                    uint32_t a, b; std::memcpy(&a, &outh[i], 4); std::memcpy(&b, &refh[i], 4);
                    require(a == b, "height bit mismatch");
                    ++exact_ok;
                }
            }
        }
    }

    std::printf("PASS guarded native bounds rejected=%d exact_ok=%d\n", rejected, exact_ok);
    return 0;
}
