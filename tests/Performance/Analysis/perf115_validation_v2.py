"""Strict revision-4 validation for Titan Worlds 1.1.5 phase-1 evidence.

This module is intentionally independent of any machine, game copy, or UI. It
validates a run directory against its copied plan, guards, probe build manifest,
CSV samples, M2 checkpoints, saved files and cold-load artefacts. Historical
revision-2 evidence is accepted only with explicit ``allow_legacy``; new probe
runs must carry complete r4 identity and build metadata.
"""
from __future__ import annotations

import csv
import datetime
import glob
import hashlib
import json
import math
import os
import re
from collections import defaultdict
from save_origin import writer_build

PROBE_VERSION = "perf115-probe-1.1.0-r6"
R7_PROBE_VERSION = "perf115-probe-1.1.0-r7"
R8_PROBE_VERSION = "perf115-probe-1.1.0-r8"
R10_PROBE_VERSION = "perf115-probe-1.1.0-r10"
R11_PROBE_VERSION = "perf115-probe-1.1.0-r11"
R9_PROBE_VERSION = "perf115-probe-1.1.0-r9"
# Revision-7 adds the split-resume probe while retaining frozen r6/r5/r4
# strict validation and plan signatures for historical evidence.
SUPPORTED_PROBE_VERSIONS = (R11_PROBE_VERSION, R10_PROBE_VERSION, R9_PROBE_VERSION, R8_PROBE_VERSION, R7_PROBE_VERSION, PROBE_VERSION, "perf115-probe-1.1.0-r5", "perf115-probe-1.1.0-r4")
COLD_OBSERVATION_VALUES = ("same-tick", "native-first-frame")
PROBE_SOURCE_ALGORITHM = "probe-source-tree-v1"
PROBE_MANIFEST_SCHEMA = "titanworlds-perf115-probe-builds-v1"
PLAN_SCHEMA = "titanworlds-perf115-plan-v1"
GUARD_SCHEMA = "titanworlds-perf115-guard-v1"
EXIT_SCHEMA = "titanworlds-perf115-exit-v1"
LAUNCH_SCHEMA = "titanworlds-perf115-launch-v1"
PRODUCT_SHA = "1a4821bfcb2c50f45d9648ebc497aaa8616609b665bc5c55c8774c888a467a7e"
PRODUCT_ZIP_SHA = "cd851febcb1ec306a47b7315dc4f7ec1edbb72eb177ca922d9752cd8f1980b1f"
PRODUCT_VERSION = "1.1.4"
PRODUCT_MANIFEST_SCHEMA = "titanworlds-perf115-tested-products-v1"
LEGACY_BASELINE_PRODUCT = "baseline-1.1.4"
PRODUCT_ROLES = ("baseline", "candidate", "fallback", "diagnostic")
UNITY_VERSION = "2022.3.62f3c1"
EXPECTED_MVID = {"29659": "a3d02def-bb21-4a0a-8d49-f164919b9105",
                 "29151": "4da04a9a-1afb-4478-934f-c1a2256c5347"}
ASSEMBLY_SHA = {
    "29659": "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c",
    "29151": "ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c",
}
GAME_VERSION = {"29659": "0.10.35.29659", "29151": "0.10.35.29151"}
M1_METRIC_COLUMNS = [
    "m_GalacticTransport", "m_DysonSphereBeforeTick", "m_Scenario", "m_Statistics", "m_WarningSystem",
    "w_FactoryFacility", "w_FactoryPowerSystem", "w_FactoryTransport", "w_FactoryInserter",
    "w_FactoryCargoPath", "w_FactoryStorage", "w_FactorySplitter", "w_FactoryConstructionSystem",
    "w_FactoryLabResearch", "w_FactoryLabOutput",
]
FEATURE_NAMES = [
    "LoadingWaitDraw", "ModelingAdvance", "MinimapUpload", "FirstLandingUpload",
    "FlattenLocalization", "SingleInputSmelt", "ProliferatorGoalRead",
]
ALLOWED_PROBE_METHODS = {
    "GameLogic::LogicFrame", "GameSave::LoadCurrentGame", "GameData::Import", "PlanetFactory::Import",
    "GameSave::SaveCurrentGame", "GameData::Export", "PlanetFactory::Export",
    "SaveMetadataStore::HashFile", "SaveMetadataStore::Load",
}
KNOWN_SAMPLE_HASHES = {
    "stress-staged": ("bf3a5b7a71dd21e11d160ec33804b8f02aa41debc588c8d10a1400ce050b3700", None),
    "fixed-dense": ("69dc065d56a336c2035ca289687c45048a07d6d8049774cb8186e13925616c96", None),
    "stress-midflight": ("7c677d2b542f88e6148761e4401fed0fe6cee2201e4d2a04153429ecece978bb",
                         "7c73bc87b914d42093de7be2fe4801ea6f3a9bb7afb3b5d4c1b7d3fdb62a517b"),
    "s3-small-v5": ("4e2272fcb41fe76c3acae58090684396f3b6d51df4464122c8e8837b60c393bc",
                    "66a615c0aa848fbd4db49c45154e623de0c066f5cb758c779163a1b52087d33e"),
    "s3-big-v2": ("9e26573130fd03e41b29aef215cb9776c51dd6378685c4f7b564db40e24c1deb",
                  "1f3fe002c453cf544ff007e1034b13a1c953a87efbf07ad736fe6e48b55395a6"),
}

PLAN_DEFAULTS = {
    "runId": "", "build": "", "scenario": "", "mode": "", "slot": "",
    "warmupSeconds": 10.0, "windowSeconds": 20.0, "windowCount": 3,
    "windowNames": "", "extraObservationSeconds": 0.0, "requestedWorkers": 15,
    "width": 3840, "height": 2160, "cameraPreset": "surface",
    "displayMode": "fullscreen", "windowAction": "steady",
    "feedMode": "none", "feedIntervalTicks": 160, "feedRemainder": 0,
    "feedStopAfterReadyTicks": -1, "feedResumeAfterReadyTicks": -1, "primeFeed": False,
    "checkPlan": "none", "checkStartTick": 10320, "checkEndTick": 11040,
    "checkIntervalTicks": 120, "componentDetail": False,
    "saveAndFingerprint": False, "saveSlot": "", "expectColdLoad": False,
    "expectedSavedSha": "", "expectedSavedEntities": -1, "gpuSampledExternally": False,
    "inspectAtReady": False, "maxEntitiesForDetail": 200000,
    "diagnosticSmeltConflict": False, "disableNativeCounters": False,
    "disableMetricRead": False, "disableResources": False,
    "autoThreadStrategy": 1, "slotSourceRun": "", "slotSourceScenario": "",
    "fixtureSpec": "", "fixtureDir": "",
}
PLAN_INT_FIELDS = {
    "windowCount", "requestedWorkers", "width", "height", "feedIntervalTicks", "feedRemainder",
    "feedStopAfterReadyTicks", "feedResumeAfterReadyTicks", "checkStartTick", "checkEndTick",
    "checkIntervalTicks", "expectedSavedEntities", "maxEntitiesForDetail", "autoThreadStrategy",
}
PLAN_FLOAT_FIELDS = {"warmupSeconds", "windowSeconds", "extraObservationSeconds"}
PLAN_BOOL_FIELDS = {
    "primeFeed", "componentDetail", "saveAndFingerprint", "expectColdLoad",
    "gpuSampledExternally", "inspectAtReady", "diagnosticSmeltConflict",
    "disableNativeCounters", "disableMetricRead", "disableResources",
}
PLAN_STR_FIELDS = {
    "runId", "build", "scenario", "mode", "slot", "windowNames", "cameraPreset",
    "displayMode", "windowAction", "feedMode", "checkPlan", "saveSlot",
    "expectedSavedSha", "slotSourceRun", "slotSourceScenario", "fixtureSpec", "fixtureDir",
}


def sha256_text(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def sha_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _reject_constant(value):
    raise ValueError("non-finite JSON constant " + str(value))


def _no_duplicate_pairs(pairs):
    out = {}
    for k, v in pairs:
        if k in out:
            raise ValueError("duplicate JSON key " + str(k))
        out[k] = v
    return out


def load_json(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f, parse_constant=_reject_constant, object_pairs_hook=_no_duplicate_pairs)


def _finite_tree(obj, path="", errors=None):
    if errors is None:
        errors = []
    if isinstance(obj, dict):
        for k, v in obj.items():
            _finite_tree(v, path + "/" + str(k), errors)
    elif isinstance(obj, list):
        for i, v in enumerate(obj):
            _finite_tree(v, path + "/" + str(i), errors)
    elif isinstance(obj, float) and not math.isfinite(obj):
        errors.append("non-finite numeric value at " + path)
    return errors


def _parse_float(v):
    if v is None or str(v).strip() == "":
        return None
    try:
        x = float(v)
    except (TypeError, ValueError):
        return None
    return x if math.isfinite(x) else float("nan")


_INT_TOKEN_RE = re.compile(r"[+-]?[0-9]+")


def _parse_int(v):
    if v is None or isinstance(v, bool):
        return None
    if isinstance(v, float):
        if not math.isfinite(v) or not v.is_integer():
            return None
        return int(v)
    s = str(v).strip()
    if not _INT_TOKEN_RE.fullmatch(s):
        return None
    return int(s)


def _strict_int(v):
    """Strict integer parser: base-10 spelling only, no floats/fractions/exponents."""
    if v is None or isinstance(v, bool):
        return None
    if isinstance(v, int):
        return v
    if isinstance(v, float):
        return None
    s = str(v).strip()
    if not _INT_TOKEN_RE.fullmatch(s):
        return None
    return int(s)


def _strict_csv_int(row, col, errors, label, allow_negative=False):
    raw = row.get(col) if isinstance(row, dict) else None
    v = _strict_int(raw)
    if v is None:
        errors.append(f"{label}: invalid integer {col}={raw!r}")
        return None
    if not allow_negative and v < 0:
        errors.append(f"{label}: negative {col}")
        return None
    return v


def _parse_iso(text):
    t = str(text)
    if t.endswith("Z"):
        t = t[:-1] + "+00:00"
    dt = datetime.datetime.fromisoformat(t)
    if dt.tzinfo is None:
        raise ValueError("timestamp is missing offset")
    return dt.timestamp()


def _check_hex(value, length=64):
    return isinstance(value, str) and re.fullmatch(r"[0-9a-fA-F]{%d}" % length, value) is not None


def _iso_equal(a, b, tol=1e-3):
    try:
        return abs(_parse_iso(a) - _parse_iso(b)) <= tol
    except Exception:
        return False


def _sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _validate_product_manifest(data, errors):
    if not isinstance(data, dict):
        errors.append("tested-products manifest is not an object")
        return None
    if data.get("schema") != PRODUCT_MANIFEST_SCHEMA:
        errors.append("tested-products manifest schema mismatch")
    products = data.get("products")
    if not isinstance(products, dict) or not products:
        errors.append("tested-products manifest products missing/invalid")
        return None
    norm_products = {}
    seen_hashes = {}
    for pid, entry in products.items():
        if not isinstance(pid, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,63}", pid):
            errors.append(f"tested-products manifest unsafe product id {pid!r}")
            continue
        if not isinstance(entry, dict):
            errors.append(f"tested-products manifest product {pid} is not an object")
            continue
        version = entry.get("version")
        if not isinstance(version, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._+-]{0,31}", version):
            errors.append(f"tested-products manifest product {pid} invalid version")
            version = ""
        dll_sha = entry.get("dllSha256")
        if not _check_hex(dll_sha, 64):
            errors.append(f"tested-products manifest product {pid} invalid dllSha256")
            dll_sha = ""
        elif not isinstance(dll_sha, str) or dll_sha != dll_sha.lower():
            errors.append(f"tested-products manifest product {pid} dllSha256 must be lowercase")
            dll_sha = str(dll_sha).lower()
        zip_sha = entry.get("zipSha256")
        if zip_sha is not None:
            if not _check_hex(zip_sha, 64):
                errors.append(f"tested-products manifest product {pid} invalid zipSha256")
                zip_sha = None
            else:
                zip_sha = str(zip_sha).lower()
        source_commit = entry.get("sourceCommit")
        if source_commit is not None and not _check_hex(source_commit, 40):
            errors.append(f"tested-products manifest product {pid} invalid sourceCommit")
        role = entry.get("role")
        if role not in PRODUCT_ROLES:
            errors.append(f"tested-products manifest product {pid} invalid role")
        sample_file = entry.get("sampleFile")
        if not isinstance(sample_file, str) or not sample_file or "/" in sample_file or "\\" in sample_file or sample_file in (".", ".."):
            errors.append(f"tested-products manifest product {pid} invalid sampleFile")
        if dll_sha:
            if dll_sha in seen_hashes:
                errors.append(f"tested-products manifest duplicate dllSha256 for {pid} and {seen_hashes[dll_sha]}")
            seen_hashes[dll_sha] = pid
        norm_products[pid] = {
            "id": pid, "version": version, "dllSha256": dll_sha, "zipSha256": zip_sha,
            "sourceCommit": source_commit, "role": role, "sampleFile": sample_file,
        }
    baseline = norm_products.get(LEGACY_BASELINE_PRODUCT)
    if baseline is None:
        errors.append("tested-products manifest missing frozen baseline entry " + LEGACY_BASELINE_PRODUCT)
    else:
        if baseline.get("version") != PRODUCT_VERSION or baseline.get("dllSha256") != PRODUCT_SHA:
            errors.append("tested-products manifest baseline identity differs from frozen 1.1.4")
        if baseline.get("role") != "baseline":
            errors.append("tested-products manifest baseline role mismatch")
        if baseline.get("zipSha256") is not None and baseline.get("zipSha256") != PRODUCT_ZIP_SHA:
            errors.append("tested-products manifest baseline zip hash differs from frozen 1.1.4")
    bindings = data.get("probeBindings")
    norm_bindings = []
    if not isinstance(bindings, list) or not bindings:
        errors.append("tested-products manifest probeBindings missing/invalid")
    else:
        seen_binding = set()
        for idx, b in enumerate(bindings):
            label = f"tested-products manifest probeBindings[{idx}]"
            if not isinstance(b, dict):
                errors.append(label + " is not an object")
                continue
            pv = b.get("probeVersion")
            if not isinstance(pv, str) or not pv.startswith("perf115-probe"):
                errors.append(label + " invalid probeVersion")
                pv = ""
            sc = b.get("sourceCommit")
            ss = b.get("sourceSha256")
            if not _check_hex(sc, 40):
                errors.append(label + " invalid sourceCommit")
            if not _check_hex(ss, 64):
                errors.append(label + " invalid sourceSha256")
            compiled = b.get("compiledAgainst")
            if compiled not in norm_products:
                errors.append(label + " compiledAgainst missing product")
            bp = b.get("products")
            if not isinstance(bp, list) or not bp or any(not isinstance(x, str) or x not in norm_products for x in bp) or len(set(bp)) != len(bp):
                errors.append(label + " products list invalid")
                bp = []
            if compiled is not None and compiled not in bp:
                errors.append(label + " products must include compiledAgainst")
            builds = b.get("builds")
            norm_builds = {}
            if not isinstance(builds, dict) or not builds:
                errors.append(label + " builds missing/invalid")
            else:
                for k, v in builds.items():
                    if str(k) not in ASSEMBLY_SHA or not _check_hex(v, 64):
                        errors.append(label + f" invalid build hash {k!r}")
                    else:
                        norm_builds[str(k)] = str(v).lower()
            key = (pv, str(sc), str(ss))
            if key in seen_binding:
                errors.append(label + " duplicate binding")
            seen_binding.add(key)
            norm_bindings.append({"probeVersion": pv, "sourceCommit": str(sc), "sourceSha256": str(ss),
                                  "compiledAgainst": compiled, "products": list(bp), "builds": norm_builds})
    return {"schema": PRODUCT_MANIFEST_SCHEMA, "products": norm_products, "probeBindings": norm_bindings}


def _load_product_manifest(source, errors):
    if isinstance(source, dict):
        return _validate_product_manifest(source, errors), None
    if not source or not os.path.isfile(str(source)):
        errors.append("missing tested-products manifest")
        return None, None
    try:
        raw = load_json(str(source))
    except Exception as e:
        errors.append(f"tested-products manifest unreadable: {type(e).__name__}")
        return None, None
    return _validate_product_manifest(raw, errors), _sha256_file(str(source))


def _preview_plan_entry(run_dir, run_id):
    path = os.path.join(run_dir, "plan-entry-source.json")
    if not os.path.isfile(path):
        return None
    try:
        pj = load_json(path)
    except Exception:
        return None
    runs = pj.get("runs") if isinstance(pj, dict) else None
    if not isinstance(runs, list):
        return None
    return next((x for x in runs if isinstance(x, dict) and x.get("runId") == run_id), None)


def _safe_rel(path):
    if not isinstance(path, str) or not path or os.path.isabs(path):
        return False
    parts = path.replace("\\", "/").split("/")
    if any(p in ("", ".", "..") for p in parts):
        return False
    return not re.match(r"^[A-Za-z]:", path)


def normalize_plan_entry(entry, errors=None, where="plan entry"):
    if errors is None:
        errors = []
    if not isinstance(entry, dict):
        errors.append(where + " is not an object")
        return None
    out = {}
    for key, default in PLAN_DEFAULTS.items():
        v = entry.get(key, default)
        if key in PLAN_INT_FIELDS:
            iv = _parse_int(v)
            if iv is None:
                errors.append(f"{where}: invalid integer {key}")
                iv = default
            out[key] = int(iv)
        elif key in PLAN_FLOAT_FIELDS:
            fv = _parse_float(v)
            if fv is None or not math.isfinite(fv):
                errors.append(f"{where}: invalid number {key}")
                fv = default
            out[key] = float(fv)
        elif key in PLAN_BOOL_FIELDS:
            if not isinstance(v, bool):
                errors.append(f"{where}: {key} must be boolean")
                v = False
            out[key] = bool(v)
        else:
            sv = "" if v is None else str(v)
            if key == "expectedSavedSha":
                sv = sv.lower()
            out[key] = sv
    # Required identity/name fields must be present and valid.
    for key in ("runId", "build", "scenario", "mode", "slot"):
        if not out[key]:
            errors.append(f"{where}: missing {key}")
    if out["build"] not in ASSEMBLY_SHA:
        errors.append(f"{where}: unsupported build {out['build']}")
    if out["mode"] not in ("M0", "M1", "M2", "FIX"):
        errors.append(f"{where}: unsupported mode {out['mode']}")
    for key in ("runId", "scenario", "slot", "saveSlot", "slotSourceRun", "slotSourceScenario"):
        val = out[key]
        if val and not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}", val):
            label = "windowName" if key == "windowNames" else key
            errors.append(f"{where}: Unsafe {label} : {val}")
    if out["width"] < 320 or out["width"] > 7680 or out["height"] < 240 or out["height"] > 4320:
        errors.append(f"{where}: unsupported resolution")
    if not (1 <= out["requestedWorkers"] <= 64):
        errors.append(f"{where}: unsupported requestedWorkers")
    if out["windowCount"] < 1 or out["windowSeconds"] <= 0 or out["warmupSeconds"] < 0 or out["extraObservationSeconds"] < 0:
        errors.append(f"{where}: invalid window/warmup configuration")
    if out["windowNames"]:
        names = [x for x in out["windowNames"].split(",") if x]
        if len(names) != out["windowCount"] or len(set(names)) != len(names):
            errors.append(f"{where}: windowNames count/uniqueness mismatch")
        for name in names:
            if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}", name):
                errors.append(f"{where}: Unsafe windowName : {name}")
    if out["feedMode"] not in ("none", "interval", "phases"):
        errors.append(f"{where}: unsupported feedMode {out['feedMode']}")
    if out["feedIntervalTicks"] <= 0:
        errors.append(f"{where}: non-positive feedIntervalTicks")
    if out["checkPlan"] not in ("none", "s2-historical", "relative7"):
        errors.append(f"{where}: unsupported checkPlan {out['checkPlan']}")
    if out["checkIntervalTicks"] <= 0:
        errors.append(f"{where}: non-positive checkIntervalTicks")
    if out["displayMode"] not in ("fullscreen", "windowed"):
        errors.append(f"{where}: unsupported displayMode {out['displayMode']}")
    if out["autoThreadStrategy"] not in (0, 1):
        errors.append(f"{where}: unsupported autoThreadStrategy")
    if entry.get("parallelThreadCount") is not None and _parse_int(entry.get("parallelThreadCount")) != out["requestedWorkers"]:
        errors.append(f"{where}: parallelThreadCount must equal requestedWorkers")
    if out["expectColdLoad"] and not out["expectedSavedSha"]:
        errors.append(f"{where}: expectColdLoad requires expectedSavedSha")
    if out["expectedSavedSha"] and not _check_hex(out["expectedSavedSha"]):
        errors.append(f"{where}: invalid expectedSavedSha")
    if out["scenario"] == "S2" and out["componentDetail"]:
        errors.append(f"{where}: componentDetail is unsupported for scenario S2")
    # Optional revision-6 plan keys. Emitted only when explicitly supplied so
    # retained revision-4/5 plan signatures stay stable.
    if "feedClearDuringPause" in entry:
        val = entry.get("feedClearDuringPause")
        if not isinstance(val, bool):
            errors.append(f"{where}: feedClearDuringPause must be boolean")
        else:
            out["feedClearDuringPause"] = val
    for key, val in (("feedStopTick", entry.get("feedStopTick") if "feedStopTick" in entry else None),
                     ("feedResumeTick", entry.get("feedResumeTick") if "feedResumeTick" in entry else None)):
        if key in entry:
            iv = _parse_int(val)
            if iv is None or iv < -1:
                errors.append(f"{where}: invalid integer {key}")
                iv = -1
            out[key] = int(iv)
    if out.get("feedClearDuringPause"):
        if out["feedMode"] != "phases":
            errors.append(f"{where}: feedClearDuringPause requires feedMode=phases")
        if out.get("feedStopTick", -1) < 0:
            errors.append(f"{where}: feedClearDuringPause requires feedStopTick")
    if out.get("feedStopTick", -1) >= 0 and out["feedMode"] != "phases":
        errors.append(f"{where}: feedStopTick requires feedMode=phases")
    if out.get("feedResumeTick", -1) >= 0:
        if out.get("feedStopTick", -1) < 0:
            errors.append(f"{where}: feedResumeTick requires feedStopTick")
        elif out["feedResumeTick"] <= out["feedStopTick"]:
            errors.append(f"{where}: feedResumeTick must be after feedStopTick")
    # Optional revision-7 split-resume keys. Emitted only when explicitly
    # supplied so revision-4/5/6 plan signatures stay stable.
    if "feedSplitTick" in entry:
        iv = _parse_int(entry.get("feedSplitTick"))
        if iv is None or iv < -1:
            errors.append(f"{where}: invalid integer feedSplitTick")
            iv = -1
        out["feedSplitTick"] = int(iv)
    if "feedDelayedResume" in entry:
        val = entry.get("feedDelayedResume")
        if not isinstance(val, bool):
            errors.append(f"{where}: feedDelayedResume must be boolean")
            val = False
        out["feedDelayedResume"] = bool(val)
    split_tick = out.get("feedSplitTick", -1)
    if split_tick >= 0:
        if out["feedMode"] != "phases":
            errors.append(f"{where}: feedSplitTick requires feedMode=phases")
        if out.get("feedStopTick", -1) < 0 or out.get("feedResumeTick", -1) < 0:
            errors.append(f"{where}: feedSplitTick requires feedStopTick and feedResumeTick")
        elif split_tick <= out.get("feedResumeTick", -1):
            errors.append(f"{where}: feedSplitTick must be after feedResumeTick")
        if out["feedIntervalTicks"] > 0 and split_tick % out["feedIntervalTicks"] == out["feedRemainder"]:
            errors.append(f"{where}: feedSplitTick must not coincide with a feed cadence tick")
    if out.get("feedDelayedResume"):
        if split_tick < 0:
            errors.append(f"{where}: feedDelayedResume requires feedSplitTick")
    # Optional full-version tested-product selector. Emitted only when supplied
    # so every historical plan signature stays unchanged.
    if "product" in entry:
        prod = "" if entry.get("product") is None else str(entry.get("product"))
        if not prod or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,63}", prod):
            errors.append(f"{where}: invalid product {entry.get('product')!r}")
            prod = ""
        out["product"] = prod
    # Optional revision-5 plan key. It is emitted into the canonical plan only
    # when explicitly supplied so every revision-4 plan signature stays stable.
    if "coldLoadObservation" in entry:
        obs = "" if entry.get("coldLoadObservation") is None else str(entry.get("coldLoadObservation"))
        if obs == "":
            obs = "same-tick"
        if obs not in COLD_OBSERVATION_VALUES:
            errors.append(f"{where}: unsupported coldLoadObservation {obs}")
            obs = "same-tick"
        out["coldLoadObservation"] = obs
    return out


def canonical_plan(plan_obj):
    errors = []
    if not isinstance(plan_obj, dict):
        raise ValueError("plan must be a JSON object")
    if plan_obj.get("schema") != PLAN_SCHEMA:
        raise ValueError("unsupported plan schema " + str(plan_obj.get("schema")))
    runs = plan_obj.get("runs")
    if not isinstance(runs, list) or not runs:
        raise ValueError("plan has no runs")
    out = []
    seen = set()
    for idx, entry in enumerate(runs):
        norm = normalize_plan_entry(entry, errors, f"runs[{idx}]")
        if norm is not None:
            if norm["runId"] in seen:
                errors.append(f"duplicate plan runId {norm['runId']}")
            seen.add(norm["runId"])
            out.append(norm)
    if errors:
        raise ValueError("; ".join(errors))
    return {"schema": PLAN_SCHEMA, "runs": out}


def plan_signature(plan_obj):
    canonical = canonical_plan(plan_obj)
    text = json.dumps(canonical, sort_keys=True, separators=(",", ":"), ensure_ascii=False, allow_nan=False)
    return sha256_text(text)


def _row_get(row, key, default=None):
    if not isinstance(row, dict):
        return default
    if key in row:
        return row[key]
    alt = key[0].upper() + key[1:]
    if alt in row:
        return row[alt]
    # PascalCase for multiword keys
    for k in row:
        if str(k).lower() == key.lower():
            return row[k]
    return default


def _num_equal(a, b):
    fa, fb = _parse_float(a), _parse_float(b)
    if fa is None or fb is None:
        return str(a) == str(b)
    if not math.isfinite(fa) or not math.isfinite(fb):
        return False
    return abs(fa - fb) <= 1e-9


def compare_plan_to_report(entry, report, identity, plan_errors):
    cfg = report.get("config") or {}
    pairs = [
        ("build", report.get("build")),
        ("scenario", report.get("scenario")),
        ("mode", report.get("mode")),
        ("slot", cfg.get("slot", entry.get("slot"))),
    ]
    for key, actual in pairs:
        if str(entry.get(key)) != str(actual):
            plan_errors.append(f"plan/report mismatch {key}: {entry.get(key)!r} != {actual!r}")
    num_fields = [
        ("warmupSeconds", "warmupSeconds"), ("windowSeconds", "windowSeconds"),
        ("windowCount", "windowCount"), ("extraObservationSeconds", "extraObservationSeconds"),
        ("requestedWorkers", "requestedWorkers"), ("width", "expectedWidth"), ("height", "expectedHeight"),
        ("feedIntervalTicks", "feedIntervalTicks"), ("feedRemainder", "feedRemainder"),
        ("feedStopAfterReadyTicks", "feedStopAfterReadyTicks"),
        ("feedResumeAfterReadyTicks", "feedResumeAfterReadyTicks"),
        ("checkStartTick", "checkStartTick"), ("checkEndTick", "checkEndTick"),
        ("checkIntervalTicks", "checkIntervalTicks"), ("expectedSavedEntities", "expectedSavedEntities"),
        ("maxEntitiesForDetail", "maxEntitiesForDetail"),
    ]
    for pk, ck in num_fields:
        if not _num_equal(entry[pk], cfg.get(ck)):
            plan_errors.append(f"plan/config mismatch {pk}: {entry[pk]!r} != {cfg.get(ck)!r}")
    str_fields = [
        ("windowNames", "windowNames"), ("cameraPreset", "cameraPreset"), ("windowAction", "windowAction"),
        ("feedMode", "feedMode"), ("checkPlan", "checkPlan"), ("saveSlot", "saveSlot"),
        ("expectedSavedSha", "expectedSavedSha"),
    ]
    for pk, ck in str_fields:
        a = entry[pk]
        b = cfg.get(ck)
        if pk == "expectedSavedSha" and isinstance(b, str):
            b = b.lower()
        if str(a) != "" and str(a) != str(b):
            plan_errors.append(f"plan/config mismatch {pk}: {a!r} != {b!r}")
        elif str(a) == "" and b not in (None, ""):
            plan_errors.append(f"plan/config mismatch {pk}: {a!r} != {b!r}")
    if "feedClearDuringPause" in entry:
        if bool(entry.get("feedClearDuringPause")) != bool(cfg.get("feedClearDuringPause")):
            plan_errors.append(f"plan/config mismatch feedClearDuringPause: {entry.get('feedClearDuringPause')!r} != {cfg.get('feedClearDuringPause')!r}")
    for k in ("feedStopTick", "feedResumeTick", "feedSplitTick"):
        if k in entry:
            if _parse_int(entry.get(k)) != _parse_int(cfg.get(k)):
                plan_errors.append(f"plan/config mismatch {k}: {entry.get(k)!r} != {cfg.get(k)!r}")
    if "feedDelayedResume" in entry:
        if bool(entry.get("feedDelayedResume")) != bool(cfg.get("feedDelayedResume")):
            plan_errors.append(f"plan/config mismatch feedDelayedResume: {entry.get('feedDelayedResume')!r} != {cfg.get('feedDelayedResume')!r}")
    bool_fields = [
        ("primeFeed", "primeFeed"), ("componentDetail", "componentDetail"),
        ("saveAndFingerprint", "saveAndFingerprint"), ("expectColdLoad", "expectColdLoad"),
        ("gpuSampledExternally", "gpuSampledExternally"), ("inspectAtReady", "inspectAtReady"),
        ("diagnosticSmeltConflict", "diagnosticSmeltConflict"),
        ("disableNativeCounters", "disableNativeCounters"), ("disableMetricRead", "disableMetricRead"),
        ("disableResources", "disableResources"),
    ]
    for pk, ck in bool_fields:
        if bool(entry[pk]) != bool(cfg.get(ck)):
            plan_errors.append(f"plan/config mismatch {pk}: {entry[pk]!r} != {cfg.get(ck)!r}")
    entry_obs = entry.get("coldLoadObservation", "same-tick")
    cfg_obs = cfg.get("coldLoadObservation", "same-tick") or "same-tick"
    if entry_obs not in COLD_OBSERVATION_VALUES:
        plan_errors.append(f"plan/config invalid coldLoadObservation {entry_obs!r}")
    elif cfg_obs != entry_obs:
        plan_errors.append(f"plan/config mismatch coldLoadObservation: {entry_obs!r} != {cfg_obs!r}")
    return plan_errors


def _load_probe_manifest(path, errors):
    if not path or not os.path.isfile(path):
        errors.append("missing probe-builds manifest")
        return None, None
    try:
        data = load_json(path)
    except Exception as e:
        errors.append(f"probe-builds manifest unreadable: {type(e).__name__}")
        return None, None
    if not isinstance(data, dict):
        errors.append("probe-builds manifest not an object")
        return None, None
    return data, sha_file(path)


