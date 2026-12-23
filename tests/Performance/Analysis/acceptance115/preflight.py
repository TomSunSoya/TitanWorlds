"""Match each real process to its registered input and prior safety check."""

from .player import load, record_time, sha, checked, GAME, GUARDS
from mixed_ledger import require


def audit_preflights(root, index):
    specs = {}
    originals = load(root / "inventory-before.json")["options"]
    for path in sorted((root / "logs").glob("preflight-*.json")):
        # Only successful checks can authorize a real launch. Preserve but
        # do not use a failed preflight as a successful receipt.
        try:
            obj = load(path)
        except ValueError:
            continue
        require(obj["schema"] == "titanworlds-perf115-preflight-v2", "unexpected check schema")
        require(
            obj["activeDspProcesses"] == 0 and obj["runCount"] == len(obj["checks"]), "bad preflight"
        )
        meta = obj["realOptionsBefore"]
        require(
            [meta["sha256"], meta["unixNs"], meta["attributes"]] == originals,
            "changed preflight options",
        )
        for item in obj["checks"]:
            specs.setdefault((item["runId"], obj["planSignature"]), []).append(
                (obj["generatedUtc"], path, item)
            )
    used = {}
    for group in index["roots"]:
        base = checked(root, group["root"])
        instrument = base / "probe-builds.json"
        manifest_digest = sha(instrument)
        probe_builds = load(instrument)["builds"]
        for batch in group["batches"]:
            for record in batch["runs"]:
                folder = checked(base, record["path"])
                start = load(folder / "launch.json")
                key = (record["runId"], start["planSignature"])
                good = [
                    s for s in specs.get(key, []) if record_time(s[0]) <= record_time(batch["start"])
                ]
                require(good, "no earlier preflight for " + record["runId"])
                _, path, verified = max(good, key=lambda x: x[0])
                b = start["build"]
                require(
                    verified["assemblySha256"] == GAME[b] and verified["guardSha256"] == GUARDS[b],
                    "wrong guard or assembly",
                )
                mapped = {
                    "mainSha256": "sampleMainSha256",
                    "sidecarSha256": "sampleSidecarSha256",
                }
                for k in (
                    "build",
                    "productId",
                    "productVersion",
                    "productSha256",
                    "productManifestSha256",
                    "sampleWriterBuild",
                    "mainSha256",
                    "sidecarSha256",
                ):
                    require(verified[k] == start[mapped.get(k, k)], "preflight mismatch " + k)
                # The driver also checks its reference probe on disk in clean
                # mode, but explicitly excludes that DLL from the live process.
                require(
                    verified["manifestSha256"] == manifest_digest
                    and verified["probeSha256"] == probe_builds[b]["dllSha256"],
                    "reference probe drift",
                )
                if start.get("productOnly"):
                    require(
                        start["probeManifestSha256"] is None
                        and start["probeSha256"] is None
                        and start["guardSha256"] == GUARDS[b],
                        "bad single-plugin launch",
                    )
                else:
                    require(start["probeManifestSha256"] == manifest_digest, "manifest drift")
                    require(verified["probeSha256"] == start["probeSha256"], "preflight probe drift")
                if path.name not in used:
                    used[path.name] = dict(sha256=sha(path), runs=[])
                used[path.name]["runs"].append(record["runId"])
    return used
