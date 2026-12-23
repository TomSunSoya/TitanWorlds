"""Read-only checks for the 1.1.5 isolated Player evidence, including rejected launches."""

import csv
import hashlib
import json
from pathlib import Path
import re

from mixed_ledger import require
import perf115_validation_v2 as V
import perf115_full_compare as compare
import verify_115_full as full
from save_origin import writer_build


GAME = {
    "29151": "ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c",
    "29659": "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c",
}
GUARDS = {
    "29151": "ae6fd66a706b62d72897db23b3473a5d6737e1e78105903472b1de88e3ca07ae",
    "29659": "038b245788c943bd092ab503b8bae07334084ad7822e723defc770a01923ac2f",
}
FEATURES = {
    "LoadingWaitDraw",
    "ModelingAdvance",
    "MinimapUpload",
    "FirstLandingUpload",
    "FlattenLocalization",
    "SingleInputSmelt",
    "ProliferatorGoalRead",
}
R9 = "bdc8fee3f91033b54f85a34b4f45af40a706217a395c9db268be71752604f832"
R10 = "979db63d27956b3d3b19188726eae82cba2ad66cd8a457ed2003777f5f09ea5e"
FIX = "36520e5780b9d287295413584fd9c39f9a70d7a3e6021be22323ed40d11224b7"
OUTLET = "7de2ddc7b7f444869dfb27de71d89d2673b91d668932a3d01b317ff11fddad48"
GOAL = "87d6abbc2153e7fc531fe022389b2656bf6fe34e9a3bd6e6803c61256fd57dbc"
PERIOD = "964325950a3ed6a2127fbd2d1bff6924050f70bc5f13f969bb58568fe83e2cde"
sha = V.sha_file
load = V.load_json
REPEAT_CONTROLS = {
    prefix + suffix
    for prefix in ("dia29-29151-s1-m1-3-", "dia30-29151-s2-m1-1-")
    for suffix in ("b", "c")
}


def normalized(data):
    b = json.dumps(
        data, separators=(",", ":"), sort_keys=True, ensure_ascii=False, allow_nan=False
    ).encode()
    return hashlib.sha256(b).hexdigest()


def checked(root, relative):
    p = (Path(root) / relative).resolve()
    require(p.is_relative_to(Path(root).resolve()), "evidence escapes root")
    return p


def record_time(value):
    return compare._parse_iso(value)


def read_plan(path):
    return load(path / "plan-entry-source.json")


def plan_row(folder):
    entries = [r for r in read_plan(folder)["runs"] if r["runId"] == folder.name]
    require(len(entries) == 1, "missing or ambiguous plan row " + folder.name)
    return entries[0]


def check_votes(run, report):
    checks = report["assertions"]
    require(
        report["status"] == "PASS" and report["stage"] == "complete" and not report["failure"],
        "incomplete probe " + run,
    )
    require(
        report["uploadGuardPassed"] is True and report["observersRemoved"] is True,
        "observer guard " + run,
    )
    require(checks and all(x["pass"] is True for x in checks), "failed assertion " + run)
    return len(checks)


def source_pair(root, plan, launch, folder):
    build, slot = plan["build"], plan["slot"]
    if plan.get("slotSourceRun"):
        scene = plan.get("slotSourceScenario") or plan["scenario"]
        src = checked(root, f"{build}/{scene}/{plan['slotSourceRun']}/saved")
    else:
        src = checked(root, "samples/" + slot)
    main = checked(src, slot + ".dsv")
    side = main.with_suffix(".dsv.twmeta")
    m = load(side)
    writer = writer_build(main, build)
    require(launch["sampleWriterBuild"] == writer, "writer " + folder.name)
    require(sha(main) == m["mainSaveSha256"] == launch["sampleMainSha256"], "main hash " + folder.name)
    require(
        main.stat().st_size == m["mainSaveBytes"] and sha(side) == launch["sampleSidecarSha256"],
        "sidecar " + folder.name,
    )
    if plan.get("slotSourceRun"):
        require(writer == build, "post-save writer")
    else:
        sm = load(root / "samples/samples-manifest.json")[slot]
        require(
            (sm["mainSha256"], sm["sidecarSha256"], sm["writerBuild"])
            == (launch["sampleMainSha256"], launch["sampleSidecarSha256"], writer),
            "unbound sample " + slot,
        )
    return dict(
        slot=slot,
        writer=writer,
        plugin=m.get("pluginVersion"),
        main=launch["sampleMainSha256"],
        sidecar=launch["sampleSidecarSha256"],
        contract=m["contract"]["contractSha256"],
    )