def _validate_manifest(manifest, manifest_sha, build, identity, launch, errors, strict,
                       expected_product=None, tested_manifest=None, probe_version=None):
    if manifest is None:
        return
    if manifest.get("schema") != PROBE_MANIFEST_SCHEMA:
        errors.append("probe-builds manifest schema mismatch")
    if manifest.get("algorithm") != PROBE_SOURCE_ALGORITHM:
        errors.append("probe-builds manifest algorithm mismatch")
    if not _check_hex(manifest.get("sourceCommit"), 40):
        errors.append("probe-builds manifest sourceCommit invalid")
    if not _check_hex(manifest.get("sourceSha256"), 64):
        errors.append("probe-builds manifest sourceSha256 invalid")
    if not manifest.get("sdkVersion") or any(ch in str(manifest.get("sdkVersion")) for ch in "\\/:") or re.search(r"[A-Za-z]:", str(manifest.get("sdkVersion"))):
        errors.append("probe-builds manifest sdkVersion invalid")
    if not manifest.get("buildArgs") or any(ch in str(manifest.get("buildArgs")) for ch in "\\/:") or "Users" in str(manifest.get("buildArgs")):
        errors.append("probe-builds manifest buildArgs invalid")
    if strict and launch and launch.get("probeManifestSha256") and manifest_sha and launch.get("probeManifestSha256") != manifest_sha:
        errors.append("launch probeManifestSha256 differs from manifest file")
    builds = manifest.get("builds")
    if not isinstance(builds, dict) or build not in builds:
        errors.append("probe-builds manifest missing build " + str(build))
        return
    b = builds[build]
    if not isinstance(b, dict):
        errors.append("probe-builds manifest build entry invalid")
        return
    labels = b.get("builds")
    if not isinstance(labels, list) or not labels:
        errors.append("probe-builds manifest missing independent build records")
        return
    hashes = set()
    for item in labels:
        if not isinstance(item, dict) or not _check_hex(item.get("dllSha256"), 64):
            errors.append("probe-builds manifest build record invalid")
            continue
        hashes.add(item["dllSha256"].lower())
    if len(hashes) != 1:
        errors.append("probe-builds manifest build labels disagree")
    expected_dll = b.get("dllSha256")
    if not _check_hex(expected_dll, 64):
        errors.append("probe-builds manifest build dll hash invalid")
    elif len(hashes) == 1 and next(iter(hashes)) != expected_dll.lower():
        errors.append("probe-builds manifest build hash does not match rebuild labels")
    if b.get("gameAssemblySha256") != ASSEMBLY_SHA.get(build):
        errors.append("probe-builds manifest game assembly hash mismatch")
    if tested_manifest is not None and expected_product is not None:
        binding = None
        for candidate in tested_manifest.get("probeBindings", []):
            if (candidate.get("probeVersion") == str(probe_version or "") and
                    candidate.get("sourceCommit") == manifest.get("sourceCommit") and
                    candidate.get("sourceSha256") == manifest.get("sourceSha256") and
                    candidate.get("builds", {}).get(build) == str(expected_dll or "").lower() and
                    expected_product.get("id") in candidate.get("products", [])):
                if binding is not None:
                    binding = "duplicate"
                    break
                binding = candidate
        if binding == "duplicate" or binding is None:
            errors.append("tested-products manifest lacks a unique probe binding for product/build/probe")
        else:
            compiled = tested_manifest.get("products", {}).get(binding.get("compiledAgainst"))
            if not compiled:
                errors.append("tested-products manifest binding compiledAgainst product missing")
            elif str(b.get("productSha256", "")).lower() != compiled.get("dllSha256"):
                errors.append("probe-builds manifest compiled-against product hash mismatch")
    elif b.get("productSha256") != PRODUCT_SHA:
        errors.append("probe-builds manifest product hash mismatch")
    if not identity:
        return
    if identity.get("probeSourceCommit") != manifest.get("sourceCommit"):
        errors.append("identity probeSourceCommit differs from manifest")
    if identity.get("probeSourceSha256") != manifest.get("sourceSha256"):
        errors.append("identity probeSourceSha256 differs from manifest")
    if identity.get("probeSdkVersion") != manifest.get("sdkVersion"):
        errors.append("identity probeSdkVersion differs from manifest")
    if identity.get("probeSourceTreeAlgorithm") != manifest.get("algorithm"):
        errors.append("identity probeSourceTreeAlgorithm differs from manifest")
    if identity.get("probeBuildArguments") != manifest.get("buildArgs"):
        errors.append("identity probeBuildArguments differs from manifest")
    if expected_dll and identity.get("probeAssemblySha256", "").lower() != expected_dll.lower():
        errors.append("identity probeAssemblySha256 differs from manifest")
    if launch and expected_dll and str(launch.get("probeSha256", "")).lower() != expected_dll.lower():
        errors.append("launch probeSha256 differs from manifest")


def _read_csv(path, errors, label):
    if not os.path.isfile(path):
        errors.append(f"missing {label}")
        return [], []
    try:
        with open(path, newline="", encoding="utf-8-sig") as f:
            r = csv.DictReader(f)
            fields = r.fieldnames or []
            rows = list(r)
        return fields, rows
    except Exception as e:
        errors.append(f"unreadable {label}: {type(e).__name__}")
        return [], []


def _finite_csv_value(row, col, errors, label, required=True, allow_blank=True):
    raw = row.get(col)
    if raw is None or str(raw).strip() == "":
        if required and not allow_blank:
            errors.append(f"{label}: missing {col}")
        return None
    try:
        v = float(raw)
    except (TypeError, ValueError):
        errors.append(f"{label}: non-numeric {col}={raw!r}")
        return None
    if not math.isfinite(v):
        errors.append(f"{label}: non-finite {col}")
        return None
    return v


def _expected_window_label(tick, windows):
    for w in windows:
        st, en = w.get("startTick"), w.get("endTick")
        if st is None or en is None:
            continue
        if int(st) < tick <= int(en):
            return w.get("name")
    return None


def _window_phase_name(window_name):
    if isinstance(window_name, str) and window_name.startswith("long"):
        return "long"
    return window_name


def _window_plan_validation(mode, cfg, report, run_dir, errors, strict):
    windows = report.get("windows") or []
    if not isinstance(windows, list):
        errors.append("windows is not a list")
        return []
    wc = cfg.get("windowCount")
    extra_obs = _parse_float(cfg.get("extraObservationSeconds")) or 0.0
    expected_count = (int(wc) if wc is not None else None)
    if expected_count is not None and extra_obs > 0:
        expected_count += 1
    if wc is not None and len(windows) != expected_count:
        if extra_obs > 0:
            errors.append(f"window count {len(windows)} != config {wc}+1 extra observation")
        else:
            errors.append(f"window count {len(windows)} != config {wc}")
    if not windows:
        errors.append("no windows in report")
    disable_nc = bool(cfg.get("disableNativeCounters"))
    disable_mr = bool(cfg.get("disableMetricRead"))
    disable_res = bool(cfg.get("disableResources"))
    expect_native = mode in ("M1", "M2") and not disable_nc
    expect_resources = mode in ("M1", "M2") and not disable_res
    expect_metrics_ready = mode in ("M1", "M2") and not disable_nc and not disable_mr
    names = []
    prev_end = None
    prev_offset = None
    for w in windows:
        name = w.get("name")
        if not isinstance(name, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}", str(name or "")):
            errors.append(f"invalid window name {name!r}")
            continue
        names.append(name)
        werr = []
        if w.get("valid") is False:
            werr.append(f"window invalid: {w.get('validationError')}")
        if w.get("overflow"):
            werr.append("window buffer overflow")
        seconds = _parse_float(w.get("seconds"))
        if seconds is None or not math.isfinite(seconds) or seconds <= 0:
            werr.append("zero, invalid or non-finite window duration")
        frames = _parse_int(w.get("frames"))
        ticks = _parse_int(w.get("ticks"))
        if frames is None or frames <= 0:
            werr.append("invalid/zero frames")
            frames = 0
        if ticks is None or ticks < 0:
            werr.append("invalid ticks")
            ticks = 0
        st = _parse_int(w.get("startTick"))
        en = _parse_int(w.get("endTick"))
        if st is None or en is None or en < st or en - st != ticks:
            werr.append("window tick delta mismatch")
        if prev_end is not None and st is not None and st < prev_end:
            werr.append("window overlaps previous window")
        if st is not None:
            prev_end = en
        start_offset = _parse_float(w.get("startOffsetSeconds"))
        if start_offset is not None and (not math.isfinite(start_offset) or start_offset < 0):
            werr.append("invalid startOffsetSeconds")
        if prev_offset is not None and start_offset is not None and start_offset < prev_offset - 1e-6:
            werr.append("window start offsets regress")
        prev_offset = start_offset
        reqw = _parse_int(cfg.get("requestedWorkers", 15))
        if reqw is not None:
            for wk in ("workersStart", "workersMid", "workersEnd"):
                if w.get(wk) != reqw:
                    werr.append(f"{wk} {w.get(wk)} != requested {reqw}")
        if w.get("usedNativeCounters") is not expect_native:
            werr.append(f"usedNativeCounters {w.get('usedNativeCounters')} != expected {expect_native}")
        if w.get("usedResources") is not expect_resources:
            werr.append(f"usedResources {w.get('usedResources')} != expected {expect_resources}")
        if w.get("metricsReady") is not expect_metrics_ready:
            werr.append(f"metricsReady {w.get('metricsReady')} != expected {expect_metrics_ready}")
        reason = str(w.get("metricUnavailableReason") or "").strip()
        if expect_metrics_ready and reason:
            werr.append(f"metricUnavailableReason present although metrics ready: {reason!r}")
        if not expect_metrics_ready and not reason:
            werr.append("metricUnavailableReason missing while metrics not ready")
        if not expect_metrics_ready and w.get("metricsReady") is False and mode in ("M0", "M1", "M2"):
            want_reason = "metric read disabled" if (disable_mr and not disable_nc) else "native counters disabled"
            if reason and reason != want_reason:
                werr.append(f"metricUnavailableReason {reason!r} != {want_reason!r}")
        # frames CSV
        fpath = os.path.join(run_dir, str(name) + ".frames.csv")
        if not os.path.isfile(fpath):
            fpath = os.path.join(run_dir, str(name) + ".m0.frames.csv")
        frame_rows = []
        if not os.path.isfile(fpath):
            werr.append("missing frames.csv")
        else:
            fields, frame_rows = _read_csv(fpath, werr, str(name) + ".frames.csv")
            if fields != ["frame_index", "time_ms", "interval_ms", "ticks_in_frame", "event"]:
                werr.append("frames.csv columns mismatch")
            if len(frame_rows) != frames:
                werr.append(f"frames.csv row count {len(frame_rows)} != report {frames}")
            intervals, times, frame_ticks, idxs = [], [], [], []
            flag_counts = {"feed": 0, "check": 0, "flag": 0}
            for i, r in enumerate(frame_rows):
                label = f"{name}.frames.csv row {i}"
                idx = _parse_int(r.get("frame_index"))
                tms = _parse_float(r.get("time_ms"))
                iv = _parse_float(r.get("interval_ms"))
                ft = _parse_int(r.get("ticks_in_frame"))
                if idx is None or idx < 0:
                    werr.append(f"{label}: invalid frame_index")
                else:
                    idxs.append(idx)
                if tms is None or not math.isfinite(tms):
                    werr.append(f"{label}: invalid time_ms")
                else:
                    times.append(tms)
                if iv is None or not math.isfinite(iv) or iv < 0:
                    werr.append(f"{label}: invalid interval_ms")
                else:
                    intervals.append(iv)
                if ft is None or ft < 0:
                    werr.append(f"{label}: invalid ticks_in_frame")
                else:
                    frame_ticks.append(ft)
                ev = str(r.get("event") or "").strip()
                if ev:
                    flag_counts["flag"] += 1
                    if ev not in ("feed", "check", "feed;check"):
                        werr.append(f"{label}: invalid event flag {ev!r}")
                    if "feed" in ev:
                        flag_counts["feed"] += 1
                    if "check" in ev:
                        flag_counts["check"] += 1
            if idxs and idxs != list(range(len(idxs))):
                werr.append("frame_index not contiguous 0..N-1")
            if len(intervals) == frames and len(times) == frames:
                acc = 0.0
                for j, (iv, tms) in enumerate(zip(intervals, times)):
                    acc += iv
                    if abs(tms - acc) > 0.02:
                        werr.append(f"frame time_ms mismatch at {j}")
                        break
            if intervals and len(intervals) == frames and seconds and math.isfinite(seconds):
                elapsed = sum(intervals) / 1000.0
                if abs(elapsed - seconds) > 0.02:
                    werr.append(f"frame CSV elapsed {elapsed:.4f}s != report seconds {seconds:.4f}s")
                if elapsed > 0:
                    re_stats = {
                        "fps": frames / elapsed, "tps": ticks / elapsed,
                        "frameP50Ms": _median(intervals), "frameP95Ms": _p95(intervals),
                        "frameP99Ms": _p99(intervals), "frameMaxMs": max(intervals),
                        "frameMeanMs": sum(intervals) / len(intervals),
                    }
                    for key, val in re_stats.items():
                        rv = _parse_float(w.get(key))
                        tol = 0.03 if key.endswith("Ms") else 0.02
                        if rv is None or abs(rv - val) > tol:
                            werr.append(f"{key} mismatch report={w.get(key)} recomputed={val}")
                for key, fn, threshold in (("fracOver33", lambda x: x > 33.3333333333333, 33.3333333333333),
                                           ("fracOver50", lambda x: x > 50.0, 50.0),
                                           ("fracOver100", lambda x: x > 100.0, 100.0)):
                    if w.get(key) is not None:
                        val = sum(1 for x in intervals if fn(x)) / len(intervals)
                        rv = _parse_float(w.get(key))
                        if rv is None or abs(rv - val) > 0.005:
                            werr.append(f"{key} mismatch report={w.get(key)} recomputed={val}")
            if frame_ticks and sum(frame_ticks) != ticks:
                werr.append(f"frame tick sum {sum(frame_ticks)} != window ticks {ticks}")
            if strict:
                for ek in ("eventFrames", "normalFrames", "feedEvents", "checkEvents", "feedMs", "checkMs"):
                    if ek not in w or w.get(ek) is None:
                        werr.append(f"missing strict event field {ek}")
            if w.get("eventFrames") is not None:
                evn = _strict_int(w.get("eventFrames"))
                if evn is None or evn != flag_counts["flag"]:
                    werr.append(f"event frame count {flag_counts['flag']} != {w.get('eventFrames')}")
            if w.get("normalFrames") is not None:
                nfn = _strict_int(w.get("normalFrames"))
                if nfn is None or frames - flag_counts["flag"] != nfn:
                    werr.append("normal frame count mismatch")
            if w.get("feedEvents") is not None:
                fen = _strict_int(w.get("feedEvents"))
                if fen is None or flag_counts["feed"] != fen:
                    werr.append(f"frame feed flags {flag_counts['feed']} != feedEvents {w.get('feedEvents')}")
            if w.get("checkEvents") is not None:
                cen = _strict_int(w.get("checkEvents"))
                if cen is None or flag_counts["check"] != cen:
                    werr.append(f"frame check flags {flag_counts['check']} != checkEvents {w.get('checkEvents')}")
            for mk in ("feedMs", "checkMs"):
                if w.get(mk) is not None:
                    mv = _parse_float(w.get(mk))
                    if mv is None or not math.isfinite(mv) or mv < 0:
                        werr.append(f"invalid event field {mk}")
        # ticks CSV for M1/M2
        tpath = os.path.join(run_dir, str(name) + ".ticks.csv")
        tick_rows = []
        if mode in ("M1", "M2"):
            if not os.path.isfile(tpath):
                werr.append("missing ticks.csv")
            else:
                tfields, tick_rows = _read_csv(tpath, werr, str(name) + ".ticks.csv")
                expected_cols = ["tick", "wall_ms"] + M1_METRIC_COLUMNS + ["event"]
                if tfields != expected_cols:
                    if any(c not in tfields for c in expected_cols):
                        werr.append("ticks.csv missing columns")
                    else:
                        werr.append("ticks.csv columns mismatch")
                if len(tick_rows) != ticks:
                    werr.append(f"ticks.csv rows {len(tick_rows)} != window ticks {ticks}")
                walls = []
                metrics_vals = {c: [] for c in M1_METRIC_COLUMNS}
                metrics_blank = {c: 0 for c in M1_METRIC_COLUMNS}
                tick_events = []
                tick_feed_flags = 0
                tick_check_flags = 0
                last_tick = None
                for idx, r in enumerate(tick_rows):
                    tv = _parse_int(r.get("tick"))
                    if tv is None:
                        werr.append(f"bad tick value at row {idx}")
                        break
                    if st is not None and last_tick is None and tv != st + 1:
                        werr.append(f"first tick {tv} != startTick+1 {st + 1}")
                    if last_tick is not None:
                        if tv == last_tick:
                            werr.append(f"duplicate tick {tv} at row {idx}")
                            break
                        if tv != last_tick + 1:
                            werr.append(f"missing tick between {last_tick} and {tv} at row {idx}")
                            break
                    last_tick = tv
                    wv = _parse_float(r.get("wall_ms"))
                    if wv is None or not math.isfinite(wv) or wv < 0:
                        werr.append(f"negative/non-finite wall_ms at row {idx}")
                        break
                    walls.append(wv)
                    ev = str(r.get("event") or "").strip()
                    if ev and ev not in ("feed", "check", "feed;check"):
                        werr.append(f"invalid tick event {ev!r} at row {idx}")
                    tick_events.append((tv, ev))
                    if "feed" in ev:
                        tick_feed_flags += 1
                    if "check" in ev:
                        tick_check_flags += 1
                    for c in M1_METRIC_COLUMNS:
                        raw = r.get(c)
                        if raw is None or str(raw).strip() == "":
                            metrics_blank[c] += 1
                            if expect_metrics_ready:
                                werr.append(f"counter gap: {c} blank at row {idx} tick {tv}")
                        else:
                            v = _parse_float(raw)
                            if v is None or not math.isfinite(v) or v < 0:
                                werr.append(f"negative/non-finite counter {c} at row {idx}")
                            elif not expect_metrics_ready:
                                werr.append(f"unexpected counter {c} at row {idx} while counters/metrics disabled")
                            else:
                                metrics_vals[c].append(v)
                if len(tick_rows) and last_tick is not None and en is not None and last_tick != en:
                    werr.append(f"last tick {last_tick} != endTick {en}")
                if strict and tick_rows:
                    if tick_feed_flags != flag_counts["feed"]:
                        werr.append(f"tick feed events {tick_feed_flags} != frame feed flags {flag_counts['feed']}")
                    if tick_check_flags != flag_counts["check"]:
                        werr.append(f"tick check events {tick_check_flags} != frame check flags {flag_counts['check']}")
                if walls:
                    re_stats = {
                        "tickMeanMs": sum(walls) / len(walls), "tickP50Ms": _median(walls),
                        "tickP95Ms": _p95(walls), "tickP99Ms": _p99(walls), "tickMaxMs": max(walls),
                    }
                    for key, val in re_stats.items():
                        rv = _parse_float(w.get(key))
                        if rv is None or abs(rv - val) > 1e-2:
                            werr.append(f"{key} mismatch report={w.get(key)} recomputed={val}")
                w["_tick_events"] = tick_events
        elif os.path.isfile(tpath):
            werr.append("unexpected ticks.csv for M0")
        # resources CSV
        rpath = os.path.join(run_dir, str(name) + ".resources.csv")
        if expect_resources:
            rfields, rrows = _read_csv(rpath, werr, str(name) + ".resources.csv")
            base_cols = ["offset_ms", "cpu_ms_total", "working_set_bytes", "private_bytes",
                         "managed_bytes", "gc0", "gc1", "gc2"]
            ext_cols = base_cols + ["working_set_available", "private_available"]
            if rfields not in (base_cols, ext_cols):
                werr.append("resources.csv columns mismatch")
            elif strict and rfields != ext_cols:
                werr.append("resources.csv missing availability columns")
            if len(rrows) < 2:
                werr.append("resources.csv has fewer than two samples")
            last_off = None
            offs_list = []
            managed_vals, gc_series = [], {"gc0": [], "gc1": [], "gc2": []}
            for idx, rr in enumerate(rrows):
                rlabel = f"{name}.resources[{idx}]"
                off = _finite_csv_value(rr, "offset_ms", werr, rlabel, True, False)
                cpu = _finite_csv_value(rr, "cpu_ms_total", werr, rlabel, True, False)
                if off is not None:
                    if off < 0:
                        werr.append("negative resources offset")
                    if last_off is not None and (off < last_off or (off == last_off and idx != len(rrows) - 1)):
                        werr.append("resources offset regresses/duplicates")
                    offs_list.append(off)
                last_off = off
                if cpu is not None and cpu < 0:
                    werr.append("negative resources cpu")
                mv = _strict_int(rr.get("managed_bytes"))
                if mv is None or mv < 0:
                    werr.append(f"{rlabel}: invalid managed_bytes={rr.get('managed_bytes')!r}")
                else:
                    managed_vals.append(mv)
                for cc in ("gc0", "gc1", "gc2"):
                    gv = _strict_int(rr.get(cc))
                    if gv is None or gv < 0:
                        werr.append(f"{rlabel}: invalid {cc}={rr.get(cc)!r}")
                    else:
                        gc_series[cc].append(gv)
                if rfields == ext_cols:
                    for col, av in (("working_set_bytes", "working_set_available"), ("private_bytes", "private_available")):
                        flag = str(rr.get(av, "")).strip().lower()
                        raws = str(rr.get(col, "")).strip()
                        if flag not in ("true", "false"):
                            werr.append(f"invalid {av}")
                        elif flag == "false":
                            if raws != "":
                                werr.append(f"unavailable {col} must be blank")
                        else:
                            iv = _strict_int(raws)
                            if iv is None or iv < 0:
                                werr.append(f"{rlabel}: invalid {col}={rr.get(col)!r}")
                elif strict:
                    for col in ("working_set_bytes", "private_bytes"):
                        raws = str(rr.get(col, "")).strip()
                        if raws != "":
                            iv = _strict_int(raws)
                            if iv is None or iv < 0:
                                werr.append(f"{rlabel}: invalid {col}={rr.get(col)!r}")
                elif rfields == base_cols:
                    for col in ("working_set_bytes", "private_bytes"):
                        raws = str(rr.get(col, "")).strip()
                        if raws != "":
                            fv = _finite_csv_value(rr, col, werr, rlabel, True, False)
                            if fv is not None and fv < 0:
                                werr.append(f"negative {col}")
            if strict and offs_list:
                if abs(offs_list[0]) > 1e-3:
                    werr.append("resources first offset is not 0")
                if seconds is not None and math.isfinite(seconds) and seconds > 0:
                    want_ms = seconds * 1000.0
                    tol_ms = max(10.0, seconds * 20.0)
                    if abs(offs_list[-1] - want_ms) > tol_ms:
                        werr.append(f"resources last offset {offs_list[-1]} does not cover window seconds {seconds}")
                    if seconds >= 1.0:
                        min_samples = max(2, int(math.floor(seconds / 0.5 * 0.8)))
                        if len(rrows) < min_samples:
                            werr.append(f"resources samples {len(rrows)} < coverage minimum {min_samples}")
                    gaps = [b - a for a, b in zip(offs_list, offs_list[1:])]
                    if gaps and max(gaps) > max(1250.0, seconds * 100.0):
                        werr.append("resources sample gap too large")
                for rk in ("managedStart", "managedEnd", "gc0", "gc1", "gc2"):
                    if rk not in w or w.get(rk) is None:
                        werr.append(f"missing strict resource report field {rk}")
                if managed_vals:
                    if _strict_int(w.get("managedStart")) != managed_vals[0]:
                        werr.append("report managedStart differs from resources CSV")
                    if _strict_int(w.get("managedEnd")) != managed_vals[-1]:
                        werr.append("report managedEnd differs from resources CSV")
                for gk in ("gc0", "gc1", "gc2"):
                    vals = gc_series[gk] if gk in gc_series else []
                    if vals and _strict_int(w.get(gk)) != vals[-1] - vals[0]:
                        werr.append(f"report {gk} differs from resources CSV delta")
        elif os.path.isfile(rpath):
            werr.append("unexpected resources.csv when resources disabled/not applicable")
        for e in werr:
            errors.append(f"window {name}: {e}")
    if cfg.get("windowNames"):
        expected_names = [x for x in str(cfg.get("windowNames")).split(",") if x]
        if extra_obs > 0:
            expected_names = expected_names + [f"long{int(math.floor(float(extra_obs) + 0.5))}"]
        if names and expected_names != names:
            errors.append(f"window names {names} != config {expected_names}")
    return windows


