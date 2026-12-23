"""Read DSP's actual writer build, independent of the retained galaxy contract."""
import argparse
import os
import struct
import sys


def writer_build(path, reader):
    # GameSave.SaveCurrentGame: magic, Int64 length, Int32 format,
    # sandbox/peace flags, optional environment damage flag, four Int32s.
    with open(path, "rb") as src:
        data = src.read(37)
        size = os.fstat(src.fileno()).st_size
    if len(data) < 36 or data[:6] != b"VFSAVE":
        raise ValueError("invalid or truncated VFSAVE header")
    length, version = struct.unpack_from("<qi", data, 6)
    offset = {7: 20, 8: 21}.get(version)
    if length != size or offset is None or len(data) < offset + 16:
        raise ValueError("invalid save length or unsupported save format")
    major, minor, release, writer = struct.unpack_from("<4i", data, offset)
    if (major, minor, release) != (0, 10, 35) or writer != {7: 29151, 8: 29659}[version]:
        raise ValueError("unverified save writer or format/build mismatch")
    if str(reader) not in ("29151", "29659") or writer > int(reader):
        raise ValueError(f"save writer {writer} incompatible with reader {reader}")
    return str(writer)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("path")
    parser.add_argument("reader", choices=("29151", "29659"))
    args = parser.parse_args()
    try:
        print(writer_build(args.path, args.reader))
    except (ValueError, OSError) as error:
        sys.exit(str(error))