def same_saved_world(source, saved, version):
    """These developed-world controls already have a scaled factory (v2)."""
    require(
        source["schema"] == saved["schema"] == "titanworlds-p2-savemeta"
        and source["schemaVersion"] == saved["schemaVersion"] == 2
        and saved["pluginVersion"] == version,
        "changed save envelope or wrong writer plugin",
    )
    for key in ("inputFingerprint", "contractSha256"):
        require(
            source[key] == saved[key] == source["contract"][key] == saved["contract"][key],
            "different save fingerprint " + key,
        )
    # The original game version and the generation settings live inside this
    # document. They must survive even if a newer game writes the main file.
    expected = normalized(source["contract"])
    require(expected == normalized(saved["contract"]), "save changed a contracted value")
    return expected


def verify_measured_save(root, folder, plan, launch, report):
    slot = plan["slot"]
    source = load(checked(root, f"samples/{slot}/{slot}.dsv.twmeta"))
    main = checked(folder, "saved/" + plan["saveSlot"] + ".dsv")
    side = main.with_suffix(".dsv.twmeta")
    saved = load(side)
    content = same_saved_world(source, saved, launch["productVersion"])
    metrics = report["measurements"]["save"]
    writer = writer_build(main, plan["build"])
    require(
        writer == plan["build"] and metrics["slot"] == plan["saveSlot"]
        and main.stat().st_size == metrics["mainBytes"] == saved["mainSaveBytes"]
        and metrics["mainSha256"] == saved["mainSaveSha256"] == sha(main)
        and metrics["sidecarSha256"] == sha(side),
        "wrong writer, length or stored file digest " + folder.name,
    )
    return dict(
        writer=writer, plugin=saved["pluginVersion"], schema=saved["schemaVersion"],
        mainBytes=saved["mainSaveBytes"], sidecarBytes=side.stat().st_size,
        main=saved["mainSaveSha256"], sidecar=metrics["sidecarSha256"],
        parsedContractSha256=content,
    )


def installed_features(product):
    """Keep the archived baseline and the scan-lock candidate independently pinned."""
    if product in ("candidate-1.1.5-scan", "candidate-1.1.5-latest"):
        return FEATURES | {"GalaxySaveLock"}
    return FEATURES


def check_power_teardown(log, expected=FEATURES):
    """Only the conflicting smelt group detaches before load."""
    name = "SingleInputSmelt"
    head, marker, tail = log.partition("TW_FEATURE_DISABLED_BEFORE_LOAD feature=" + name)
    pattern = r"TW_FEATURE_UNINSTALLED feature=(\w+)"
    require(
        marker
        and re.findall(pattern, head) == [name]
        and sorted(re.findall(pattern, tail)) == sorted(expected - {name}),
        "incomplete or incorrectly ordered power fallback teardown",
    )


def short_window_exclusion(file, record, errors):
    """Only the two original, byte-bound 140 s M2 launches are ineligible.

    The independent 180 s repeat must pass every check without exceptions.
    """
    require(
        sha(file) == "926c48e6bd7fe5b16351eb748057c54acb4ce25864d75b1b463ffc6ac623abb4",
        "the insufficient M2 pair index changed",
    )
    index = load(file)
    arms = {a["runId"]: a for a in index["rows"]}
    row = arms.get(record["runId"])
    require(
        row is not None and record["tree"] == row["tree"] and errors == row["errors"],
        "unexpected M2 exclusion or changed original trace",
    )
    record.update(status="EXCLUDED", reason=index["reason"], observedTicks=row["ticks"])


def peak_readback(folder):
    retries = load(folder / "process-peak-retries.json")
    require(type(retries) is list, "expected a process peak audit")
    if not retries:
        return []
    with (folder / "process-resources.csv").open(encoding="utf-8-sig", newline="") as f:
        samples = list(csv.DictReader(f))
    last = -1
    for item in retries:
        i, peaks = item["sample"], item["peaks"]
        require(
            set(item) == {"sample", "working", "initial", "peaks"}
            and type(i) is int and last < i < len(samples)
            and type(peaks) is list and 1 <= len(peaks) <= 2
            and all(type(v) is int and v >= 0 for v in [*peaks, item["initial"], item["working"]]),
            "invalid process peak retry",
        )
        require(
            item["initial"] < item["working"] == int(samples[i]["working_set_bytes"])
            and all(v < item["working"] for v in peaks[:-1])
            and item["working"] <= peaks[-1] == int(samples[i]["peak_working_set_bytes"]),
            "process peak observations inconsistent with sample",
        )
        last = i
    return retries


