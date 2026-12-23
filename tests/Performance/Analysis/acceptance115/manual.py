"""Verify private copies and logs for each uninstrumented, interactive installation."""

import re
from mixed_ledger import require
from save_origin import writer_build
from .player import GAME, checked, load, sha


def verify_slots(root, build, rid):
    d = checked(root, "manual-evidence/" + rid)
    facts = load(d / "slots.json")
    initial = load(root / "manual-inputs.json")
    for slot, row in load(root / "samples/samples-manifest.json").items():
        initial[slot] = dict(
            main=row["mainSha256"],
            writer=row["writerBuild"],
            sidecar=row["sidecarSha256"],
            bytes=row["mainBytes"],
        )
    require(set(initial) <= set(facts), "original manual input missing")
    for name, fact in facts.items():
        require(name.isalnum() or name == "_lastexit_", "invalid slot")
        main = checked(d, name + ".dsv")
        twin = checked(d, name + ".dsv.twmeta")
        got = dict(
            main=sha(main),
            writer=writer_build(main, build),
            bytes=main.stat().st_size,
            sidecar=sha(twin) if twin.is_file() else None,
        )
        require(all(fact.get(k) == v for k, v in got.items()), "unexpected manual output")
        if name in initial:
            require(all(initial[name].get(k) == v for k, v in got.items()), "original pair changed")
        if twin.is_file():
            m = load(twin)
            matched = m["mainSaveSha256"] == got["main"] and m["mainSaveBytes"] == got["bytes"]
            require((name != "rejected") == matched == fact["matched"], "incorrect sidecar match")
            anchor = m["schema"] == "titanworlds-p5-virtual-anchor-savemeta"
            require(anchor or m["schema"] == "titanworlds-p2-savemeta", "unknown slot schema")
            require(
                m["contract"]["contractSha256"] == fact["contract"]
                and (anchor or m["contractSha256"] == fact["contract"])
                and m["schemaVersion"] == fact["schema"]
                and m["contract"]["runtimeVersion" if anchor else "generatorVersion"]
                == fact["generator"]
                and m["pluginVersion"] == fact["version"],
                "wrong metadata",
            )
        elif not name.startswith("ordinar") and name != "_lastexit_":
            raise ValueError("missing sidecar")
    return facts


def verify_menu(root, build, rid):
    f = checked(root, f"{build}/Clean/{rid}")
    proof = load(f / "product-only.json")
    start = load(f / "launch.json")
    diagnostics = f / "TitanWorlds-diagnostics/diagnostics"
    final = load(diagnostics / "latest-generation.json")
    require(
        start["productOnly"]
        and not start["probeSha256"]
        and proof["clientProfile"] == start["clientProfile"] == (root.name == "cli")
        and proof["plugins"] == ["TitanWorlds.dll"]
        and proof["preloaderMethods"] == 16,
        "wrong product installation",
    )
    ident = final["identity"]
    require(
        final["pluginVersion"] == start["productVersion"]
        and ident["assemblySha256"] == GAME[build]
        and ident["gameVersion"] == "0.10.35." + build
        and ident["exactBuildMatched"]
        and ident["bepInExVersion"] == "5.4.17.0",
        "wrong player diagnostic",
    )
    log = (f / "Player.log").read_text(encoding="utf-8-sig", errors="replace")
    actions = re.findall(
        r"TW_GENERATION_OK context=(\w+) stars=(\d+) planets=(\d+) snapshotHash=([a-f0-9]{64})", log
    )
    snap = final["snapshot"]
    stars = snap["stars"]
    planets = [p for s in stars for p in s["planets"]]
    require(
        actions
        and actions[-1]
        == (final["context"], str(len(stars)), str(len(planets)), final["snapshotHash"]),
        "wrong last snapshot",
    )
    require(
        len(actions) >= 2 and "Frame 10 Load Complete" in log.split("TW_GENERATION_OK")[-1],
        "load incomplete",
    )
    refusal = rid in ("rcc-clean1-first", "stb-clean1-first") and root.name == "clean1" and build == "29659"
    require(log.count("TW_GENERATION_FAILED") == int(refusal), "missing or extra failure")
    require(
        ("TW_PLUGIN_UNLOADED" in log or (rid == "stb-clean1-first" and load(f / "process-exited.json")["timedOut"] is True))
        and "TW_FEATURE_DISABLED_" not in log
        and "TW_SAVE_FAILED" not in log,
        "teardown or save",
    )
    p2 = snap.get("p2") or {}
    return dict(
        actions=actions,
        final=dict(
            snapshot=final["snapshotHash"],
            stars=len(stars),
            planets=len(planets),
            mode=p2.get("mode"),
            birth=snap["birthPlanetId"],
            radius=next(p["realRadius"] for p in planets if p["id"] == snap["birthPlanetId"]),
            contract=p2.get("contractSha256"),
            seed=snap["input"]["seed"],
            peace=snap["input"]["isPeaceMode"],
        ),
        slots=verify_slots(root, build, rid),
        product=start["productVersion"],
        client=proof["clientProfile"],
        pid=start["pid"],
        copied=[int(v) for v in re.findall(r"TW_COMPATIBILITY_COPY chars=(\d+)", log)],
    )


