using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using HarmonyLib;
using TitanWorlds.Diagnostics;
using SW = System.Diagnostics.Stopwatch;

namespace TitanWorlds.Performance
{
    internal sealed partial class PerformanceProbePlugin
    {
        private const int WorkerFrom = 10560, WorkerThrough = 13120, WorkerWidth = 15;
        private bool workerDiagnostic;
        private static WorkerStamp[] workerRecords;
        private static int workerOffset = -1;

        // Separate writers never share a cache line. Only task boundaries are
        // sampled. Do not probe the assembler bodies, queue or barrier itself.
        [StructLayout(LayoutKind.Explicit, Size = 128)]
        private struct WorkerStamp
        {
            [FieldOffset(0)] public long Begin;
            [FieldOffset(8)] public long End;
            [FieldOffset(16)] public long Next;
            [FieldOffset(24)] public int Count;
            [FieldOffset(28)] public int Calls;
        }

        private void InstallWorkerDiagnostic()
        {
            if (cfg.Mode != "FIX" || cfg.Scenario != "S2" || cfg.FeedMode != "phases" ||
                !cfg.PrimeFeed || cfg.FeedDelayedResume || cfg.RequestedWorkers != WorkerWidth)
                throw new InvalidDataException("Expected the synchronous S2 worker diagnostic.");
            InstallLogicHookOnly();
            workerDiagnostic = true;
            var dispatch = AccessTools.DeclaredMethod(typeof(GameLogic), "OnGameLogicFrame",
                new[] { typeof(int), typeof(int), typeof(int) });
            if (dispatch == null) throw new MissingMethodException("OnGameLogicFrame");
            probeHarmony.Patch(dispatch, new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(DispatchBegin)),
                new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(DispatchEnd)));
        }

        private static void BeginWorkerFrame()
        {
            long tick = GameMain.gameTick;
            int offset = tick < WorkerFrom || tick > WorkerThrough ? -1 : (int)(tick - WorkerFrom) * WorkerWidth;
            Volatile.Write(ref workerOffset, offset);
        }

        private static void DispatchBegin(int __0, int __1, int __2)
        {
            if ((__0 != (int)EGameLogicTask.FactoryFacility && __0 != (int)EGameLogicTask.EnemyGround) ||
                (uint)__1 >= WorkerWidth) return;
            int offset = Volatile.Read(ref workerOffset);
            if (offset < 0) return;
            ref WorkerStamp stamp = ref workerRecords[offset + __1];
            if (__0 == (int)EGameLogicTask.FactoryFacility)
            {
                stamp.Count = __2;
                stamp.Calls++;
                stamp.Begin = SW.GetTimestamp();
            }
            else stamp.Next = SW.GetTimestamp();
        }

        private static void DispatchEnd(int __0, int __1)
        {
            if (__0 != (int)EGameLogicTask.FactoryFacility || (uint)__1 >= WorkerWidth) return;
            int offset = Volatile.Read(ref workerOffset);
            if (offset >= 0) workerRecords[offset + __1].End = SW.GetTimestamp();
        }

        private IEnumerator WorkerAcceptance()
        {
            var tm = GameMain.logic.threadController.threadManager;
            int task = (int)EGameLogicTask.FactoryFacility;
            int index = tm.GetTaskIndexByEnumValue(task);
            int following = tm.GetTaskEnumValue(index + 1);
            int mask = tm.phaseBarrierMask;
            Check(following == (int)EGameLogicTask.EnemyGround, "verified immediately following task");
            Check(CaptureWorkers() == WorkerWidth && GameMain.gameTick < WorkerFrom, "worker fixture existing world");
            workerRecords = new WorkerStamp[(WorkerThrough - WorkerFrom + 1) * WorkerWidth];
            ConfigureFeedSchedule();
            FeedControlled(readyTick, "prime", "all", true);
            double deadline = Now + 250;
            while (GameMain.gameTick <= WorkerThrough && status != "FAIL")
            {
                if (Now > deadline) throw new TimeoutException("worker observation");
                yield return null;
            }
            Volatile.Write(ref workerOffset, -1);
            feedSchedule = null;
            int complete = 0;
            using (var output = new StreamWriter(Path.Combine(runDir, "workers.csv"), false, new UTF8Encoding(false)))
            {
                output.WriteLine("tick,ordinal,count,begin,end,next,calls");
                for (int i = 0; i < workerRecords.Length; i++)
                {
                    var s = workerRecords[i];
                    if (s.Count == WorkerWidth && s.Calls == 1 && s.Begin > 0 && s.End >= s.Begin && s.Next >= s.End)
                        complete++;
                    output.WriteLine($"{WorkerFrom + i / WorkerWidth},{i % WorkerWidth},{s.Count},{s.Begin},{s.End},{s.Next},{s.Calls}");
                }
            }
            Record("taskObservation", new { fromTick = WorkerFrom, toTick = WorkerThrough, workers = WorkerWidth,
                task, following, mask, barrier = (mask & (1 << (task % 10))) != 0, frequency = SW.Frequency,
                rows = workerRecords.Length, complete });
            Check(complete == workerRecords.Length && CaptureWorkers() == WorkerWidth,
                "one full facility stage and dispatch gap for every worker and tick", complete.ToString());
            Record("workerFeatures", BuildFeatureAudit());
            CheckWorldAudit();
        }

        private MethodInfo powerTarget;
        private static int conflictObserved;
        private const string PowerOwner = "local.perf115.diagnostic.power";

        private void InstallPowerConflict(bool consumer)
        {
            powerTarget = consumer
                ? AccessTools.DeclaredMethod(typeof(PowerConsumerComponent), "SetRequiredEnergy", new[] { typeof(bool), typeof(int) })
                : AccessTools.DeclaredMethod(typeof(AssemblerComponent), "SetPCState", new[] { typeof(PowerConsumerComponent[]) });
            if (powerTarget == null) throw new MissingMethodException("selected power dependency");
            diagnosticConflictHarmony = new Harmony(PowerOwner);
            diagnosticConflictHarmony.Patch(powerTarget, new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(ObservePower)));
            Record("diagnosticSmeltConflict", new { owner = PowerOwner, method = powerTarget.DeclaringType.Name + "::" + powerTarget.Name });
        }

        private static void ObservePower()
        {
            if (Volatile.Read(ref conflictObserved) == 0) Volatile.Write(ref conflictObserved, 1);
        }

        private IEnumerator VerifyPowerConflict()
        {
            Volatile.Write(ref conflictObserved, 0);
            long start = GameMain.gameTick;
            double deadline = Now + 30;
            while (GameMain.gameTick < start + 180)
            {
                if (Now > deadline) throw new TimeoutException("power conflict world");
                yield return null;
            }
            Check(Volatile.Read(ref conflictObserved) == 1, "foreign energy callback actually ran after load");
            Check(Harmony.GetPatchInfo(powerTarget)?.Owners.Contains(PowerOwner) == true, "foreign energy patch retained");
            string zh = CompatibilityReport.BuildDiagnosticSummary(true);
            string en = CompatibilityReport.BuildDiagnosticSummary(false);
            Check(!zh.Contains(PowerOwner) && !en.Contains(PowerOwner) &&
                en.Contains("unverified-plugin") && zh.Contains("unverified-plugin"), "unregistered owner sanitized");
            Record("conflictReports", new { zh, en, target = powerTarget.Name, start, end = GameMain.gameTick });
            CheckWorldAudit();
        }
    }
}