def _median(vals):
    s = sorted(vals)
    n = len(s)
    if not n:
        return float("nan")
    return s[n // 2] if n % 2 else (s[n // 2 - 1] + s[n // 2]) / 2.0


def _p95(vals):
    s = sorted(vals)
    return s[max(1, min(len(s), math.ceil(0.95 * len(s)))) - 1]


def _p99(vals):
    s = sorted(vals)
    return s[max(1, min(len(s), math.ceil(0.99 * len(s)))) - 1]


def _r7_action(supply_mode, clear_flag):
    if supply_mode == "all":
        return "supply+clear" if clear_flag else "supply-only"
    if supply_mode == "early":
        return "supply-early+clear" if clear_flag else "supply-early-only"
    if supply_mode == "delayed":
        return "supply-delayed+clear" if clear_flag else "supply-delayed-only"
    return "clear-only" if clear_flag else "traverse-only"


def _r7_hist(text, expected_active, errors, label, field):
    if not isinstance(text, str):
        errors.append(f"{label}: invalid {field}")
        return None
    parts = [x.strip() for x in text.split(",")]
    if len(parts) != 10:
        errors.append(f"{label}: {field} must have 10 buckets")
        return None
    vals = []
    for part in parts:
        v = _strict_int(part)
        if v is None or v < 0:
            errors.append(f"{label}: invalid {field} value {part!r}")
            return None
        vals.append(v)
    if expected_active is not None and sum(vals) != expected_active:
        errors.append(f"{label}: {field} sum {sum(vals)} != active {expected_active}")
    return vals


def _feed_validation(cfg, report, windows, identity, errors, strict, info):
    m = report.get("measurements") or {}
    feeds_obj = report.get("feedSummary")
    if not isinstance(feeds_obj, dict):
        errors.append("missing feedSummary")
        feeds = []
    else:
        feeds = feeds_obj.get("records")
        if not isinstance(feeds, list):
            errors.append("feedSummary records invalid")
            feeds = []
        if _parse_int(feeds_obj.get("count")) != len(feeds):
            errors.append("feedSummary count mismatch")
    info["feedCount"] = len(feeds)
    mode = cfg.get("feedMode") or "none"
    prime_feed = bool(cfg.get("primeFeed"))
    probe_version = str(info.get("probeVersion") or report.get("probeVersion") or "")
    r6 = probe_version == "perf115-probe-1.1.0-r6"
    r7 = probe_version in (R7_PROBE_VERSION, R8_PROBE_VERSION, R9_PROBE_VERSION, R10_PROBE_VERSION, R11_PROBE_VERSION)
    modern = r6 or r7
    clear_cfg = bool(cfg.get("feedClearDuringPause")) if (modern or "feedClearDuringPause" in cfg) else False
    stop_abs = _parse_int(cfg.get("feedStopTick")) if "feedStopTick" in cfg else None
    resume_abs = _parse_int(cfg.get("feedResumeTick")) if "feedResumeTick" in cfg else None
    split_abs = _parse_int(cfg.get("feedSplitTick")) if "feedSplitTick" in cfg else None
    if stop_abs is None:
        stop_abs = -1
    if resume_abs is None:
        resume_abs = -1
    if split_abs is None:
        split_abs = -1
    delayed_cfg = bool(cfg.get("feedDelayedResume")) if "feedDelayedResume" in cfg else False
    if modern:
        if "feedClearDuringPause" not in cfg or not isinstance(cfg.get("feedClearDuringPause"), bool):
            errors.append("feed config missing/invalid feedClearDuringPause")
        if _strict_int(cfg.get("feedStopTick")) is None or _strict_int(cfg.get("feedStopTick")) < -1:
            errors.append("feed config invalid feedStopTick")
        if _strict_int(cfg.get("feedResumeTick")) is None or _strict_int(cfg.get("feedResumeTick")) < -1:
            errors.append("feed config invalid feedResumeTick")
    if r7:
        if "feedSplitTick" not in cfg or _strict_int(cfg.get("feedSplitTick")) is None or _strict_int(cfg.get("feedSplitTick")) < -1:
            errors.append("feed config missing/invalid feedSplitTick")
        if "feedDelayedResume" not in cfg or not isinstance(cfg.get("feedDelayedResume"), bool):
            errors.append("feed config missing/invalid feedDelayedResume")
        if split_abs >= 0:
            if mode != "phases" or stop_abs < 0 or resume_abs < 0:
                errors.append("feed config feedSplitTick requires phases with stop/resume")
            elif split_abs <= resume_abs:
                errors.append("feed config feedSplitTick must be after feedResumeTick")
            interval_cfg = _parse_int(cfg.get("feedIntervalTicks"))
            rem_cfg = _parse_int(cfg.get("feedRemainder"))
            if interval_cfg and interval_cfg > 0 and rem_cfg is not None and split_abs % interval_cfg == rem_cfg:
                errors.append("feed config feedSplitTick coincides with feed cadence")
        if delayed_cfg and split_abs < 0:
            errors.append("feed config feedDelayedResume requires feedSplitTick")
    for i, fr in enumerate(feeds):
        if not isinstance(fr, dict):
            errors.append(f"feed record {i} not object")
            continue
        label = f"feed record {i}"
        tick = _parse_int(fr.get("tick"))
        if tick is None:
            errors.append(f"{label}: invalid tick")
            continue
        if tick < 0:
            errors.append(f"{label}: negative tick")
        for key in ("startOffsetMs", "endOffsetMs", "durationMs"):
            v = _parse_float(fr.get(key))
            if v is None or not math.isfinite(v):
                errors.append(f"{label}: invalid {key}")
        dur = _parse_float(fr.get("durationMs"))
        if dur is not None and dur < 0:
            errors.append(f"{label}: negative duration")
        for key in ("affected", "provided", "output", "active"):
            v = _parse_int(fr.get(key))
            if v is None:
                errors.append(f"{label}: invalid {key}")
            elif v < 0:
                errors.append(f"{label}: negative {key}")
        affected = _parse_int(fr.get("affected"))
        if affected is not None and affected <= 0:
            errors.append(f"{label}: affected <= 0")
        provided = _parse_int(fr.get("provided"))
        if provided is not None and provided < 0:
            errors.append(f"{label}: negative provided")
        active = _parse_int(fr.get("active"))
        if active is not None and affected is not None and active > affected:
            errors.append(f"{label}: active exceeds affected")
        if modern:
            if not isinstance(fr.get("supplyEnabled"), bool) or not isinstance(fr.get("clearEnabled"), bool):
                errors.append(f"{label}: invalid supplyEnabled/clearEnabled")
            supply_flag = fr.get("supplyEnabled")
            clear_flag = fr.get("clearEnabled")
            if r6:
                expected_action = ("supply+clear" if supply_flag and clear_flag else
                                   "supply-only" if supply_flag else
                                   "clear-only" if clear_flag else "none") if isinstance(supply_flag, bool) and isinstance(clear_flag, bool) else None
            else:
                supply_mode = fr.get("supplyMode")
                expected_action = _r7_action(supply_mode, clear_flag) if (
                    supply_mode in ("all", "early", "delayed", "none") and isinstance(clear_flag, bool)) else None
                if supply_mode not in ("all", "early", "delayed", "none"):
                    errors.append(f"{label}: invalid supplyMode {supply_mode!r}")
                if isinstance(supply_flag, bool) and supply_mode in ("all", "early", "delayed", "none"):
                    want_supply = supply_mode != "none"
                    if supply_flag != want_supply:
                        errors.append(f"{label}: supplyEnabled {supply_flag} inconsistent with supplyMode {supply_mode!r}")
            if expected_action is not None and fr.get("action") != expected_action:
                errors.append(f"{label}: action {fr.get('action')!r} != {expected_action!r}")
            r6_vals = {}
            for key in ("suppliedAssemblers", "suppliedChanged", "clearedAssemblers", "clearedNonZero"):
                v = _strict_int(fr.get(key))
                if v is None or v < 0:
                    errors.append(f"{label}: invalid {key}={fr.get(key)!r}")
                elif affected is not None and v > affected:
                    errors.append(f"{label}: {key} {v} exceeds affected {affected}")
                r6_vals[key] = v
            output = _parse_int(fr.get("output"))
            if r6:
                if supply_flag is False:
                    if (provided or 0) != 0 or (r6_vals.get("suppliedAssemblers") or 0) != 0 or (r6_vals.get("suppliedChanged") or 0) != 0:
                        errors.append(f"{label}: supply disabled but supplied counts non-zero")
                elif supply_flag is True and affected is not None and r6_vals.get("suppliedAssemblers") != affected:
                    errors.append(f"{label}: suppliedAssemblers {r6_vals.get('suppliedAssemblers')} != affected {affected}")
                if (r6_vals.get("suppliedChanged") or 0) > 0 and (provided or 0) <= 0:
                    errors.append(f"{label}: suppliedChanged without provided items")
                if (provided or 0) > 0 and (r6_vals.get("suppliedChanged") or 0) == 0:
                    errors.append(f"{label}: provided items without suppliedChanged assemblers")
                if provided is not None and r6_vals.get("suppliedChanged") is not None and provided < r6_vals["suppliedChanged"]:
                    errors.append(f"{label}: provided {provided} < suppliedChanged {r6_vals['suppliedChanged']}")
                if clear_flag is False:
                    if (output or 0) != 0 or (r6_vals.get("clearedAssemblers") or 0) != 0 or (r6_vals.get("clearedNonZero") or 0) != 0:
                        errors.append(f"{label}: clear disabled but cleared counts non-zero")
                elif clear_flag is True and affected is not None and r6_vals.get("clearedAssemblers") != affected:
                    errors.append(f"{label}: clearedAssemblers {r6_vals.get('clearedAssemblers')} != affected {affected}")
                if (r6_vals.get("clearedNonZero") or 0) > 0 and (output or 0) <= 0:
                    errors.append(f"{label}: clearedNonZero without output items")
                if (output or 0) > 0 and (r6_vals.get("clearedNonZero") or 0) == 0:
                    errors.append(f"{label}: output items without clearedNonZero assemblers")
                if output is not None and r6_vals.get("clearedNonZero") is not None and output < r6_vals["clearedNonZero"]:
                    errors.append(f"{label}: output {output} < clearedNonZero {r6_vals['clearedNonZero']}")
            else:
                # Revision-7 group split, supply modes, stock conservation and histograms.
                int_fields = ("earlyAffected", "delayedAffected", "earlyActive", "delayedActive",
                              "earlySuppliedAssemblers", "delayedSuppliedAssemblers",
                              "earlyClearedAssemblers", "delayedClearedAssemblers",
                              "earlyProvided", "delayedProvided", "earlyOutput", "delayedOutput",
                              "earlyCycles", "delayedCycles", "earlyServed", "delayedServed",
                              "earlyProducedStock", "delayedProducedStock",
                              "earlyNeedsStock", "delayedNeedsStock")
                rv = {}
                for key in int_fields:
                    v = _strict_int(fr.get(key))
                    if v is None or v < 0:
                        errors.append(f"{label}: invalid {key}={fr.get(key)!r}")
                    rv[key] = v
                ea, da = rv.get("earlyAffected"), rv.get("delayedAffected")
                if affected is not None and ea is not None and da is not None:
                    if ea + da != affected:
                        errors.append(f"{label}: earlyAffected+delayedAffected {ea+da} != affected {affected}")
                    if ea <= 0 or da <= 0:
                        errors.append(f"{label}: split groups must both be non-empty")
                    elif abs(ea - da) * 50 > affected + 50:
                        errors.append(f"{label}: split groups not approximately half ({ea}/{da} of {affected})")
                eact, dact = rv.get("earlyActive"), rv.get("delayedActive")
                if active is not None and eact is not None and dact is not None:
                    if eact + dact != active:
                        errors.append(f"{label}: earlyActive+delayedActive {eact+dact} != active {active}")
                    if ea is not None and eact > ea:
                        errors.append(f"{label}: earlyActive exceeds earlyAffected")
                    if da is not None and dact > da:
                        errors.append(f"{label}: delayedActive exceeds delayedAffected")
                esup, dsup = rv.get("earlySuppliedAssemblers"), rv.get("delayedSuppliedAssemblers")
                ecl, dcl = rv.get("earlyClearedAssemblers"), rv.get("delayedClearedAssemblers")
                eprov, dprov = rv.get("earlyProvided"), rv.get("delayedProvided")
                eout, dout = rv.get("earlyOutput"), rv.get("delayedOutput")
                if None not in (esup, dsup, r6_vals.get("suppliedAssemblers")) and esup + dsup != r6_vals["suppliedAssemblers"]:
                    errors.append(f"{label}: group supplied sum {esup+dsup} != suppliedAssemblers {r6_vals['suppliedAssemblers']}")
                if None not in (ecl, dcl, r6_vals.get("clearedAssemblers")) and ecl + dcl != r6_vals["clearedAssemblers"]:
                    errors.append(f"{label}: group cleared sum {ecl+dcl} != clearedAssemblers {r6_vals['clearedAssemblers']}")
                if None not in (eprov, dprov) and provided is not None and eprov + dprov != provided:
                    errors.append(f"{label}: group provided sum {eprov+dprov} != provided {provided}")
                if None not in (eout, dout) and output is not None and eout + dout != output:
                    errors.append(f"{label}: group output sum {eout+dout} != output {output}")
                sm = fr.get("supplyMode")
                if None not in (ea, da, esup, dsup):
                    want_early = ea if sm in ("all", "early") else 0
                    want_delayed = da if sm in ("all", "delayed") else 0
                    if esup != want_early or dsup != want_delayed:
                        errors.append(f"{label}: group supplied ({esup},{dsup}) != expected ({want_early},{want_delayed}) for supplyMode {sm!r}")
                if sm == "early" and dprov not in (None, 0):
                    errors.append(f"{label}: delayedProvided non-zero in early supply")
                if sm == "delayed" and eprov not in (None, 0):
                    errors.append(f"{label}: earlyProvided non-zero in delayed supply")
                if sm == "none" and (provided or 0) != 0:
                    errors.append(f"{label}: supplyMode none but provided non-zero")
                if r6_vals.get("suppliedAssemblers") is not None:
                    if supply_flag is False and (r6_vals["suppliedAssemblers"] != 0 or r6_vals.get("suppliedChanged") != 0 or (provided or 0) != 0):
                        errors.append(f"{label}: supply disabled but supplied counts non-zero")
                    if supply_flag is True and r6_vals["suppliedAssemblers"] == 0:
                        errors.append(f"{label}: supply enabled but suppliedAssemblers zero")
                if (r6_vals.get("suppliedChanged") or 0) > (r6_vals.get("suppliedAssemblers") if r6_vals.get("suppliedAssemblers") is not None else 10**18):
                    errors.append(f"{label}: suppliedChanged exceeds suppliedAssemblers")
                if (r6_vals.get("suppliedChanged") or 0) > 0 and (provided or 0) <= 0:
                    errors.append(f"{label}: suppliedChanged without provided items")
                if (provided or 0) > 0 and (r6_vals.get("suppliedChanged") or 0) == 0:
                    errors.append(f"{label}: provided items without suppliedChanged assemblers")
                if provided is not None and r6_vals.get("suppliedChanged") is not None and provided < r6_vals["suppliedChanged"]:
                    errors.append(f"{label}: provided {provided} < suppliedChanged {r6_vals['suppliedChanged']}")
                if provided is not None and r6_vals.get("suppliedAssemblers") is not None and provided > 8 * r6_vals["suppliedAssemblers"]:
                    errors.append(f"{label}: provided {provided} > 8*suppliedAssemblers")
                for grp, sup, prov in (("early", esup, eprov), ("delayed", dsup, dprov)):
                    if sup is not None and prov is not None and prov > 8 * sup:
                        errors.append(f"{label}: {grp} provided {prov} > 8*supplied {sup}")
                if clear_flag is True:
                    if None not in (ea, da, ecl, dcl) and (ecl != ea or dcl != da):
                        errors.append(f"{label}: clear enabled group cleared ({ecl},{dcl}) != affected ({ea},{da})")
                    if r6_vals.get("clearedAssemblers") not in (None, affected):
                        errors.append(f"{label}: clearedAssemblers {r6_vals.get('clearedAssemblers')} != affected {affected}")
                    ep, dp = rv.get("earlyProducedStock"), rv.get("delayedProducedStock")
                    if ep is not None and eout is not None and eout != ep:
                        errors.append(f"{label}: earlyOutput {eout} != earlyProducedStock {ep}")
                    if dp is not None and dout is not None and dout != dp:
                        errors.append(f"{label}: delayedOutput {dout} != delayedProducedStock {dp}")
                    if None not in (ep, dp) and output is not None and output != ep + dp:
                        errors.append(f"{label}: output {output} != producedStock sum {ep+dp}")
                else:
                    if (output or 0) != 0 or (eout or 0) != 0 or (dout or 0) != 0:
                        errors.append(f"{label}: clear disabled but output non-zero")
                    if r6_vals.get("clearedAssemblers") not in (None, 0) or r6_vals.get("clearedNonZero") not in (None, 0):
                        errors.append(f"{label}: clear disabled but cleared counts non-zero")
                if (r6_vals.get("clearedNonZero") or 0) > 0 and (output or 0) <= 0:
                    errors.append(f"{label}: clearedNonZero without output items")
                if (output or 0) > 0 and (r6_vals.get("clearedNonZero") or 0) == 0:
                    errors.append(f"{label}: output items without clearedNonZero assemblers")
                if output is not None and r6_vals.get("clearedNonZero") is not None and output < r6_vals["clearedNonZero"]:
                    errors.append(f"{label}: output {output} < clearedNonZero {r6_vals['clearedNonZero']}")
                for grp, aff, srv in (("early", ea, rv.get("earlyServed")), ("delayed", da, rv.get("delayedServed"))):
                    if aff is not None and srv is not None and srv > 8 * aff:
                        errors.append(f"{label}: {grp} served stock {srv} > 8*affected {aff}")
                eh_text, dh_text = fr.get("earlyProgressHistogram"), fr.get("delayedProgressHistogram")
                split_stats_cfg = split_abs >= 0 or delayed_cfg
                hist_needed = report.get("mode") == "M2" and split_stats_cfg
                if hist_needed:
                    _r7_hist(eh_text, eact, errors, label, "earlyProgressHistogram")
                    _r7_hist(dh_text, dact, errors, label, "delayedProgressHistogram")
                else:
                    if eh_text != "" or dh_text != "":
                        errors.append(f"{label}: M1/non-split progress histogram must be empty")
        # expected controlled count for S2
        if report.get("scenario") == "S2":
            s2 = m.get("s2Ready") or {}
            svc = _parse_int(s2.get("serviced"))
            if svc is not None and affected is not None and affected != svc:
                errors.append(f"{label}: affected {affected} != S2 serviced {svc}")
        # r4 prime/tick separation
        if strict:
            for k in ("readyTick", "plannedTick", "actualTick"):
                if _parse_int(fr.get(k)) is None:
                    errors.append(f"{label}: missing {k}")
            for k in ("startOffsetMs", "endOffsetMs", "durationMs", "phase", "provided", "output", "active"):
                if fr.get(k) is None:
                    errors.append(f"{label}: missing {k}")
            if modern:
                for k in ("action", "supplyEnabled", "clearEnabled", "suppliedAssemblers",
                          "suppliedChanged", "clearedAssemblers", "clearedNonZero"):
                    if k not in fr or fr.get(k) is None:
                        errors.append(f"{label}: missing r6 field {k}")
            if r7:
                for k in ("supplyMode", "earlyAffected", "delayedAffected", "earlyActive", "delayedActive",
                          "earlySuppliedAssemblers", "delayedSuppliedAssemblers",
                          "earlyClearedAssemblers", "delayedClearedAssemblers",
                          "earlyProvided", "delayedProvided", "earlyOutput", "delayedOutput",
                          "earlyCycles", "delayedCycles", "earlyServed", "delayedServed",
                          "earlyProducedStock", "delayedProducedStock",
                          "earlyNeedsStock", "delayedNeedsStock",
                          "earlyProgressHistogram", "delayedProgressHistogram"):
                    if k not in fr or fr.get(k) is None:
                        errors.append(f"{label}: missing r7 field {k}")
            related = _parse_int(fr.get("readyTick"))
            planned = _parse_int(fr.get("plannedTick"))
            actual = _parse_int(fr.get("actualTick"))
            if fr.get("phase") == "prime":
                if planned != related:
                    errors.append(f"{label}: prime plannedTick != readyTick")
                if actual is None or related is None or actual < related or actual > related + 30:
                    errors.append(f"{label}: prime actualTick out of range")
                if actual != tick:
                    errors.append(f"{label}: prime tick != actualTick")
                if modern and (fr.get("action") != "supply+clear" or fr.get("supplyEnabled") is not True or fr.get("clearEnabled") is not True):
                    errors.append(f"{label}: prime must supply+clear")
                if r7 and fr.get("supplyMode") != "all":
                    errors.append(f"{label}: prime supplyMode must be all")
            elif planned is not None and actual is not None:
                if planned != tick or actual != tick:
                    errors.append(f"{label}: scheduled feed tick/actual/planned mismatch")
                if related is not None and actual <= related:
                    errors.append(f"{label}: scheduled feed not after readyTick")
    ready_tick = _parse_int(m.get("readyTick"))
    # strict requires observation bounds; legacy derives from prime/relative scan
    obs_end = _parse_int(m.get("feedObservationEndTick"))
    if strict:
        if ready_tick is None:
            errors.append("missing measurements.readyTick")
        if obs_end is None:
            errors.append("missing measurements.feedObservationEndTick")
    if ready_tick is None:
        prime = next((fr for fr in feeds if isinstance(fr, dict) and fr.get("phase") == "prime"), None)
        if prime is not None:
            ready_tick = _parse_int(prime.get("tick"))
        elif cfg.get("checkPlan") == "relative7" and report.get("checkpointScans"):
            scans = report.get("checkpointScans") or []
            first = _parse_int(scans[0].get("tick")) if scans else None
            if first is not None:
                ready_tick = first - int(cfg.get("checkIntervalTicks", 600))
    if windows:
        ends = [_parse_int(w.get("endTick")) for w in windows]
        ends = [e for e in ends if e is not None]
        if ends and (obs_end is None or not strict):
            obs_end = max(ends)
    if not strict:
        ft = [t for t in (_parse_int(fr.get("tick")) for fr in feeds if isinstance(fr, dict)) if t is not None]
        if ft and (obs_end is None or max(ft) > obs_end):
            obs_end = max(ft)
    expected = []
    if mode == "none":
        if feeds:
            errors.append("feed records present although feedMode none")
    elif mode in ("interval", "phases"):
        if prime_feed:
            expected.append(("prime", ready_tick, True, True, "all" if r7 else None))
        if ready_tick is not None and obs_end is not None:
            interval = int(cfg.get("feedIntervalTicks", 160))
            rem = int(cfg.get("feedRemainder", 0))
            stop = int(cfg.get("feedStopAfterReadyTicks", -1))
            resume = int(cfg.get("feedResumeAfterReadyTicks", -1))
            if interval > 0:
                for t in range(max(0, ready_tick + 1), max(ready_tick, obs_end) + 1):
                    cadence = (t % interval == rem)
                    if mode == "interval":
                        in_pause = False
                    else:
                        if stop_abs >= 0:
                            in_pause = t >= stop_abs and (resume_abs < 0 or t < resume_abs)
                        else:
                            rel = t - ready_tick
                            in_pause = stop >= 0 and rel >= stop and (resume < 0 or rel < resume)
                    if r7:
                        feed_enabled = cadence and not in_pause
                        clear_enabled = cadence if clear_cfg else feed_enabled
                        split_due = mode == "phases" and split_abs >= 0 and t == split_abs and t >= ready_tick
                        if split_due:
                            sm = "delayed" if delayed_cfg else "none"
                            se = sm != "none"
                            expected.append((None, t, se, False, sm))
                            continue
                        if not feed_enabled and not clear_enabled:
                            continue
                        sm = "none"
                        if feed_enabled:
                            if delayed_cfg and resume_abs >= 0 and t == resume_abs:
                                sm = "early"
                            else:
                                sm = "all"
                        expected.append((None, t, sm != "none", clear_enabled, sm))
                    else:
                        if not cadence:
                            continue
                        if in_pause and not clear_cfg:
                            continue
                        expected.append((None, t, not in_pause, True, None))
    if mode != "none":
        prime_feeds = [fr for fr in feeds if isinstance(fr, dict) and fr.get("phase") == "prime"]
        if prime_feed and len(prime_feeds) != 1:
            errors.append("planned prime feed missing/duplicated")
        if not prime_feed and prime_feeds:
            errors.append("unexpected prime feed record")
        if prime_feeds and isinstance(feeds[0], dict) and feeds[0].get("phase") != "prime":
            errors.append("prime feed is not first feed record")
        if not feeds or sum(_parse_int(fr.get("provided")) or 0 for fr in feeds) <= 0:
            errors.append("feed plan has no records/provided")
        if strict or expected:
            got = []
            for fr in feeds:
                if not isinstance(fr, dict):
                    continue
                got.append((_parse_int(fr.get("tick")), fr.get("phase")))
            exp_norm = []
            for phase, t, supply, clear, sm in expected:
                if phase == "prime":
                    continue
                if phase is None:
                    wname = _expected_window_label(t, windows)
                    phase = _window_phase_name(wname) if wname else "outside"
                exp_norm.append((t, phase, supply, clear, sm))
            got_sched = []
            for gt, gp in got:
                if gp == "prime":
                    continue
                got_sched.append((gt, gp))
            if strict or ready_tick is not None:
                if [t for t, _, _, _, _ in exp_norm] != [gt for gt, _ in got_sched]:
                    missing = sorted(set(t for t, _, _, _, _ in exp_norm) - set(gt for gt, _ in got_sched))
                    extra = sorted(set(gt for gt, _ in got_sched) - set(t for t, _, _, _, _ in exp_norm))
                    errors.append(f"feed tick sequence mismatch missing={missing[:6]} extra={extra[:6]}")
                else:
                    sched_records = [fr for fr in feeds if isinstance(fr, dict) and fr.get("phase") != "prime"]
                    for (gt, gp), (et, ep, es, ec, esm), fr in zip(got_sched, exp_norm, sched_records):
                        if gp != ep:
                            errors.append(f"feed tick {gt} phase {gp!r} != {ep!r}")
                        if modern and isinstance(fr.get("supplyEnabled"), bool) and isinstance(fr.get("clearEnabled"), bool):
                            if fr.get("supplyEnabled") != es or fr.get("clearEnabled") != ec:
                                errors.append(f"feed tick {gt} action flags supply={fr.get('supplyEnabled')} clear={fr.get('clearEnabled')} != expected supply={es} clear={ec}")
                            if r7:
                                if fr.get("supplyMode") != esm:
                                    errors.append(f"feed tick {gt} supplyMode {fr.get('supplyMode')!r} != expected {esm!r}")
                                want_action = _r7_action(esm, ec)
                                if fr.get("action") != want_action:
                                    errors.append(f"feed tick {gt} action {fr.get('action')!r} != expected {want_action!r}")
                        elif modern and (es, ec) != (True, True):
                            errors.append(f"feed tick {gt} expected paused clear-only schedule but flags missing")
            # scheduled modulo rule legacy check
            for fr in feeds:
                if not isinstance(fr, dict) or fr.get("phase") == "prime":
                    continue
                t = _parse_int(fr.get("tick"))
                if r7 and split_abs >= 0 and t == split_abs:
                    continue
                if t is not None and t % int(cfg.get("feedIntervalTicks", 160)) != int(cfg.get("feedRemainder", 0)):
                    errors.append(f"feed at tick {t} does not match schedule modulo")
        # window feed event counts/ms
        for w in windows:
            st, en = _parse_int(w.get("startTick")), _parse_int(w.get("endTick"))
            if st is None or en is None:
                continue
            inwin = [fr for fr in feeds if isinstance(fr, dict) and fr.get("phase") != "prime"
                     and _parse_int(fr.get("tick")) is not None and st < _parse_int(fr.get("tick")) <= en]
            if w.get("feedEvents") is not None and _parse_int(w.get("feedEvents")) != len(inwin):
                errors.append(f"window {w.get('name')}: feedEvents {w.get('feedEvents')} != feed records {len(inwin)}")
            if w.get("feedMs") is not None:
                fm = _parse_float(w.get("feedMs"))
                sm = sum(_parse_float(fr.get("durationMs")) or 0.0 for fr in inwin)
                if fm is None or abs(fm - sm) > 0.05:
                    errors.append(f"window {w.get('name')}: feedMs {fm} != sum {sm}")

CK_REPORT_FIELD = {
    "tick": "tick", "phase": "phase", "kind": "kind", "index": "index", "planet_id": "planetId",
    "entities": "entities", "assemblers": "assemblers", "active": "active", "belts": "belts",
    "inserters": "inserters", "stations": "stations", "ships_in_transit": "shipsInTransit",
    "storage_boxes": "storageBoxes", "recipes": "recipes", "cycles": "cycles", "time_sum": "timeSum",
    "extra_time_sum": "extraTimeSum", "served_sum": "servedSum", "produced_sum": "producedSum",
    "needs_sum": "needsSum", "power_required": "powerRequired",
    "power_energy_required": "powerEnergyRequired", "power_energy_served": "powerEnergyServed",
    "power_energy_capacity": "powerEnergyCapacity", "power_energy_stored": "powerEnergyStored",
    "station_energy": "stationEnergy", "station_storage": "stationStorage", "box_storage": "boxStorage",
    "product_register": "productRegister", "consume_register": "consumeRegister",
    "fingerprint": "fingerprint", "tickcheck_fingerprint": "tickCheckFingerprint", "scan_id": "scanId",
    "box_slots": "boxSlots", "assembler_buffers": "assemblerBuffers",
    "power_required_w": "powerRequiredW", "power_energy_required_w": "powerEnergyRequiredW",
    "power_energy_served_w": "powerEnergyServedW", "power_energy_capacity_w": "powerEnergyCapacityW",
    "box_capacity": "boxCapacity", "box_used_slots": "boxUsedSlots", "box_free_slots": "boxFreeSlots",
    "box_slot_detail": "boxSlotDetail", "station_capacity": "stationCapacity",
    "station_used_slots": "stationUsedSlots", "station_free_slots": "stationFreeSlots",
    "station_slot_detail": "stationSlotDetail", "station_in_transit_items": "stationInTransitItems",
    "assembler_buffers_by_recipe": "assemblerBuffersByRecipe", "belt_items": "beltItems",
    "inserter_items": "inserterItems", "structure_fingerprint": "structureFingerprint",
    "connections_fingerprint": "connectionsFingerprint", "station_demand": "stationDemand",
    "station_supply": "stationSupply", "inventory_notes": "inventoryNotes",
    "scan_ms": "scanMs",
}


CK_STRICT_INT_COLS = {
    "tick", "index", "planet_id", "entities", "assemblers", "active", "belts", "inserters",
    "stations", "ships_in_transit", "storage_boxes", "cycles", "time_sum", "extra_time_sum",
    "served_sum", "produced_sum", "needs_sum", "power_required", "power_energy_required",
    "power_energy_served", "power_energy_capacity", "power_energy_stored", "station_energy",
    "scan_id", "box_slots", "box_capacity", "box_used_slots", "box_free_slots",
    "station_capacity", "station_used_slots", "station_free_slots", "tickcheck_fingerprint",
    "power_required_w", "power_energy_required_w", "power_energy_served_w",
    "power_energy_capacity_w",
}


def _values_equal(a, b):
    if a is None and b is None:
        return True
    # Preserve exact 64-bit integer / fingerprint comparisons instead of widening to float.
    ia, ib = _strict_int(a), _strict_int(b)
    if ia is not None and ib is not None:
        return ia == ib
    if isinstance(a, (int, float)) and isinstance(b, (int, float)) and not isinstance(a, bool) and not isinstance(b, bool):
        if isinstance(a, int) or isinstance(b, int):
            return a == b
    fa, fb = _parse_float(a), _parse_float(b)
    if fa is not None and fb is not None and math.isfinite(fa) and math.isfinite(fb):
        return abs(fa - fb) <= 1e-9
    return str("" if a is None else a).strip() == str("" if b is None else b).strip()


def _parse_int_array(text):
    s = str(text or "").strip()
    if not s:
        return []
    out = []
    for part in s.split(","):
        v = _strict_int(part.strip())
        if v is None or v < 0:
            return None
        out.append(v)
    return out


def _parse_count_pairs(text, errors, label, allow_empty=True):
    s = str(text or "").strip()
    if not s:
        if not allow_empty:
            errors.append(f"{label}: empty item map")
        return {}
    out = {}
    for part in s.split(";"):
        part = part.strip()
        if ":" not in part:
            errors.append(f"{label}: invalid item pair {part!r}")
            return None
        k, v = part.split(":", 1)
        ki, vi = _parse_int(k), _parse_int(v)
        if ki is None or ki <= 0 or vi is None or vi < 0:
            errors.append(f"{label}: invalid item pair {part!r}")
            return None
        if ki in out:
            errors.append(f"{label}: duplicate item {ki}")
            return None
        out[ki] = vi
    return out


def _parse_recipe_map(text, errors, label):
    pairs = _parse_count_pairs(text, errors, label, allow_empty=True)
    if pairs is None:
        return None
    return pairs


def _fmt_count_pairs(mapping):
    return ";".join(f"{k}:{mapping[k]}" for k in sorted(mapping))


def _parse_slot_detail(text, kind, errors, label):
    s = str(text or "").strip()
    if not s:
        return []
    want = 5 if kind == "box" else 7
    out = []
    seen = set()
    for part in s.split(";"):
        fields = part.split(":")
        if len(fields) != want:
            errors.append(f"{label}: invalid {kind}_slot_detail token {part!r}")
            return None
        vals = [_strict_int(f) for f in fields]
        if any(v is None for v in vals):
            errors.append(f"{label}: non-integer {kind}_slot_detail token {part!r}")
            return None
        if any(v < 0 for v in vals):
            errors.append(f"{label}: negative {kind}_slot_detail value in {part!r}")
            return None
        oid, slot, item, count = vals[0], vals[1], vals[2], vals[3]
        if oid <= 0:
            errors.append(f"{label}: non-positive {kind}_slot_detail object id in {part!r}")
            return None
        if (oid, slot) in seen:
            errors.append(f"{label}: duplicate {kind}_slot_detail slot {oid}:{slot}")
            return None
        seen.add((oid, slot))
        if count > 0 and item <= 0:
            errors.append(f"{label}: positive count without item in {part!r}")
            return None
        if item == 0 and count != 0:
            errors.append(f"{label}: itemless slot with count in {part!r}")
            return None
        out.append(tuple(vals))
    return out


def _parse_buffer_triplet(text, errors, label):
    parts = str(text or "").split(";")
    if len(parts) != 3:
        errors.append(f"{label}: assembler_buffers must have 3 semicolon groups")
        return None
    out = []
    for g in parts:
        toks = g.split(",") if g != "" else []
        vals = [_strict_int(t) for t in toks]
        if any(v is None or v < 0 for v in vals):
            errors.append(f"{label}: invalid assembler_buffers group {g!r}")
            return None
        out.append(vals)
    return out


def _parse_buffers_by_recipe(text, errors, label):
    s = str(text or "").strip()
    if not s:
        return {}
    out = {}
    for part in s.split("|"):
        fields = part.split(":")
        if len(fields) != 5:
            errors.append(f"{label}: invalid assembler_buffers_by_recipe entry {part!r}")
            return None
        rid, n = _strict_int(fields[0]), _strict_int(fields[1])
        if rid is None or n is None or rid <= 0 or n < 0:
            errors.append(f"{label}: invalid assembler_buffers_by_recipe id/count in {part!r}")
            return None
        groups = []
        for g in fields[2:]:
            vals = [_strict_int(t) for t in g.split(",")] if g != "" else []
            if any(v is None or v < 0 for v in vals):
                errors.append(f"{label}: invalid assembler_buffers_by_recipe array in {part!r}")
                return None
            groups.append(vals)
        if rid in out:
            errors.append(f"{label}: duplicate assembler_buffers_by_recipe recipe {rid}")
            return None
        out[rid] = (n, groups)
    return out


def _validate_inventory(getv, errors, label, require_strict=True):
    """Validate slot accounting, slot detail and slot maps for one checkpoint/saved row."""
    def gi(key):
        v = getv(key)
        if require_strict:
            return _strict_int(v)
        return _parse_int(v)
    box_slots, box_cap = gi("box_slots"), gi("box_capacity")
    box_used, box_free = gi("box_used_slots"), gi("box_free_slots")
    st_cap, st_used, st_free = gi("station_capacity"), gi("station_used_slots"), gi("station_free_slots")
    for nm, val in (("box_slots", box_slots), ("box_capacity", box_cap),
                    ("box_used_slots", box_used), ("box_free_slots", box_free),
                    ("station_capacity", st_cap), ("station_used_slots", st_used),
                    ("station_free_slots", st_free)):
        if val is None or val < 0:
            errors.append(f"{label}: invalid/negative {nm}")
    box_entries = _parse_slot_detail(getv("box_slot_detail"), "box", errors, label)
    st_entries = _parse_slot_detail(getv("station_slot_detail"), "station", errors, label)
    if box_entries is not None:
        if len(box_entries) != box_slots:
            errors.append(f"{label}: box_slot_detail tokens {len(box_entries)} != box_slots {box_slots}")
        if box_cap is not None and box_slots != box_cap:
            errors.append(f"{label}: box_slots {box_slots} != box_capacity {box_cap}")
        calc_used = sum(1 for t in box_entries if t[2] > 0 and t[3] > 0)
        calc_free = len(box_entries) - calc_used
        if box_used != calc_used or box_free != calc_free:
            errors.append(f"{label}: box slot counts {box_used}+{box_free} != detail {calc_used}+{calc_free}")
        box_map = {}
        for t in box_entries:
            if t[2] > 0 and t[3] > 0:
                box_map[t[2]] = box_map.get(t[2], 0) + t[3]
        if str(getv("box_storage") or "") != _fmt_count_pairs(box_map):
            errors.append(f"{label}: box_storage differs from box_slot_detail")
    if st_entries is not None:
        if len(st_entries) != st_cap:
            errors.append(f"{label}: station_slot_detail tokens {len(st_entries)} != station_capacity {st_cap}")
        calc_used = sum(1 for t in st_entries if t[2] > 0 and t[3] > 0)
        calc_free = len(st_entries) - calc_used
        if st_used != calc_used or st_free != calc_free:
            errors.append(f"{label}: station slot counts {st_used}+{st_free} != detail {calc_used}+{calc_free}")
        combined = {}
        if box_entries is not None:
            for t in box_entries:
                if t[2] > 0 and t[3] > 0:
                    combined[t[2]] = combined.get(t[2], 0) + t[3]
        for t in st_entries:
            if t[2] > 0 and t[3] > 0:
                combined[t[2]] = combined.get(t[2], 0) + t[3]
        if str(getv("station_storage") or "") != _fmt_count_pairs(combined):
            errors.append(f"{label}: station_storage differs from box+station slot detail")
        detail_index = {(t[0], t[1]): t for t in st_entries}
        seen_orders = set()
        for kind, key in (("demand", "station_demand"), ("supply", "station_supply")):
            sval = str(getv(key) or "").strip()
            if not sval:
                continue
            for part in sval.split(";"):
                fields = part.split(":")
                if len(fields) != 8:
                    errors.append(f"{label} {key}: invalid station order pair {part!r}")
                    continue
                vals = [_strict_int(x) for x in fields]
                if any(v is None or v < 0 for v in vals):
                    errors.append(f"{label} {key}: non-integer/negative value in {part!r}")
                    continue
                sid, slot, item, local_ord, remote_ord, keep, ll, rl = vals
                if sid <= 0 or slot < 0 or item <= 0:
                    errors.append(f"{label} {key}: invalid station/item id in {part!r}")
                    continue
                ent = detail_index.get((sid, slot))
                if ent is None:
                    errors.append(f"{label} {key}: unknown station slot {sid}:{slot}")
                elif ent[2] != item or ent[5] != ll or ent[6] != rl:
                    errors.append(f"{label} {key}: station slot/item/logic mismatch for {sid}:{slot}")
                if kind == "demand":
                    if local_ord <= 0:
                        errors.append(f"{label} {key}: demand requires local order > 0")
                else:
                    if local_ord != 0 or (remote_ord <= 0 and keep <= 0):
                        errors.append(f"{label} {key}: supply requires local=0 and remote/keep > 0")
                if (kind, sid, slot) in seen_orders:
                    errors.append(f"{label} {key}: duplicate station order slot {sid}:{slot}")
                seen_orders.add((kind, sid, slot))


def _aggregate_component_buffers(recs):
    s8, p8, n8 = [0] * 8, [0] * 8, [0] * 8
    per = {}
    for rec in recs:
        pr = per.setdefault(rec["rid"], {"n": 0, "s": [0] * 8, "p": [0] * 8, "ne": [0] * 8})
        pr["n"] += 1
        for key, arrk in (("s", "served_all"), ("p", "produced_all"), ("ne", "needs_all")):
            vals = rec[arrk]
            for k, v in enumerate(vals[:8]):
                pr[key][k] += v
        for k, v in enumerate(rec["served_all"][:8]):
            s8[k] += v
        for k, v in enumerate(rec["produced_all"][:8]):
            p8[k] += v
        for k, v in enumerate(rec["needs_all"][:8]):
            n8[k] += v
    buf = ";".join([",".join(map(str, s8)), ",".join(map(str, p8)), ",".join(map(str, n8))])
    parts = []
    for rr in sorted(per):
        q = per[rr]
        parts.append(f"{rr}:{q['n']}:" + ",".join(map(str, q["s"])) + ":" +
                     ",".join(map(str, q["p"])) + ":" + ",".join(map(str, q["ne"])))
    return buf, "|".join(parts)


def _tickcheck_fp(recs):
    h = 7
    for rec in sorted(recs, key=lambda r: r["aid"]):
        if rec["rid"] != 1:
            continue
        h = (h * 31 + rec["aid"] + rec["served0"] * 3 + rec["produced0"] * 7 +
             rec["time"] * 13 + rec["cycle_count"] * 17 + rec["needs0"] * 19 +
             (43 if rec["replicating"] else 0)) & ((1 << 64) - 1)
    return h - (1 << 64) if h >= (1 << 63) else h


ROW_REQUIRED_FIELDS = [
    "PlanetId", "Tick", "Index", "ScanId", "ScanMs", "Kind", "Phase", "Entities", "Assemblers",
    "Active", "Belts", "Inserters", "Stations", "ShipsInTransit", "StorageBoxes", "Recipes",
    "Cycles", "TimeSum", "ExtraTimeSum", "ServedSum", "ProducedSum", "NeedsSum", "PowerRequired",
    "PowerEnergyRequired", "PowerEnergyServed", "PowerEnergyCapacity", "PowerEnergyStored",
    "StationEnergy", "StationStorage", "BoxStorage", "ProductRegister", "ConsumeRegister",
    "Fingerprint", "TickCheckFingerprint", "BoxSlots", "AssemblerBuffers", "PowerRequiredW",
    "PowerEnergyRequiredW", "PowerEnergyServedW", "PowerEnergyCapacityW", "BoxCapacity",
    "BoxUsedSlots", "BoxFreeSlots", "BoxSlotDetail", "StationCapacity", "StationUsedSlots",
    "StationFreeSlots", "StationSlotDetail", "StationInTransitItems", "AssemblerBuffersByRecipe",
    "BeltItems", "InserterItems", "StructureFingerprint", "ConnectionsFingerprint",
    "ConnectionsEntityFp", "ConnectionsBeltFp", "ConnectionsInserterFp", "StationDemand",
    "StationSupply", "InventoryNotes",
]

ROW_INT_FIELDS = [
    "PlanetId", "Tick", "Index", "ScanId", "Entities", "Assemblers", "Active", "Belts",
    "Inserters", "Stations", "ShipsInTransit", "StorageBoxes", "Cycles", "TimeSum", "ExtraTimeSum",
    "ServedSum", "ProducedSum", "NeedsSum", "PowerRequired", "PowerEnergyRequired",
    "PowerEnergyServed", "PowerEnergyCapacity", "PowerEnergyStored", "StationEnergy", "BoxSlots",
    "PowerRequiredW", "PowerEnergyRequiredW", "PowerEnergyServedW", "PowerEnergyCapacityW",
    "BoxCapacity", "BoxUsedSlots", "BoxFreeSlots", "StationCapacity", "StationUsedSlots",
    "StationFreeSlots",
]

ROW_FP_FIELDS = ["Fingerprint", "StructureFingerprint", "ConnectionsFingerprint",
                 "ConnectionsEntityFp", "ConnectionsBeltFp", "ConnectionsInserterFp"]

ROW_HEX_RE = re.compile(r"[0-9a-f]{16}")


def _validate_transport_map(raw, count, tag, notes, errors, label):
    # In r9 the count refers to installed entities. A complete inventory can
    # legitimately contain no cargo. Only the exact empty string encodes {}.
    if not isinstance(raw, str) or raw != raw.strip():
        errors.append(f"{label}: missing or malformed inventory map")
        return
    details = notes.split(";")
    if any(x.startswith("belt_inserter_cargo=error") for x in details):
        errors.append(f"{label}: failed cargo scan")
        return
    skipped = any(x == tag+"=skipped" or x.startswith(tag+"=skipped:") for x in details)
    if skipped and raw:
        errors.append(f"{label}: skipped scan contains cargo")
    if not raw and count and count > 0 and not skipped:
        # ScanPlanet appends this pair after its cargo pass, including when
        # the sparse map is empty. Recognize only the known r9 completion form.
        if (details[-2:] != ["targetAcceptCapacity=not_exposed", "assemblerBufferItemLimits=not_exposed"]
                or any(x.startswith(tag+"=") for x in details)):
            errors.append(f"{label}: empty cargo map without completed scan or explicit skip")


def _validate_saved_row_schema(row, errors, label, expected_tick=None, allow_null_phase=False):
    if not isinstance(row, dict):
        errors.append(f"{label}: not an object")
        return None
    low = {str(k).lower(): v for k, v in row.items()}
    def gv(key):
        return low.get(key.lower())
    for f in ROW_REQUIRED_FIELDS:
        if f.lower() not in low:
            errors.append(f"{label}: missing field {f}")
    ints = {}
    for f in ROW_INT_FIELDS:
        raw = gv(f)
        v = _strict_int(raw)
        if v is None or v < 0:
            errors.append(f"{label}: invalid/negative {f}={raw!r}")
        ints[f] = v
    tcf = _strict_int(gv("TickCheckFingerprint"))
    if tcf is None:
        errors.append(f"{label}: invalid TickCheckFingerprint={gv('TickCheckFingerprint')!r}")
    if expected_tick is not None and ints.get("Tick") != expected_tick:
        errors.append(f"{label}: Tick {gv('Tick')!r} != expected saved tick {expected_tick}")
    pid = ints.get("PlanetId")
    if pid is None or pid <= 0:
        errors.append(f"{label}: invalid PlanetId")
    for f in ROW_FP_FIELDS:
        fv = str(gv(f) or "")
        if not ROW_HEX_RE.fullmatch(fv):
            errors.append(f"{label}: invalid {f}={gv(f)!r}")
    if not str(gv("Kind") or "").strip():
        errors.append(f"{label}: missing Kind")
    if not allow_null_phase and "phase" in low and not str(gv("Phase") or "").strip():
        errors.append(f"{label}: missing Phase")
    if not allow_null_phase and "phase" not in low:
        errors.append(f"{label}: missing field Phase")
    if ints.get("Assemblers") is not None and ints.get("Entities") is not None and ints["Assemblers"] > ints["Entities"]:
        errors.append(f"{label}: Assemblers > Entities")
    if ints.get("Active") is not None and ints.get("Assemblers") is not None and ints["Active"] > ints["Assemblers"]:
        errors.append(f"{label}: Active > Assemblers")
    recipes = _parse_recipe_map(gv("Recipes"), errors, f"{label} Recipes")
    if recipes is not None and ints.get("Assemblers") is not None and sum(recipes.values()) != ints["Assemblers"]:
        errors.append(f"{label}: Recipes sum != Assemblers")
    bufs = _parse_buffer_triplet(gv("AssemblerBuffers"), errors, label)
    if bufs is not None:
        if any(len(g) != 8 for g in bufs):
            errors.append(f"{label}: AssemblerBuffers groups must have 8 slots")
    byr = _parse_buffers_by_recipe(gv("AssemblerBuffersByRecipe"), errors, label)
    if byr is not None:
        if sum(v[0] for v in byr.values()) != ints.get("Assemblers"):
            errors.append(f"{label}: AssemblerBuffersByRecipe counts != Assemblers")
        for rid, (cnt, groups) in byr.items():
            if any(len(g) != 8 for g in groups):
                errors.append(f"{label}: AssemblerBuffersByRecipe recipe {rid} arrays must have 8 slots")
            if recipes is not None and rid not in recipes:
                errors.append(f"{label}: AssemblerBuffersByRecipe recipe {rid} missing from Recipes")
            if recipes is not None and rid in recipes and recipes[rid] != cnt:
                errors.append(f"{label}: AssemblerBuffersByRecipe count for recipe {rid} != Recipes")
    for rawk, wk in (("PowerRequired", "PowerRequiredW"),
                     ("PowerEnergyRequired", "PowerEnergyRequiredW"),
                     ("PowerEnergyServed", "PowerEnergyServedW"),
                     ("PowerEnergyCapacity", "PowerEnergyCapacityW")):
        rv, wv = ints.get(rawk), ints.get(wk)
        if rv is not None and wv is not None and wv != rv * 60:
            errors.append(f"{label}: {wk} != {rawk}*60")
    for f in ("ProductRegister", "ConsumeRegister", "StationInTransitItems", "BeltItems", "InserterItems"):
        _parse_count_pairs(gv(f), errors, f"{label} {f}")
    inv_map = {"box_slots": "BoxSlots", "box_capacity": "BoxCapacity",
               "box_used_slots": "BoxUsedSlots", "box_free_slots": "BoxFreeSlots",
               "station_capacity": "StationCapacity", "station_used_slots": "StationUsedSlots",
               "station_free_slots": "StationFreeSlots", "box_slot_detail": "BoxSlotDetail",
               "station_slot_detail": "StationSlotDetail", "box_storage": "BoxStorage",
               "station_storage": "StationStorage", "station_demand": "StationDemand",
               "station_supply": "StationSupply"}
    _validate_inventory(lambda k: gv(inv_map.get(k, k)), errors, label, require_strict=True)
    notes = str(gv("InventoryNotes") or "")
    if not notes.strip():
        errors.append(f"{label}: InventoryNotes empty")
    _validate_transport_map(gv("BeltItems"), ints.get("Belts"), "belt_cargo", notes, errors, label+" BeltItems")
    _validate_transport_map(gv("InserterItems"), ints.get("Inserters"), "inserter_holding", notes, errors, label+" InserterItems")
    return {"ints": ints, "tickCheckFingerprint": tcf, "recipes": recipes,
            "byRecipe": byr, "low": low}


def _checkpoint_plan_validation(cfg, report, run_dir, windows, errors, strict, info):
    m = report.get("measurements") or {}
    scans = report.get("checkpointScans") or []
    checkpoints = report.get("checkpoints") or []
    scans_path = os.path.join(run_dir, "m2-scans.csv")
    ck_path = os.path.join(run_dir, "m2-checkpoints.csv")
    comp_path = os.path.join(run_dir, "m2-components.csv")
    mode = report.get("mode")
    if mode != "M2":
        if scans or checkpoints or cfg.get("checkPlan") not in (None, "none") or cfg.get("componentDetail"):
            errors.append("M2 checkpoints configured/present outside M2")
        if os.path.isfile(scans_path) or os.path.isfile(ck_path) or os.path.isfile(comp_path):
            errors.append("M2 checkpoint artifacts present outside M2")
        return
    plan = cfg.get("checkPlan") or "none"
    srows = []
    if os.path.isfile(scans_path):
        sfields, srows = _read_csv(scans_path, errors, "m2-scans.csv")
        if sfields != ["scan_id", "tick", "phase", "kind", "window_name", "index", "scan_ms", "row_count"]:
            errors.append("m2-scans.csv columns mismatch")
    elif plan != "none" or scans:
        errors.append("missing m2-scans.csv for M2 run")
    if not isinstance(scans, list):
        errors.append("checkpointScans invalid")
        scans = []
    if not isinstance(checkpoints, list):
        errors.append("checkpoints invalid")
        checkpoints = []
    if len(srows) != len(scans):
        errors.append(f"m2-scans.csv rows {len(srows)} != report scans {len(scans)}")
    # compare report scans to CSV rows
    for i, sr in enumerate(scans):
        if i < len(srows):
            cr = srows[i]
            for key, col in (("scanId", "scan_id"), ("tick", "tick"), ("phase", "phase"), ("kind", "kind"),
                             ("windowName", "window_name"), ("index", "index"), ("rowCount", "row_count")):
                a = _parse_int(sr.get(key)) if key in ("scanId", "tick", "index", "rowCount") else sr.get(key)
                b = _parse_int(cr.get(col)) if col in ("scan_id", "tick", "index", "row_count") else cr.get(col)
                if a != b:
                    errors.append(f"scan {sr.get('scanId')} report/CSV mismatch {key}")
            if not _num_equal(sr.get("scanMs"), cr.get("scan_ms")) and abs((_parse_float(sr.get("scanMs")) or 0)-(_parse_float(cr.get("scan_ms")) or 0)) > 0.002:
                errors.append(f"scan {sr.get('scanId')} report/CSV scan_ms mismatch")
    # CSV numeric sanity
    for i, cr in enumerate(srows):
        for col in ("scan_id", "tick", "index", "row_count"):
            v = _parse_int(cr.get(col))
            if v is None or v < 0:
                errors.append(f"m2-scans.csv row {i}: invalid {col}")
        ms = _finite_csv_value(cr, "scan_ms", errors, f"m2-scans.csv row {i}", True, True)
        if ms is not None and ms < 0:
            errors.append("negative scan_ms")
    # expected scan ticks by logic tick plan
    ready_tick = _parse_int(m.get("readyTick"))
    interval = int(cfg.get("checkIntervalTicks", 120))
    if plan == "none":
        expected_ticks = []
    elif plan == "relative7":
        if ready_tick is None:
            # legacy derive from first scan
            if scans:
                ft = _parse_int(scans[0].get("tick"))
                if ft is not None:
                    ready_tick = ft - interval
            if ready_tick is None:
                errors.append("relative7 missing readyTick")
                expected_ticks = []
            else:
                expected_ticks = [ready_tick + interval * (k + 1) for k in range(7)]
        else:
            expected_ticks = [ready_tick + interval * (k + 1) for k in range(7)]
    elif plan == "s2-historical":
        start_t = int(cfg.get("checkStartTick", 10320))
        end_t = int(cfg.get("checkEndTick", 11040))
        expected_ticks = list(range(start_t, end_t + 1, interval)) if end_t >= start_t and interval > 0 else []
    else:
        expected_ticks = []
        errors.append(f"unsupported checkPlan {plan}")
    actual_ticks = [_parse_int(r.get("tick")) for r in srows]
    if plan != "none" or scans:
        if actual_ticks != expected_ticks:
            errors.append(f"checkpoint scan ticks {actual_ticks[:10]} != planned {expected_ticks[:10]} (counts {len(actual_ticks)}/{len(expected_ticks)})")
        if plan == "relative7":
            warm = sum(1 for r in srows if r.get("window_name") == "outside" or r.get("phase") == "warmup")
            # warmup is optional only if window0 starts before first scan; windows determine expected below
    # scan ordering/labels
    seen_ids = set()
    by_sid = defaultdict(list)
    for i, sr in enumerate(srows):
        sid = _parse_int(sr.get("scan_id"))
        if sid is None:
            errors.append(f"m2-scans.csv row {i}: bad scan_id")
            continue
        if sid in seen_ids:
            errors.append(f"duplicate scan_id {sid}")
        seen_ids.add(sid)
        if sid != i + 1:
            errors.append(f"scan_id {sid} not sequential at row {i}")
        idx = _parse_int(sr.get("index"))
        if idx != i + 1:
            errors.append(f"scan index {idx} != {i + 1}")
        tick = _parse_int(sr.get("tick"))
        if tick is not None:
            wname = _expected_window_label(tick, windows)
            if wname is None:
                if sr.get("window_name") != "outside":
                    errors.append(f"scan {sid}: window_name {sr.get('window_name')} expected outside")
            elif sr.get("window_name") != wname:
                errors.append(f"scan {sid}: window_name {sr.get('window_name')} != {wname}")
            if sr.get("kind") != "checkpoint":
                errors.append(f"scan {sid}: kind != checkpoint")
    if plan == "relative7":
        allowed_outside = {"warmup", "outside", "long"} | {w.get("name") for w in windows}
        for sr in srows:
            t = _parse_int(sr.get("tick"))
            wname = _expected_window_label(t, windows) if t is not None else None
            if wname is None:
                # Outside scans may retain the prior feed/window label in older probes; r5 resets to outside.
                if sr.get("phase") not in allowed_outside:
                    if strict:
                        errors.append(f"relative7 scan {sr.get('scan_id')} outside phase {sr.get('phase')!r}")
            else:
                want_phase = _window_phase_name(wname)
                if sr.get("phase") != want_phase:
                    errors.append(f"relative7 scan {sr.get('scan_id')} phase {sr.get('phase')!r} != {want_phase}")
    # checkpoint CSV
    ck_fields = []
    crows = []
    if os.path.isfile(ck_path):
        ck_fields, crows = _read_csv(ck_path, errors, "m2-checkpoints.csv")
    elif srows:
        errors.append("missing m2-checkpoints.csv for scans")
    if ck_fields:
        required_cols = [
            "tick", "phase", "kind", "index", "scan_ms", "planet_id", "entities", "assemblers",
            "active", "belts", "inserters", "stations", "ships_in_transit", "storage_boxes",
            "recipes", "cycles", "time_sum", "extra_time_sum", "served_sum", "produced_sum",
            "needs_sum", "power_required", "power_energy_required", "power_energy_served",
            "power_energy_capacity", "power_energy_stored", "station_energy", "station_storage",
            "box_storage", "product_register", "consume_register", "fingerprint",
            "tickcheck_fingerprint", "scan_id", "box_slots", "assembler_buffers",
            "power_required_w", "power_energy_required_w", "power_energy_served_w",
            "power_energy_capacity_w",
        ]
        for c in required_cols:
            if c not in ck_fields:
                errors.append("m2-checkpoints.csv missing column " + c)
        if strict:
            if "power_energy_stored_w" in ck_fields:
                errors.append("m2-checkpoints.csv contains forbidden stored*60 column")
            for extra in ("box_capacity", "box_used_slots", "box_free_slots", "box_slot_detail",
                          "station_capacity", "station_used_slots", "station_free_slots", "station_slot_detail",
                          "station_in_transit_items", "assembler_buffers_by_recipe", "belt_items",
                          "inserter_items", "structure_fingerprint", "connections_fingerprint",
                          "station_demand", "station_supply", "inventory_notes"):
                if extra not in ck_fields:
                    errors.append("m2-checkpoints.csv missing r4 inventory column " + extra)
    scan_map = {}
    for sr in srows:
        sid = _parse_int(sr.get("scan_id"))
        if sid is not None:
            scan_map[sid] = sr
    expected_planets = None
    exp_ids = m.get("expectedCheckpointPlanetIds")
    if isinstance(exp_ids, list) and exp_ids:
        expected_planets = [int(x) for x in exp_ids]
    elif report.get("scenario") == "S2" and len(srows):
        expected_planets = [103, 211, 310, 408]
    loaded_factories = _parse_int((m.get("world") or {}).get("loadedFactories"))
    for idx, cr in enumerate(crows):
        label = f"m2-checkpoints.csv row {idx}"
        sid = _parse_int(cr.get("scan_id"))
        if sid is None or sid not in scan_map:
            errors.append(f"{label}: orphan scan_id {cr.get('scan_id')}")
            continue
        sr = scan_map[sid]
        if _parse_int(cr.get("tick")) != _parse_int(sr.get("tick")):
            errors.append(f"{label}: tick mismatch scan {sid}")
        if cr.get("phase") != sr.get("phase") or cr.get("kind") != sr.get("kind") or _parse_int(cr.get("index")) != _parse_int(sr.get("index")):
            errors.append(f"{label}: phase/kind/index mismatch scan {sid}")
        ck_ints = {}
        for col in ("tick", "kind", "scan_id", "planet_id", "index", "entities", "assemblers", "active",
                    "belts", "inserters", "stations", "ships_in_transit", "storage_boxes",
                    "cycles", "time_sum", "extra_time_sum", "served_sum", "produced_sum",
                    "needs_sum", "power_required", "power_energy_required", "power_energy_served",
                    "power_energy_capacity", "power_energy_stored", "station_energy", "box_slots",
                    "box_capacity", "box_used_slots", "box_free_slots", "station_capacity",
                    "station_used_slots", "station_free_slots", "tickcheck_fingerprint"):
            if col in ("kind",):
                continue
            if col not in cr:
                if strict:
                    errors.append(f"{label}: missing integer column {col}")
                ck_ints[col] = None
                continue
            allow_neg = col == "tickcheck_fingerprint"
            v = _strict_csv_int(cr, col, errors, label, allow_negative=allow_neg)
            if v is not None and v < 0 and not allow_neg:
                errors.append(f"{label}: negative {col}")
            ck_ints[col] = v
        pid = ck_ints.get("planet_id")
        if pid is None or pid <= 0:
            errors.append(f"{label}: invalid planet_id {cr.get('planet_id')}")
        entities = ck_ints.get("entities")
        assemblers = ck_ints.get("assemblers")
        active = ck_ints.get("active")
        if assemblers is not None and entities is not None and assemblers > entities:
            errors.append(f"{label}: assemblers {assemblers} > entities {entities}")
        if active is not None:
            if active < 0:
                errors.append(f"{label}: negative active")
            elif assemblers is not None and active > assemblers:
                errors.append(f"{label}: active {active} exceeds assemblers {assemblers}")
        recipes = _parse_recipe_map(cr.get("recipes"), errors, f"{label} recipes")
        if recipes is not None and assemblers is not None and sum(recipes.values()) != assemblers:
            errors.append(f"{label}: recipe counts sum {sum(recipes.values())} != assemblers {assemblers}")
        _validate_inventory(lambda k: cr.get(k), errors, label, require_strict=True)
        _parse_count_pairs(cr.get("product_register"), errors, f"{label} product_register")
        _parse_count_pairs(cr.get("consume_register"), errors, f"{label} consume_register")
        _parse_count_pairs(cr.get("belt_items"), errors, f"{label} belt_items")
        _parse_count_pairs(cr.get("inserter_items"), errors, f"{label} inserter_items")
        notes = str(cr.get("inventory_notes") or "")
        if strict and not notes.strip():
            errors.append(f"{label}: inventory_notes empty")
        if strict:
            _validate_transport_map(cr.get("belt_items"), ck_ints.get("belts"), "belt_cargo", notes, errors, label+" belt_items")
            _validate_transport_map(cr.get("inserter_items"), ck_ints.get("inserters"), "inserter_holding", notes, errors, label+" inserter_items")
        # fingerprints and formats
        if strict:
            for fk in ("fingerprint", "structure_fingerprint", "connections_fingerprint"):
                if not re.fullmatch(r"[0-9a-f]{16}", str(cr.get(fk) or "")):
                    errors.append(f"{label}: invalid {fk} {cr.get(fk)!r}")
            if ck_ints.get("tickcheck_fingerprint") is None:
                errors.append(f"{label}: invalid tickcheck_fingerprint")
        # derived W columns are x60 from per-tick native energy fields
        for rawk, wk in (("power_required", "power_required_w"),
                         ("power_energy_required", "power_energy_required_w"),
                         ("power_energy_served", "power_energy_served_w"),
                         ("power_energy_capacity", "power_energy_capacity_w")):
            if rawk in cr and wk in cr:
                rv = ck_ints.get(rawk)
                wv = _finite_csv_value(cr, wk, errors, label, True, False)
                if rv is not None and wv is not None:
                    if wv < 0 or abs(wv - rv * 60.0) > max(1.0, abs(rv * 60.0) * 1e-6):
                        errors.append(f"{label}: power W mismatch {wk}={wv} raw={rv}")
        if "power_energy_stored_w" in cr and strict:
            errors.append(f"{label}: forbidden stored_w field")
        cr["_ints"] = ck_ints
        cr["_recipes"] = recipes
        by_sid[sid].append(cr)
    # report checkpoints and CSV rows must describe the same records field by field.
    if strict:
        def _rep_val(row, camel, snake):
            for key in (camel, snake):
                if key in row:
                    return True, row[key]
            low = {str(k).lower(): k for k in row}
            for key in (camel.lower(), snake.lower()):
                if key in low:
                    return True, row[low[key]]
            return False, None
        rep_pairs = {}
        for i, rr in enumerate(checkpoints):
            if not isinstance(rr, dict):
                errors.append(f"report checkpoints row {i} not object")
                continue
            rsid = _parse_int(rr.get("scanId", rr.get("scan_id")))
            rpid = _parse_int(rr.get("planetId", rr.get("planet_id")))
            key = (rsid, rpid)
            if key in rep_pairs:
                errors.append(f"report checkpoints duplicate scan/planet {key}")
            rep_pairs[key] = rr
        csv_pairs = {}
        for cr in crows:
            key = (_parse_int(cr.get("scan_id")), _parse_int(cr.get("planet_id")))
            if key in csv_pairs:
                errors.append(f"m2-checkpoints.csv duplicate scan/planet {key}")
            csv_pairs[key] = cr
        if set(rep_pairs) != set(csv_pairs):
            errors.append(f"report checkpoints keys {len(rep_pairs)} != CSV keys {len(csv_pairs)}")
        for key, cr in csv_pairs.items():
            rr = rep_pairs.get(key)
            if rr is None:
                continue
            for col, camel in CK_REPORT_FIELD.items():
                if col == "scan_ms":
                    if str(cr.get(col) or "").strip() != "":
                        errors.append(f"m2-checkpoints.csv scan_ms must be blank at scan {key[0]} planet {key[1]}")
                    found, rv = _rep_val(rr, "scanMs", "scan_ms")
                    if not found or rv is None:
                        errors.append(f"report checkpoint scan {key[0]} planet {key[1]} missing scanMs")
                    else:
                        rv_f = _parse_float(rv)
                        sr_scan = scan_map.get(key[0]) or {}
                        want_ms = _parse_float(sr_scan.get("scan_ms"))
                        if rv_f is None or not math.isfinite(rv_f) or rv_f < 0:
                            errors.append(f"report checkpoint scan {key[0]} planet {key[1]} invalid scanMs {rv!r}")
                        elif rv_f != 0.0 and (want_ms is None or abs(rv_f - want_ms) > 1e-6):
                            errors.append(f"report checkpoint scan {key[0]} planet {key[1]} scanMs {rv_f} does not match scan {want_ms}")
                    continue
                if col not in cr:
                    continue
                found, rv = _rep_val(rr, camel, col)
                if not found:
                    errors.append(f"report checkpoint scan {key[0]} planet {key[1]} missing {camel}")
                elif col in ("belt_items", "inserter_items", "inventory_notes") and rv != cr[col]:
                    errors.append(f"report/CSV mismatch scan {key[0]} planet {key[1]} {col}")
                elif col in CK_STRICT_INT_COLS:
                    rv_i = _strict_int(rv)
                    cv_i = _strict_int(cr.get(col))
                    if rv_i is None:
                        errors.append(f"report/CSV mismatch scan {key[0]} planet {key[1]} {col}: non-integer {camel} {rv!r}")
                    elif rv_i != cv_i:
                        errors.append(f"report/CSV mismatch scan {key[0]} planet {key[1]} {col}: {rv!r} != {cr.get(col)!r}")
                elif not _values_equal(cr.get(col), rv):
                    errors.append(f"report/CSV mismatch scan {key[0]} planet {key[1]} {col}: {rv!r} != {cr.get(col)!r}")
    if expected_planets is None and srows:
        first_sid = _parse_int(srows[0].get("scan_id"))
        first_planets = sorted({p for p in (_parse_int(r.get("planet_id")) for r in by_sid.get(first_sid, []))
                                if p is not None and p > 0})
        if first_planets:
            expected_planets = first_planets
    for sr in srows:
        sid = _parse_int(sr.get("scan_id"))
        arr = by_sid.get(sid, [])
        rc = _parse_int(sr.get("row_count"))
        if rc is None or rc <= 0:
            errors.append(f"scan {sid}: empty/invalid row_count")
        if len(arr) != rc:
            errors.append(f"scan {sid}: checkpoint rows {len(arr)} != row_count {rc}")
        # per-scan report checkpoint rows count
        rep_rows = [r for r in checkpoints if _parse_int(r.get("scanId", r.get("scan_id"))) == sid]
        if len(rep_rows) != len(arr):
            errors.append(f"scan {sid}: report checkpoints {len(rep_rows)} != CSV {len(arr)}")
        planets = [_parse_int(r.get("planet_id")) for r in arr]
        if len(planets) != len(set(planets)):
            errors.append(f"scan {sid}: duplicate planet_id")
        if any(p is None or p <= 0 for p in planets):
            errors.append(f"scan {sid}: invalid planet_id")
        if expected_planets is not None and sorted(p for p in planets if p is not None) != sorted(expected_planets):
            errors.append(f"scan {sid}: planet set {planets} != expected {expected_planets}")
        if loaded_factories is not None and len(arr) != loaded_factories:
            errors.append(f"scan {sid}: planet rows {len(arr)} != loadedFactories {loaded_factories}")
        if expected_planets is not None and planets and sorted(planets) != sorted(expected_planets):
            errors.append(f"scan {sid}: planet set changed")
        # window checkEvents/checkMs
        tick = _parse_int(sr.get("tick"))
        for w in windows:
            st, en = _parse_int(w.get("startTick")), _parse_int(w.get("endTick"))
            if st is not None and en is not None and tick is not None and w.get("name") == sr.get("window_name"):
                if w.get("checkEvents") is not None and _parse_int(w.get("checkEvents")) != sum(1 for s in srows if _parse_int(s.get("tick")) is not None and st < _parse_int(s.get("tick")) <= en and s.get("window_name") == w.get("name")):
                    errors.append(f"window {w.get('name')}: checkEvents mismatch plan")
                sm = sum(_parse_float(s.get("scan_ms")) or 0.0 for s in srows if _parse_int(s.get("tick")) is not None and st < _parse_int(s.get("tick")) <= en and s.get("window_name") == w.get("name"))
                if w.get("checkMs") is not None and abs((_parse_float(w.get("checkMs")) or 0.0) - sm) > 0.05:
                    errors.append(f"window {w.get('name')}: checkMs mismatch scan total")
    # components detail
    comp_rows = []
    comp_fields = []
    if cfg.get("componentDetail"):
        if not os.path.isfile(comp_path) or os.path.getsize(comp_path) == 0:
            errors.append("missing/empty m2-components.csv for componentDetail")
        else:
            comp_fields, comp_rows = _read_csv(comp_path, errors, "m2-components.csv")
            if not comp_rows:
                errors.append("empty m2-components.csv")
            required = ["tick", "planet_id", "assembler_id", "entity_id", "recipe_id", "replicating",
                        "time", "extra_time", "cycle_count", "extra_cycle_count", "served0", "produced0",
                        "needs0", "required_energy"]
            if strict:
                required += ["served_all", "produced_all", "needs_all", "scan_id", "phase", "kind"]
            for c in required:
                if c not in comp_fields:
                    errors.append("m2-components.csv missing column " + c)
            if strict:
                save = m.get("save") if isinstance(m.get("save"), dict) else None
                save_tick = _parse_int(save.get("tick")) if isinstance(save, dict) else None
                fp_obj = None
                sfp_path = os.path.join(run_dir, "saved-fingerprint.json")
                if os.path.isfile(sfp_path):
                    try:
                        fp_obj = load_json(sfp_path)
                    except Exception:
                        fp_obj = None
                ck_by_pair = {}
                for cr in crows:
                    ck_by_pair[(_parse_int(cr.get("scan_id")), _parse_int(cr.get("planet_id")))] = cr
                by_scan_planet = defaultdict(list)
                save_by_planet = defaultdict(list)
                mapping_by_planet = defaultdict(list)
                entity_mapping_by_planet = defaultdict(list)
                comp_int_names = ("tick", "planet_id", "assembler_id", "entity_id", "recipe_id",
                                  "scan_id", "time", "extra_time", "cycle_count", "extra_cycle_count",
                                  "served0", "produced0", "needs0", "required_energy")
                for i, r in enumerate(comp_rows):
                    label = f"m2-components.csv row {i}"
                    cv = {}
                    for col in comp_int_names:
                        raw = r.get(col)
                        v = _strict_int(raw)
                        if v is None:
                            errors.append(f"{label}: invalid integer {col}={raw!r}")
                        cv[col] = v
                    sid, pid, aid, eid, rid, t = (cv.get("scan_id"), cv.get("planet_id"),
                                                  cv.get("assembler_id"), cv.get("entity_id"),
                                                  cv.get("recipe_id"), cv.get("tick"))
                    if None in (sid, pid, aid, eid, rid, t):
                        errors.append(f"{label}: missing/invalid scan/planet/assembler/entity/recipe/tick")
                        continue
                    if pid <= 0 or aid <= 0 or eid <= 0 or rid <= 0:
                        errors.append(f"{label}: non-positive planet/assembler/entity/recipe id")
                    if sid < 0 or t < 0:
                        errors.append(f"{label}: negative scan_id/tick")
                    for col in ("time", "extra_time", "cycle_count", "extra_cycle_count",
                                "served0", "produced0", "needs0", "required_energy"):
                        v = cv.get(col)
                        if v is None:
                            cv[col] = 0
                        elif v < 0:
                            errors.append(f"{label}: negative {col}")
                    rep_raw = str(r.get("replicating", "")).strip()
                    if rep_raw not in ("0", "1", "True", "False", "true", "false"):
                        errors.append(f"{label}: invalid replicating")
                        rep = 0
                    else:
                        rep = 1 if rep_raw in ("1", "True", "true") else 0
                    arrays = {}
                    for col in ("served_all", "produced_all", "needs_all"):
                        txt = str(r.get(col, "")).strip()
                        if not txt:
                            errors.append(f"{label}: missing {col}")
                            arrays[col] = None
                            continue
                        vals = _parse_int_array(txt)
                        if vals is None:
                            errors.append(f"{label}: invalid {col} value")
                        elif not vals:
                            errors.append(f"{label}: empty {col}")
                        elif len(vals) > 8:
                            errors.append(f"{label}: {col} has {len(vals)} slots (>8)")
                        arrays[col] = vals
                    for col0, colall in (("served0", "served_all"), ("produced0", "produced_all"), ("needs0", "needs_all")):
                        v0 = cv.get(col0)
                        vals = arrays.get(colall)
                        if v0 is not None and vals is not None:
                            if not vals and v0 != 0:
                                errors.append(f"{label}: {col0}={v0} but {colall} empty")
                            elif vals and vals[0] != v0:
                                errors.append(f"{label}: {col0}={v0} != first {colall}={vals[0]}")
                    kind = str(r.get("kind") or "")
                    phase = str(r.get("phase") or "")
                    rec = {"aid": aid, "eid": eid, "rid": rid, "tick": t, "phase": phase, "kind": kind,
                           "replicating": rep,
                           "time": cv.get("time") or 0, "extra_time": cv.get("extra_time") or 0,
                           "cycle_count": cv.get("cycle_count") or 0,
                           "extra_cycle_count": cv.get("extra_cycle_count") or 0,
                           "served0": cv.get("served0") or 0,
                           "produced0": cv.get("produced0") or 0,
                           "needs0": cv.get("needs0") or 0,
                           "required_energy": cv.get("required_energy") or 0,
                           "served_all": arrays.get("served_all") or [],
                           "produced_all": arrays.get("produced_all") or [],
                           "needs_all": arrays.get("needs_all") or []}
                    if kind == "save":
                        if not isinstance(save, dict) or save_tick is None:
                            errors.append(f"{label}: save component row without save summary")
                        elif t != save_tick:
                            errors.append(f"{label}: save component tick {t} != save tick {save_tick}")
                        if phase != "save":
                            errors.append(f"{label}: save component phase {phase!r} != 'save'")
                        if sid != 0:
                            errors.append(f"{label}: save component scan_id {sid} != 0")
                        save_by_planet[pid].append(rec)
                        mapping_by_planet[pid].append((f"save tick {t}", {aid: (eid, rid)}))
                        entity_mapping_by_planet[pid].append((f"save tick {t}", {eid: (aid, rid)}))
                    elif kind == "checkpoint":
                        if sid not in scan_map:
                            errors.append(f"{label}: orphan component scan_id {sid}")
                            continue
                        sr = scan_map[sid]
                        if t != _parse_int(sr.get("tick")):
                            errors.append(f"{label}: tick {t} != scan {sid} tick {sr.get('tick')}")
                        if phase != str(sr.get("phase")):
                            errors.append(f"{label}: phase {phase!r} != scan {sid} phase {sr.get('phase')!r}")
                        by_scan_planet[(sid, pid)].append(rec)
                        mapping_by_planet[pid].append((f"scan {sid}", {aid: (eid, rid)}))
                        entity_mapping_by_planet[pid].append((f"scan {sid}", {eid: (aid, rid)}))
                    else:
                        errors.append(f"{label}: invalid component kind {kind!r}")
                # Checkpoint components aggregate into their checkpoint row.
                for (sid, pid), recs in sorted(by_scan_planet.items()):
                    cr = ck_by_pair.get((sid, pid))
                    if cr is None:
                        errors.append(f"scan {sid} planet {pid}: orphan component rows without checkpoint row")
                        continue
                    ci = cr.get("_ints") or {}
                    aids = [x["aid"] for x in recs]
                    eids = [x["eid"] for x in recs]
                    if len(aids) != len(set(aids)):
                        errors.append(f"scan {sid} planet {pid}: duplicate assembler rows")
                    if len(eids) != len(set(eids)):
                        errors.append(f"scan {sid} planet {pid}: duplicate entity ids")
                    if ci.get("assemblers") != len(recs):
                        errors.append(f"scan {sid} planet {pid}: component rows {len(recs)} != assemblers {cr.get('assemblers')}")
                    checks = [
                        ("active", ci.get("active"), sum(x["replicating"] for x in recs)),
                        ("cycles", ci.get("cycles"), sum(x["cycle_count"] for x in recs)),
                        ("time_sum", ci.get("time_sum"), sum(x["time"] for x in recs)),
                        ("extra_time_sum", ci.get("extra_time_sum"), sum(x["extra_time"] for x in recs)),
                        ("served_sum", ci.get("served_sum"), sum(x["served0"] for x in recs)),
                        ("produced_sum", ci.get("produced_sum"), sum(x["produced0"] for x in recs)),
                        ("needs_sum", ci.get("needs_sum"), sum(x["needs0"] for x in recs)),
                        ("power_required", ci.get("power_required"), sum(x["required_energy"] for x in recs)),
                    ]
                    for fld, got, want in checks:
                        if got != want:
                            errors.append(f"scan {sid} planet {pid}: {fld} {got} != component sum {want}")
                    hist = defaultdict(int)
                    for x in recs:
                        hist[x["rid"]] += 1
                    rmap = cr.get("_recipes")
                    if rmap is not None and dict(hist) != rmap:
                        errors.append(f"scan {sid} planet {pid}: recipes {rmap} != component histogram {dict(hist)}")
                    buf, by_recipe = _aggregate_component_buffers(recs)
                    if str(cr.get("assembler_buffers") or "") != buf:
                        errors.append(f"scan {sid} planet {pid}: assembler_buffers differs from component arrays")
                    if str(cr.get("assembler_buffers_by_recipe") or "") != by_recipe:
                        errors.append(f"scan {sid} planet {pid}: assembler_buffers_by_recipe differs from component aggregation")
                    tcf = _tickcheck_fp(recs)
                    if ci.get("tickcheck_fingerprint") != tcf:
                        errors.append(f"scan {sid} planet {pid}: tickcheck_fingerprint {ci.get('tickcheck_fingerprint')} != recomputed {tcf}")
                for (sid, pid), cr in ck_by_pair.items():
                    recs = by_scan_planet.get((sid, pid), [])
                    ci = cr.get("_ints") or {}
                    if ci.get("assemblers") is not None and ci.get("assemblers") != len(recs):
                        errors.append(f"scan {sid} planet {pid}: component rows {len(recs)} != assemblers {cr.get('assemblers')}")
                # assembler_id <-> entity_id/recipe bindings must not drift between scans or save.
                merged_by_planet = defaultdict(dict)
                for pid, entries in mapping_by_planet.items():
                    for glabel, gmap in entries:
                        for aid, pair in gmap.items():
                            if aid in merged_by_planet[pid] and merged_by_planet[pid][aid][0] != pair:
                                errors.append(
                                    f"planet {pid}: assembler {aid} entity/recipe changed at {glabel}: "
                                    f"{merged_by_planet[pid][aid][0]} != {pair}")
                            merged_by_planet[pid][aid] = (pair, glabel)
                merged_entity = defaultdict(dict)
                for pid, entries in entity_mapping_by_planet.items():
                    for glabel, gmap in entries:
                        for eid, pair in gmap.items():
                            if eid in merged_entity[pid] and merged_entity[pid][eid][0] != pair:
                                errors.append(
                                    f"planet {pid}: entity {eid} assembler/recipe changed at {glabel}: "
                                    f"{merged_entity[pid][eid][0]} != {pair}")
                            merged_entity[pid][eid] = (pair, glabel)
                # Save component rows are validated as their own group.
                saved_rows = {}
                if isinstance(fp_obj, dict) and isinstance(fp_obj.get("rows"), list):
                    for row in fp_obj["rows"]:
                        if isinstance(row, dict):
                            rpid = _parse_int(_row_get(row, "planetId"))
                            if rpid is not None:
                                saved_rows[rpid] = row
                if save_by_planet:
                    if not isinstance(save, dict) or save_tick is None:
                        errors.append("save component rows present without save summary")
                    for pid, recs in sorted(save_by_planet.items()):
                        aids = [x["aid"] for x in recs]
                        eids = [x["eid"] for x in recs]
                        if len(aids) != len(set(aids)):
                            errors.append(f"save planet {pid}: duplicate assembler rows")
                        if len(eids) != len(set(eids)):
                            errors.append(f"save planet {pid}: duplicate entity ids")
                        srow = saved_rows.get(pid)
                        if srow is None:
                            errors.append(f"save planet {pid}: orphan save component rows without saved-fingerprint row")
                            continue
                        checks = [
                            ("Assemblers", _strict_int(_row_get(srow, "assemblers")), len(recs)),
                            ("Active", _strict_int(_row_get(srow, "active")), sum(x["replicating"] for x in recs)),
                            ("Cycles", _strict_int(_row_get(srow, "cycles")), sum(x["cycle_count"] for x in recs)),
                            ("TimeSum", _strict_int(_row_get(srow, "timeSum")), sum(x["time"] for x in recs)),
                            ("ExtraTimeSum", _strict_int(_row_get(srow, "extraTimeSum")), sum(x["extra_time"] for x in recs)),
                            ("ServedSum", _strict_int(_row_get(srow, "servedSum")), sum(x["served0"] for x in recs)),
                            ("ProducedSum", _strict_int(_row_get(srow, "producedSum")), sum(x["produced0"] for x in recs)),
                            ("NeedsSum", _strict_int(_row_get(srow, "needsSum")), sum(x["needs0"] for x in recs)),
                            ("PowerRequired", _strict_int(_row_get(srow, "powerRequired")), sum(x["required_energy"] for x in recs)),
                        ]
                        for fld, got, want in checks:
                            if got is None or got != want:
                                errors.append(f"save planet {pid}: saved-fingerprint {fld} {got} != component sum {want}")
                        hist = defaultdict(int)
                        for x in recs:
                            hist[x["rid"]] += 1
                        srmap = _parse_recipe_map(_row_get(srow, "recipes"), errors, f"save planet {pid} recipes")
                        if srmap is not None and dict(hist) != srmap:
                            errors.append(f"save planet {pid}: Recipes {srmap} != component histogram {dict(hist)}")
                        buf, by_recipe = _aggregate_component_buffers(recs)
                        if str(_row_get(srow, "assemblerBuffers") or "") != buf:
                            errors.append(f"save planet {pid}: AssemblerBuffers differs from component arrays")
                        if str(_row_get(srow, "assemblerBuffersByRecipe") or "") != by_recipe:
                            errors.append(f"save planet {pid}: AssemblerBuffersByRecipe differs from component aggregation")
                        stcf = _strict_int(_row_get(srow, "tickCheckFingerprint"))
                        want_tcf = _tickcheck_fp(recs)
                        if stcf != want_tcf:
                            errors.append(f"save planet {pid}: TickCheckFingerprint {stcf} != recomputed {want_tcf}")
                    for pid, srow in saved_rows.items():
                        expected_asm = _strict_int(_row_get(srow, "assemblers"))
                        got_asm = len(save_by_planet.get(pid, []))
                        if expected_asm is not None and expected_asm != got_asm:
                            errors.append(f"save planet {pid}: component rows {got_asm} != saved assemblers {expected_asm}")
                        if expected_asm == 0 and got_asm != 0:
                            errors.append(f"save planet {pid}: component rows {got_asm} != saved assemblers 0")
                elif save is not None and saved_rows:
                    for pid, srow in saved_rows.items():
                        expected_asm = _strict_int(_row_get(srow, "assemblers"))
                        if expected_asm:
                            errors.append(f"save planet {pid}: missing save component rows for {expected_asm} assemblers")
            else:
                # legacy component files contain save rows at tick 0; check finite numeric values
                for i, r in enumerate(comp_rows):
                    for col in ("tick", "planet_id", "assembler_id", "recipe_id", "time", "extra_time",
                                "cycle_count", "served0", "produced0", "needs0", "required_energy"):
                        if col in r:
                            _finite_csv_value(r, col, errors, f"m2-components.csv row {i}", True, False)
    else:
        if os.path.isfile(comp_path) and strict:
            errors.append("unexpected m2-components.csv without componentDetail")
    info["scans"] = len(srows)
    info["checkpointRows"] = len(crows)


def _row_int(row, key):
    v = _parse_int(_row_get(row, key))
    return v if v is not None else 0


def _aggregate_row_fingerprint(rows):
    h = 17
    for row in sorted(rows, key=lambda r: _row_int(r, "planetId")):
        h = (h * 31 + _row_int(row, "planetId") + _row_int(row, "entities") * 3 +
             _row_int(row, "assemblers") * 7 + _row_int(row, "cycles") * 11 +
             _row_int(row, "producedSum") * 13) & ((1 << 64) - 1)
    return f"{h:016x}"


def _joined_row_fp(rows, key):
    return "|".join(str(_row_get(r, key) or "") for r in
                    sorted(rows, key=lambda r: _row_int(r, "planetId")))


def _rows_by_planet(rows, errors, label):
    out = {}
    if not isinstance(rows, list) or not rows:
        errors.append(f"{label}: rows missing/empty")
        return out
    for i, row in enumerate(rows):
        if not isinstance(row, dict):
            errors.append(f"{label}: row {i} not object")
            continue
        pid = _parse_int(_row_get(row, "planetId"))
        if pid is None:
            errors.append(f"{label}: row {i} missing planetId")
            continue
        if pid in out:
            errors.append(f"{label}: duplicate planetId {pid}")
            continue
        out[pid] = row
    return out


def _save_validation(cfg, report, run_dir, root_dir, errors, strict, info, plan_entry):
    m = report.get("measurements") or {}
    save = m.get("save")
    if cfg.get("saveAndFingerprint") and not isinstance(save, dict):
        errors.append("expected save summary missing")
        return
    if not isinstance(save, dict):
        if os.path.isfile(os.path.join(run_dir, "m2-checkpoints.csv")) and cfg.get("mode") == "M2":
            pass
        return
    if save.get("success") is not True:
        errors.append("save failed")
    if strict:
        if save.get("sidecarContractValid") is not True:
            errors.append("save sidecarContractValid false/missing")
        if save.get("sidecarError") not in (None, ""):
            errors.append(f"save sidecarError present: {save.get('sidecarError')!r}")
    main_sha = str(save.get("mainSha256") or "").lower()
    side_sha = str(save.get("sidecarSha256") or "").lower()
    if not _check_hex(main_sha) or not _check_hex(side_sha):
        errors.append("save summary missing/invalid file hashes")
    if save.get("mainSha256") and save.get("sidecarMainSha256") and str(save.get("sidecarMainSha256")).lower() != main_sha:
        errors.append("save sidecar main hash mismatch")
    if save.get("mainBytes") is not None and save.get("sidecarMainBytes") is not None and _parse_int(save.get("mainBytes")) != _parse_int(save.get("sidecarMainBytes")):
        errors.append("save sidecar byte length mismatch")
    if save.get("sidecarMatches") is not True:
        errors.append("save sidecarMatches false")
    saved_fp = os.path.join(run_dir, "saved-fingerprint.json")
    fp_obj = None
    if not os.path.isfile(saved_fp):
        errors.append("missing saved-fingerprint.json")
    else:
        try:
            fp_obj = load_json(saved_fp)
        except Exception as e:
            errors.append(f"saved-fingerprint.json unreadable: {type(e).__name__}")
    if fp_obj is not None and isinstance(fp_obj, dict):
        if fp_obj.get("mainSha256") != main_sha or fp_obj.get("sidecarSha256") != side_sha:
            errors.append("saved-fingerprint file hashes differ from save summary")
        if _parse_int(fp_obj.get("mainBytes")) != _parse_int(save.get("mainBytes")):
            errors.append("saved-fingerprint mainBytes differ from save summary")
        if str(fp_obj.get("sidecarMainSha256", "")).lower() not in ("", main_sha):
            errors.append("saved-fingerprint sidecarMainSha256 differs from save summary")
        if fp_obj.get("sidecarMainBytes") is not None and _parse_int(fp_obj.get("sidecarMainBytes")) != _parse_int(save.get("mainBytes")):
            errors.append("saved-fingerprint sidecarMainBytes differs from save summary")
        if strict:
            for k in ("mainSha256", "sidecarSha256", "mainBytes", "tick", "rows", "structureFingerprint",
                      "connectionsFingerprint", "contractSha256", "boxStorage", "stationStorage", "fingerprint",
                      "entities", "assemblers", "belts", "inserters", "stations", "storageBoxes", "boxSlots",
                      "cycles", "producedSum"):
                if k not in fp_obj:
                    errors.append(f"saved-fingerprint missing {k}")
            if _parse_int(fp_obj.get("tick")) is None or _parse_int(fp_obj.get("tick")) < 0:
                errors.append("saved-fingerprint tick invalid")
            elif _parse_int(save.get("tick")) != _parse_int(fp_obj.get("tick")):
                errors.append("saved-fingerprint tick differs from save summary")
        rows = fp_obj.get("rows")
        if strict or isinstance(rows, list):
            rmap = _rows_by_planet(rows, errors, "saved-fingerprint") if strict else {}
            if strict:
                tick = _strict_int(fp_obj.get("tick"))
                row_meta = {}
                for pid, row in rmap.items():
                    meta = _validate_saved_row_schema(row, errors, f"saved-fingerprint planet {pid}", expected_tick=tick)
                    if meta is not None:
                        row_meta[pid] = meta
                def _sum_i(field):
                    total = 0
                    for pid in rmap:
                        meta = row_meta.get(pid)
                        val = meta["ints"].get(field) if meta else None
                        if val is not None:
                            total += val
                    return total
                sums = {
                    "entities": _sum_i("Entities"),
                    "assemblers": _sum_i("Assemblers"),
                    "belts": _sum_i("Belts"),
                    "inserters": _sum_i("Inserters"),
                    "stations": _sum_i("Stations"),
                    "storageBoxes": _sum_i("StorageBoxes"),
                    "boxSlots": _sum_i("BoxSlots"),
                    "cycles": _sum_i("Cycles"),
                    "producedSum": _sum_i("ProducedSum"),
                }
                for key, want in sums.items():
                    if _strict_int(fp_obj.get(key)) != want:
                        errors.append(f"saved-fingerprint {key} {fp_obj.get(key)} != row sum {want}")
                    if key in save and _strict_int(save.get(key)) != want:
                        errors.append(f"save summary {key} {save.get(key)} != row sum {want}")
                rfp = _aggregate_row_fingerprint(list(rmap.values()))
                if str(fp_obj.get("fingerprint", "")) != rfp:
                    errors.append(f"saved-fingerprint fingerprint {fp_obj.get('fingerprint')} != recomputed {rfp}")
                if str(save.get("fingerprint", "")) != rfp:
                    errors.append(f"save summary fingerprint {save.get('fingerprint')} != recomputed {rfp}")
                joint_struct = _joined_row_fp(list(rmap.values()), "structureFingerprint")
                joint_conn = _joined_row_fp(list(rmap.values()), "connectionsFingerprint")
                joint_box = _joined_row_fp(list(rmap.values()), "boxStorage")
                joint_station = _joined_row_fp(list(rmap.values()), "stationStorage")
                for obj_name, obj in (("saved-fingerprint", fp_obj), ("save summary", save)):
                    if str(obj.get("structureFingerprint", "")) != joint_struct:
                        errors.append(f"{obj_name} structureFingerprint differs from saved rows")
                    if str(obj.get("connectionsFingerprint", "")) != joint_conn:
                        errors.append(f"{obj_name} connectionsFingerprint differs from saved rows")
                if str(fp_obj.get("boxStorage", "")) != joint_box or str(save.get("boxStorage", "")) != joint_box:
                    errors.append("boxStorage differs from saved row join")
                if str(fp_obj.get("stationStorage", "")) != joint_station or str(save.get("stationStorage", "")) != joint_station:
                    errors.append("stationStorage differs from saved row join")
    saved_dir = os.path.join(run_dir, "saved")
    if cfg.get("saveAndFingerprint") or cfg.get("saveSlot"):
        if not os.path.isdir(saved_dir):
            errors.append("missing saved directory")
    if os.path.isdir(saved_dir):
        slot = save.get("slot") or cfg.get("saveSlot")
        if not slot:
            errors.append("save slot missing")
        else:
            main_p = os.path.join(saved_dir, str(slot) + ".dsv")
            side_p = os.path.join(saved_dir, str(slot) + ".dsv.twmeta")
            if not os.path.isfile(main_p):
                errors.append(f"missing saved artifact {slot}.dsv")
            else:
                actual_main = sha_file(main_p)
                actual_bytes = os.path.getsize(main_p)
                if actual_main != main_sha:
                    errors.append("saved main hash differs from save summary")
                if actual_bytes != _parse_int(save.get("mainBytes")):
                    errors.append("saved main bytes differ from save summary")
            if not os.path.isfile(side_p):
                errors.append(f"missing saved artifact {slot}.dsv.twmeta")
            else:
                actual_side = sha_file(side_p)
                if actual_side != side_sha:
                    errors.append("saved sidecar hash differs from save summary")
                if fp_obj is not None and fp_obj.get("sidecarSha256") and fp_obj.get("sidecarSha256") != actual_side:
                    errors.append("saved sidecar actual hash differs from saved-fingerprint")
                try:
                    sj = load_json(side_p)
                    if sj.get("mainSaveSha256") != main_sha or _parse_int(sj.get("mainSaveBytes")) != _parse_int(save.get("mainBytes")):
                        errors.append("saved sidecar content main hash/bytes mismatch")
                    contract = sj.get("contract")
                    cs = str(sj.get("contractSha256", ""))
                    if not _check_hex(cs) or set(cs) == {"0"} or not isinstance(contract, dict):
                        errors.append("saved sidecar contract invalid")
                    else:
                        if contract.get("schema") not in ("titanworlds-p4-contract", "titanworlds-p2-contract", "titanworlds-contract") and "contract" not in str(contract.get("schema", "")):
                            errors.append("saved sidecar contract schema unexpected")
                        casm = str(contract.get("assemblySha256", "")).lower()
                        cver = contract.get("gameVersion")
                        if casm not in ASSEMBLY_SHA.values() or not any(casm == ASSEMBLY_SHA[b] and cver == GAME_VERSION[b] for b in ASSEMBLY_SHA):
                            errors.append("saved sidecar contract assembly/gameVersion invalid")
                        # If the source sample sidecar exists, the frozen contract must be preserved.
                        src_side = None
                        if root_dir:
                            src_run = (plan_entry or {}).get("slotSourceRun") if isinstance(plan_entry, dict) else ""
                            if src_run:
                                src_sc = (plan_entry.get("slotSourceScenario") or report.get("scenario")) if isinstance(plan_entry, dict) else report.get("scenario")
                                src_dir = os.path.join(root_dir, str(report.get("build")), str(src_sc), str(src_run), "saved")
                                if os.path.isdir(src_dir):
                                    cands = [x for x in glob.glob(os.path.join(src_dir, "*.dsv.twmeta"))]
                                    if len(cands) == 1:
                                        src_side = cands[0]
                            else:
                                cand = os.path.join(root_dir, "samples", str(cfg.get("slot")), str(cfg.get("slot")) + ".dsv.twmeta")
                                if os.path.isfile(cand):
                                    src_side = cand
                        if src_side:
                            try:
                                ssj = load_json(src_side)
                                if ssj.get("contractSha256") != cs:
                                    errors.append("saved sidecar contract hash differs from frozen source contract")
                                if ssj.get("contract") != contract:
                                    errors.append("saved sidecar contract content differs from frozen source contract")
                            except Exception as e:
                                errors.append(f"saved source sample sidecar unreadable: {type(e).__name__}")
                        elif strict:
                            errors.append("saved sidecar frozen source sample not found")
                        if str(contract.get("contractSha256", "")) != cs:
                            errors.append("saved sidecar contract hash field mismatch")
                        if fp_obj is not None and strict and fp_obj.get("contractSha256") != cs:
                            errors.append("saved-fingerprint contract hash differs from sidecar")
                        if strict:
                            if save.get("contractSha256") != cs:
                                errors.append("save summary contractSha256 differs from sidecar")
                            if save.get("sidecarContractSha256") != cs:
                                errors.append("save summary sidecarContractSha256 differs from sidecar")
                except Exception as e:
                    errors.append(f"saved sidecar unreadable: {type(e).__name__}")
            if strict and fp_obj is not None:
                rows = fp_obj.get("rows")
                if not isinstance(rows, list) or not rows:
                    errors.append("saved-fingerprint rows missing/empty")
                else:
                    for i, r in enumerate(rows):
                        if not isinstance(r, dict) or _parse_int(_row_get(r, "planetId")) is None or not _row_get(r, "structureFingerprint"):
                            errors.append(f"saved-fingerprint row {i} missing planet/structure")
                        if _row_get(r, "tickCheckFingerprint") is None:
                            errors.append(f"saved-fingerprint row {i} missing tickCheckFingerprint")
    info["save"] = {"slot": save.get("slot"), "mainSha256": main_sha, "sidecarSha256": side_sha}


def _cold_validation(cfg, report, run_dir, root_dir, errors, strict, info, plan_entry):
    m = report.get("measurements") or {}
    cold = m.get("coldLoad")
    if cfg.get("expectColdLoad") and not isinstance(cold, dict):
        errors.append("expected cold load summary missing")
        return
    if not isinstance(cold, dict):
        if os.path.isfile(os.path.join(run_dir, "cold-load-fingerprint.json")):
            errors.append("cold-load-fingerprint present without coldLoad summary")
        return
    obs = str(cfg.get("coldLoadObservation", "same-tick") or "same-tick")
    if obs not in COLD_OBSERVATION_VALUES:
        errors.append(f"cold load unsupported observation mode {obs!r}")
        obs = "same-tick"
    probe_version = str(info.get("probeVersion") or report.get("probeVersion") or "")
    new_probe = probe_version in (R11_PROBE_VERSION, R10_PROBE_VERSION, R9_PROBE_VERSION, R8_PROBE_VERSION, R7_PROBE_VERSION, PROBE_VERSION, "perf115-probe-1.1.0-r5")
    native_qualification = "native-unverified"
    for key in ("sidecarMatches", "atReady"):
        if key not in cold:
            errors.append(f"cold load missing {key}")
    if cold.get("sidecarMatches") is not True:
        errors.append("cold load sidecarMatches false")
    same_tick = obs == "same-tick"
    cold_int_fields = ("mainBytes", "tick", "entities", "expectedEntities", "cycles", "expectedCycles",
                       "continuedCycles", "continuedCyclesAfterReady", "producedSum", "continuedProduced")
    if strict:
        for key in ("slot", "mainSha256", "expectedSavedSha", "mainBytes", "sidecarSha256",
                    "sidecarContractValid", "contractSha256", "atReady", "tick", "entities",
                    "expectedEntities", "cycles", "expectedCycles", "continuedCycles",
                    "continuedCyclesAfterReady", "producedSum", "continuedProduced",
                    "fingerprint", "structureFingerprint", "connectionsFingerprint", "rows",
                    "readyRowsJson"):
            if key not in cold:
                errors.append(f"cold load missing strict field {key}")
            elif key in cold_int_fields and _strict_int(cold.get(key)) is None:
                errors.append(f"cold load invalid integer strict field {key}={cold.get(key)!r}")
            elif key in cold_int_fields and key != "continuedProduced" and _strict_int(cold.get(key)) < 0:
                errors.append(f"cold load negative strict field {key}={cold.get(key)!r}")
            elif key in ("slot", "mainSha256", "expectedSavedSha", "sidecarSha256", "contractSha256",
                         "fingerprint", "structureFingerprint", "connectionsFingerprint", "readyRowsJson"):
                if cold.get(key) is None or (isinstance(cold.get(key), str) and not cold.get(key).strip()):
                    errors.append(f"cold load null/empty strict field {key}")
        if cold.get("sidecarContractValid") is not True:
            errors.append("cold load sidecarContractValid false/missing")
        for key in ("mainSha256", "expectedSavedSha", "sidecarSha256", "contractSha256"):
            if not _check_hex(str(cold.get(key) or "").lower()):
                errors.append(f"cold load invalid hash field {key}")
        try:
            rrj = json.loads(str(cold.get("readyRowsJson") or ""))
            if not isinstance(rrj, list) or not rrj:
                errors.append("cold load readyRowsJson must be a non-empty JSON array")
        except Exception:
            errors.append("cold load readyRowsJson invalid JSON")
    at_ready = cold.get("atReady")
    at_ready_int_fields = ("tick", "savedTick", "entities", "assemblers", "belts", "inserters", "stations",
                           "storageBoxes", "cycles", "producedSum", "expectedEntities", "expectedAssemblers",
                           "expectedBelts", "expectedInserters", "expectedStations",
                           "expectedStorageBoxes", "expectedCycles")
    at_ready_bool_fields = ("structureMatches", "sameTickCompared", "sameTickStateMatches", "expectedRowsPresent")
    at_ready_fp_fields = ("structureFingerprint", "connectionsFingerprint", "fingerprint", "expectedFingerprint")
    if not isinstance(at_ready, dict):
        errors.append("cold load atReady missing/invalid")
        at_ready = {}
    else:
        if at_ready.get("matchesExpected") is not True:
            errors.append("cold load at-ready structure mismatch")
        if strict:
            if at_ready.get("structureMatches") is not True:
                errors.append("cold load atReady structureMatches false/missing")
            for k in ("tick", "savedTick", "rows", "structureFingerprint", "connectionsFingerprint",
                      "sameTickCompared", "sameTickStateMatches", "expectedRowsPresent",
                      "entities", "assemblers", "belts", "inserters", "stations", "storageBoxes",
                      "cycles", "producedSum", "fingerprint", "expectedFingerprint",
                      "expectedEntities", "expectedAssemblers", "expectedBelts", "expectedInserters",
                      "expectedStations", "expectedStorageBoxes", "expectedCycles"):
                if k not in at_ready:
                    errors.append(f"cold load atReady missing {k}")
            for k in at_ready_int_fields:
                if k in at_ready and (_strict_int(at_ready.get(k)) is None or _strict_int(at_ready.get(k)) < 0):
                    errors.append(f"cold load atReady invalid integer {k}={at_ready.get(k)!r}")
            for k in at_ready_bool_fields:
                if k in at_ready and not isinstance(at_ready.get(k), bool):
                    errors.append(f"cold load atReady non-boolean {k}={at_ready.get(k)!r}")
            for k in at_ready_fp_fields:
                if k in at_ready and (not isinstance(at_ready.get(k), str) or not at_ready.get(k).strip()):
                    errors.append(f"cold load atReady null/invalid {k}={at_ready.get(k)!r}")
    main_sha = str(cold.get("mainSha256") or "").lower()
    side_sha = str(cold.get("sidecarSha256") or "").lower()
    if not _check_hex(main_sha) or not _check_hex(side_sha):
        errors.append("cold load hash missing/invalid")
    if cold.get("sidecarSha256") == "0" * 64:
        errors.append("cold load sidecarSha256 invalid")
    if strict:
        if str(cold.get("expectedSavedSha") or "").lower() != main_sha:
            errors.append("cold load expectedSavedSha differs from main hash")
    elif cold.get("expectedSavedSha") and str(cold.get("expectedSavedSha")).lower() != main_sha:
        errors.append("cold load expectedSavedSha differs from main hash")
    # Independent cold-load fingerprint file must match the report cold summary.
    cfp = os.path.join(run_dir, "cold-load-fingerprint.json")
    if not os.path.isfile(cfp):
        errors.append("missing cold-load-fingerprint.json")
    else:
        try:
            cfj = load_json(cfp)
            if not isinstance(cfj, dict):
                errors.append("cold-load-fingerprint.json not object")
            else:
                for key in ("mainSha256", "sidecarSha256", "sidecarMatches", "atReady", "rows",
                            "entities", "tick", "cycles", "continuedCycles", "fingerprint"):
                    if key not in cfj:
                        errors.append(f"cold-load-fingerprint missing {key}")
                if strict and cfj != cold:
                    errors.append("cold-load-fingerprint differs from report coldLoad summary")
                if str(cfj.get("mainSha256", "")).lower() != main_sha:
                    errors.append("cold-load-fingerprint mainSha256 mismatch")
                if str(cfj.get("sidecarSha256", "")).lower() != side_sha:
                    errors.append("cold-load-fingerprint sidecarSha256 mismatch")
                if cfj.get("sidecarMatches") is not True:
                    errors.append("cold-load-fingerprint sidecarMatches false")
                if isinstance(cfj.get("atReady"), dict) and isinstance(at_ready, dict):
                    if str(cfj["atReady"].get("fingerprint", "")) != str(at_ready.get("fingerprint", "")):
                        errors.append("cold-load-fingerprint atReady fingerprint mismatch")
                    if cfj["atReady"].get("matchesExpected") is not True:
                        errors.append("cold-load-fingerprint atReady matchesExpected false")
                    if strict and cfj["atReady"] != at_ready:
                        errors.append("cold-load-fingerprint atReady differs from report")
        except Exception as e:
            errors.append(f"cold-load-fingerprint.json invalid: {type(e).__name__}")
    expected_sha = str(cfg.get("expectedSavedSha") or "").lower()
    if expected_sha and main_sha != expected_sha:
        errors.append("cold load main hash differs from expected saved hash")
    exp_ent = _parse_int(cfg.get("expectedSavedEntities"))
    if exp_ent is not None and exp_ent >= 0 and _parse_int(cold.get("entities")) != exp_ent:
        errors.append("cold load entity count differs from expected saved entity count")
    # Source saved artifacts / run cross-check.
    source_run = plan_entry.get("slotSourceRun") if plan_entry else ""
    source_sc = (plan_entry.get("slotSourceScenario") or report.get("scenario")) if plan_entry else report.get("scenario")
    source_dir = None
    source_main = None
    source_save = None
    source_cfg_slot = None
    if source_run and root_dir:
        source_dir = os.path.join(root_dir, str(report.get("build")), str(source_sc), str(source_run), "saved")
    if source_dir and os.path.isdir(source_dir):
        slot = cold.get("slot") or cfg.get("slot")
        cand = os.path.join(source_dir, str(slot) + ".dsv")
        if os.path.isfile(cand):
            source_main = cand
        else:
            matches = glob.glob(os.path.join(source_dir, "*.dsv"))
            matches = [p for p in matches if not p.endswith(".moddsv") and not p.endswith(".twmeta")]
            if len(matches) == 1:
                source_main = matches[0]
        src_rep_path = os.path.join(os.path.dirname(source_dir), "run-probe-report.json")
        if os.path.isfile(src_rep_path):
            try:
                src_rep = load_json(src_rep_path)
                source_save = (src_rep.get("measurements") or {}).get("save")
                if not isinstance(source_save, dict):
                    source_save = None
                source_cfg_slot = (src_rep.get("config") or {}).get("slot")
            except Exception:
                source_save = None
    exp_fp = None
    exp_fp_path = os.path.join(run_dir, "expected-saved-fingerprint.json")
    if source_main:
        actual_main = sha_file(source_main)
        actual_main_bytes = os.path.getsize(source_main)
        actual_side_p = source_main + ".twmeta"
        actual_side = sha_file(actual_side_p) if os.path.isfile(actual_side_p) else None
        if actual_main != main_sha:
            errors.append("cold load main hash differs from source saved artifact")
        if _parse_int(cold.get("mainBytes")) != actual_main_bytes:
            errors.append("cold load mainBytes differs from source saved artifact")
        if actual_side is None or actual_side != side_sha:
            errors.append("cold load sidecar hash differs from source saved artifact")
        try:
            src_side_obj = load_json(actual_side_p) if os.path.isfile(actual_side_p) else {}
        except Exception:
            src_side_obj = {}
        if src_side_obj.get("mainSaveSha256") != main_sha or _parse_int(src_side_obj.get("mainSaveBytes")) != actual_main_bytes:
            errors.append("source sidecar main hash/bytes mismatch")
        if strict:
            src_cs = str(src_side_obj.get("contractSha256") or "")
            src_contract = src_side_obj.get("contract")
            if not _check_hex(src_cs) or src_cs != str(cold.get("contractSha256") or ""):
                errors.append("cold load contract hash differs from source sidecar contract")
            if not isinstance(src_contract, dict) or str(src_contract.get("contractSha256") or "") != src_cs:
                errors.append("source sidecar nested contract hash mismatch")
            if root_dir and source_cfg_slot:
                sample_side = os.path.join(root_dir, "samples", str(source_cfg_slot), str(source_cfg_slot) + ".dsv.twmeta")
                if os.path.isfile(sample_side):
                    try:
                        sample_obj = load_json(sample_side)
                        if sample_obj.get("contract") != src_contract or sample_obj.get("contractSha256") != src_cs:
                            errors.append("source sidecar contract differs from frozen source sample")
                    except Exception as e:
                        errors.append(f"cold source sample sidecar unreadable: {type(e).__name__}")
                elif strict:
                    errors.append("cold source frozen sample sidecar not found")
        # expected-saved-fingerprint must equal source saved-fingerprint and describe this hash.
        src_fp = os.path.join(os.path.dirname(source_dir), "saved-fingerprint.json")
        if not os.path.isfile(exp_fp_path):
            errors.append("missing expected-saved-fingerprint.json")
        else:
            try:
                exp_fp = load_json(exp_fp_path)
                if not isinstance(exp_fp, dict):
                    errors.append("expected-saved-fingerprint.json not object")
                    exp_fp = None
                else:
                    if str(exp_fp.get("mainSha256", "")).lower() != actual_main:
                        errors.append("expected-saved-fingerprint main hash differs from source")
                    if str(exp_fp.get("sidecarSha256", "")).lower() != str(actual_side or "").lower():
                        errors.append("expected-saved-fingerprint sidecar hash differs from source")
                    if _parse_int(exp_fp.get("mainBytes")) != actual_main_bytes:
                        errors.append("expected-saved-fingerprint mainBytes differs from source")
                    if os.path.isfile(src_fp):
                        if sha_file(src_fp) != sha_file(exp_fp_path):
                            errors.append("expected-saved-fingerprint differs from source run saved-fingerprint")
                    elif strict:
                        errors.append("source saved-fingerprint.json missing")
                    if strict and exp_fp.get("contractSha256") != cold.get("contractSha256"):
                        errors.append("cold load contract hash differs from expected saved contract")
                    if strict and source_save is not None:
                        for key in ("mainSha256", "sidecarSha256"):
                            if str(source_save.get(key, "")).lower() != str(exp_fp.get(key, "")).lower():
                                errors.append(f"expected-saved-fingerprint {key} differs from source save summary")
                        if _parse_int(source_save.get("mainBytes")) != _parse_int(exp_fp.get("mainBytes")):
                            errors.append("expected-saved-fingerprint mainBytes differs from source save summary")
                        if _parse_int(source_save.get("tick")) != _parse_int(exp_fp.get("tick")):
                            errors.append("expected-saved-fingerprint tick differs from source save summary")
                    elif strict and source_save is None:
                        errors.append("cold load source save summary not resolvable for strict validation")
            except Exception as e:
                errors.append(f"expected-saved-fingerprint.json invalid: {type(e).__name__}")
    else:
        if strict:
            errors.append("cold load source saved artifact not resolvable for strict validation")
    if strict:
        exp_int_fields = ("tick", "entities", "assemblers", "belts", "inserters", "stations",
                          "storageBoxes", "boxSlots", "cycles", "producedSum")
        if isinstance(exp_fp, dict):
            for k in exp_int_fields:
                v = _strict_int(exp_fp.get(k))
                if v is None or v < 0:
                    errors.append(f"expected-saved-fingerprint invalid {k}={exp_fp.get(k)!r}")
            for k in ("fingerprint", "structureFingerprint", "connectionsFingerprint"):
                if not isinstance(exp_fp.get(k), str) or not exp_fp.get(k):
                    errors.append(f"expected-saved-fingerprint missing {k}")
        exp_map = _rows_by_planet(exp_fp.get("rows"), errors, "expected-saved-fingerprint") if isinstance(exp_fp, dict) else {}
        ready_rows = at_ready.get("rows") if isinstance(at_ready, dict) else None
        ready_map = _rows_by_planet(ready_rows, errors, "cold load atReady")
        cont_rows = cold.get("rows")
        cont_map = _rows_by_planet(cont_rows, errors, "cold load continued")
        exp_tick = _strict_int(exp_fp.get("tick")) if isinstance(exp_fp, dict) else None
        saved_tick = _strict_int(at_ready.get("savedTick"))
        ready_tick = _strict_int(at_ready.get("tick"))
        cold_tick = _strict_int(cold.get("tick"))
        if exp_tick is None or exp_tick < 0:
            errors.append("expected-saved-fingerprint tick invalid")
        if saved_tick is None or saved_tick != exp_tick:
            errors.append(f"cold load savedTick {at_ready.get('savedTick')} != expected saved tick {exp_tick}")
        if ready_tick is None or cold_tick is None or ready_tick != cold_tick:
            errors.append(f"cold load atReady tick {at_ready.get('tick')} != cold tick {cold.get('tick')}")
        if exp_map and ready_map and set(exp_map) != set(ready_map):
            errors.append("cold load atReady planets differ from expected saved rows")
        if exp_map and cont_map and set(cont_map) != set(exp_map):
            errors.append("cold load continued planets differ from expected saved rows")
        exp_meta, ready_meta, cont_meta = {}, {}, {}
        for pid, row in exp_map.items():
            m = _validate_saved_row_schema(row, errors, f"expected saved planet {pid}", expected_tick=exp_tick)
            if m is not None:
                exp_meta[pid] = m
        for pid, row in ready_map.items():
            m = _validate_saved_row_schema(row, errors, f"cold load atReady planet {pid}", expected_tick=ready_tick, allow_null_phase=True)
            if m is not None:
                ready_meta[pid] = m
        for pid, row in cont_map.items():
            m = _validate_saved_row_schema(row, errors, f"cold load continued planet {pid}", expected_tick=None, allow_null_phase=True)
            if m is not None:
                cont_meta[pid] = m
        # per-planet ticks (strict, non-null)
        for pid in exp_map:
            rt = _strict_int(_row_get(exp_map[pid], "tick"))
            if rt is None:
                errors.append(f"expected saved planet {pid} missing Tick")
            elif rt != exp_tick:
                errors.append(f"expected saved planet {pid} Tick {rt} != saved tick {exp_tick}")
        for pid in ready_map:
            rt = _strict_int(_row_get(ready_map[pid], "tick"))
            if rt is None:
                errors.append(f"cold load atReady planet {pid} missing Tick")
            elif ready_tick is not None and rt != ready_tick:
                errors.append(f"cold load atReady planet {pid} Tick {rt} != ready tick {ready_tick}")
        for pid in cont_map:
            rt = _strict_int(_row_get(cont_map[pid], "tick"))
            if rt is None:
                errors.append(f"cold load continued planet {pid} missing Tick")
            elif ready_tick is not None and rt < ready_tick:
                errors.append(f"cold load continued planet {pid} Tick {rt} < ready tick {ready_tick}")
        metadata_keys = {"tick", "kind", "phase", "index", "scanid", "scanms"}
        transient = {"consumeregister", "productregister",
                     "powerenergycapacity", "powerenergycapacityw",
                     "powerenergyrequired", "powerenergyrequiredw",
                     "powerenergyserved", "powerenergyservedw"}
        static_cold = {"entities", "assemblers", "belts", "inserters", "stations",
                       "storageboxes", "boxslots", "structurefingerprint"}
        req_lower = {f.lower(): f for f in ROW_REQUIRED_FIELDS}
        for pid in sorted(set(exp_map) & set(ready_map)):
            er, gr = exp_map[pid], ready_map[pid]
            ekeys = {str(k).lower(): k for k in er}
            gkeys = {str(k).lower(): k for k in gr}
            for low, fname in req_lower.items():
                k = ekeys.get(low, fname)
                if k not in er:
                    continue
                if low in metadata_keys:
                    continue
                if low in transient:
                    continue
                if not same_tick and low not in static_cold:
                    continue
                if low not in gkeys:
                    errors.append(f"cold load planet {pid} atReady missing {k}")
                    continue
                if not _values_equal(er[k], gr[gkeys[low]]):
                    errors.append(f"cold load planet {pid} {k} differs from saved: {er[k]!r} != {gr[gkeys[low]]!r}")
        # aggregates
        agg_fields = (("entities", "Entities"), ("assemblers", "Assemblers"), ("belts", "Belts"),
                      ("inserters", "Inserters"), ("stations", "Stations"),
                      ("storageBoxes", "StorageBoxes"), ("boxSlots", "BoxSlots"),
                      ("cycles", "Cycles"), ("producedSum", "ProducedSum"))
        def _sum_rows(rm, meta):
            out = {}
            for k, field in agg_fields:
                total = 0
                for pid in rm:
                    v = (meta.get(pid) or {}).get("ints", {}).get(field)
                    if v is not None:
                        total += v
                out[k] = total
            return out
        ready_sums = _sum_rows(ready_map, ready_meta)
        exp_sums = _sum_rows(exp_map, exp_meta)
        for key, _field in agg_fields:
            av = _strict_int(at_ready.get(key))
            if key == "boxSlots":
                if at_ready.get("boxSlots") is not None and av != ready_sums[key]:
                    errors.append(f"cold load atReady boxSlots {at_ready.get('boxSlots')} != row sum {ready_sums[key]}")
            elif av != ready_sums[key]:
                errors.append(f"cold load atReady {key} {at_ready.get(key)} != row sum {ready_sums[key]}")
            exp_attr = "expected" + key[0].upper() + key[1:]
            ev = _strict_int(at_ready.get(exp_attr))
            if key == "boxSlots":
                if at_ready.get(exp_attr) is not None and ev != exp_sums[key]:
                    errors.append(f"cold load atReady expectedBoxSlots {at_ready.get(exp_attr)} != saved row sum {exp_sums[key]}")
            elif key == "producedSum":
                if at_ready.get(exp_attr) is not None and ev != exp_sums[key]:
                    errors.append(f"cold load atReady expectedProducedSum {at_ready.get(exp_attr)} != saved row sum {exp_sums[key]}")
            elif ev != exp_sums[key]:
                errors.append(f"cold load atReady {exp_attr} {at_ready.get(exp_attr)} != saved row sum {exp_sums[key]}")
            if isinstance(exp_fp, dict):
                fv = _strict_int(exp_fp.get(key))
                if fv != exp_sums[key]:
                    errors.append(f"expected-saved-fingerprint {key} {exp_fp.get(key)} != saved row sum {exp_sums[key]}")
            if key == "boxSlots":
                continue
            if key == "producedSum":
                # atReady exposes expected values for counts/cycles, not expectedProducedSum.
                continue
            if same_tick or key in ("entities", "assemblers", "belts", "inserters", "stations", "storageBoxes"):
                if av != ev:
                    errors.append(f"cold load atReady {key} != {exp_attr}")
        # fingerprints and joins
        ready_fp_re = _aggregate_row_fingerprint(list(ready_map.values())) if ready_map else None
        exp_fp_re = _aggregate_row_fingerprint(list(exp_map.values())) if exp_map else None
        if ready_fp_re is not None:
            if str(at_ready.get("fingerprint")) != ready_fp_re:
                errors.append(f"cold load atReady fingerprint {at_ready.get('fingerprint')} != recomputed {ready_fp_re}")
        if exp_fp_re is not None:
            if str(at_ready.get("expectedFingerprint")) != exp_fp_re:
                errors.append(f"cold load atReady expectedFingerprint {at_ready.get('expectedFingerprint')} != recomputed saved {exp_fp_re}")
            if isinstance(exp_fp, dict) and str(exp_fp.get("fingerprint")) != exp_fp_re:
                errors.append(f"expected-saved-fingerprint fingerprint {exp_fp.get('fingerprint')} != recomputed {exp_fp_re}")
        if same_tick and exp_fp_re is not None and ready_fp_re is not None and exp_fp_re != ready_fp_re:
            errors.append(f"cold load fingerprint differs saved {exp_fp_re} != ready {ready_fp_re}")
        ready_struct = _joined_row_fp(list(ready_map.values()), "structureFingerprint") if ready_map else None
        exp_struct = _joined_row_fp(list(exp_map.values()), "structureFingerprint") if exp_map else None
        ready_conn = _joined_row_fp(list(ready_map.values()), "connectionsFingerprint") if ready_map else None
        exp_conn = _joined_row_fp(list(exp_map.values()), "connectionsFingerprint") if exp_map else None
        if ready_struct is not None and ready_struct != exp_struct:
            errors.append("cold load atReady structure fingerprint differs from saved")
        if same_tick and ready_conn is not None and ready_conn != exp_conn:
            errors.append("cold load atReady connections fingerprint differs from saved")
        for label, val in (("atReady structureFingerprint", at_ready.get("structureFingerprint")),
                           ("cold structureFingerprint", cold.get("structureFingerprint"))):
            if ready_struct is not None and str(val) != ready_struct:
                errors.append(f"cold load {label} {val} != recomputed {ready_struct}")
        if isinstance(exp_fp, dict) and exp_struct is not None and str(exp_fp.get("structureFingerprint")) != exp_struct:
            errors.append(f"cold load expected structureFingerprint {exp_fp.get('structureFingerprint')} != recomputed {exp_struct}")
        for label, val in (("atReady connectionsFingerprint", at_ready.get("connectionsFingerprint")),
                           ("cold connectionsFingerprint", cold.get("connectionsFingerprint"))):
            if ready_conn is not None and str(val) != ready_conn:
                errors.append(f"cold load {label} {val} != recomputed {ready_conn}")
        if isinstance(exp_fp, dict) and exp_conn is not None and str(exp_fp.get("connectionsFingerprint")) != exp_conn:
            errors.append(f"cold load expected connectionsFingerprint {exp_fp.get('connectionsFingerprint')} != recomputed {exp_conn}")
        # same-tick vs explicitly named native observation
        freeze = cold.get("freeze")
        if at_ready.get("expectedRowsPresent") is not True:
            errors.append("cold load expectedRowsPresent not true")
        if same_tick:
            if at_ready.get("sameTickCompared") is not True:
                errors.append("cold load sameTickCompared not true")
            if at_ready.get("sameTickStateMatches") is not True:
                errors.append("cold load sameTickStateMatches not true")
            if exp_tick is None or ready_tick != exp_tick or saved_tick != exp_tick or cold_tick != exp_tick:
                hint = " (+1-frame ordinary observation must use coldLoadObservation=native-first-frame)" if (ready_tick is not None and exp_tick is not None and ready_tick == exp_tick + 1) else ""
                errors.append(f"cold load strict same-tick qualification failed: saved={saved_tick} expected={exp_tick} ready={ready_tick} cold={cold_tick}{hint}")
            if new_probe:
                freeze_keys = ("enabled", "mode", "engaged", "skippedFrames", "compensatedTicks",
                               "firstRawTick", "firstCompensatedTick", "lastRawTick",
                               "lastCompensatedTick", "readyTick", "savedTick")
                if not isinstance(freeze, dict):
                    errors.append("cold load freeze metadata missing")
                else:
                    for fk in freeze_keys:
                        if fk not in freeze:
                            errors.append(f"cold load freeze missing {fk}")
                    if freeze.get("enabled") is not True:
                        errors.append("cold load freeze enabled not true")
                    if freeze.get("mode") != "same-tick":
                        errors.append(f"cold load freeze mode {freeze.get('mode')!r} != same-tick")
                    if freeze.get("engaged") is not True:
                        errors.append("cold load freeze not engaged")
                    sf = _strict_int(freeze.get("skippedFrames"))
                    ct = _strict_int(freeze.get("compensatedTicks"))
                    if sf is None or sf < 1:
                        errors.append("cold load freeze skippedFrames invalid")
                    if ct is None or sf is None or ct != sf:
                        errors.append(f"cold load freeze compensatedTicks {ct} != skippedFrames {sf}")
                    for a, b in (("firstRawTick", "firstCompensatedTick"), ("lastRawTick", "lastCompensatedTick")):
                        va, vb = _strict_int(freeze.get(a)), _strict_int(freeze.get(b))
                        if va is None or vb is None:
                            errors.append(f"cold load freeze {a}/{b} missing")
                        else:
                            if va != vb + 1:
                                errors.append(f"cold load freeze {a}/{b} compensation invalid")
                            if exp_tick is not None and (vb != exp_tick or va != exp_tick + 1):
                                errors.append(f"cold load freeze {a}/{b} ticks do not match saved tick {exp_tick}")
                    frt, fst = _strict_int(freeze.get("readyTick")), _strict_int(freeze.get("savedTick"))
                    if ready_tick is not None and frt != ready_tick:
                        errors.append("cold load freeze readyTick mismatch")
                    if exp_tick is not None and fst != exp_tick:
                        errors.append("cold load freeze savedTick mismatch")
            if cold.get("observationMode") not in (None, "", "same-tick"):
                errors.append(f"cold load observationMode {cold.get('observationMode')!r} conflicts with plan same-tick")
        else:
            # Explicitly named ordinary observation; never a substitute for same-tick acceptance.
            if cold.get("observationMode") != "native-first-frame":
                errors.append("cold load native observation must be named native-first-frame")
            if at_ready.get("sameTickCompared") is not False:
                errors.append("cold load native observation sameTickCompared must be false")
            if at_ready.get("sameTickStateMatches") is not False:
                errors.append("cold load native observation sameTickStateMatches must be false")
            if new_probe:
                freeze_keys = ("enabled", "mode", "engaged", "skippedFrames", "compensatedTicks",
                               "firstRawTick", "firstCompensatedTick", "lastRawTick",
                               "lastCompensatedTick", "readyTick", "savedTick")
                if not isinstance(freeze, dict):
                    errors.append("cold load native observation missing freeze metadata")
                else:
                    for fk in freeze_keys:
                        if fk not in freeze:
                            errors.append(f"cold load native freeze missing {fk}")
                    if freeze.get("enabled") is not True or freeze.get("mode") != "native-first-frame":
                        errors.append("cold load native freeze metadata invalid")
                    if freeze.get("engaged") is not False or _strict_int(freeze.get("skippedFrames")) != 0 or _strict_int(freeze.get("compensatedTicks")) != 0:
                        errors.append("cold load native observation must not freeze/compensate")
                    for fk in ("firstRawTick", "firstCompensatedTick", "lastRawTick", "lastCompensatedTick"):
                        if freeze.get(fk) is not None:
                            errors.append(f"cold load native freeze {fk} must be null")
                    if ready_tick is not None and _strict_int(freeze.get("readyTick")) != ready_tick:
                        errors.append("cold load native freeze readyTick mismatch")
                    if exp_tick is not None and _strict_int(freeze.get("savedTick")) != exp_tick:
                        errors.append("cold load native freeze savedTick mismatch")
            nf = cold.get("nativeFirstFrame")
            if not isinstance(nf, dict):
                errors.append("cold load native observation missing nativeFirstFrame")
            else:
                nf_int_fields = ("readyTick", "firstLogicTick", "tickAdvance", "freezeSkippedFrames",
                                 "entities", "powerEnergyRequired", "powerEnergyServed",
                                 "powerEnergyCapacity", "registerNonEmptyPlanets")
                for k in nf_int_fields:
                    v = _strict_int(nf.get(k))
                    if v is None or v < 0:
                        errors.append(f"cold load nativeFirstFrame invalid {k}={nf.get(k)!r}")
                if nf.get("observed") is not True:
                    errors.append("cold load native observation not observed")
                n_rows = nf.get("rows")
                n_map = _rows_by_planet(n_rows, errors, "cold load nativeFirstFrame")
                n_meta = {}
                ft0 = _strict_int(nf.get("firstLogicTick"))
                for pid, row in n_map.items():
                    m = _validate_saved_row_schema(row, errors, f"cold load native first frame planet {pid}",
                                                   expected_tick=ft0, allow_null_phase=True)
                    if m is not None:
                        n_meta[pid] = m
                if exp_map and n_map and set(n_map) != set(exp_map):
                    errors.append("cold load native first frame planets differ from saved")
                ft = _strict_int(nf.get("firstLogicTick"))
                rt = _strict_int(nf.get("readyTick"))
                ta = _strict_int(nf.get("tickAdvance"))
                if ft is None or rt is None or ft != rt + 1 or ta != 1:
                    if ft is not None and rt is not None and ft > rt + 1:
                        native_qualification = "native-delayed-observation"
                    errors.append(f"cold load native firstLogicTick {ft} must equal readyTick {rt} + 1 with tickAdvance=1 (got {ta})")
                elif probe_version in (R8_PROBE_VERSION, R9_PROBE_VERSION, R10_PROBE_VERSION, R11_PROBE_VERSION) and (
                    nf.get("capturePoint") != "LogicFrame.postfix" or
                    nf.get("qualification") != "native-first-frame-observation"
                ):
                    errors.append("cold load native first frame lacks LogicFrame.postfix qualification")
                else:
                    native_qualification = "native-first-frame-observation"
                if _strict_int(nf.get("freezeSkippedFrames")) != 0:
                    errors.append("cold load native first frame freezeSkippedFrames != 0")
                if ready_tick is not None and rt != ready_tick:
                    errors.append("cold load native first frame readyTick mismatch")
                if n_map:
                    for pid, meta in n_meta.items():
                        ints = meta["ints"]
                        for rawk, wk in (("PowerRequired", "PowerRequiredW"),
                                         ("PowerEnergyRequired", "PowerEnergyRequiredW"),
                                         ("PowerEnergyServed", "PowerEnergyServedW"),
                                         ("PowerEnergyCapacity", "PowerEnergyCapacityW")):
                            rv, wv = ints.get(rawk), ints.get(wk)
                            if rv is not None and wv is not None and wv != rv * 60:
                                errors.append(f"cold load native first frame planet {pid} {wk} != {rawk}*60")
                    n_entities = sum(m["ints"].get("Entities") or 0 for m in n_meta.values())
                    n_req = sum(m["ints"].get("PowerEnergyRequired") or 0 for m in n_meta.values())
                    n_served = sum(m["ints"].get("PowerEnergyServed") or 0 for m in n_meta.values())
                    n_cap = sum(m["ints"].get("PowerEnergyCapacity") or 0 for m in n_meta.values())
                    n_reg = sum(1 for m in n_meta.values()
                                if str(_row_get(m["low"], "productregister") or "") != "" or
                                   str(_row_get(m["low"], "consumeregister") or "") != "")
                    for fld, want in (("entities", n_entities), ("powerEnergyRequired", n_req),
                                      ("powerEnergyServed", n_served), ("powerEnergyCapacity", n_cap),
                                      ("registerNonEmptyPlanets", n_reg)):
                        if _strict_int(nf.get(fld)) != want:
                            errors.append(f"cold load native first frame {fld} {nf.get(fld)} != row sum {want}")
                    if exp_map and n_map:
                        for pid in sorted(set(n_map) & set(exp_map)):
                            gkeys = {str(k).lower(): k for k in n_map[pid]}
                            ekeys = {str(k).lower(): k for k in exp_map[pid]}
                            for low in static_cold:
                                if low not in gkeys or low not in ekeys:
                                    errors.append(f"cold load native first frame planet {pid} missing {low}")
                                    continue
                                if not _values_equal(exp_map[pid][ekeys[low]], n_map[pid][gkeys[low]]):
                                    errors.append(f"cold load native first frame planet {pid} {gkeys[low]} differs from saved")
                    exp_meta_vals = [exp_meta.get(pid) or {"ints": {}, "low": {}} for pid in exp_map]
                    saved_req = sum(m["ints"].get("PowerEnergyRequired") or 0 for m in exp_meta_vals)
                    saved_served = sum(m["ints"].get("PowerEnergyServed") or 0 for m in exp_meta_vals)
                    saved_cap = sum(m["ints"].get("PowerEnergyCapacity") or 0 for m in exp_meta_vals)
                    saved_reg = sum(1 for m in exp_meta_vals
                                    if str(_row_get(m["low"], "productregister") or "") != "" or
                                       str(_row_get(m["low"], "consumeregister") or "") != "")
                    if saved_served > 0 and n_served <= 0:
                        errors.append("cold load native first frame powerEnergyServed not repopulated")
                    if saved_req > 0 and n_req <= 0:
                        errors.append("cold load native first frame powerEnergyRequired not repopulated")
                    if saved_cap > 0 and n_cap <= 0:
                        errors.append("cold load native first frame powerEnergyCapacity not repopulated")
                    if probe_version in (R10_PROBE_VERSION, R11_PROBE_VERSION):
                        from cold_activity import check_native_activity
                        try:
                            check_native_activity(run_dir, nf, ready_meta, n_meta, saved_reg > 0)
                        except (OSError, KeyError, TypeError, ValueError) as exc:
                            errors.append(f"cold native activity proof: {exc}")
                    elif saved_reg > 0 and n_reg <= 0:
                        errors.append("cold load native first frame registers not repopulated")
                    if not (n_served > 0 or n_cap > 0 or n_reg > 0):
                        errors.append("cold load native first frame transient fields not populated")
        # continued state and continuation arithmetic
        if cont_map:
            cont_sums = {}
            for k, field in (("entities", "Entities"), ("cycles", "Cycles"), ("producedSum", "ProducedSum")):
                cont_sums[k] = sum((cont_meta.get(pid) or {}).get("ints", {}).get(field) or 0 for pid in cont_map)
            cv_ent = _strict_int(cold.get("entities"))
            cv_cyc = _strict_int(cold.get("cycles"))
            cv_prod = _strict_int(cold.get("producedSum"))
            if cv_ent != cont_sums["entities"]:
                errors.append(f"cold load entities {cold.get('entities')} != continued row sum {cont_sums['entities']}")
            if cv_cyc != cont_sums["cycles"]:
                errors.append(f"cold load cycles {cold.get('cycles')} != continued row sum {cont_sums['cycles']}")
            if cv_prod != cont_sums["producedSum"]:
                errors.append(f"cold load producedSum {cold.get('producedSum')} != continued row sum {cont_sums['producedSum']}")
            cont_fp = _aggregate_row_fingerprint(list(cont_map.values()))
            if str(cold.get("fingerprint")) != cont_fp:
                errors.append(f"cold load continued fingerprint {cold.get('fingerprint')} != recomputed {cont_fp}")
            cont_ticks = {_strict_int(_row_get(r, "tick")) for r in cont_map.values()}
            if len(cont_ticks) != 1 or None in cont_ticks:
                errors.append("cold load continued rows have inconsistent/missing Tick")
            exp_cycles_ready = _strict_int(at_ready.get("cycles"))
            exp_cycles_saved = _strict_int(at_ready.get("expectedCycles"))
            exp_ent_ready = _strict_int(at_ready.get("entities"))
            exp_ent_saved = _strict_int(at_ready.get("expectedEntities"))
            exp_prod_ready = _strict_int(at_ready.get("producedSum"))
            cv_exp_cycles = _strict_int(cold.get("expectedCycles"))
            if cv_exp_cycles != exp_cycles_saved:
                errors.append(f"cold load expectedCycles {cold.get('expectedCycles')} != atReady expectedCycles {exp_cycles_saved}")
            if cv_exp_cycles is not None and isinstance(exp_fp, dict) and _strict_int(exp_fp.get("cycles")) != cv_exp_cycles:
                errors.append(f"cold load expectedCycles {cv_exp_cycles} != expected saved cycles {exp_fp.get('cycles')}")
            if _strict_int(cold.get("expectedEntities")) != exp_ent_saved:
                errors.append("cold load expectedEntities != atReady expectedEntities")
            cv_cont_cyc = _strict_int(cold.get("continuedCycles"))
            cv_cont_after = _strict_int(cold.get("continuedCyclesAfterReady"))
            cv_cont_prod = _strict_int(cold.get("continuedProduced"))
            if None in (cv_cyc, cv_exp_cycles, cv_cont_cyc):
                errors.append("cold load continuedCycles formula unavailable/invalid")
            elif cv_cont_cyc != cv_cyc - cv_exp_cycles:
                errors.append("cold load continuedCycles formula mismatch")
            if None in (cv_cyc, exp_cycles_ready, cv_cont_after):
                errors.append("cold load continuedCyclesAfterReady formula unavailable/invalid")
            elif cv_cont_after != cv_cyc - exp_cycles_ready:
                errors.append("cold load continuedCyclesAfterReady formula mismatch")
            if None in (cv_prod, exp_prod_ready, cv_cont_prod):
                errors.append("cold load continuedProduced formula unavailable/invalid")
            elif cv_cont_prod != cv_prod - exp_prod_ready:
                errors.append("cold load continuedProduced formula mismatch")
            if cv_cyc is None or exp_cycles_ready is None or cv_cyc < exp_cycles_ready:
                errors.append("cold load continued cycles regressed")
    else:
        # Historical/legacy mode keeps prior structural checks only.
        if cold.get("continuedCycles") is not None:
            cc = _parse_float(cold.get("continuedCycles"))
            if cc is None or not math.isfinite(cc) or cc < 0:
                errors.append("cold load continuedCycles invalid")
        if isinstance(exp_fp, dict) and isinstance(at_ready, dict) and isinstance(at_ready.get("rows"), list):
            exp_rows = {int(_row_get(r, "planetId")): r for r in exp_fp.get("rows", []) if isinstance(r, dict) and _row_get(r, "planetId") is not None}
            got_rows = {int(_row_get(r, "planetId")): r for r in at_ready["rows"] if isinstance(r, dict) and _row_get(r, "planetId") is not None}
            if set(exp_rows) != set(got_rows):
                errors.append("cold load atReady planets differ from expected saved rows")
    info["cold"] = {"slot": cold.get("slot"), "mainSha256": main_sha, "sidecarSha256": side_sha,
                    "observation": obs,
                    "qualification": "same-tick" if same_tick else native_qualification}


def _guard_validation(run_id, report, launch, exit_obj, identity, root_dir, errors, warnings, strict,
                      allowed_failed_exits=None):
    allowed_failed = set(allowed_failed_exits or [])
    if not isinstance(launch, dict):
        return None
    gr = launch.get("guardReceipt")
    ex_gr = exit_obj.get("guardReceipt") if isinstance(exit_obj, dict) else None
    if not gr:
        errors.append("launch missing guardReceipt reference")
        return None
    if ex_gr is not None and ex_gr != gr:
        errors.append("guardReceipt mismatch launch/exit")
    if strict and isinstance(exit_obj, dict) and ex_gr is None:
        errors.append("process-exited missing guardReceipt")
    if strict and not isinstance(exit_obj, dict):
        errors.append("process-exited missing/invalid for guard chain")
    if strict and isinstance(launch, dict) and launch.get("batchId") is None:
        errors.append("launch missing batchId")
    if strict:
        expected_gr = f"setup/guard-receipts/{launch.get('batchId')}.json"
        if str(gr).replace("\\", "/") != expected_gr:
            errors.append(f"guardReceipt path {gr!r} != canonical {expected_gr!r}")
    if not _safe_rel(str(gr)):
        errors.append("guardReceipt path unsafe/absolute")
        return None
    grp = os.path.join(root_dir, str(gr))
    if not os.path.isfile(grp):
        errors.append(f"guard receipt missing: {gr}")
        return None
    try:
        grec = load_json(grp)
    except Exception as e:
        errors.append(f"guard receipt unreadable: {type(e).__name__}")
        return None
    if not isinstance(grec, dict):
        errors.append("guard receipt not object")
        return None
    core = ("batchId", "before", "endGuard", "after", "guardBatchEndUtc", "exits",
            "minPostExitGuardSeconds", "remainingProcesses")
    for need in core:
        if need not in grec:
            errors.append(f"guard receipt missing field {need}")
    if strict:
        for need in ("schema", "guardBatchStartUtc", "guardBatchEndUtc", "lastProcessExitUtc",
                     "postExitGuardSeconds", "minPostExitGuardSeconds", "remainingProcesses",
                     "processedRuns", "cancelled", "exits", "previousBatchId",
                     "previousBatchAfterHash", "previousBatchEndUtc"):
            if need not in grec:
                errors.append(f"guard receipt missing strict field {need}")
        if grec.get("schema") != GUARD_SCHEMA:
            errors.append("guard receipt schema mismatch")
        if not re.fullmatch(r"\d{8}-\d{9}-[0-9a-f]{8}", str(grec.get("batchId") or "")):
            errors.append("guard receipt batchId format invalid")
    if grec.get("batchId") != launch.get("batchId"):
        errors.append("guard receipt batchId mismatch")
    if grec.get("error") not in (None, ""):
        err_text = str(grec.get("error"))
        explained = bool(allowed_failed) and any(str(rid) in err_text for rid in allowed_failed)
        if not explained:
            errors.append(f"guard receipt error recorded: {grec.get('error')}")
    if grec.get("cancelled") is True:
        errors.append("guard receipt cancelled true")
    elif grec.get("cancelled") not in (False, None):
        errors.append("guard receipt cancelled invalid")
    before = grec.get("before") if isinstance(grec.get("before"), dict) else None
    if not before or not _check_hex(str(before.get("sha256", ""))):
        errors.append("guard receipt before state invalid")
    else:
        for phase in ("endGuard", "after"):
            ph = grec.get(phase)
            if not isinstance(ph, dict):
                errors.append(f"guard receipt {phase} invalid")
                continue
            if ph.get("sha256") != before.get("sha256"):
                errors.append(f"guard receipt options hash changed in {phase}")
            if strict:
                for key in ("writeTimeUtc", "unixNs", "attributes"):
                    if key not in ph:
                        errors.append(f"guard receipt {phase} missing {key}")
                if ph.get("sha256") != before.get("sha256"):
                    errors.append(f"guard receipt {phase} state mismatch")
        if strict and grec.get("after") != grec.get("before"):
            # writeTime/attrs must be unchanged; JSON number equality
            for key in ("sha256", "writeTimeUtc", "unixNs", "attributes"):
                if (grec.get("after") or {}).get(key) != before.get(key):
                    errors.append("guard receipt after state differs from before")
        if strict and grec.get("endGuard") != grec.get("before"):
            errors.append("guard receipt endGuard state differs from before")
    exits = grec.get("exits")
    if not isinstance(exits, list) or not exits:
        errors.append("guard receipt exits empty/invalid")
        exits = []
    mine = [e for e in exits if isinstance(e, dict) and e.get("runId") == run_id]
    if len(mine) != 1:
        errors.append(f"guard receipt {run_id} exit count {len(mine)} != 1")
    for e in mine:
        for k in ("pid", "exitCode", "startedUtc", "exitedUtc"):
            if k not in e:
                errors.append(f"guard receipt exit missing {k}")
        if launch and e.get("pid") != launch.get("pid"):
            errors.append("guard receipt exit pid mismatch")
        if exit_obj and e.get("pid") != exit_obj.get("pid"):
            errors.append("guard receipt exit pid differs from process-exited")
        if e.get("exitCode") != 0:
            errors.append("guard receipt own exitCode not zero")
        if e.get("timedOut") is not False or e.get("cancelled") is not False:
            errors.append("guard receipt own run timed out/cancelled")
        if e.get("optionsMatch") is not True:
            errors.append("guard receipt own optionsMatch false")
        if e.get("remainingProcessesAtExit") not in (0,):
            errors.append("guard receipt own remainingProcessesAtExit not zero")
        if e.get("error") not in (None, ""):
            errors.append(f"guard receipt own run error recorded: {e.get('error')}")
        # Chain launch -> process-exited -> guard receipt identity and timeline.
        if launch:
            if strict:
                if not _iso_equal(launch.get("startedUtc"), e.get("startedUtc")):
                    errors.append("guard receipt startedUtc differs from launch startedUtc")
            elif launch.get("startedUtc") and e.get("startedUtc") and not _iso_equal(launch.get("startedUtc"), e.get("startedUtc")):
                errors.append("guard receipt startedUtc differs from launch startedUtc")
            if isinstance(exit_obj, dict):
                if strict:
                    if exit_obj.get("runId") != run_id:
                        errors.append("process-exited runId mismatch")
                    if exit_obj.get("batchId") != grec.get("batchId"):
                        errors.append("process-exited batchId differs from guard receipt")
                    if exit_obj.get("guardReceipt") != gr:
                        errors.append("process-exited guardReceipt differs from launch")
                    if exit_obj.get("scenario") != report.get("scenario"):
                        errors.append("process-exited scenario mismatch")
                    if exit_obj.get("mode") != report.get("mode"):
                        errors.append("process-exited mode mismatch")
                    if str(exit_obj.get("build")) != str(report.get("build")):
                        errors.append("process-exited build mismatch")
                    if exit_obj.get("pid") != e.get("pid"):
                        errors.append("process-exited pid differs from guard receipt")
                    if not _iso_equal(exit_obj.get("startedUtc"), e.get("startedUtc")):
                        errors.append("process-exited startedUtc differs from guard receipt")
                    if not _iso_equal(exit_obj.get("exitedUtc"), e.get("exitedUtc")):
                        errors.append("process-exited exitedUtc differs from guard receipt")
                    for k in ("exitCode", "optionsMatch", "remainingProcessesAtExit", "cancelled", "timedOut"):
                        if exit_obj.get(k) != e.get(k):
                            errors.append(f"process-exited {k} differs from guard receipt")
                    if exit_obj.get("error") not in (None, ""):
                        errors.append(f"process-exited error recorded: {exit_obj.get('error')}")
                else:
                    if exit_obj.get("runId") is not None and exit_obj.get("runId") != run_id:
                        errors.append("process-exited runId mismatch")
                    if exit_obj.get("batchId") is not None and exit_obj.get("batchId") != grec.get("batchId"):
                        errors.append("process-exited batchId differs from guard receipt")
                    if exit_obj.get("guardReceipt") is not None and exit_obj.get("guardReceipt") != gr:
                        errors.append("process-exited guardReceipt differs from launch")
                    if exit_obj.get("scenario") is not None and exit_obj.get("scenario") != report.get("scenario"):
                        errors.append("process-exited scenario mismatch")
                    if exit_obj.get("mode") is not None and exit_obj.get("mode") != report.get("mode"):
                        errors.append("process-exited mode mismatch")
                    if exit_obj.get("build") is not None and str(exit_obj.get("build")) != str(report.get("build")):
                        errors.append("process-exited build mismatch")
                    if exit_obj.get("pid") != e.get("pid"):
                        errors.append("process-exited pid differs from guard receipt")
                    if exit_obj.get("startedUtc") and not _iso_equal(exit_obj.get("startedUtc"), e.get("startedUtc")):
                        errors.append("process-exited startedUtc differs from guard receipt")
                    if exit_obj.get("exitedUtc") and not _iso_equal(exit_obj.get("exitedUtc"), e.get("exitedUtc")):
                        errors.append("process-exited exitedUtc differs from guard receipt")
                    for k in ("exitCode", "optionsMatch", "remainingProcessesAtExit", "cancelled", "timedOut"):
                        if k in exit_obj and exit_obj.get(k) != e.get(k):
                            errors.append(f"process-exited {k} differs from guard receipt")
                    if exit_obj.get("error") not in (None, ""):
                        errors.append(f"process-exited error recorded: {exit_obj.get('error')}")
    # verify every exit identity/timeline
    seen_runs = set()
    for e in exits:
        if not isinstance(e, dict):
            errors.append("guard receipt exit not object")
            continue
        for k in ("runId", "pid", "exitCode", "startedUtc", "exitedUtc", "optionsMatch",
                  "remainingProcessesAtExit", "cancelled", "timedOut"):
            if k not in e:
                errors.append(f"guard receipt exit missing {k}")
        rid = e.get("runId")
        if not rid:
            errors.append("guard receipt exit missing runId")
        elif rid in seen_runs:
            errors.append(f"guard receipt duplicate exit runId {rid}")
        seen_runs.add(rid)
        if rid not in allowed_failed:
            if e.get("exitCode") != 0:
                errors.append(f"guard receipt exit {rid} exitCode {e.get('exitCode')} != 0")
        if e.get("optionsMatch") is not True:
            errors.append(f"guard receipt exit {rid} optionsMatch false")
        if e.get("remainingProcessesAtExit") != 0:
            errors.append(f"guard receipt exit {rid} remainingProcessesAtExit != 0")
        if e.get("timedOut") is not False or e.get("cancelled") is not False:
            errors.append(f"guard receipt exit {rid} timed out/cancelled")
        if e.get("error") not in (None, "") and rid not in allowed_failed:
            errors.append(f"guard receipt exit {rid} error recorded: {e.get('error')}")
        try:
            st = _parse_iso(e["startedUtc"])
            en = _parse_iso(e["exitedUtc"])
            if en < st:
                errors.append("guard receipt exit before start")
        except Exception:
            errors.append("guard receipt bad exit timestamp")
        if e.get("pid") == launch.get("pid") and e.get("runId") != run_id:
            errors.append("guard receipt pid belongs to another runId")
    try:
        batch_end = _parse_iso(grec["guardBatchEndUtc"])
        batch_start = _parse_iso(grec.get("guardBatchStartUtc", launch.get("guardBatchStartUtc", "")))
        if batch_end < batch_start:
            errors.append("guard receipt batch end before start")
        if strict:
            if not _iso_equal(launch.get("guardBatchStartUtc"), grec.get("guardBatchStartUtc")):
                errors.append("launch guardBatchStartUtc differs from guard receipt")
        elif launch.get("guardBatchStartUtc") and not _iso_equal(launch.get("guardBatchStartUtc"), grec.get("guardBatchStartUtc")):
            errors.append("launch guardBatchStartUtc differs from guard receipt")
        for e in exits:
            if not isinstance(e, dict) or not e.get("startedUtc") or not e.get("exitedUtc"):
                continue
            st = _parse_iso(e["startedUtc"])
            en = _parse_iso(e["exitedUtc"])
            if st < batch_start:
                errors.append(f"guard receipt exit {e.get('runId')} started before batch start")
            if en > batch_end:
                errors.append(f"guard receipt exit {e.get('runId')} exited after batch end")
        tails = []
        for e in exits:
            if isinstance(e, dict) and e.get("exitedUtc"):
                tails.append(batch_end - _parse_iso(e["exitedUtc"]))
        if not tails:
            errors.append("guard receipt has no exit times")
        else:
            mn = min(tails)
            if mn < 119.999:
                errors.append(f"guard receipt recomputed tail {mn:.6f}s below 120s")
            if grec.get("minPostExitGuardSeconds") is not None:
                mps = _parse_float(grec.get("minPostExitGuardSeconds"))
                if mps is None or not math.isfinite(mps) or mps < 119.999:
                    errors.append("guard receipt minPostExitGuardSeconds below 120s")
                elif abs(mps - mn) > 0.01:
                    errors.append(f"guard receipt minPostExitGuardSeconds {mps} differs from recomputed {mn}")
            if strict:
                last_exit = max((_parse_iso(e["exitedUtc"]) for e in exits if isinstance(e, dict) and e.get("exitedUtc")), default=None)
                if last_exit is None or grec.get("lastProcessExitUtc") is None:
                    errors.append("guard receipt lastProcessExitUtc missing")
                else:
                    if abs(_parse_iso(grec["lastProcessExitUtc"]) - last_exit) > 0.01:
                        errors.append("guard receipt lastProcessExitUtc mismatch")
                    post = _parse_float(grec.get("postExitGuardSeconds"))
                    recomputed_post = batch_end - last_exit
                    if post is None or post < 119.999:
                        errors.append("guard receipt postExitGuardSeconds below 120s")
                    elif abs(post - recomputed_post) > 0.01:
                        errors.append(f"guard receipt postExitGuardSeconds {post} differs from recomputed {recomputed_post}")
        # sequential start after previous end within batch
        ordered = sorted([e for e in exits if isinstance(e, dict) and e.get("startedUtc") and e.get("exitedUtc")],
                         key=lambda e: _parse_iso(e["startedUtc"]))
        for a, b in zip(ordered, ordered[1:]):
            if _parse_iso(b["startedUtc"]) < _parse_iso(a["exitedUtc"]):
                errors.append("guard receipt overlapping owned processes")
        # keep chronological exits = receipt order (prevents reordering/insertion slips)
        if ordered and [e.get("runId") for e in ordered] != [e.get("runId") for e in exits if isinstance(e, dict)]:
            errors.append("guard receipt exits are not in chronological order")
    except Exception as e:
        errors.append(f"guard receipt timing unreadable: {type(e).__name__}")
    rem = grec.get("remainingProcesses")
    if rem != 0:
        if not strict and rem == 1 and isinstance(identity, dict) and "r2-working-tree" in str(identity.get("probeSourceRevision", "")):
            warnings.append("legacy guard receipt remainingProcesses=1 retained as historical boundary")
        else:
            errors.append(f"guard receipt remainingProcesses {rem} != 0")
    if strict:
        if _parse_int(grec.get("processedRuns")) != len(exits):
            errors.append("guard receipt processedRuns != exits count")
        prev_id = grec.get("previousBatchId")
        prev_hash = grec.get("previousBatchAfterHash")
        prev_end = grec.get("previousBatchEndUtc")
        if prev_id in (None, ""):
            if prev_hash not in (None, "") or prev_end not in (None, ""):
                errors.append("guard receipt previous batch fields inconsistent (id missing)")
        else:
            if not _check_hex(str(prev_hash or ""), 64):
                errors.append("guard receipt previousBatchAfterHash invalid")
            if not prev_end:
                errors.append("guard receipt previousBatchEndUtc missing")
            else:
                try:
                    if _parse_iso(prev_end) > _parse_iso(grec.get("guardBatchStartUtc", "")):
                        errors.append("guard receipt overlaps previous batch")
                except Exception:
                    errors.append("guard receipt bad previous batch timestamp")
            if prev_hash and before and prev_hash != before.get("sha256"):
                errors.append("guard receipt previous batch hash differs from current before hash")
    return grec


def _sample_validation(cfg, report, run_dir, root_dir, plan_entry, launch, exit_obj, identity, errors, warnings, strict):
    if not isinstance(launch, dict):
        return
    slot = cfg.get("slot")
    source_run = plan_entry.get("slotSourceRun") if plan_entry else ""
    source_sc = (plan_entry.get("slotSourceScenario") or report.get("scenario")) if plan_entry else report.get("scenario")
    src_dir = None
    if source_run and root_dir:
        src_dir = os.path.join(root_dir, str(report.get("build")), str(source_sc), str(source_run), "saved")
    elif root_dir:
        src_dir = os.path.join(root_dir, "samples", str(slot))
    found_main = None
    if src_dir and os.path.isdir(src_dir):
        cand = os.path.join(src_dir, str(slot) + ".dsv")
        if os.path.isfile(cand):
            found_main = cand
        elif source_run:
            matches = [p for p in glob.glob(os.path.join(src_dir, "*.dsv"))
                       if not p.endswith(".moddsv") and ".dsv." not in p]
            if len(matches) == 1:
                found_main = matches[0]
    if found_main:
        if strict:
            try:
                writer = writer_build(found_main, report.get("build"))
                if source_run and writer != str(report.get("build")):
                    errors.append("saved artifact writer differs from source run")
                manifest_path = os.path.join(root_dir, "samples", "samples-manifest.json")
                item = {}
                if not source_run and os.path.isfile(manifest_path):
                    item = load_json(manifest_path).get(slot, {})
                # Historical roots lack both provenance fields. Their main
                # header is still mandatory, and deleting one field is invalid.
                if "sampleWriterBuild" in launch or "writerBuild" in item:
                    if launch.get("sampleWriterBuild") != writer:
                        errors.append("launch sampleWriterBuild differs from VFSAVE")
                    if not source_run and (str(item.get("writerBuild")) != writer or any(
                            str(item.get(k, "")).lower() != str(launch.get(l, "")).lower()
                            for k, l in (("mainSha256", "sampleMainSha256"), ("sidecarSha256", "sampleSidecarSha256")))):
                        errors.append("sample manifest identity differs from writer or launch")
            except (OSError, ValueError, TypeError, AttributeError) as exc:
                errors.append(f"save writer validation failed: {exc}")
        actual_main = sha_file(found_main)
        actual_side = sha_file(found_main + ".twmeta") if os.path.isfile(found_main + ".twmeta") else None
        launch_main = str(launch.get("sampleMainSha256") or "").lower()
        launch_side = str(launch.get("sampleSidecarSha256") or "").lower()
        if launch_main != actual_main:
            errors.append("launch sampleMainSha256 does not match frozen sample")
        if actual_side is not None and launch_side != actual_side:
            errors.append("launch sampleSidecarSha256 does not match frozen sample")
        if actual_side is None and strict:
            errors.append("sample sidecar missing")
    else:
        if strict:
            errors.append("strict validation missing actual sample source files")
        else:
            known = KNOWN_SAMPLE_HASHES.get(str(slot))
            if known:
                lm = str(launch.get("sampleMainSha256") or "").lower()
                ls = str(launch.get("sampleSidecarSha256") or "").lower()
                if lm != known[0]:
                    errors.append("launch sampleMainSha256 does not match known historical sample")
                if known[1] and ls != known[1]:
                    errors.append("launch sampleSidecarSha256 does not match known historical sample")
            else:
                warnings.append("sample source files unavailable for legacy run; hash not independently rechecked")


def _options_validation(cfg, report, run_dir, root_dir, plan_entry, launch, identity, errors, warnings, strict):
    orb = os.path.join(run_dir, "options-readback.json")
    if not os.path.isfile(orb):
        if strict or plan_entry is not None:
            errors.append("missing options-readback.json")
        return
    try:
        ob = load_json(orb)
    except Exception as e:
        errors.append(f"options-readback.json unreadable: {type(e).__name__}")
        return
    required = ("templateSha256", "optionsSha256", "requestedWorkers", "parallelThreadCount",
                "autoThreadStrategy", "logicalFrameThreadsCount", "width", "height")
    for key in required:
        if key not in ob:
            errors.append(f"options-readback.json missing {key}")
    reqw = _parse_int(cfg.get("requestedWorkers", 15))
    expw = _parse_int(cfg.get("expectedWidth"))
    exph = _parse_int(cfg.get("expectedHeight"))
    checks = (("requestedWorkers", reqw), ("parallelThreadCount", reqw),
              ("logicalFrameThreadsCount", reqw), ("width", expw), ("height", exph))
    for key, expected in checks:
        if expected is not None and _parse_int(ob.get(key)) != expected:
            errors.append(f"options-readback.json {key} mismatch")
    auto = _parse_int(ob.get("autoThreadStrategy"))
    if auto not in (0, 1):
        errors.append("options-readback.json autoThreadStrategy invalid")
    if plan_entry is not None and auto != plan_entry.get("autoThreadStrategy", 1):
        errors.append("options-readback.json autoThreadStrategy differs from plan")
    if launch and isinstance(launch.get("optionsReadback"), dict):
        lr = launch["optionsReadback"]
        for key in required:
            if lr.get(key) != ob.get(key):
                errors.append(f"launch optionsReadback {key} differs from options-readback.json")
    elif identity and (strict or "probeSourceRevision" in identity):
        errors.append("launch missing optionsReadback")
    if strict:
        for key in ("templateSha256", "optionsSha256"):
            if not _check_hex(str(ob.get(key, "")), 64):
                errors.append(f"options-readback.json {key} invalid")
        if root_dir:
            tmpl = os.path.join(root_dir, "setup", "options-template.xml")
            if not os.path.isfile(tmpl):
                errors.append("missing root/setup/options-template.xml")
            elif sha_file(tmpl) != ob.get("templateSha256"):
                errors.append("options-readback templateSha256 differs from actual template")
        used = os.path.join(run_dir, "options-used.xml")
        if not os.path.isfile(used):
            errors.append("missing options-used.xml for strict run")
        else:
            if sha_file(used) != ob.get("optionsSha256"):
                errors.append("options-readback optionsSha256 differs from options-used.xml")
            try:
                import xml.etree.ElementTree as ET
                root = ET.parse(used).getroot()
                def text(xpath):
                    node = root.find(xpath)
                    return node.text if node is not None else None
                checks_xml = {
                    "LogicalFrameThreadsCount": (".//LogicalFrameThreadsCount", reqw),
                    "ParallelThreadCount": (".//ParallelFramework/ParallelThreadCount", reqw),
                    "AutoThreadStrategy": (".//ParallelFramework/AutoThreadStrategy", plan_entry.get("autoThreadStrategy", 1) if plan_entry else auto),
                    "ResolutionWidth": (".//Video/ResolutionWidth", expw),
                    "ResolutionHeight": (".//Video/ResolutionHeight", exph),
                }
                for label, (xp, expected) in checks_xml.items():
                    tv = text(xp)
                    if expected is not None and _parse_int(tv) != expected:
                        errors.append(f"options-used.xml {label} {tv} != expected {expected}")
            except Exception as e:
                errors.append(f"options-used.xml unreadable: {type(e).__name__}")
    else:
        # legacy still cross-check workers/readback if present
        if "probeSourceRevision" in (identity or {}) and not any(_check_hex(str(ob.get(k, "")), 64) for k in ("templateSha256",)):
            pass


def _plan_validation(run_id, cfg, report, identity, launch, exit_obj, root_dir, expected_plan, errors, warnings, strict, info):
    planp = os.path.join(os.path.dirname(os.path.join(root_dir, "x")), "")  # unused
    plan_path = os.path.join(info["runDir"], "plan-entry-source.json")
    if not os.path.isfile(plan_path):
        if strict or (identity and "probeSourceRevision" in identity and not info.get("historical")):
            errors.append("missing plan-entry-source.json")
        return None
    try:
        pj = load_json(plan_path)
    except Exception as e:
        errors.append(f"plan-entry-source unreadable: {type(e).__name__}")
        return None
    try:
        canonical = canonical_plan(pj)
    except Exception as e:
        errors.append(f"plan-entry-source invalid: {e}")
        return None
    entry = next((x for x in canonical["runs"] if x["runId"] == run_id), None)
    if entry is None:
        errors.append(f"plan-entry-source missing run {run_id}")
        return None
    sig = plan_signature(pj)
    info["planSignature"] = sig
    if strict:
        if not launch or launch.get("planSignature") != sig:
            errors.append("launch planSignature differs from plan-entry-source")
        if launch and launch.get("planSha256") and launch.get("planSha256") != sha_file(plan_path):
            errors.append("launch planSha256 differs from copied plan file")
    compare_plan_to_report(entry, report, identity, errors)
    if expected_plan is not None:
        try:
            exp_can = canonical_plan(expected_plan)
            exp_sig = plan_signature(expected_plan)
            exp_entry = next((x for x in exp_can["runs"] if x["runId"] == run_id), None)
            if exp_entry is None:
                errors.append(f"run {run_id} not present in expected plan")
            else:
                if exp_sig != sig:
                    errors.append("copied plan signature differs from expected plan")
                else:
                    compare_plan_to_report(exp_entry, report, identity, errors)
        except Exception as e:
            errors.append(f"expected plan invalid: {e}")
    return entry


def _worker_boundary_validation(cfg, report, windows, errors, strict):
    m = report.get("measurements") if isinstance(report.get("measurements"), dict) else {}
    req_w = _parse_int(cfg.get("requestedWorkers", 15))
    names = [w.get("name") for w in windows if isinstance(w, dict) and isinstance(w.get("name"), str)]
    expected = ["workers.boundary.warmupStart"]
    for name in names:
        expected += [f"workers.boundary.{name}.start", f"workers.boundary.{name}.end"]
    actual = sorted(k for k in m if isinstance(k, str) and k.startswith("workers.boundary."))
    if strict:
        for k in expected:
            if k not in m:
                errors.append(f"missing worker boundary snapshot {k}")
        for k in actual:
            if k not in expected:
                errors.append(f"unexpected worker boundary snapshot {k}")
    for k in actual:
        v = m.get(k)
        if not isinstance(v, dict):
            errors.append(f"{k}: snapshot not an object")
            continue
        enabled = _parse_int(v.get("enabledWorkerThreadCount"))
        wtc = _parse_int(v.get("workerThreadCount"))
        if enabled != req_w:
            errors.append(f"{k}: enabledWorkerThreadCount {v.get('enabledWorkerThreadCount')} != requested {req_w}")
        if wtc != req_w:
            errors.append(f"{k}: workerThreadCount {v.get('workerThreadCount')} != requested {req_w}")
        ws = v.get("workers")
        if not isinstance(ws, list):
            errors.append(f"{k}: workers list missing/invalid")
            continue
        if len(ws) != req_w:
            errors.append(f"{k}: worker sample count {len(ws)} != requested {req_w}")
        idxs = []
        for j, w in enumerate(ws):
            if not isinstance(w, dict):
                errors.append(f"{k}: worker[{j}] not object")
                continue
            idx = _parse_int(w.get("index"))
            if idx is None:
                errors.append(f"{k}: worker[{j}] missing index")
            else:
                idxs.append(idx)
            if _parse_int(w.get("running")) not in (0, 1):
                errors.append(f"{k}: worker[{j}] invalid running value")
            if _parse_int(w.get("runningProcessor")) is None:
                errors.append(f"{k}: worker[{j}] missing runningProcessor")
            if _parse_int(w.get("participantIndex")) is None:
                errors.append(f"{k}: worker[{j}] missing participantIndex")
            if _parse_int(w.get("threadIndex")) is None:
                errors.append(f"{k}: worker[{j}] missing threadIndex")
        if idxs and sorted(idxs) != list(range(len(ws))):
            errors.append(f"{k}: worker indices not contiguous 0..{len(ws) - 1}")


def validate_run_dir(run_dir, expected_plan=None, probe_manifest=None, strict=True, allow_legacy=False,
                     product_manifest=None, allowed_failed_exits=None):
    """Validate one revision-4 run directory.

    ``strict=True`` requires the committed-format probe r4 metadata and all
    independent artefacts. ``allow_legacy=True`` permits historical evidence
    while still rejecting corruption of existing fields and all common checks.
    """
    run_dir = os.path.abspath(run_dir)
    root_dir = os.path.abspath(os.path.join(run_dir, "..", "..", ".."))
    errors = []
    warnings = []
    info = {"runDir": run_dir, "errors": errors, "warnings": warnings,
            "strict": bool(strict), "historical": False}
    report_path = os.path.join(run_dir, "run-probe-report.json")
    if not os.path.isfile(report_path):
        errors.append("missing run-probe-report.json")
        return info
    try:
        report = load_json(report_path)
    except Exception as e:
        errors.append(f"unreadable run-probe-report.json: {type(e).__name__}")
        return info
    if not isinstance(report, dict):
        errors.append("run-probe-report.json is not an object")
        return info
    info["report"] = report
    _finite_tree(report, "", errors)

    probe_version = str(report.get("probeVersion") or "")
    info["probeVersion"] = probe_version
    trace = (report.get("measurements") or {}).get("saveTrace") if isinstance(report.get("measurements"), dict) else None
    if str(report.get("runId", "")).startswith("trace-save-") or trace is not None:
        if (probe_version != R11_PROBE_VERSION or not str(report.get("runId", "")).startswith("trace-save-")
                or report.get("mode") != "M0" or report.get("scenario") != "S1" or str(report.get("build")) != "29659"
                or not isinstance(trace, list) or not trace):
            errors.append("invalid diagnostic save trace or scope")
    if not probe_version.startswith("perf115-probe"):
        errors.append(f"unexpected probe version {probe_version}")
    elif probe_version not in SUPPORTED_PROBE_VERSIONS:
        if strict and not allow_legacy:
            errors.append(f"unsupported probe version {probe_version} requires explicit legacy mode")
        else:
            info["historical"] = True
    if report.get("schema") != "titanworlds-perf115-run-v1":
        errors.append(f"schema mismatch: {report.get('schema')}")
    if report.get("status") != "PASS":
        errors.append(f"probe status {report.get('status')} failure={report.get('failure')}")
    if report.get("failure"):
        errors.append(f"probe failure field present: {report.get('failure')}")
    if report.get("stage") != "complete":
        errors.append(f"probe did not reach complete stage: {report.get('stage')}")
    if not report.get("uploadGuardPassed"):
        errors.append("upload guard not verified")
    if not report.get("observersRemoved"):
        errors.append("probe observers not removed")
    run_id = report.get("runId")
    if not isinstance(run_id, str) or not run_id:
        errors.append("runId missing")
        run_id = ""
    if run_id != os.path.basename(run_dir):
        errors.append(f"runId {run_id} does not match directory name")
    cfg = report.get("config") if isinstance(report.get("config"), dict) else {}
    info["config"] = cfg
    build = str(report.get("build"))
    if build not in ASSEMBLY_SHA:
        errors.append(f"unsupported build {build}")
    mode = report.get("mode")
    if mode not in ("M0", "M1", "M2", "FIX"):
        errors.append(f"unsupported mode {mode}")
    assertions = report.get("assertions")
    if not isinstance(assertions, list) or len(assertions) == 0:
        errors.append("empty assertions list")
    else:
        for a in assertions:
            if not isinstance(a, dict) or a.get("pass") is not True:
                errors.append(f"failed assertion: {a.get('name') if isinstance(a, dict) else a}")
    tested_manifest = None
    tested_manifest_sha = None
    preview_entry = _preview_plan_entry(run_dir, run_id)
    if product_manifest is not None:
        tested_manifest, tested_manifest_sha = _load_product_manifest(product_manifest, errors)
        if tested_manifest is None:
            expected_product = {"id": LEGACY_BASELINE_PRODUCT, "version": PRODUCT_VERSION,
                                "dllSha256": PRODUCT_SHA, "role": "baseline"}
        else:
            product_id = ""
            if isinstance(preview_entry, dict) and preview_entry.get("product") not in (None, ""):
                product_id = str(preview_entry.get("product"))
            elif preview_entry is None:
                errors.append("cannot resolve tested product without plan-entry-source.json")
            product_id = product_id or LEGACY_BASELINE_PRODUCT
            expected_product = tested_manifest.get("products", {}).get(product_id)
            if expected_product is None:
                errors.append(f"plan product {product_id!r} missing from tested-products manifest")
                expected_product = {"id": product_id, "version": PRODUCT_VERSION,
                                    "dllSha256": PRODUCT_SHA, "role": "baseline"}
            info["testedProduct"] = {
                "id": expected_product.get("id"), "version": expected_product.get("version"),
                "dllSha256": expected_product.get("dllSha256"), "role": expected_product.get("role"),
            }
            info["testedProductsManifestSha256"] = tested_manifest_sha
    else:
        expected_product = {"id": LEGACY_BASELINE_PRODUCT, "version": PRODUCT_VERSION,
                            "dllSha256": PRODUCT_SHA, "role": "baseline"}
        if isinstance(preview_entry, dict) and preview_entry.get("product") not in (None, "", LEGACY_BASELINE_PRODUCT):
            errors.append("non-baseline plan product requires tested-products manifest")
    expected_product_sha = str(expected_product.get("dllSha256") or "").lower()
    expected_product_version = str(expected_product.get("version") or "")
    expected_product_id = str(expected_product.get("id") or "")
    if isinstance(cfg, dict):
        if cfg.get("expectedProductSha") and str(cfg.get("expectedProductSha")).lower() != expected_product_sha:
            errors.append("config expectedProductSha differs from expected product")
        if cfg.get("expectedProductVersion") not in (None, "") and str(cfg.get("expectedProductVersion")) != expected_product_version:
            errors.append("config expectedProductVersion differs from expected product")
        if strict:
            if not cfg.get("expectedProductSha"):
                errors.append("config missing expectedProductSha")
            if not cfg.get("expectedProductVersion"):
                errors.append("config missing expectedProductVersion")
    # identity
    identity = None
    id_path = os.path.join(run_dir, "identity.json")
    if os.path.isfile(id_path):
        try:
            identity = load_json(id_path)
        except Exception as e:
            errors.append(f"identity.json unreadable: {type(e).__name__}")
    else:
        errors.append("missing identity.json")
    info["identity"] = identity
    if isinstance(identity, dict):
        _finite_tree(identity, "identity", errors)
    if not isinstance(identity, dict):
        identity = {}
        errors.append("missing identity")
    else:
        if str(identity.get("productSha256", "")).lower() != expected_product_sha:
            errors.append(f"product sha mismatch: {identity.get('productSha256')}")
        if identity.get("productVersion") != expected_product_version:
            errors.append(f"product version mismatch: {identity.get('productVersion')}")
        if identity.get("gameVersion") != GAME_VERSION.get(build):
            errors.append(f"game version mismatch: {identity.get('gameVersion')} for {build}")
        if identity.get("unityVersion") != UNITY_VERSION:
            errors.append(f"unity version mismatch: {identity.get('unityVersion')}")
        if str(identity.get("diskAssemblySha256", "")).lower() != ASSEMBLY_SHA.get(build):
            errors.append(f"assembly sha mismatch: {identity.get('diskAssemblySha256')}")
        if build in EXPECTED_MVID and identity.get("loadedGameAssemblyMvid") != EXPECTED_MVID[build]:
            errors.append(f"loaded MVID mismatch: {identity.get('loadedGameAssemblyMvid')}")
        if build in EXPECTED_MVID and identity.get("productAssemblyMvid") and identity.get("productAssemblyMvid") != EXPECTED_MVID[build]:
            errors.append("product assembly MVID mismatch")
        if str(identity.get("productAssemblySha256", "")).lower() != ASSEMBLY_SHA.get(build):
            errors.append("product reported assembly sha mismatch")
        if strict:
            for need in ("runId", "build", "mode", "scenario", "pid", "startedUtc",
                         "probeSourceRevision", "requestedWorkers", "productAssemblyMvid",
                         "loadedGameAssemblyMvid"):
                if need not in identity or identity.get(need) in (None, ""):
                    errors.append(f"identity missing strict field {need}")
        if identity.get("runId") != run_id:
            errors.append("identity runId mismatch")
        if str(identity.get("build")) != str(report.get("build")):
            errors.append("identity build mismatch")
        if identity.get("mode") != report.get("mode"):
            errors.append("identity mode mismatch")
        if identity.get("scenario") != report.get("scenario"):
            errors.append("identity scenario mismatch")
        try:
            _parse_iso(identity.get("startedUtc"))
        except Exception:
            errors.append("identity startedUtc missing/invalid")
        exp_w = _parse_int(cfg.get("expectedWidth", cfg.get("width")))
        exp_h = _parse_int(cfg.get("expectedHeight", cfg.get("height")))
        if (exp_w is not None and identity.get("screenWidth") != exp_w) or (exp_h is not None and identity.get("screenHeight") != exp_h):
            errors.append("identity screen size differs from config")
        if not identity.get("stopwatchFrequency"):
            errors.append("missing stopwatch frequency")
        if mode in ("M1", "M2") and not identity.get("nativeCounterFrequency"):
            errors.append("missing native counter frequency for " + str(mode))
        req_w = _parse_int(cfg.get("requestedWorkers", identity.get("requestedWorkers", 15)))
        if identity.get("actualWorkersAtMenu") != req_w:
            errors.append(f"actual workers at menu {identity.get('actualWorkersAtMenu')} != requested {req_w}")
        if identity.get("requestedWorkers") is not None and identity.get("requestedWorkers") != req_w:
            errors.append("identity requestedWorkers mismatch")
        if strict:
            if identity.get("probeVersion") != probe_version:
                errors.append("identity probeVersion mismatch")
            for key in ("probeSourceCommit", "probeSourceSha256", "probeSdkVersion", "probeBuildArguments", "probeSourceTreeAlgorithm"):
                val = str(identity.get(key, ""))
                if val in ("", "unknown", "uncommitted"):
                    errors.append(f"probe metadata missing/placeholder: {key}")
            if not _check_hex(identity.get("probeSourceCommit"), 40):
                errors.append("probeSourceCommit invalid")
            if not _check_hex(identity.get("probeSourceSha256"), 64):
                errors.append("probeSourceSha256 invalid")
            if identity.get("probeSourceTreeAlgorithm") != PROBE_SOURCE_ALGORITHM:
                errors.append("probeSourceTreeAlgorithm mismatch")
            if not _check_hex(identity.get("probeAssemblySha256"), 64):
                errors.append("missing/invalid probeAssemblySha256")
            if not isinstance(identity.get("probeDependencies"), dict) or not identity.get("probeDependencies"):
                errors.append("missing probeDependencies")
        else:
            # Even historical rows with explicit placeholder metadata are rejected.
            for key in ("probeSourceRevision", "probeSourceCommit", "probeSourceSha256", "probeSdkVersion"):
                if key in identity and str(identity.get(key)) in ("", "unknown", "uncommitted"):
                    errors.append(f"probe metadata placeholder: {key}")
    # launch
    launch = None
    lp = os.path.join(run_dir, "launch.json")
    if os.path.isfile(lp):
        try:
            launch = load_json(lp)
        except Exception as e:
            errors.append(f"unreadable launch.json: {type(e).__name__}")
    else:
        errors.append("missing launch.json")
    info["launch"] = launch
    if isinstance(launch, dict):
        _finite_tree(launch, "launch", errors)
        if strict:
            for need in ("schema", "pid", "planRunId", "startedUtc", "guardBatchStartUtc", "batchId",
                         "guardReceipt", "productSha256", "probeSha256", "planSignature", "planSha256",
                         "probeManifestSha256", "sampleMainSha256", "sampleSidecarSha256",
                         "scenario", "mode", "build", "optionsReadback"):
                if need not in launch or launch.get(need) in (None, ""):
                    errors.append(f"launch missing strict field {need}")
        if strict and launch.get("schema") != LAUNCH_SCHEMA:
            errors.append("launch schema mismatch")
        if launch.get("planRunId") != run_id:
            errors.append("launch planRunId mismatch")
        if strict and str(launch.get("build")) != str(report.get("build")):
            errors.append("launch build mismatch")
        if launch.get("pid") is not None and identity.get("pid") is not None and launch.get("pid") != identity.get("pid"):
            errors.append("identity pid differs from launch")
        if strict and (launch.get("pid") is None or identity.get("pid") is None or launch.get("pid") != identity.get("pid")):
            errors.append("identity/launch pid missing or mismatched")
        if str(launch.get("productSha256", "")).lower() != expected_product_sha:
            errors.append("launch product sha mismatch")
        if tested_manifest is not None:
            if launch.get("productId") != expected_product_id:
                errors.append("launch productId mismatch")
            if launch.get("productVersion") != expected_product_version:
                errors.append("launch productVersion mismatch")
            if tested_manifest_sha is not None and launch.get("productManifestSha256") != tested_manifest_sha:
                errors.append("launch productManifestSha256 differs from tested-products manifest")
            if not launch.get("productManifestSha256"):
                errors.append("launch missing productManifestSha256")
            if preview_entry is not None and preview_entry.get("product") in (None, ""):
                errors.append("tested-product run plan must name its product")
        else:
            if launch.get("productId") not in (None, "", LEGACY_BASELINE_PRODUCT):
                errors.append("non-baseline launch productId requires tested-products manifest")
            if launch.get("productVersion") not in (None, "", PRODUCT_VERSION):
                errors.append("non-baseline launch productVersion requires tested-products manifest")
            if launch.get("productManifestSha256"):
                errors.append("unexpected productManifestSha256 in legacy baseline launch")
            if isinstance(preview_entry, dict) and preview_entry.get("product") not in (None, "", LEGACY_BASELINE_PRODUCT):
                errors.append("non-baseline plan product requires tested-products manifest")
        for key in ("planRunId", "scenario", "mode"):
            if key in launch and launch.get(key) != report.get({"planRunId": "runId"}.get(key, key)):
                errors.append(f"launch {key} mismatch")
        if str(launch.get("probeSha256", "")).lower() and identity.get("probeAssemblySha256"):
            if str(launch.get("probeSha256")).lower() != str(identity.get("probeAssemblySha256")).lower():
                errors.append("launch probe sha differs from loaded probe assembly sha")
        if identity.get("probeAssemblySha256") and not launch.get("probeSha256"):
            errors.append("launch missing probe sha")
        if launch.get("startedUtc") and identity.get("startedUtc"):
            try:
                if abs(_parse_iso(launch["startedUtc"]) - _parse_iso(identity["startedUtc"])) > 120:
                    errors.append("launch/identity time mismatch")
            except Exception:
                errors.append("bad launch/identity timestamp")
    else:
        launch = None
    # process exit
    exit_obj = None
    xp = os.path.join(run_dir, "process-exited.json")
    if not os.path.isfile(xp):
        errors.append("missing process-exited.json")
    else:
        try:
            exit_obj = load_json(xp)
        except Exception as e:
            errors.append(f"process-exited.json unreadable: {type(e).__name__}")
        if not isinstance(exit_obj, dict):
            errors.append("process-exited.json is not an object")
            exit_obj = None
        else:
            _finite_tree(exit_obj, "exit", errors)
            info["exit"] = exit_obj
            if strict:
                for need in ("schema", "runId", "scenario", "mode", "build", "pid", "startedUtc",
                             "exitedUtc", "exitCode", "timedOut", "cancelled", "remainingProcessesAtExit",
                             "optionsMatch", "guardReceipt", "batchId", "guardBatchStartUtc", "probeStatus"):
                    if need not in exit_obj or exit_obj.get(need) in (None, ""):
                        errors.append(f"process-exited missing strict field {need}")
            if strict and exit_obj.get("schema") != EXIT_SCHEMA:
                errors.append("process-exited schema mismatch")
            if exit_obj.get("runId") is not None and exit_obj.get("runId") != run_id:
                errors.append("process-exited runId mismatch")
            if launch and exit_obj.get("pid") != launch.get("pid"):
                errors.append("exit receipt pid differs from launch")
            if identity.get("pid") is not None and exit_obj.get("pid") != identity.get("pid"):
                errors.append("identity pid differs from exit receipt")
            if strict and (identity.get("pid") is None or exit_obj.get("pid") is None or identity.get("pid") != exit_obj.get("pid")):
                errors.append("identity/exit pid missing or mismatched")
            if strict:
                for src_name, src in (("launch", launch), ("exit", exit_obj)):
                    if isinstance(src, dict):
                        try:
                            if abs(_parse_iso(src.get("startedUtc")) - _parse_iso(identity.get("startedUtc"))) > 120:
                                errors.append(f"identity/exit timestamp mismatch ({src_name})")
                        except Exception:
                            errors.append(f"identity/{src_name} timestamp invalid")
            if strict and launch:
                for key in ("batchId", "guardReceipt"):
                    if exit_obj.get(key) != launch.get(key):
                        errors.append(f"process-exited {key} differs from launch")
                if launch.get("guardBatchStartUtc") is not None and not _iso_equal(exit_obj.get("guardBatchStartUtc"), launch.get("guardBatchStartUtc")):
                    errors.append("process-exited guardBatchStartUtc differs from launch")
                for key, actual in (("scenario", report.get("scenario")), ("mode", report.get("mode")), ("build", report.get("build"))):
                    if str(exit_obj.get(key)) != str(actual):
                        errors.append(f"process-exited {key} mismatch")
                if launch.get("startedUtc") and not _iso_equal(launch.get("startedUtc"), exit_obj.get("startedUtc")):
                    errors.append("launch/exit start time mismatch")
            if exit_obj.get("startedUtc") and exit_obj.get("exitedUtc"):
                try:
                    if _parse_iso(exit_obj["exitedUtc"]) < _parse_iso(exit_obj["startedUtc"]):
                        errors.append("exit before start")
                except Exception:
                    errors.append("bad exit receipt timestamp")
            if exit_obj.get("exitCode") != 0:
                errors.append(f"abnormal exit code {exit_obj.get('exitCode')}")
            if strict:
                if exit_obj.get("timedOut") is not False or exit_obj.get("cancelled") is not False:
                    errors.append("process timed out or cancelled")
            elif exit_obj.get("timedOut") or exit_obj.get("cancelled"):
                errors.append("process timed out or cancelled")
            if exit_obj.get("remainingProcessesAtExit") != 0:
                errors.append("DSPGAME processes remained after exit")
            if exit_obj.get("optionsMatch") is not True:
                errors.append("real options guard match failed")
            if strict and exit_obj.get("probeStatus") != "PASS":
                errors.append("process-exited probeStatus not PASS")
    # sample validation needs entry/plan first
    plan_entry = _plan_validation(run_id, cfg, report, identity, launch, exit_obj, root_dir, expected_plan, errors, warnings, strict, info)
    # options
    _options_validation(cfg, report, run_dir, root_dir, plan_entry, launch, identity, errors, warnings, strict)
    # manifest
    manifest = None
    manifest_sha = None
    if strict:
        raw_manifests = probe_manifest
        if raw_manifests is None:
            raw_manifests = [os.path.join(root_dir, "probe-builds.json")]
        elif isinstance(raw_manifests, (str, dict)):
            raw_manifests = [raw_manifests]
        if not isinstance(raw_manifests, (list, tuple)) or not raw_manifests:
            errors.append("invalid probe manifest argument")
            raw_manifests = []
        loaded = []
        for item in raw_manifests:
            if isinstance(item, str):
                m, msha = _load_probe_manifest(item, errors)
                if m is not None:
                    loaded.append((m, msha))
            elif isinstance(item, dict):
                loaded.append((item, None))
            else:
                errors.append("invalid probe manifest argument")
        if len(loaded) == 1:
            _validate_manifest(loaded[0][0], loaded[0][1], build, identity, launch, errors, strict,
                               expected_product, tested_manifest, probe_version)
        elif loaded:
            chosen = None
            for m, msha in loaded:
                builds = m.get("builds") if isinstance(m.get("builds"), dict) else {}
                b = builds.get(build) if isinstance(builds.get(build), dict) else {}
                if (identity and identity.get("probeAssemblySha256") == b.get("dllSha256") and
                        identity.get("probeSourceCommit") == m.get("sourceCommit") and
                        identity.get("probeSourceSha256") == m.get("sourceSha256")):
                    chosen = (m, msha)
                    break
            if chosen is None:
                errors.append("no supplied probe manifest matches loaded probe identity")
            else:
                _validate_manifest(chosen[0], chosen[1], build, identity, launch, errors, strict,
                                   expected_product, tested_manifest, probe_version)
    elif isinstance(probe_manifest, dict):
        _validate_manifest(probe_manifest, None, build, identity, launch, errors, strict,
                           expected_product, tested_manifest, probe_version)
    # guard
    guard = _guard_validation(run_id, report, launch, exit_obj, identity, root_dir, errors, warnings, strict,
                              allowed_failed_exits=allowed_failed_exits)
    info["guard"] = guard
    # samples
    _sample_validation(cfg, report, run_dir, root_dir, plan_entry, launch, exit_obj, identity, errors, warnings, strict)
    # feature audit / logs
    m = report.get("measurements") if isinstance(report.get("measurements"), dict) else {}
    world_audit = m.get("featureAuditWorld") if isinstance(m.get("featureAuditWorld"), dict) else {}
    rows = world_audit.get("rows") or []
    row_map = {r.get("feature"): r.get("stateKey") for r in rows if isinstance(r, dict)}
    diagnostic_smelt = bool(cfg.get("diagnosticSmeltConflict"))
    for f in FEATURE_NAMES:
        st = row_map.get(f)
        if st is None:
            errors.append(f"missing feature row {f} in world audit")
        elif diagnostic_smelt and f == "SingleInputSmelt":
            if st not in ("native", "blocked"):
                errors.append(f"diagnostic smelt group did not fall back: {st}")
        elif st in ("native", "blocked", "pending", "waiting-world"):
            errors.append(f"probe fallback or unavailable feature {f}: {st}")
    if world_audit.get("residualBlocked"):
        errors.append("residual patch block reported")
    foreign = [o for o in (world_audit.get("foreignOwners") or [])
               if not (str(o).startswith("harmony-auto-") or str(o).startswith("org.bepinex.")
                       or (diagnostic_smelt and str(o).startswith("local.perf115.diagnostic.smeltconflict@")))]
    if foreign:
        errors.append(f"foreign Harmony owners observed: {foreign}")
    for pm in (world_audit.get("probePatchedMethods") or []):
        if pm not in ALLOWED_PROBE_METHODS:
            errors.append(f"probe patched non-whitelisted method {pm}")
    patch_audit = m.get("probePatchAudit") if isinstance(m.get("probePatchAudit"), dict) else {}
    for pm in (patch_audit.get("probeMethods") or []):
        if pm not in ALLOWED_PROBE_METHODS:
            errors.append(f"probe patch audit unexpected method {pm}")
    logs = {}
    log_path = os.path.join(run_dir, "BepInEx-LogOutput.log")
    if os.path.isfile(log_path):
        if os.path.getsize(log_path) == 0:
            errors.append("BepInEx-LogOutput.log is empty")
        with open(log_path, encoding="utf-8", errors="replace") as f:
            txt = f.read()
        logs["hasLog"] = True
        for marker, msg, warn in (("TW_PERF_OBSERVERS_REMOVED", "BepInEx log missing TW_PERF_OBSERVERS_REMOVED", False),
                                  ("TW_PERF_END PASS", "BepInEx log missing TW_PERF_END PASS", strict),
                                  ("TW_PLUGIN_START version=" + expected_product_version, "BepInEx log missing product start", strict),
                                  ("TW_PLUGIN_UNLOADED", "BepInEx log missing TW_PLUGIN_UNLOADED (fast Application.Quit may skip MonoBehaviour unload log; feature uninstall logs checked)", False),
                                  ("TW_FEATURE_UNINSTALLED", "BepInEx log missing TW_FEATURE_UNINSTALLED cleanup lines", False)):
            if marker not in txt:
                (errors if msg.endswith("empty") or (strict and warn) else warnings).append(msg)
        if "TW_FEATURE_DISABLED_BEFORE_LOAD" in txt and not diagnostic_smelt:
            errors.append("probe or conflict triggered TW_FEATURE_DISABLED_BEFORE_LOAD")
        if ("TW_FEATURE_INSTALL_FAILED" in txt or "TW_FEATURE_UNAVAILABLE" in txt) and not diagnostic_smelt:
            errors.append("product feature failed/unavailable in baseline run")
        if "TW_FEATURE_RESIDUE_BLOCK" in txt or "TW_CLEANUP_FAILED" in txt:
            errors.append("product cleanup/residue log present")
        if "TW_PLUGIN_DISABLED" in txt:
            errors.append("product disabled in log")
    else:
        errors.append("missing BepInEx-LogOutput.log")
    player_log = os.path.join(run_dir, "Player.log")
    if not os.path.isfile(player_log):
        errors.append("missing Player.log")
    elif os.path.getsize(player_log) == 0:
        errors.append("Player.log is empty")
    info["logs"] = logs
    # r4/r2 worker captures
    if (strict or (identity and "probeSourceRevision" in identity)):
        req_w = _parse_int(cfg.get("requestedWorkers", 15))
        for key in ("workers.menu", "workers.afterLoad"):
            if m.get(key) != req_w:
                if key == "workers.afterLoad" and cfg.get("expectColdLoad") and m.get("coldHoldEngaged") and m.get(key) in (0, None):
                    warnings.append("cold-load ready worker count unavailable before first resumed tick; menu/window workers verified")
                else:
                    errors.append(f"{key} {m.get(key)} != requested {req_w}")
    # windows
    windows = _window_plan_validation(mode, cfg, report, run_dir, errors, strict)
    _worker_boundary_validation(cfg, report, windows, errors, strict)
    warm = _parse_float(m.get("warmupSecondsActual"))
    if warm is None or not math.isfinite(warm):
        if cfg.get("warmupSeconds") is not None and float(cfg.get("warmupSeconds") or 0) > 0:
            errors.append("missing/invalid warmupSecondsActual")
    elif cfg.get("warmupSeconds") is not None and warm + 0.05 < float(cfg["warmupSeconds"]):
        errors.append(f"warmup boundary too short: {warm} < {cfg['warmupSeconds']}")
    # feed
    _feed_validation(cfg, report, windows, identity, errors, strict, info)
    # M2 checkpoints
    _checkpoint_plan_validation(cfg, report, run_dir, windows, errors, strict, info)
    # save and cold
    _save_validation(cfg, report, run_dir, root_dir, errors, strict, info, plan_entry)
    _cold_validation(cfg, report, run_dir, root_dir, errors, strict, info, plan_entry)
    # cross-check tick events with feed/check dates for M1/M2 windows
    feeds = (report.get("feedSummary") or {}).get("records") or []
    scans = report.get("checkpointScans") or []
    for w in windows:
        tev = w.get("_tick_events")
        if not tev:
            continue
        st, en = _parse_int(w.get("startTick")), _parse_int(w.get("endTick"))
        if st is None or en is None:
            continue
        ft = {_parse_int(fr.get("tick")) for fr in feeds if isinstance(fr, dict) and fr.get("phase") != "prime"}
        ct = {_parse_int(s.get("tick")) for s in scans if isinstance(s, dict) and (s.get("windowName") or s.get("window_name")) == w.get("name")}
        for tick, ev in tev:
            if st < tick <= en:
                exp_f = tick in ft
                exp_c = tick in ct
                got_f = "feed" in ev
                got_c = "check" in ev
                if got_f != exp_f or got_c != exp_c:
                    errors.append(f"window {w.get('name')} tick {tick}: event {ev!r} does not match feed/check plan")
    # process resources file strict
    if strict:
        rp = os.path.join(run_dir, "process-resources.csv")
        if not os.path.isfile(rp):
            errors.append("missing process-resources.csv")
        else:
            rf, rr = _read_csv(rp, errors, "process-resources.csv")
            want_proc_cols = ["offset_ms", "cpu_ms_total", "working_set_bytes", "private_bytes", "peak_working_set_bytes"]
            if rf != want_proc_cols:
                errors.append("process-resources.csv columns mismatch")
            if len(rr) < 2:
                errors.append("process-resources.csv has fewer than two samples")
            last_poff = None
            for i, row in enumerate(rr):
                plabel = f"process-resources[{i}]"
                off = _finite_csv_value(row, "offset_ms", errors, plabel, True, False)
                if off is not None:
                    if off < 0:
                        errors.append("negative process-resources offset")
                    if last_poff is not None and off < last_poff:
                        errors.append("process-resources offset regresses")
                    last_poff = off
                cpu = _finite_csv_value(row, "cpu_ms_total", errors, plabel, True, False)
                if cpu is not None and cpu < 0:
                    errors.append("negative process-resources cpu")
                vals = {}
                for col in ("working_set_bytes", "private_bytes", "peak_working_set_bytes"):
                    v = _strict_int(row.get(col))
                    if v is None or v < 0:
                        errors.append(f"invalid process-resources {col}={row.get(col)!r}")
                    vals[col] = v
                if vals["working_set_bytes"] is not None and vals["peak_working_set_bytes"] is not None and vals["peak_working_set_bytes"] < vals["working_set_bytes"]:
                    errors.append("process-resources peak_working_set_bytes < working_set_bytes")
    info["valid"] = not errors
    return info