def english_session(base, *, latest=False):
    build, rid = ("29659", "stb-clean2-english") if latest else ("29151", "rcc-clean2-english")
    record = verify_menu(base / "clean2", build, rid)
    options = base / "clean2" / build / "Clean" / rid / "options-used.xml"
    require("<Language>1033</Language>" in options.read_text(encoding="utf-8-sig"), "wrong UI language")
    slot = record["slots"]["archive110"]
    require(
        slot["version"] == "1.1.0"
        and slot["writer"] == "29151"
        and record["slots"]["_lastexit_"]["version"] == "1.1.5"
        and slot["contract"] == record["final"]["contract"] == record["slots"]["_lastexit_"]["contract"]
        and record["final"]["mode"] == "expanded"
        and record["final"]["radius"] == 1000
        and record["final"]["snapshot"]
        == "89fedcf3bb6da08e848f8070ec5071c4c1403c6a334a5eaffe95e30d58f7880c"
        and record["slots"]["_lastexit_"]["writer"] == build
        and record["copied"] == ([838] if latest else [775]),
        "early expanded archive, geometry or copy action missing",
    )
    return dict(session=record, observations=sha(base / "analysis/clean2-ui.md"))


def preview_composition(snapshot):
    """Use moon parents and gas products to check the four visible preview totals."""
    counts = dict(rocky=0, gas=0, ice=0, moons=0)
    for s in snapshot["stars"]:
        for body in s["planets"]:
            if body["parentPlanetId"]:
                counts["moons"] += 1
            elif body["type"] == "Gas":
                products = sorted(body["gas"]["items"])
                require(products in ([1011, 1120], [1120, 1121]), "unknown gas output in preview")
                counts["ice" if 1011 in products else "gas"] += 1
            else:
                counts["rocky"] += 1
    return counts


