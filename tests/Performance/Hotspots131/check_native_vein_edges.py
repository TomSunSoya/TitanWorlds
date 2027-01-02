"""Verify boundary, NaN fallback, sentinel safety, and ABI v4 QueryHeight edges."""
import argparse
import ctypes as c
import math
from pathlib import Path
import struct


def f32(value):
    return struct.unpack("<f", struct.pack("<f", value))[0]


def bits(value):
    return struct.unpack("<I", struct.pack("<f", value))[0]


def managed_reference(sx, sy, sz, limit_sq, x, y, z, uniform_limit_sq):
    min_spacing = math.inf
    for i in range(len(sx)):
        dx = f32(f32(x) - f32(sx[i]))
        dy = f32(f32(y) - f32(sy[i]))
        dz = f32(f32(z) - f32(sz[i]))
        d = f32(f32(f32(dx * dx) + f32(dy * dy)) + f32(dz * dz))
        lim = f32(uniform_limit_sq) if limit_sq is None else f32(limit_sq[i])
        if d < lim:
            return f32(0.0)
        if d < min_spacing or math.isnan(d):
            min_spacing = d
    return f32(min_spacing)


def check_one(fn, sx, sy, sz, limit_sq, x, y, z, uniform_limit_sq, mode, expect_fallback=False):
    n = len(sx)
    # Pad one sentinel element beyond count to prove no out-of-bounds read.
    pad_sx = (c.c_float * (n + 1))(*sx, 0.0)
    pad_sy = (c.c_float * (n + 1))(*sy, 0.0)
    pad_sz = (c.c_float * (n + 1))(*sz, 0.0)
    if limit_sq is None:
        lim_ptr = None
    else:
        pad_lim = (c.c_float * (n + 1))(*limit_sq, 1e30)
        lim_ptr = pad_lim
    got = fn(4, pad_sx, pad_sy, pad_sz, lim_ptr, n, x, y, z, uniform_limit_sq, mode)
    if expect_fallback:
        if not (got < 0.0):
            raise SystemExit(f"Expected fallback (<0) for mode={mode}, n={n}, got {got!r}")
        return
    exp = managed_reference(sx, sy, sz, limit_sq, x, y, z, uniform_limit_sq)
    if bits(got) != bits(exp):
        raise SystemExit(
            f"Mismatch mode={mode} n={n} uniform={limit_sq is None}: got={got!r} ({bits(got):#x}) exp={exp!r} ({bits(exp):#x})"
        )


