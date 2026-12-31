"""Compare all post-preview game bytes of six verified 29659 saves at one tick."""
import argparse
from contextlib import ExitStack
import hashlib
import json
from pathlib import Path
import re
import struct

from player_results import check, digest, obj, writer_build


def split(stream, size, tick):
    # Save format 8, following SourcePair.CheckHeader and VanillaHeader.
    # No search for marker bytes in a PNG, account or arbitrary game data.
    header = stream.read(57)
    check(len(header) == 57 and header[:6] == b"VFSAVE", "Missing VFSAVE")
    check(struct.unpack_from("<qi", header, 6) == (size, 8), "Save size or version")
    check(struct.unpack_from("<q", header, 37)[0] == tick, "Different tick")
    count, = struct.unpack_from("<i", header, 53)
    check(20 <= count < size - len(header), "Invalid preview size")
    check(stream.read(8) == b"\x89PNG\r\n\x1a\n", "Unexpected preview format")
    stream.seek(57 + count - 12)
    check(stream.read(12) == b"\0\0\0\0IEND\xaeB\x60\x82", "Incomplete PNG")
    return header[:6] + header[14:45], count


def compare(streams):
    check(len(streams) > 1, "Need multiple independent saves")
    size = 0
    sha = hashlib.sha256()
    while True:
        block = streams[0].read(1 << 20)
        for other in streams[1:]:
            if other.read(1 << 20) != block:
                raise ValueError(f"Different payload in block starting at {size}")
        if not block:
            break
        size += len(block)
        sha.update(block)
    check(size > 0, "Empty game payload")
    return dict(payload_bytes=size, payload_sha256=sha.hexdigest())


def audit(root):
    check((root / "isolated.flag").is_file(), "Use a disposable test campaign")
    saves = (root / "data/docs/Dyson Sphere Program/Save").resolve(strict=True)
    check(root.resolve() in saves.parents, "Unexpected save directory")
    summary = obj(root / "manifests/large-formal.json")
    check(len(summary["pairs"]) == 3, "Expected three pairs")
    headers, previews, streams = set(), {}, []
    expected = summary["input"]["contract"]
    with ExitStack() as opened:
        for i, pair in enumerate(summary["pairs"], 1):
            check([x["arm"] for x in pair] == ["base", "next"], "Wrong arm order")
            for receipt in pair:
                label = receipt["case"]
                check(re.fullmatch(f"bench{i}[a-z]?-{receipt['arm']}", label) and
                      not receipt["overlap"] and receipt["tick"] == 62018, "Wrong measurement")
                main = saves / f"measured-{label[5:]}.dsv"
                side = main.with_suffix(".dsv.twmeta")
                check(main.resolve(strict=True).parent == side.resolve(strict=True).parent == saves,
                      "Linked fixture")
                out, meta = receipt["output"], obj(side)
                check(int(writer_build(main, 29659)) == out["writer"] == 29659, "Wrong writer")
                check(digest(main) == out["main"] == meta["mainSaveSha256"] and
                      digest(side) == out["side"] and meta["contractSha256"] == expected == out["contract"] and
                      main.stat().st_size == meta["mainSaveBytes"] == out["bytes"], "Pair or output changed")
                handle = opened.enter_context(main.open("rb"))
                header, image_bytes = split(handle, out["bytes"], 62018)
                headers.add(header)
                previews[label] = image_bytes
                streams.append(handle)
        check(len(headers) == 1, "Protected header fields differ")
        result = compare(streams)
    return dict(tick=62018, preview_bytes=previews, **result)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    print(json.dumps(audit(parser.parse_args().root), indent=2))