def collect_run(root, folder, event, guard, rejected, product_table):
    rid = folder.name
    start = load(folder / "launch.json")
    end = load(folder / "process-exited.json")
    plan = plan_row(folder)
    b = plan["build"]
    build = str(b)
    clean = start.get("productOnly") is True
    require(start["planRunId"] == end["runId"] == rid == event["runId"], "launch id " + rid)
    require(start["batchId"] == end["batchId"] == guard["batchId"], "batch mismatch " + rid)
    require(
        start["guardReceipt"]
        == end["guardReceipt"]
        == "setup/guard-receipts/" + guard["batchId"] + ".json",
        "guard filename " + rid,
    )
    require(start["pid"] == event["pid"] == end["pid"] and start["pid"] > 0, "pid mismatch " + rid)
    require(
        record_time(start["startedUtc"])
        == record_time(event["startedUtc"])
        == record_time(end["startedUtc"]),
        "start mismatch " + rid,
    )
    require(
        record_time(end["exitedUtc"]) == record_time(event["exitedUtc"])
        and end["exitCode"] == event["exitCode"],
        "exit mismatch " + rid,
    )
    require(
        end["optionsMatch"]
        and end["optionsAtExit"] == guard["before"]
        and end["remainingProcessesAtExit"] == 0,
        "unsafe exit " + rid,
    )
    for k in ("build", "scenario", "mode"):
        require(start[k] == plan[k] == end[k], "plan mismatch " + rid + " " + k)
    require(folder.relative_to(root).as_posix() == f"{build}/{plan['scenario']}/{rid}", "misplaced run")
    require(V.plan_signature(read_plan(folder)) == start["planSignature"], "plan digest " + rid)
    require(sha(root / "products.json") == start["productManifestSha256"], "product manifest " + rid)
    product = product_table[plan["product"]]
    require(
        start["productId"] == plan["product"]
        and start["productSha256"] == product["dllSha256"]
        and start["productVersion"] == product["version"],
        "product identity " + rid,
    )
    require(
        sha(root / "samples" / product["sampleFile"]) == start["productSha256"],
        "missing product fixture " + rid,
    )
    errors = []
    rec = dict(
        path=folder.relative_to(root).as_posix(),
        runId=rid,
        pid=start["pid"],
        started=start["startedUtc"],
        exited=end["exitedUtc"],
        product=plan["product"],
        build=build,
        scenario=plan["scenario"],
        mode=plan["mode"],
        exitCode=end["exitCode"],
        planSha256=start["planSha256"],
        probe=start["probeSha256"],
        sample=source_pair(root, plan, start, folder),
        productSha256=product["dllSha256"],
        tree=full._tree_digest(folder, errors, rid),
        status="EXCLUDED" if rejected else "PASS",
    )
    require(not errors, str(errors))
    require(
        end["exitCode"] == (3 if rejected else 0)
        and not end["timedOut"]
        and not end["cancelled"]
        and not end.get("error"),
        "bad exit " + rid,
    )
    log = (folder / "BepInEx-LogOutput.log").read_text(encoding="utf-8-sig", errors="replace")
    pl = (folder / "Player.log").read_text(encoding="utf-8-sig", errors="replace")
    require(
        f"TW_PLUGIN_START version={product['version']} assemblySha256={GAME[build]}" in log
        and "TW_PLUGIN_ENABLED" in log,
        "plugin identity " + rid,
    )
    require("Patching [Assembly-CSharp] with [DeepSteamGuard]" in log, "upload preloader " + rid)
    methods = (folder / "upload-guard.txt").read_text(encoding="utf-8-sig").splitlines()
    require(len(methods) == len(set(methods)) == 16, "incomplete upload guard " + rid)
    rec["guardMethods"] = normalized(sorted(methods))
    require(
        rec["guardMethods"] == "f4345b1975a264e54e5f895fd05d9de5638ba9e70d21d3d8b8cea48befa6a256",
        "different Steam guard coverage " + rid,
    )
    if rejected:
        failed = load(folder / "run-probe-report.json")
        require(
            failed["runId"] == rid
            and failed["status"] == "FAIL"
            and failed["observersRemoved"]
            and failed["uploadGuardPassed"]
            and "TW_PLUGIN_UNLOADED" in pl,
            "unexpected excluded run " + rid,
        )
        diagnostic = (
            "cold load same-tick state" if rid == "pf-29659-s3-b-f" else "blueprint build check failed"
        )
        require(diagnostic in failed["failure"], "unexpected rejection " + rid)
        rec["reason"] = rejected
        return rec
    rec["guardWarnings"] = []
    rollback = (
        "TW_SAVE_FAILED metadata commit failed; previous save restored: UnauthorizedAccessException:"
    )
    induced = [line for line in pl.splitlines() if rollback in line]
    if induced:
        require(
            plan["scenario"] == "Archive"
            and len(induced) == 1
            and (folder / "fixture-spec.ini")
            .read_text(encoding="utf-8-sig")
            .strip()
            .endswith("|rollback")
            and plan["saveSlot"] + ".dsv.twmeta.tmp" in induced[0],
            "unexpected I/O failure",
        )
        pl = pl.replace(induced[0], "", 1)
    rec["logChecks"] = dict(
        injectedWriteErrors=len(induced),
        loaderUnloaded="TW_PLUGIN_UNLOADED" in log,
        playerUnloaded="TW_PLUGIN_UNLOADED" in pl,
        unloaded="TW_PLUGIN_UNLOADED" in log or "TW_PLUGIN_UNLOADED" in pl,
        installed=sorted(set(re.findall(r"TW_FEATURE_INSTALLED feature=(\w+)", log))),
        uninstalled=sorted(set(re.findall(r"TW_FEATURE_UNINSTALLED feature=(\w+)", log))),
        disabled=re.findall(r"TW_FEATURE_DISABLED_BEFORE_LOAD feature=(\w+)", log),
        playerExceptions=len(re.findall(r"\w+Exception:|Fatal error|Crash!!!", pl)),
        rollback=log.count("TW_SAVE_FAILED metadata commit failed; previous save restored"),
    )
    lc = rec["logChecks"]
    # Preserve both the raw Unity exception count and the outcome of the
    # intentional save mismatch. No other run is allowed this exception.
    first_clean = clean and build == "29659" and (
        rid == "rcc-clean1-first" or
        (rid == "stb-clean1-first" and plan["product"] == "candidate-1.1.5-latest")
    )
    if first_clean:
        bad = load(folder / "TitanWorlds-diagnostics/diagnostics/latest-failure.json")
        why = "save metadata does not belong to this save file (SHA-256 mismatch)."
        marker = "TW_GENERATION_FAILED context=Load stage=Persistence path=save reason=" + why
        message = "TitanWorldsGenerationException: Titan Worlds Persistence failed at save: " + why
        wanted = ["TitanWorlds.Validation." + message, message]
        parts = pl.split(marker)
        require(
            len(parts) == 2
            and pl.count("TW_GENERATION_FAILED") == 1
            and log.count(marker) == 1
            and log.count("TW_GENERATION_FAILED") == 1,
            "missing or extra refused load",
        )
        prior, after = parts
        lines = [x for x in pl.splitlines() if "Exception:" in x]
        require(
            lines == wanted
            and "P2Runtime.ResolveLoad" in after
            and "UnityEngine.Debug:LogException(Exception)" in after
            and after.index(wanted[0]) < after.index("UnityEngine.Debug:LogException(Exception)"),
            "wrong refused-load cause",
        )
        require(
            bad["marker"] == "TW_GENERATION_FAILED"
            and bad["pluginVersion"] == "1.1.5"
            and bad["stage"] == "Persistence"
            and bad["context"] == "Load"
            and bad["dataPath"] == "save"
            and bad["identity"]["assemblySha256"] == GAME[build]
            and bad["reason"] == why
            and bad["errorType"] == "TitanWorldsGenerationException",
            "wrong private diagnostic",
        )
        recovery = "TW_GENERATION_OK context=Load stars=20 planets=300 snapshotHash=e73a6974f5bc4d6b6cbd7024ee57377a2b86c9fb23836a3aee964fb240d78394"
        # On dismissal DSP returns to a menu demo. Demo choice varies on
        # startup, whereas the test saves loaded here are all 20-star worlds.
        demo = re.search(
            r"TW_GENERATION_OK context=Load stars=(32|64) planets=\d+ snapshotHash=[0-9a-f]{64}", after
        )
        require(
            recovery in prior
            and "TW_SAVE_METADATA_OK save=archive115.dsv" in prior
            and demo is not None
            and recovery in after
            and after.index("GameMain.OnDestroy()") < demo.start() < after.index(recovery)
            and "Frame 10 Load Complete" in after[demo.end() : after.index(recovery)]
            and after[: after.index(recovery)].count("TW_GENERATION_OK") == 1
            and "Frame 10 Load Complete" in after.split(recovery)[1]
            and "TW_SAVE_METADATA_OK save=rejected.dsv" not in pl,
            "no clean in-process recovery",
        )
        lc["expectedMismatch"] = {
            "refusals": 1,
            "exceptionHeaders": len(wanted),
            "sameProcessRecovery": True,
        }
    require(
        lc["playerExceptions"] == (2 if first_clean else 0)
        and "rollback FAILED" not in log
        and "Fatal error" not in pl
        and "Crash!!!" not in pl,
        "unexpected Player exception " + rid,
    )
    if not lc["loaderUnloaded"] and lc["playerUnloaded"]:
        rec["guardWarnings"].append("terminal marker in Player.log only")
    if not lc["unloaded"]:
        rec["guardWarnings"].append("missing TW_PLUGIN_UNLOADED")
    expected_features = installed_features(plan["product"])
    require(set(lc["installed"]) == expected_features, "feature install " + rid)
    if clean:
        only = load(folder / "product-only.json")
        require(
            only["preloaderMethods"] == 16
            and only["guardSha256"] == GUARDS[build]
            and only["productSha256"] == start["productSha256"]
            and only["plugins"] == ["TitanWorlds.dll"],
            "uncertified clean launch",
        )
        require(
            start["probeSha256"] is None
            and not (folder / "run-probe-report.json").exists()
            and not (folder / "probe-config.ini").exists()
            and "TW_PERF_" not in log
            and "Performance Probe" not in log,
            "unexpected instrument in clean launch",
        )
        require(
            lc["unloaded"] and set(lc["uninstalled"]) == expected_features and not lc["disabled"],
            "clean patch teardown",
        )
        require(start["clientProfile"] == only["clientProfile"], "wrong manager state")
        rec.update(productOnly=True, clientProfile=only["clientProfile"])
        return rec
    report = load(folder / "run-probe-report.json")
    ident = load(folder / "identity.json")
    probe = load(root / "probe-builds.json")
    pinned = probe["builds"][build]
    require(
        start["probeManifestSha256"] == sha(root / "probe-builds.json")
        and pinned["dllSha256"] == start["probeSha256"] == ident["probeAssemblySha256"]
        and probe["sourceCommit"] == ident["probeSourceCommit"]
        and probe["sourceSha256"] == ident["probeSourceSha256"],
        "wrong compiled probe " + rid,
    )
    require(
        ident["pid"] == start["pid"]
        and ident["productSha256"] == start["productSha256"]
        and ident["diskAssemblySha256"] == GAME[build]
        and ident["bepInExVersion"] == "5.4.17.0"
        and ident["gameVersion"].endswith("." + build),
        "loaded dependency " + rid,
    )
    require(
        "TW_PERF_UPLOAD_GUARD_OK 16 stubs" in log and "TW_PERF_OBSERVERS_REMOVED" in log,
        "guard or cleanup " + rid,
    )
    require(report["runId"] == ident["runId"] == rid, "wrong probe run")
    rec.update(
        assertions=check_votes(rid, report),
        gameMvid=ident["loadedGameAssemblyMvid"],
        loader=ident["bepInExVersion"],
        harmony=ident["harmonyVersion"],
        unity=ident["unityVersion"],
    )
    if plan.get("fixtureSpec"):
        require(sha(folder / "fixture-spec.ini") == start["fixtureSpecSha256"], "fixture hash " + rid)
    if plan.get("diagnosticSmeltConflict"):
        require(lc["disabled"] == ["SingleInputSmelt"], "wrong power fallback")
        check_power_teardown(log if "-batchmode" in start["args"] else pl, expected_features)
    else:
        require(not lc["disabled"], "unexpected feature fallback " + rid)
        require(set(lc["uninstalled"]) == expected_features, "feature uninstall " + rid)
    if plan["mode"] == "FIX":
        expected = (PERIOD,) if root.name == "period" else (R9, FIX, OUTLET, GOAL)
        require(rec["probe"] in expected, "unexpected diagnostic instrument")
    else:
        require(
            rec["probe"] == (R10 if plan.get("expectColdLoad") else R9),
            "non-reference measuring instrument",
        )
        validation = V.validate_run_dir(
            str(folder),
            expected_plan=read_plan(folder),
            probe_manifest=str(root / "probe-builds.json"),
            strict=True,
            allow_legacy=False,
            product_manifest=str(root / "products.json"),
        )
        require(not validation["errors"], f"{rid} {validation['errors'][:4]}")
        rec["runWarnings"] = validation["warnings"]
        if plan.get("saveAndFingerprint") and root.name in ("checks", "flow", "formal", "calibration"):
            rec["saved"] = verify_measured_save(root, folder, plan, start, report)
        if root.name in ("formal", "calibration"):
            rec["peakRetries"] = peak_readback(folder)
    return rec