def check_query_height(qh, caps, modes):
    checks = 0
    prec = 4
    p1 = prec + 1
    data_len = p1 * p1 * 4
    imp = 4
    fs = imp * imp
    cs = 3 * fs
    imap_len = 8 * cs
    verts = (c.c_float * (data_len * 3))()
    heights = (c.c_ushort * data_len)()
    imap = (c.c_int32 * imap_len)()
    for i in range(data_len):
        a = (i / max(1, data_len - 1)) * 2.0 - 1.0
        b = math.sin(i * 0.73)
        d = math.cos(i * 1.19)
        m = math.sqrt(a * a + b * b + d * d) or 1.0
        verts[i * 3 + 0] = f32(a / m)
        verts[i * 3 + 1] = f32(b / m)
        verts[i * 3 + 2] = f32(d / m)
        heights[i] = 19800 + (i * 37) % 1200
    for i in range(imap_len):
        imap[i] = i % data_len
    qx = (c.c_float * 4)(0.6, -0.3, 0.0, float("nan"))
    qy = (c.c_float * 4)(0.5, 0.7, 0.0, 0.0)
    qz = (c.c_float * 4)(0.6245, -0.648, 0.0, 1.0)
    out_ref = (c.c_float * 4)()
    out_got = (c.c_float * 4)()

    # ABI v3 must be rejected
    if qh(3, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, 1.0, 0, out_ref, 0) != 0:
        raise SystemExit("tw_query_height_batch did not reject ABI v3")
    checks += 1
    # Invalid widen_fp / mode / null pointers / bad precision / non-positive scale must be rejected
    for label, call_args in [
        ("bad_widen", (4, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, 1.0, 2, out_ref, 0)),
        ("bad_mode", (4, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, 1.0, 0, out_ref, 9)),
        ("null_out", (4, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, 1.0, 0, None, 0)),
        ("bad_scale", (4, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, 0.0, 0, out_ref, 0)),
        ("huge_prec", (4, verts, heights, imap, imap_len, 20000, imp, fs, cs, qx, qy, qz, 4, 1.0, 0, out_ref, 0)),
    ]:
        if qh(*call_args) != 0:
            raise SystemExit(f"tw_query_height_batch did not reject {label}")
        checks += 1

    # Unsupported forced mode must return 0 (no silent spoof)
    for mode, cap_bit in ((1, 1), (2, 2), (3, 4)):
        if (caps & cap_bit) == 0:
            if qh(4, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, 1.0, 0, out_ref, mode) != 0:
                raise SystemExit(f"tw_query_height_batch accepted unsupported mode={mode}")
            checks += 1

    # Exact bit parity across all supported modes, widen_fp in (0, 1) + NaN sentinel (-1.0f) + scale=1.0 vs scale=5.0
    for wf in (0, 1):
        for scale in (1.0, 5.0):
            if qh(4, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, scale, wf, out_ref, 0) != 1:
                raise SystemExit(f"tw_query_height_batch scalar failed wf={wf} scale={scale}")
            if not (out_ref[3] < 0.0):
                raise SystemExit(f"Expected -1.0f sentinel for NaN query, got {out_ref[3]!r}")
            for mode in modes:
                if qh(4, verts, heights, imap, imap_len, prec, imp, fs, cs, qx, qy, qz, 4, scale, wf, out_got, mode) != 1:
                    raise SystemExit(f"tw_query_height_batch failed wf={wf} mode={mode} scale={scale}")
                for i in range(4):
                    if bits(out_got[i]) != bits(out_ref[i]):
                        raise SystemExit(
                            f"QueryHeight mismatch wf={wf} mode={mode} scale={scale} i={i}: "
                            f"got={bits(out_got[i]):#x} exp={bits(out_ref[i]):#x}"
                        )
                    checks += 1
    # Count=0 succeeds
    if qh(4, None, None, None, 0, 0, 0, 0, 0, None, None, None, 0, 1.0, 0, None, 0) != 1:
        raise SystemExit("tw_query_height_batch count=0 failed")
    checks += 1
    return checks


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("dll", type=Path)
    args = ap.parse_args()
    lib = c.CDLL(str(args.dll.resolve(strict=True)))
    lib.tw_native_abi.restype = c.c_uint32
    lib.tw_native_caps.restype = c.c_uint32
    abi = lib.tw_native_abi()
    caps = lib.tw_native_caps()
    if abi != 4:
        raise SystemExit(f"Unexpected ABI {abi}")
    fn = lib.tw_vein_min_dist_sq_pre
    fn.restype = c.c_float
    fn.argtypes = [
        c.c_uint32,
        c.POINTER(c.c_float),
        c.POINTER(c.c_float),
        c.POINTER(c.c_float),
        c.POINTER(c.c_float),
        c.c_uint32,
        c.c_float,
        c.c_float,
        c.c_float,
        c.c_float,
        c.c_int32,
    ]
    qh = lib.tw_query_height_batch
    qh.restype = c.c_int32
    qh.argtypes = [
        c.c_uint32,
        c.POINTER(c.c_float),
        c.POINTER(c.c_ushort),
        c.POINTER(c.c_int32),
        c.c_int32,
        c.c_int32,
        c.c_int32,
        c.c_int32,
        c.c_int32,
        c.POINTER(c.c_float),
        c.POINTER(c.c_float),
        c.POINTER(c.c_float),
        c.c_uint32,
        c.c_float,
        c.c_int32,
        c.POINTER(c.c_float),
        c.c_int32,
    ]

    checks = 0
    # 1. Invalid inputs return < 0 (including old ABI v3)
    dummy = (c.c_float * 4)(1.0, 2.0, 3.0, 4.0)
    bad_calls = [
        fn(3, dummy, dummy, dummy, None, 4, 0, 0, 0, 0.1, 2),
        fn(4, None, dummy, dummy, None, 4, 0, 0, 0, 0.1, 2),
        fn(4, dummy, dummy, dummy, None, 4, 0, 0, 0, -0.1, 2),
        fn(4, dummy, dummy, dummy, None, 4, 0, 0, 0, float("nan"), 2),
        fn(4, dummy, dummy, dummy, None, 4, float("nan"), 0, 0, 0.1, 2),
        fn(4, dummy, dummy, dummy, None, 4, 0, 0, 0, 0.1, 9),
    ]
    for idx, val in enumerate(bad_calls):
        if not (val < 0.0):
            raise SystemExit(f"Bad call #{idx} did not reject: {val!r}")
        checks += 1

    modes = [0]
    for mode, cap_bit in ((1, 1), (2, 2), (3, 4)):
        if (caps & cap_bit) != 0:
            modes.append(mode)
        else:
            if not (fn(4, dummy, dummy, dummy, None, 4, 0, 0, 0, 0.1, mode) < 0.0):
                raise SystemExit(f"Unsupported forced mode={mode} did not reject")
            checks += 1

    # 2. Exact threshold boundaries in every AVX-512/AVX2/SSE2 lane and scalar tail.
    x0 = f32(0.1)
    exact_d = f32(x0 * x0)
    exact_bits = bits(exact_d)
    below_lim = struct.unpack("<f", struct.pack("<I", exact_bits - 1))[0]
    above_lim = struct.unpack("<f", struct.pack("<I", exact_bits + 1))[0]
    if not (bits(below_lim) == exact_bits - 1 and bits(above_lim) == exact_bits + 1 and
            below_lim < exact_d < above_lim and
            len({bits(below_lim), bits(exact_d), bits(above_lim)}) == 3):
        raise SystemExit(
            f"Binary32 stepping invalid: below={bits(below_lim):#010x} exact={bits(exact_d):#010x} above={bits(above_lim):#010x}"
        )
    if (bits(below_lim), bits(exact_d), bits(above_lim)) != (0x3C23D70A, 0x3C23D70B, 0x3C23D70C):
        raise SystemExit(
            f"Unexpected IEEE-754 float32 bits for 0.1f*0.1f: {(hex(bits(below_lim)), hex(bits(exact_d)), hex(bits(above_lim)))}"
        )
    for mode in modes:
        sx1 = (c.c_float * 1)(0.0)
        sy1 = (c.c_float * 1)(0.0)
        sz1 = (c.c_float * 1)(0.0)
        g_below = fn(4, sx1, sy1, sz1, (c.c_float * 1)(below_lim), 1, x0, 0.0, 0.0, 0.0, mode)
        g_exact = fn(4, sx1, sy1, sz1, (c.c_float * 1)(exact_d), 1, x0, 0.0, 0.0, 0.0, mode)
        g_above = fn(4, sx1, sy1, sz1, (c.c_float * 1)(above_lim), 1, x0, 0.0, 0.0, 0.0, mode)
        if bits(g_below) != exact_bits or bits(g_exact) != exact_bits or bits(g_above) != 0:
            raise SystemExit(
                f"Isolated strict (<) boundary failed mode={mode}: below={g_below!r} exact={g_exact!r} above={g_above!r}"
            )
        checks += 3
    for n in (1, 3, 4, 5, 7, 8, 9, 12, 13, 15, 16, 17, 19, 25, 33):
        for lane in range(n):
            for lim in (below_lim, exact_d, above_lim):
                sx = [0.8] * n
                sy = [0.8] * n
                sz = [0.8] * n
                lim_arr = [0.001] * n
                sx[lane] = 0.0
                sy[lane] = 0.0
                sz[lane] = 0.0
                lim_arr[lane] = lim
                for mode in modes:
                    check_one(fn, sx, sy, sz, lim_arr, x0, 0.0, 0.0, 0.0, mode)
                    checks += 1
        for lim in (below_lim, exact_d, above_lim):
            for lane in (0, n // 2, n - 1):
                sx = [0.8] * n
                sy = [0.8] * n
                sz = [0.8] * n
                sx[lane] = 0.0
                sy[lane] = 0.0
                sz[lane] = 0.0
                for mode in modes:
                    check_one(fn, sx, sy, sz, None, x0, 0.0, 0.0, lim, mode)
                    checks += 1

    # 3. CRITICAL NaN-then-reject-0 tests: NaN in ANY lane MUST return < 0 fallback
    for n in (1, 4, 8, 12, 15, 16, 17, 19, 33):
        for nan_lane in (0, n // 2, n - 1):
            sx = [0.8] * n
            sy = [0.8] * n
            sz = [0.8] * n
            lim_arr = [0.01] * n
            sx[nan_lane] = float("nan")
            if n > 1 and nan_lane != n - 1:
                sx[n - 1] = 0.0
                sy[n - 1] = 0.0
                sz[n - 1] = 0.0
                lim_arr[n - 1] = 1.0
                exp = managed_reference(sx, sy, sz, lim_arr, 0.0, 0.0, 0.0, 0.0)
                if exp != 0.0:
                    raise SystemExit("Sanity check failed: NaN-then-reject-0 reference did not return 0")
            for mode in modes:
                check_one(fn, sx, sy, sz, lim_arr, 0.0, 0.0, 0.0, 0.0, mode, expect_fallback=True)
                check_one(fn, sx, sy, sz, None, 0.0, 0.0, 0.0, 0.01, mode, expect_fallback=True)
                checks += 2

    # 4. Empty count returns +inf
    for mode in modes:
        val = fn(4, None, None, None, None, 0, 0.0, 0.0, 0.0, 0.0, mode)
        if not math.isinf(val) or val <= 0:
            raise SystemExit(f"Expected +inf for count=0 mode={mode}, got {val!r}")
        checks += 1

    # 5. ABI v4 QueryHeight edges
    checks += check_query_height(qh, caps, modes)

    print(f"PASS native vein+height edges abi={abi} caps={caps} modes={modes} checks={checks}")


if __name__ == "__main__":
    main()
