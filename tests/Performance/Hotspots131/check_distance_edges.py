"""Check spacing equality, single-ULP neighbors, lane boundaries and the C ABI. No timing."""
import argparse
import ctypes as c
import hashlib
from pathlib import Path
import struct


class Site(c.Structure):
    _pack_ = 4
    _fields_ = [(field, c.c_float) for field in ("x", "y", "z", "extent")]


def f(value):
    return c.c_float(value).value


def neighbor(positive, offset):
    n, = struct.unpack("<I", struct.pack("<f", positive))
    return struct.unpack("<f", struct.pack("<I", n + offset))[0]


def verify(dll):
    if c.sizeof(Site) != 16 or Site.extent.offset != 12 or c.sizeof(c.c_void_p) != 8:
        raise RuntimeError("Expected a packed float4 on x64")
    lib = c.CDLL(str(dll))
    lib.tw_relief_abi.argtypes = []
    lib.tw_relief_abi.restype = c.c_uint32
    if lib.tw_relief_abi() != 1:
        raise RuntimeError("Wrong experiment ABI")
    distance = lib.tw_distance
    distance.argtypes = [c.POINTER(Site), c.c_uint32] + [c.c_float] * 5 + [c.c_int]
    distance.restype = c.c_float
    distance_pre = lib.tw_distance_precomputed
    distance_pre.argtypes = [c.POINTER(Site), c.c_uint32] + [c.c_float] * 3 + [c.POINTER(c.c_float), c.c_float, c.c_int]
    distance_pre.restype = c.c_float
    total = 0
    for variant in (0, 1):
        if distance(None, 0, 0, 0, 0, 1, 1000, variant) != -1 or \
                distance(c.byref(Site()), 1, 0, 0, 0, 1, 0, variant) != -1 or \
                distance_pre(None, 1, 0, 0, 0, None, 0.0, variant) != -1 or \
                distance_pre(c.byref(Site()), 1, 0, 0, 0, None, float("nan"), variant) != -1:
            raise AssertionError("Invalid input must signal managed fallback")
    for count in (1, 3, 4, 5, 7, 15, 16, 17, 28, 511, 512, 525):
        # Extra, occupied origin site is a canary just outside the declared range.
        sites = (Site * (count + 1))()
        limits = (c.c_float * (count + 1))()
        for i in range(count):
            sites[i] = Site(1, 0, 0, 0)
        for index in sorted({0, 1, 2, 3, count - 1, count - 2, count - 3, count - 4}):
            if not 0 <= index < count:
                continue
            for radius in (300, 500, 1000):
                def_lim = f(f(f(2.1) * 14) / radius)
                def_lim_sq = f(def_lim * def_lim)
                for extent, other in ((0, 0), (f(8.1), 24)):
                    span = f(f(extent + other) + f(2.1))
                    threshold = f(max(f(f(2.1) * 14), span) / radius)
                    threshold_sq = f(threshold * threshold)
                    for i in range(count):
                        limits[i] = def_lim_sq
                    limits[index] = threshold_sq
                    for axis in range(3):
                        for ulp in (-1, 0, 1):
                            vector = [0, 0, 0]
                            vector[axis] = neighbor(threshold, ulp)
                            sites[index] = Site(*vector, other)
                            squared = f(vector[axis] * vector[axis])
                            # The production comparison is strictly less than.
                            expected = 0 if squared < threshold_sq else squared
                            raw = bytes(sites)
                            for variant in (0, 1):
                                actual = distance(sites, count, 0, 0, 0, extent, radius, variant)
                                actual_pre = distance_pre(sites, count, 0, 0, 0, limits, def_lim_sq, variant)
                                if expected != actual or expected != actual_pre or bytes(sites) != raw:
                                    raise AssertionError((variant, count, index, radius, extent, axis, ulp, expected, actual, actual_pre))
                                if other == 0 and extent == 0:
                                    actual_u = distance_pre(sites, count, 0, 0, 0, None, def_lim_sq, variant)
                                    if expected != actual_u:
                                        raise AssertionError(("uniform", variant, count, index, radius, axis, ulp, expected, actual_u))
                                    total += 1
                                total += 2
                            sites[index] = Site(1, 0, 0, 0)
    print(f"PASS {total} exact distance results and immutable inputs, 8 invalid calls refused")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--expected", required=True, help="SHA-256 of the reviewed experiment module")
    args = parser.parse_args()
    path = Path(__file__).resolve().parent / "bin/Release/netstandard2.1/tw_relief_probe.dll"
    if hashlib.sha256(path.read_bytes()).hexdigest() != args.expected.lower():
        parser.error("Unexpected module")
    verify(path)