def collect_root(root, rejected, products):
    root = Path(root)
    errors = []
    files = sorted((root / "setup/guard-receipts").glob("*.json"))
    launches = {p.parent.name: p.parent for p in root.glob("*/*/*/launch.json")}
    require(len(launches) == len(list(root.glob("*/*/*/launch.json"))), "duplicate launch")
    expected = set(launches) - set(rejected)
    require(not set(rejected) - set(launches), "missing rejected launches")
    require(load(root / "products.json")["products"] == products, "different product table")
    exclusions = set(rejected)
    compare.validate_guard_chain(str(root), expected, errors, exclusions)
    require(not errors, f"{root.name} {errors[:4]}")
    batches = []
    for receipt in files:
        g = load(receipt)
        require(receipt.stem == g["batchId"], "receipt filename")
        runs = []
        for event in g["exits"]:
            name = event["runId"]
            runs.append(collect_run(root, launches[name], event, g, rejected.get(name), products))
        batches.append(
            dict(
                guardReceipt=sha(receipt),
                cancelled=g["cancelled"],
                start=g["guardBatchStartUtc"],
                end=g["guardBatchEndUtc"],
                tail=g["minPostExitGuardSeconds"],
                optionsHash=g["before"]["sha256"],
                runs=runs,
            )
        )
    return dict(
        root=root.name,
        batches=batches,
        source=[
            sha(root / n)
            for n in ("products.json", "probe-builds.json", "samples/samples-manifest.json")
        ],
    )


