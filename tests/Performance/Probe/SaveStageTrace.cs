using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using HarmonyLib;

namespace TitanWorlds.Performance
{
    // A separate observer for diagnostic saves. It is installed after the measured
    // frame window and removed before validation. It never supplies formal timings.
    internal sealed partial class PerformanceProbePlugin
    {
        private struct SaveStamp
        {
            internal MethodBase Method;
            internal ESaveDataEntry Section;
            internal long Timestamp;
            internal int Gen0;
            internal int Gen2;
            internal bool End;
        }

        private static SaveStamp[] saveStamps;
        private static int saveStampCount;
        private struct ScanWait
        {
            internal long Begin;
            internal long Acquired;
            internal bool Scan;
            internal bool Compute;
        }

        private static ScanWait[] scanWaits;
        private static int scanWaitCount;

        // Instrument the original call, including its by-ref taken flag. The native
        // finally still releases the very same monitor for every single planet.
        private static void TracePlanetEnter(object gate, ref bool taken)
        {
            int i = scanWaitCount++;
            bool capture = scanWaits != null && i < scanWaits.Length;
            if (capture)
            {
                scanWaits[i].Scan = PlanetModelingManager.scanBusy;
                scanWaits[i].Compute = PlanetModelingManager.computeBusy;
                scanWaits[i].Begin = Stopwatch.GetTimestamp();
            }
            Monitor.Enter(gate, ref taken);
            if (capture) scanWaits[i].Acquired = Stopwatch.GetTimestamp();
        }

        private static IEnumerable<CodeInstruction> TracePlanetExport(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo enter = AccessTools.DeclaredMethod(typeof(Monitor), nameof(Monitor.Enter),
                new[] { typeof(object), typeof(bool).MakeByRefType() });
            int hits = 0;
            foreach (CodeInstruction code in instructions)
            {
                if (code.Calls(enter))
                {
                    code.operand = AccessTools.DeclaredMethod(typeof(PerformanceProbePlugin), nameof(TracePlanetEnter));
                    hits++;
                }
                yield return code;
            }
            if (hits != 1) throw new InvalidOperationException("Unexpected native planet lock count");
        }

        private void StartSaveTrace()
        {
            if (cfg.Mode != "M0" || cfg.Build != "29659" || cfg.Scenario != "S1" ||
                probeHarmony != null || saveStamps != null)
                throw new InvalidOperationException("Expected a standalone M0 save trace");
            probeHarmony = new Harmony(ProbeOwner);
            ObserveSave(typeof(PerformanceMonitor), "ResetForSaving");
            ObserveSave(typeof(GameCamera), "CaptureSaveScreenshot");
            ObserveSave(typeof(GameCamera), "CaptureScreenshot", typeof(int), typeof(int));
            ObserveSave(typeof(AchievementSystem), "NotifyBeforeGameSave");
            ObserveSave(typeof(PropertySystem), "NotifyBeforeGameSave");
            ObserveSave(typeof(GameScenarioLogic), "NotifyBeforeGameSave");
            ObserveSave(typeof(PerformanceMonitor), "BeginStream", typeof(Stream));
            ObserveSave(typeof(GameData), "Export", typeof(BinaryWriter));
            ObserveSave(typeof(PlanetFactory), "Export", typeof(Stream), typeof(BinaryWriter));
            ObserveSave(typeof(PlanetData), "ExportRuntime", typeof(BinaryWriter));
            ObserveSave(typeof(PerformanceMonitor), "EndStream");
            ObserveSave(typeof(STEAMX), "UploadScoreToLeaderboard", typeof(GameData));
            ObserveSave(typeof(PerformanceMonitor), "BeginData", typeof(ESaveDataEntry));
            ObserveSave(typeof(PerformanceMonitor), "EndData", typeof(ESaveDataEntry));
            probeHarmony.Patch(AccessTools.DeclaredMethod(typeof(GalaxyData), "ExportRuntimeData",
                new[] { typeof(BinaryWriter) }), transpiler: new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(TracePlanetExport)));
            scanWaitCount = 0;
            GalaxyData galaxy = GameMain.data.galaxy;
            int planets = 0;
            for (int star = 0; star < galaxy.starCount; star++) planets += galaxy.stars[star].planetCount;
            scanWaits = new ScanWait[planets];
            saveStampCount = 0;
            saveStamps = new SaveStamp[2048];
            MarkSave(null, default, false);
        }

        private void ObserveSave(Type type, string name, params Type[] args)
        {
            MethodInfo m = AccessTools.DeclaredMethod(type, name, args);
            if (m == null) throw new MissingMethodException(type.FullName, name);
            bool section = type == typeof(PerformanceMonitor) && (name == "BeginData" || name == "EndData");
            var prefix = new HarmonyMethod(typeof(PerformanceProbePlugin),
                section ? nameof(SaveSectionPrefix) : nameof(SaveMethodPrefix));
            var postfix = section ? null : new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(SaveMethodPostfix));
            probeHarmony.Patch(m, prefix, postfix);
        }

        private static void SaveSectionPrefix(MethodBase __originalMethod, ESaveDataEntry __0) =>
            MarkSave(__originalMethod, __0, __originalMethod.Name == "EndData");
        private static void SaveMethodPrefix(MethodBase __originalMethod) => MarkSave(__originalMethod, default, false);
        private static void SaveMethodPostfix(MethodBase __originalMethod) => MarkSave(__originalMethod, default, true);

        private static void MarkSave(MethodBase method, ESaveDataEntry section, bool end)
        {
            if (saveStamps == null) return;
            int i = saveStampCount++;
            if (i >= saveStamps.Length) return;
            saveStamps[i] = new SaveStamp
            {
                Timestamp = Stopwatch.GetTimestamp(), Gen0 = GC.CollectionCount(0), Gen2 = GC.CollectionCount(2),
                Method = method, Section = section, End = end
            };
        }

        private void FinishSaveTrace()
        {
            MarkSave(null, default, true);
            SaveStamp[] items = saveStamps;
            saveStamps = null;
            ScanWait[] waits = scanWaits;
            scanWaits = null;
            probeHarmony.UnpatchSelf();
            if (scanWaitCount != waits.Length || scanWaitCount == 0)
                throw new InvalidOperationException("Unexpected number of per-planet lock observations");
            var acquisitions = new object[scanWaitCount];
            for (int i = 0; i < acquisitions.Length; i++)
            {
                var x = waits[i];
                acquisitions[i] = new
                {
                    index = i, beginMs = (x.Begin - items[0].Timestamp) * 1000.0 / Stopwatch.Frequency,
                    waitMs = (x.Acquired - x.Begin) * 1000.0 / Stopwatch.Frequency,
                    scan = x.Scan, compute = x.Compute
                };
            }
            Record("planetLockTrace", acquisitions);
            if (saveStampCount > items.Length) throw new InvalidOperationException("Save trace overflow");
            var result = new object[saveStampCount];
            for (int i = 0; i < result.Length; i++)
            {
                var p = items[i];
                result[i] = new
                {
                    ms = (p.Timestamp - items[0].Timestamp) * 1000.0 / Stopwatch.Frequency,
                    method = p.Method == null ? "outer" : p.Method.DeclaringType.Name + "::" + p.Method.Name,
                    section = p.Section.ToString(), end = p.End,
                    gc0 = p.Gen0 - items[0].Gen0, gc2 = p.Gen2 - items[0].Gen2
                };
            }
            Record("saveTrace", result);
        }
    }
}
