"""Build a synthetic isolated root for driver safety tests (test mode only)."""
import argparse
import json
import os
import shutil
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import test_analysis as T
import perf115_validation_v2 as V


def make_plan_entry(run_id, slot, scenario="S0", mode="M0", **over):
    e = dict(V.PLAN_DEFAULTS)
    e.update({
        "runId": run_id, "build": "29659", "scenario": scenario, "mode": mode, "slot": slot,
        "warmupSeconds": 1.0, "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0",
    })
    e.update(over)
    return e


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--root", required=True)
    p.add_argument("--plan-out", required=True)
    p.add_argument("--run-id", required=True)
    p.add_argument("--extra-run-id", action="append", default=[])
    p.add_argument("--create-run", action="store_true")
    p.add_argument("--no-samples-product", action="store_true")
    p.add_argument("--slot", default="test-slot")
    a = p.parse_args()
    root = os.path.abspath(a.root)
    os.makedirs(root, exist_ok=True)
    run_id = a.run_id
    entries = [make_plan_entry(run_id, a.slot)] + [make_plan_entry(x, a.slot) for x in a.extra_run_id]
    plan = {"schema": V.PLAN_SCHEMA, "runs": entries}
    # Create a run (and common root fixtures) then remove it when only preflight payload is wanted.
    d = T.make_run(root, run_id=run_id, mode="M0", scenario="S0", slot=a.slot,
                   plan_entries=entries, intervals=[10.0] * 4, n_windows=1)
    # fake isolated game/profile tree (test-mode bypasses exact native hashes only)
    build_root = os.path.join(root, "29659")
    game = os.path.join(build_root, "game")
    profile = os.path.join(build_root, "profile")
    for sub in ("DSPGAME_Data/Managed", "Configs", "BepInEx/core", "BepInEx/patchers", "BepInEx/plugins"):
        os.makedirs(os.path.join(game, sub), exist_ok=True)
    T.write_text(os.path.join(game, "TWPerfTestStub.exe"), "fake-exe-placeholder\n")
    T.write_text(os.path.join(game, "DSPGAME_Data", "Managed", "Assembly-CSharp.dll"), "fake-assembly\n")
    T.write_text(os.path.join(game, "Configs", "path.txt"), profile + "\n")
    T.write_text(os.path.join(game, "BepInEx", "core", "BepInEx.dll"), "fake-loader\n")
    T.write_text(os.path.join(game, "BepInEx", "core", "0Harmony.dll"), "fake-harmony\n")
    T.write_text(os.path.join(game, "BepInEx", "patchers", "DeepSteamGuard.dll"), "fake-guard\n")
    os.makedirs(os.path.join(profile, "Dyson Sphere Program", "Save"), exist_ok=True)
    os.makedirs(os.path.join(profile, "Dyson Sphere Program"), exist_ok=True)
    T.write_text(os.path.join(root, "setup", "test-real-options.xml"), "<real-options-sentinel/>\n")
    os.makedirs(os.path.join(root, "build", "probe29659"), exist_ok=True)
    T.write_text(os.path.join(root, "build", "probe29659", "TitanWorlds.PerformanceProbe.dll"), "fake-probe\n")
    T.write_text(os.path.join(root, "samples", "TitanWorlds-1.1.4.dll"), "fake-product\n")
    sample = os.path.join(root, "samples", a.slot, a.slot + ".dsv")
    T.write_json(os.path.join(root, "samples", "samples-manifest.json"), {
        a.slot: {"writerBuild": "29151", "mainSha256": T.sha_file(sample),
                 "sidecarSha256": T.sha_file(sample + ".twmeta")}})
    if a.create_run:
        receipt = os.path.join(d, "launch.json")
        launch = V.load_json(receipt)
        launch["sampleWriterBuild"] = V.writer_build(sample, "29659")
        T.write_json(receipt, launch)
    plan_out = os.path.abspath(a.plan_out)
    os.makedirs(os.path.dirname(plan_out), exist_ok=True)
    T.write_json(plan_out, plan)
    if not a.create_run:
        shutil.rmtree(os.path.join(build_root, "S0", run_id), ignore_errors=True)
    print(json.dumps({"root": root, "plan": plan_out, "runId": run_id, "runDir": d,
                      "manifest": os.path.join(root, "probe-builds.json")}))


if __name__ == "__main__":
    main()