def original_inventories(root):
    root = Path(root)
    first = load(root / "inventory-before.json")
    require(first.get("game") and first.get("docs") and first.get("options"), "initial inventory")
    hashes = {}
    for path in sorted(root.glob("inventory-*.json")):
        require(
            load(path) == first, "original file set, bytes or option metadata changed: " + path.stem
        )
        hashes[path.name] = sha(path)
    return dict(
        game=len(first["game"]),
        docs=len(first["docs"]),
        options=first["options"][0],
        comparisons=hashes,
    )


def manifest(root, products, rejected, *, interrupted=()):
    """Index every guarded run, with its actual files and receipt, in wall-clock order."""
    root = Path(root)
    active = {p.parents[1] for p in root.glob("*/setup/guard-receipts")}
    require(
        active == {p.parents[3] for p in root.glob("*/*/*/*/launch.json")}, "run without guarded root"
    )
    inventories = original_inventories(root)
    groups = []
    seen = set()
    probes = set()
    guards = set()
    batches = []
    require(set(interrupted) <= {p.name for p in active}, "missing previously interrupted root")
    for base in sorted(active):
        if base.name in interrupted:
            continue  # verified separately against the pinned failed receipts and directory digests
        group = collect_root(base, rejected.get(base.name, {}), products)
        for batch in group["batches"]:
            require(
                batch["tail"] >= 120 and batch["optionsHash"] == inventories["options"],
                "guard mismatch",
            )
            batches.append(batch)
            stop = record_time(batch["start"])
            for run in batch["runs"]:
                require(
                    run["runId"] not in seen and record_time(run["started"]) >= stop,
                    "reused run ID or overlap",
                )
                seen.add(run["runId"])
                stop = record_time(run["exited"])
                if run["status"] == "PASS":
                    guards.add(run["guardMethods"])
                    if run["probe"]:
                        probes.add(run["probe"])
        groups.append(group)
    require(len(guards) == 1, "upload guard methods changed")
    require(not set(rejected) - {d.name for d in active}, "missing rejected batch")
    last = None
    for b in sorted(batches, key=lambda x: record_time(x["start"])):
        if last:
            require(record_time(b["start"]) >= record_time(last["end"]), "overlapping batches")
        last = b
    require(len(inventories["comparisons"]) >= len(batches) + 1, "missing inventory check")
    allruns = [r for b in batches for r in b["runs"]]
    return dict(
        inventory=inventories,
        roots=groups,
        instruments=sorted(probes),
        totals={
            "processes": len(seen),
            "batches": len(batches),
            "minGuardSeconds": min(b["tail"] for b in batches),
            "qualified": sum(r["status"] == "PASS" for r in allruns),
            "excluded": sum(r["status"] == "EXCLUDED" for r in allruns),
            "missingTerminalLog": sorted(
                r["runId"] for r in allruns if r.get("logChecks") and not r["logChecks"]["unloaded"]
            ),
        },
    )