def clean_sessions(base):
    root = base / "clean1"
    runs = {
        t: verify_menu(root, "29659", "rcc-clean1-" + t)
        for t in ("first", "large", "plain", "cold", "back")
    }
    first = runs["first"]
    slots = first["slots"]
    require(len({v["pid"] for v in runs.values()}) == 5, "expected independent clean sessions")
    require(
        all(v["product"] == ("1.1.4" if k == "back" else "1.1.5") for k, v in runs.items()),
        "rollback identity",
    )
    require(
        slots["rejected"]["main"] == slots["fourstar"]["main"]
        and slots["rejected"]["sidecar"] == slots["archive113"]["sidecar"]
        and not slots["rejected"]["matched"],
        "wrong rejection input",
    )
    require(
        slots["ordinary"]["writer"] == "29151"
        and slots["ordinar"]["writer"] == "29659"
        and slots["ordinary"]["sidecar"] is slots["ordinar"]["sidecar"] is None,
        "native save protection",
    )
    named = {s: v for s, v in slots.items() if s != "_lastexit_"}
    for rec in runs.values():
        require(
            {s: v for s, v in rec["slots"].items() if s != "_lastexit_"} == named,
            "manual originals changed",
        )
    old = slots["archive113"]
    new = slots["archive115"]
    require(
        (old["version"], new["version"]) == ("1.1.3", "1.1.5")
        and old["contract"] == new["contract"]
        and old["schema"] == new["schema"] == 2
        and old["main"] != new["main"]
        and old["sidecar"] != new["sidecar"],
        "incorrect upgraded save",
    )
    original = root / "manual-evidence/rcc-clean1-first"
    published = [load(original / (s + ".dsv.twmeta")) for s in ("archive113", "archive115")]
    for field in ("contract", "inputFingerprint", "contractSha256"):
        require(published[0][field] == published[1][field], "contract drift " + field)
    require(first["copied"] == [632], "missing interactive clipboard marker")
    large = first["final"]
    # Preserve the menu's 2x choice and the generated topology through
    # a separate, uninstrumented Continue launch.
    snapshots = []
    for tag in ("first", "large"):
        folder = root / "29659/Clean" / ("rcc-clean1-" + tag)
        saved = load(folder / "TitanWorlds-diagnostics/diagnostics/latest-generation.json")
        snapshots.append(saved["snapshot"])
    require(
        snapshots[0] == snapshots[1] == load(root / "expanded-new.json")["snapshot"],
        "complete generated snapshot changed on Continue",
    )
    require(
        large == runs["large"]["final"]
        and large["radius"] == 400
        and large["mode"] == "expanded"
        and (large["seed"], large["birth"], large["stars"], large["planets"]) == (8016459, 103, 64, 774)
        and not large["peace"]
        and slots["_lastexit_"]["contract"]
        == large["contract"]
        == runs["large"]["slots"]["_lastexit_"]["contract"],
        "fresh-world geometry",
    )
    composition = preview_composition(snapshots[0])
    require(
        composition == dict(rocky=353, gas=53, ice=27, moons=341),
        "actual bodies differ from the observed 2x preview",
    )
    plain = runs["plain"]["final"]
    require(
        plain["peace"]
        and plain["stars"] == 20
        and plain["planets"] == 68
        and not plain["contract"]
        and runs["plain"]["slots"]["_lastexit_"]["sidecar"] is None,
        "native save changed",
    )
    restored = runs["cold"]["final"]
    require(
        restored == runs["back"]["final"]
        and restored["contract"] == old["contract"]
        and not restored["peace"]
        and restored["stars"] == 20
        and restored["planets"] == 300,
        "different restored or rollback world",
    )
    require(
        [v[0] for v in first["actions"] if v[3] == restored["snapshot"]] == ["Load", "Load"]
        and [v[0] for v in first["actions"] if v[3] == plain["snapshot"]] == ["Load"],
        "named save identity",
    )
    require(
        all(
            len(v["actions"]) == 2 and v["actions"][-1][0] == "Load"
            for k, v in runs.items()
            if k != "first"
        ),
        "not cold load",
    )
    native_new = root / "native-new.dsv"
    require(
        writer_build(native_new, "29659") == "29659"
        and not native_new.with_suffix(".dsv.twmeta").exists(),
        "native new-game file",
    )
    # DSP supplies a fresh random seed on entering the native New Game screen.
    # Compare the actual preview of this creation, not last session's seed.
    created = [x for x in first["actions"] if x[0] == "NewGame"]
    native_report = load(root / "native-new.json")
    snapshot = native_report["snapshot"]
    bodies = [p for star in snapshot["stars"] for p in star["planets"]]
    require(
        native_report["context"] == "NewGame"
        and native_report["pluginVersion"] == "1.1.5"
        and not snapshot.get("p2")
        and not snapshot["input"]["isPeaceMode"]
        and len(snapshot["stars"]) == 64
        and next(p for p in bodies if p["id"] == snapshot["birthPlanetId"])["realRadius"] == 200,
        "ordinary creation was not the expected native world",
    )
    require(
        len(created) == 2
        and created[0] == ("NewGame", "64", str(len(bodies)), native_report["snapshotHash"])
        and created[1][3] == large["snapshot"]
        and created[0][3] != created[1][3]
        and ("Preview", *created[0][1:]) in first["actions"][: first["actions"].index(created[0])],
        "vanilla new-game preview mismatch",
    )
    return dict(
        sessions=runs,
        newNativeFile=sha(native_new),
        nativeSnapshot=sha(root / "native-new.json"),
        nativeSeed=snapshot["input"]["seed"],
        previewTotals=composition,
        observations=sha(base / "analysis/clean1-ui.md"),
    )