def check_cold(folder):
    e = plan_row(folder)
    parent = folder.parents[2] / e["build"] / e["slotSourceScenario"] / e["slotSourceRun"]
    fp = load(parent / "saved-fingerprint.json")
    report = load(folder / "run-probe-report.json")
    m = report["measurements"]["coldLoad"]
    mode = m["observationMode"]
    ready = m["atReady"]
    require(
        fp["mainSha256"] == e["expectedSavedSha"] == m["mainSha256"]
        and fp["sidecarSha256"] == m["sidecarSha256"]
        and m["sidecarMatches"]
        and m["sidecarContractValid"],
        "saved pair identity " + e["runId"],
    )
    require(
        ready["structureMatches"]
        and ready["matchesExpected"]
        and ready["expectedRowsPresent"]
        and ready["entities"] == e["expectedSavedEntities"] == fp["entities"]
        and ready["savedTick"] == fp["tick"]
        and m["contractSha256"] == fp["contractSha256"],
        "restored factory or contract changed",
    )
    for key in (
        "structureFingerprint",
        "connectionsFingerprint",
        "belts",
        "inserters",
        "stations",
        "storageBoxes",
        "assemblers",
    ):
        require(ready[key] == fp[key], "restored " + key + " differs")
    require(
        mode == e["coldLoadObservation"] and m["continuedCyclesAfterReady"] >= 0,
        "cold-load mode or counters",
    )
    require(ready["cycles"] + m["continuedCyclesAfterReady"] == m["cycles"], "post-ready cycle delta")
    result = dict(
        parent=e["slotSourceRun"],
        runId=e["runId"],
        mode=mode,
        saved=fp["tick"],
        ready=ready["tick"],
        cycles=ready["cycles"],
        later=m["continuedCyclesAfterReady"],
        entities=ready["entities"],
        mainSha256=m["mainSha256"],
        sidecarSha256=m["sidecarSha256"],
        contract=m["contractSha256"],
        freeze=m["freeze"],
    )
    if mode == "same-tick":
        require(
            ready["sameTickCompared"] and ready["sameTickStateMatches"] and ready["tick"] == fp["tick"],
            "incomplete frozen comparison",
        )
    else:
        first = m["nativeFirstFrame"]
        require(
            first["observed"]
            and first["qualification"] == "native-first-frame-observation"
            and first["firstLogicTick"] == ready["tick"] + 1
            and first["freezeSkippedFrames"] == 0
            and all(r["Tick"] == ready["tick"] + 1 for r in first["rows"]),
            "delayed native observation",
        )
        result["firstFrame"] = {k: v for k, v in first.items() if k != "rows"}
    return result


def archive(folder, report):
    e = plan_row(folder)
    m = report["measurements"]
    world = m["archiveRuntime"]
    digest = world["geometry"]
    require(
        re.fullmatch("[0-9a-f]{64}", digest) and world["stars"] > 0 and world["bodies"] > 0,
        "missing geometry",
    )
    a = m.get("archiveInput")
    launch = load(folder / "launch.json")
    result = {k: v for k, v in world.items() if k != "summary"}
    states = dict(re.findall(r"^- (\w+) \| state=([a-z-]+)", world["summary"], re.MULTILINE))
    require(FEATURES.issubset(states), "incomplete per-feature archive report")
    if e["slot"] == "archive113":
        require(states["SingleInputSmelt"] == "active", "no actual smelting in the upgrade sample")
    if a and a["anchorFixture"]:
        require(set(states.values()) == {"native"}, "unexpected optimization in the anchor")
    result["features"] = states
    if e["scenario"] == "New":
        n = m["generation"]
        require(
            n["members"] in (1, 4)
            and n["stars"] == world["stars"] == 20
            and n["bodies"] == world["bodies"] == 300
            and n["queueSeconds"] > 0
            and n["ready"] >= n["visible"] >= 0
            and n["ready"] >= n["factory"] > 0
            and world["state"] == ("enabled" if n["members"] == 4 else "not-applicable"),
            "generation and preview",
        )
        result["generated"] = n
    else:
        require(
            a["archiveHash"] == launch["sampleMainSha256"]
            and a["archiveSideHash"] == launch["sampleSidecarSha256"],
            "archive pair changed on entry",
        )
        require(
            world["WorldKey"] == ("vanilla" if a["anchorFixture"] else "expanded")
            and world["end"] - world["tick"] >= 300,
            "bad legacy world eligibility",
        )
        result["in"] = a
    if e.get("slotSourceRun"):
        parent = folder.parents[2] / e["build"] / e["slotSourceScenario"] / e["slotSourceRun"]
        source = load(parent / "run-probe-report.json")["measurements"]
        require(
            source["archiveOutput"]["contract"] == a["archiveContract"]
            and source["archiveRuntime"]["geometry"] == digest
            and a["archiveAction"] == "read",
            "legacy cold replay failed",
        )
    if e.get("saveSlot"):
        out = m["archiveOutput"]
        p = folder / "saved" / (e["saveSlot"] + ".dsv")
        s = p.with_suffix(".dsv.twmeta")
        doc = load(s)
        require(
            sha(p) == out["a"] == doc["mainSaveSha256"]
            and sha(s) == out["b"]
            and doc["contract"]["contractSha256"] == out["contract"]
            and writer_build(p, e["build"]) == e["build"]
            and doc["pluginVersion"] == "1.1.5",
            "incorrect writer version or mismatched pair",
        )
        if a:
            require(a["archiveContract"] == out["contract"], "archive contract drift")
        if e["scenario"] == "New":
            layout = doc["contract"]
            g = layout["galactic"]
            members = m["generation"]["members"]
            orig = [entry["initialCount"] for entry in g["systems"]]
            require(
                len(orig) == 20
                and g["maximum"] == orig[0] == len(layout["master"]["stars"]) == members,
                "new system multiplicity",
            )
            require(
                all(1 <= v <= members for v in orig) and not layout["input"]["isPeaceMode"],
                "unexpected native or galaxy settings",
            )
            log_text = (folder / "Player.log").read_text(encoding="utf-8-sig", errors="replace")
            measured = re.findall(
                r"TW_GENERATION_OK context=NewGame stars=20 planets=300 snapshotHash=([a-fA-F0-9]{64}) durationMs=([\d.]+)",
                log_text,
            )
            require(len(measured) == 1 and float(measured[0][1]) > 0, "missing native generation cost")
            result["generationMs"] = float(measured[0][1])
            result["galaxyHash"] = measured[0][0]
            result["initialMultiplicity"] = orig
        result["out"] = out
        if a and a["archiveAction"] == "rollback":
            failure = m["archiveFailure"]
            require(
                failure["mismatched"] and not failure["accepted"] and failure["exactPair"],
                "failed write did not roll back",
            )
            log = (folder / "BepInEx-LogOutput.log").read_text(encoding="utf-8-sig", errors="replace")
            require(
                log.count("TW_SAVE_FAILED metadata commit failed; previous save restored") == 1,
                "missing explicit rollback message",
            )
            result["rollback"] = failure
    return result


def cold_sources(sc, origins):
    """The prior halted campaign is the only one with replacement IDs."""
    from . import resumption

    sources = {}
    checks = (resumption.controls(sc) if sc.resolve() == resumption.SC.resolve()
              else load(sc / "state-complete.json")["runs"])
    for group, rows in (("checks", checks), ("flow", load(sc / "split-plan.json")["runs"])):
        for row in rows:
            if row.get("saveAndFingerprint"):
                sources[row["runId"]] = group, row
    require(len(sources) == (8 if sc.name in ("1.1.5-latest", "1.1.5-settlement") else 16) and set(origins) == set(sources), "unexpected cold input set")
    for rid, src in origins.items():
        group, parent = sources[rid]
        slot = parent["saveSlot"]
        require(
            src["root"] == group
            and src["original"] == f"{group}/{parent['build']}/{parent['scenario']}/{rid}"
            and set(src["files"]) == {
                "run-probe-report.json", "saved-fingerprint.json",
                f"saved/{slot}.dsv", f"saved/{slot}.dsv.twmeta",
            },
            "wrong source files for cold input " + rid,
        )
    return {rid: row for rid, (_, row) in sources.items()}


def check_cold_plan(root, sc, evidence):
    root = Path(root)
    plan = load(sc / "cold-r10-plan.json")
    origins = load(evidence / "cold-r10-inputs.json")["sources"]
    sources = cold_sources(sc, origins)
    old = {}
    for source in ("state-cold-plan.json", "split-cold-plan.json"):
        for item in load(sc / source)["runs"]:
            old[item["runId"]] = item
    require(len(old) == len(plan["runs"]) == 2 * len(origins), "incomplete cold plan")
    resolved = {}
    for rid, src in origins.items():
        original = checked(root, src["original"])
        require(original.name == rid, "different save source")
        copied = checked(root / "read10", original.relative_to(root / src["root"]))
        for name, digest in src["files"].items():
            require(
                sha(checked(original, name)) == sha(checked(copied, name)) == digest,
                "cold artifact changed: " + rid,
            )
        require(len(src["files"]) == 4, "incomplete cold input")
    result = []
    for entry in plan["runs"]:
        item = dict(entry)
        item["runId"] = item["runId"].removesuffix("-r10")
        require(old.pop(item["runId"]) == item, "plan changed during cold replay")
        require(entry["slotSourceRun"] in origins, "unbound write")
        parent = sources[entry["slotSourceRun"]]
        require(
            all(entry[k] == parent[k] for k in ("build", "product", "scenario"))
            and entry["slotSourceScenario"] == parent["scenario"]
            and entry["slot"] == parent["saveSlot"],
            "cold load switched product, build or slot",
        )
        relative = f"{entry['build']}/{entry['scenario']}/{entry['runId']}"
        folder = checked(root / "read10", relative)
        require(plan_row(folder) == entry, "cold plan drift")
        record = check_cold(folder)
        result.append(record)
        resolved.setdefault(record["parent"], set()).add(record["mode"])
    require(
        not old
        and set(resolved) == set(origins)
        and all(v == {"same-tick", "native-first-frame"} for v in resolved.values()),
        "incomplete cold replay",
    )
    return result
