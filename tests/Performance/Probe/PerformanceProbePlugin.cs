using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Models;
using UnityEngine;
using SW = System.Diagnostics.Stopwatch;

namespace TitanWorlds.Performance
{
    internal sealed class FeedRecord
    {
        public long ReadyTick;
        public long PlannedTick;
        public long ActualTick;
        public long Tick;
        public string Phase;
        public double StartOffsetMs;
        public double EndOffsetMs;
        public double DurationMs;
        public int Affected;
        public long Provided;
        public long Output;
        public int Active;
        public string Action;
        public bool SupplyEnabled;
        public bool ClearEnabled;
        public int SuppliedAssemblers;
        public int SuppliedChanged;
        public int ClearedAssemblers;
        public int ClearedNonZero;
        public string SupplyMode;
        public int EarlyAffected;
        public int DelayedAffected;
        public int EarlyActive;
        public int DelayedActive;
        public int EarlySuppliedAssemblers;
        public int DelayedSuppliedAssemblers;
        public int EarlyClearedAssemblers;
        public int DelayedClearedAssemblers;
        public long EarlyProvided;
        public long DelayedProvided;
        public long EarlyOutput;
        public long DelayedOutput;
        public long EarlyCycles;
        public long DelayedCycles;
        public long EarlyServed;
        public long DelayedServed;
        public long EarlyProducedStock;
        public long DelayedProducedStock;
        public long EarlyNeedsStock;
        public long DelayedNeedsStock;
        public string EarlyProgressHistogram;
        public string DelayedProgressHistogram;
    }

    internal sealed class WindowResult
    {
        public string Name;
        public string Mode;
        public string Scenario;
        public string Phase;
        public long StartTick;
        public long EndTick;
        public double StartOffsetSeconds;
        public double Seconds;
        public int Frames;
        public long Ticks;
        public double Fps;
        public double Tps;
        public double TicksPerFrame;
        public double FrameMeanMs;
        public double FrameP50Ms;
        public double FrameP95Ms;
        public double FrameP99Ms;
        public double FrameMaxMs;
        public double FracOver33;
        public double FracOver50;
        public double FracOver100;
        public double TickMeanMs;
        public double TickP50Ms;
        public double TickP95Ms;
        public double TickP99Ms;
        public double TickMaxMs;
        public int FeedEvents;
        public double FeedMs;
        public int CheckEvents;
        public double CheckMs;
        public int EventFrames;
        public int NormalFrames;
        public double NormalFrameP50Ms;
        public double EventFrameP50Ms;
        public bool Overflow;
        public bool Valid = true;
        public string ValidationError = "";
        public double ManagedStart;
        public double ManagedEnd;
        public int Gc0;
        public int Gc1;
        public int Gc2;
        public bool UsedNativeCounters;
        public bool UsedResources;
        public int WorkersStart = -1;
        public int WorkersMid = -1;
        public int WorkersEnd = -1;
        public bool MetricsReady;
        public string MetricUnavailableReason = "";
        public string ResourceNotes = "";
    }

    internal sealed class CheckpointPlanetRow
    {
        public long Tick;
        public string Phase;
        public string Kind;
        public int Index;
        public double ScanMs;
        public int ScanId;
        public int PlanetId;
        public long Entities;
        public int Assemblers;
        public int Active;
        public int Belts;
        public int Inserters;
        public int Stations;
        public int ShipsInTransit;
        public int StorageBoxes;
        public string Recipes;
        public long Cycles;
        public long TimeSum;
        public long ExtraTimeSum;
        public long ServedSum;
        public long ProducedSum;
        public long NeedsSum;
        public long PowerRequired;
        public long PowerEnergyRequired;
        public long PowerEnergyServed;
        public long PowerEnergyCapacity;
        public long PowerEnergyStored;
        public long StationEnergy;
        public string StationStorage;
        public string BoxStorage;
        public string ProductRegister;
        public string ConsumeRegister;
        public string Fingerprint;
        public long TickCheckFingerprint;
        public long BoxSlots;
        public string AssemblerBuffers = "";
        public long PowerEnergyRequiredW;
        public long PowerEnergyServedW;
        public long PowerEnergyCapacityW;
        public long PowerRequiredW;
        public long BoxCapacity;
        public int BoxUsedSlots;
        public int BoxFreeSlots;
        public string BoxSlotDetail = "";
        public long StationCapacity;
        public int StationUsedSlots;
        public int StationFreeSlots;
        public string StationSlotDetail = "";
        public string StationInTransitItems = "";
        public string AssemblerBuffersByRecipe = "";
        public string BeltItems = "";
        public string InserterItems = "";
        public string StructureFingerprint = "";
        public string ConnectionsFingerprint = "";
        public string ConnectionsEntityFp = "";
        public string ConnectionsBeltFp = "";
        public string ConnectionsInserterFp = "";
        public string StationDemand = "";
        public string StationSupply = "";
        public string InventoryNotes = "";
    }

    internal sealed class CheckpointScanRow
    {
        public int ScanId;
        public long Tick;
        public string Phase;
        public string Kind;
        public string WindowName;
        public int Index;
        public double ScanMs;
        public int RowCount;
    }

    internal sealed class CheckpointComponentRow
    {
        public long Tick;
        public int PlanetId;
        public int AssemblerId;
        public int EntityId;
        public int RecipeId;
        public bool Replicating;
        public int Time;
        public int ExtraTime;
        public int CycleCount;
        public int ExtraCycleCount;
        public int Served0;
        public int Produced0;
        public int Needs0;
        public string ServedAll = "";
        public string ProducedAll = "";
        public string NeedsAll = "";
        public long RequiredEnergy;
        public int ScanId;
        public string Phase = "";
        public string Kind = "";
    }

    [BepInPlugin("local.perf115.probe", "Titan Worlds 1.1.5 Phase 1 Performance Probe", "1.0.0")]
    [BepInDependency("net.titanworlds.plugin")]
    internal sealed partial class PerformanceProbePlugin : BaseUnityPlugin
    {
        internal const string ProbeVersion = "perf115-probe-1.1.0-r11";
        internal const string ProbeOwner = "local.perf115.probe";
        internal const string ProbeBuildConfiguration = "Release";

        private static readonly int[] S2Planets = { 103, 211, 310, 408 };

        private ProbeConfig cfg;
        private string runDir;
        private string stage = "boot";
        private string status = "RUNNING";
        private string failure;
        private bool running;
        private Harmony probeHarmony;
        private bool loadTimingPatched;
        private bool observersRemoved;
        private bool uploadGuardPassed;
        private Harmony diagnosticConflictHarmony;
        private FeedSchedulePlan feedSchedule;

        private static long nativeCounterFrequency;
        private static bool nativeCountersEnabled;
        private static bool recording;
        private static bool coldHoldLogic;
        private static bool coldHoldEngaged;
        private static int frameCursor;
        private static int tickCursor;
        private static bool sampleOverflow;
        private static int frameEventFlags;
        private static double windowStartSeconds;
        private static string activeWindowName = "";
        private static double sessionStartSeconds;

        private const int MaxFrames = 200000;
        private const int MaxTicks = 200000;
        private const int MaxResources = 8192;
        private static readonly double[] FrameIntervals = new double[MaxFrames];
        private static readonly int[] FrameTicks = new int[MaxFrames];
        private static readonly byte[] FrameFlags = new byte[MaxFrames];
        private static readonly long[] TickIds = new long[MaxTicks];
        private static readonly double[] TickWall = new double[MaxTicks];
        private static readonly byte[] TickFlags = new byte[MaxTicks];
        private static readonly string[] MetricNames =
        {
            "m_GalacticTransport", "m_DysonSphereBeforeTick", "m_Scenario", "m_Statistics", "m_WarningSystem",
            "w_FactoryFacility", "w_FactoryPowerSystem", "w_FactoryTransport", "w_FactoryInserter",
            "w_FactoryCargoPath", "w_FactoryStorage", "w_FactorySplitter", "w_FactoryConstructionSystem",
            "w_FactoryLabResearch", "w_FactoryLabOutput"
        };
        private static readonly EGameLogicTask[] MetricTasks =
        {
            EGameLogicTask.GalacticTransport, EGameLogicTask.DysonSphereBeforeTick, EGameLogicTask.Scenario,
            EGameLogicTask.Statistics, EGameLogicTask.WarningSystem,
            EGameLogicTask.FactoryFacility, EGameLogicTask.FactoryPowerSystem, EGameLogicTask.FactoryTransport,
            EGameLogicTask.FactoryInserter, EGameLogicTask.FactoryCargoPath, EGameLogicTask.FactoryStorage,
            EGameLogicTask.FactorySplitter, EGameLogicTask.FactoryConstructionSystem,
            EGameLogicTask.FactoryLabResearch, EGameLogicTask.FactoryLabOutput
        };
        private static readonly bool[] MetricIsWorker =
        {
            false, false, false, false, false,
            true, true, true, true, true, true, true, true, true, true
        };
        private static readonly double[][] TickMetrics = InitializeMetricArrays();
        private static int[] metricIndices;
        private static long[] cachedMainBegin, cachedMainEnd, cachedWorkerBegin, cachedWorkerEnd;
        private static bool metricsReady;

        private static readonly double[] ResourceOffsets = new double[MaxResources];
        private static readonly double[] ResourceCpuMs = new double[MaxResources];
        private static readonly long[] ResourceWorkingSet = new long[MaxResources];
        private static readonly long[] ResourcePrivate = new long[MaxResources];
        private static readonly bool[] ResourceWorkingSetValid = new bool[MaxResources];
        private static readonly bool[] ResourcePrivateValid = new bool[MaxResources];
        private static readonly long[] ResourceManaged = new long[MaxResources];
        private static readonly int[] ResourceGc0 = new int[MaxResources];
        private static readonly int[] ResourceGc1 = new int[MaxResources];
        private static readonly int[] ResourceGc2 = new int[MaxResources];
        private static int resourceCursor;
        private static Process cachedProcess;
        private static double resourceStartSeconds;
        private static double resourceCpuBaseMs;

        private static PerformanceProbePlugin instance;
        private static readonly List<FeedRecord> FeedRecords = new List<FeedRecord>();
        private static readonly List<CheckpointPlanetRow> CheckpointRows = new List<CheckpointPlanetRow>();
        private static readonly List<CheckpointScanRow> CheckpointScans = new List<CheckpointScanRow>();
        private static readonly List<CheckpointComponentRow> ComponentRows = new List<CheckpointComponentRow>();
        private static readonly List<CheckpointPlanetRow> ColdReadyRows = new List<CheckpointPlanetRow>();
        private static readonly List<CheckpointPlanetRow> ColdNativeFirstFrameRows = new List<CheckpointPlanetRow>();
        private static int coldHoldSkipCount;
        private static int coldHoldCompensatedCount;
        private static long coldHoldFirstRawTick = -1;
        private static long coldHoldFirstCompTick = -1;
        private static long coldHoldLastRawTick = -1;
        private static long coldHoldLastCompTick = -1;
        private static bool coldNativeFirstFrameObserved;
        private static bool coldNativePending;
        private static long coldNativeFirstFrameTick = -1;
        private static int nextScanId = 1;
        private static int m2CheckpointScanCount;
        private static int[] allItemIds;
        private static readonly List<object> WindowResults = new List<object>();
        private static long readyTick = -1;
        private static long m2AnchorTick = -1;
        private static int m2CheckpointCount;
        private static string feedPhaseLabel = "warmup";

        private object worldSummary;
        private object featureAuditWorld;
        private object loadTimingSummary;
        private object saveSummary;
        private object coldLoadSummary;
        private readonly List<object> assertions = new List<object>();
        private readonly Dictionary<string, object> measurements = new Dictionary<string, object>();

        private struct MethodCounter
        {
            public long Count;
            public long Ticks;
            public bool Active;
        }
        private static readonly Dictionary<MethodBase, MethodCounter> TimedMethods = new Dictionary<MethodBase, MethodCounter>();

        private static double Now => SW.GetTimestamp() / (double)SW.Frequency;
        private static double MsFromTicks(long ticks) => ticks * 1000.0 / SW.Frequency;

        private static double[][] InitializeMetricArrays()
        {
            double[][] arrays = new double[MetricNames.Length][];
            for (int i = 0; i < arrays.Length; i++)
            {
                arrays[i] = new double[MaxTicks];
                for (int j = 0; j < MaxTicks; j++) arrays[i][j] = double.NaN;
            }
            return arrays;
        }

        private static int CaptureWorkers()
        {
            try
            {
                if (GameMain.logic != null && GameMain.logic.threadController != null &&
                    GameMain.logic.threadController.threadManager != null)
                    return GameMain.logic.threadController.threadManager.enabledWorkerThreadCount;
            }
            catch { }
            return -1;
        }

        private void Awake()
        {
            instance = this;
            try
            {
                string arg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--tw-perf-run=", StringComparison.Ordinal));
                if (arg == null) return;
                runDir = Path.GetFullPath(arg.Substring("--tw-perf-run=".Length)).TrimEnd('\\', '/');
                if (!Directory.Exists(runDir)) throw new InvalidOperationException("Run directory does not exist");
                if (File.Exists(Path.Combine(runDir, "run-probe-report.json")))
                    throw new InvalidOperationException("Run directory already contains results");
                if (File.Exists(Path.Combine(runDir, "identity.json")))
                    throw new InvalidOperationException("Run directory already contains identity.json");
                cfg = ProbeConfig.Load(Path.Combine(runDir, "probe-config.ini"));
                if (cfg.Build != "29659" && cfg.Build != "29151")
                    throw new InvalidDataException("Unsupported build tag " + cfg.Build);
                if (!Path.GetFileName(runDir).Equals(cfg.RunId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("runId does not match run directory name");
                if (!string.Equals(Path.GetFullPath(cfg.ExpectedGameRoot).TrimEnd('\\', '/'),
                        Path.GetFullPath(Paths.GameRootPath).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Game root mismatch");
                InstallUploadGuard();
                AudioListener.volume = 0f;
                cachedProcess = Process.GetCurrentProcess();
                running = true;
                sessionStartSeconds = Now;
                StartCoroutine(Guarded(Run()));
            }
            catch (Exception e)
            {
                failure = "awake: " + e;
                Logger.LogError("TW_PERF_AWAKE_FAIL " + e.GetType().Name);
                status = "FAIL";
                TryPersist();
                Application.Quit(2);
            }
        }

        private void InstallUploadGuard()
        {
            try
            {
                string receipt = Path.Combine(runDir, "upload-guard.txt");
                if (!File.Exists(receipt)) throw new InvalidDataException("Missing upload guard receipt");
                string[] methods = File.ReadAllLines(receipt).Where(l => l.Trim().Length > 0).ToArray();
                if (methods.Distinct(StringComparer.Ordinal).Count() != 16)
                    throw new InvalidDataException("Incomplete upload guard receipt");
                Assembly game = typeof(GameMain).Assembly;
                foreach (string path in methods)
                {
                    int dot = path.IndexOf('.');
                    if (dot <= 0) throw new InvalidDataException("Bad guard entry");
                    Type type = game.GetType(path.Substring(0, dot), true);
                    MethodInfo method = type.GetMethod(path.Substring(dot + 1), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
                    if (method == null) throw new InvalidDataException("Missing guard method " + path);
                    byte[] expected = method.ReturnType == typeof(bool) ? new byte[] { 0x16, 0x2a } : new byte[] { 0x2a };
                    byte[] il = method.GetMethodBody()?.GetILAsByteArray();
                    if (il == null || !expected.SequenceEqual(il)) throw new InvalidDataException("Guard not active " + path);
                }
                uploadGuardPassed = true;
                Logger.LogInfo("TW_PERF_UPLOAD_GUARD_OK 16 stubs");
            }
            catch (Exception e)
            {
                Logger.LogError("TW_PERF_UPLOAD_GUARD_FAIL " + e.GetType().Name);
                Environment.Exit(75);
            }
        }

        private void LateUpdate()
        {
            if (!running) return;
            AudioListener.volume = 0f;
            try
            {
                DSPGame.globalOption.dataUploadToMilkyWay = EUploadDataToMilkyWay.Ban;
                PARTNER.willUploadDataToMilkyWay = EUploadDataToMilkyWay.Ban;
                DSPGame.backgroundPause = false;
                GameSave.dontSaveToLastExit = true;
            }
            catch { }
        }

        private void OnApplicationQuit() { RemoveObservers(); }

        private void RemoveObservers()
        {
            if (observersRemoved) return;
            observersRemoved = true;
            try
            {
                recording = false;
                if (diagnosticConflictHarmony != null) diagnosticConflictHarmony.UnpatchSelf();
                if (probeHarmony != null) probeHarmony.UnpatchSelf();
                if (nativeCountersEnabled)
                {
                    SetProfilerState(false);
                    nativeCountersEnabled = false;
                }
                string[] remaining = Harmony.GetAllPatchedMethods()
                    .Where(m => { Patches p = Harmony.GetPatchInfo(m); return p != null && p.Owners != null && p.Owners.Contains(ProbeOwner); })
                    .Select(m => m.DeclaringType?.FullName + "::" + m.Name).ToArray();
                if (remaining.Length != 0) throw new InvalidOperationException("Probe patches remain: " + string.Join(",", remaining));
                Logger.LogInfo("TW_PERF_OBSERVERS_REMOVED");
            }
            catch (Exception e)
            {
                Logger.LogError("TW_PERF_CLEANUP_FAIL " + e.GetType().Name);
                failure = "cleanup: " + e.Message;
                status = "FAIL";
            }
        }

        private IEnumerator Guarded(IEnumerator root)
        {
            Stack<IEnumerator> stack = new Stack<IEnumerator>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                object current = null;
                try
                {
                    IEnumerator it = stack.Peek();
                    if (!it.MoveNext()) { stack.Pop(); continue; }
                    current = it.Current;
                    if (current is IEnumerator nested) { stack.Push(nested); continue; }
                }
                catch (Exception e)
                {
                    failure = stage + ": " + e;
                    Logger.LogError("TW_PERF_FAIL " + stage + " " + e.GetType().Name);
                    break;
                }
                yield return current;
            }
            recording = false;
            try { if (cfg != null && cfg.Mode != "FIX") TryRecord("feedObservationEndTick", GameMain.gameTick); } catch { }
            try
            {
                status = failure == null ? "PASS" : "FAIL";
                RemoveObservers();
                if (failure == null)
                {
                    TryRecord("featureAuditEnd", BuildFeatureAudit());
                    CheckEndAudit();
                }
                Persist();
                Logger.LogInfo("TW_PERF_END " + status);
            }
            catch (Exception e)
            {
                failure = (failure == null ? "" : failure + " | ") + "finalize: " + e;
                status = "FAIL";
                TryPersist();
                Logger.LogError("TW_PERF_FINALIZE_FAIL " + e.GetType().Name);
            }
            yield return null;
            running = false;
            Application.Quit(status == "PASS" ? 0 : 3);
        }

        private void TryRecord(string key, object value)
        {
            try { measurements[key] = value; } catch { }
        }

        private void Check(bool pass, string name, string detail = "")
        {
            assertions.Add(new { name, pass, detail = detail ?? "" });
            if (!pass)
            {
                Logger.LogError("TW_PERF_CHECK_FAIL " + name);
                throw new InvalidOperationException(name + (string.IsNullOrEmpty(detail) ? "" : " " + detail));
            }
        }

        private void Record(string name, object value) { measurements[name] = value; }
        private void TryPersist() { try { Persist(); } catch { } }

        private static object ConfigObject(ProbeConfig c)
        {
            return new
            {
                runId = c.RunId, build = c.Build, scenario = c.Scenario, mode = c.Mode, slot = c.Slot, saveSlot = c.SaveSlot,
                coldSourceRun = c.ColdSourceRun, warmupSeconds = c.WarmupSeconds, windowSeconds = c.WindowSeconds,
                windowCount = c.WindowCount, windowNames = c.WindowNames, extraObservationSeconds = c.ExtraObservationSeconds,
                requestedWorkers = c.RequestedWorkers, expectedWidth = c.ExpectedWidth, expectedHeight = c.ExpectedHeight,
                expectedGameVersion = c.ExpectedGameVersion, expectedUnityVersion = c.ExpectedUnityVersion,
                expectedAssemblySha = c.ExpectedAssemblySha, expectedProductSha = c.ExpectedProductSha,
                expectedProductVersion = c.ExpectedProductVersion, expectedGameRoot = c.ExpectedGameRoot,
                expectedProfileDir = c.ExpectedProfileDir, feedMode = c.FeedMode, feedIntervalTicks = c.FeedIntervalTicks,
                feedRemainder = c.FeedRemainder, feedStopAfterReadyTicks = c.FeedStopAfterReadyTicks,
                feedResumeAfterReadyTicks = c.FeedResumeAfterReadyTicks,
                feedStopTick = c.FeedStopTick, feedResumeTick = c.FeedResumeTick,
                feedClearDuringPause = c.FeedClearDuringPause,
                feedSplitTick = c.FeedSplitTick, feedDelayedResume = c.FeedDelayedResume, primeFeed = c.PrimeFeed,
                checkPlan = c.CheckPlan, checkStartTick = c.CheckStartTick, checkEndTick = c.CheckEndTick,
                checkIntervalTicks = c.CheckIntervalTicks, componentDetail = c.ComponentDetail,
                cameraPreset = c.CameraPreset, windowAction = c.WindowAction, saveAndFingerprint = c.SaveAndFingerprint,
                expectColdLoad = c.ExpectColdLoad, coldLoadObservation = c.ColdLoadObservation,
                expectedSavedSha = c.ExpectedSavedSha,
                expectedSavedEntities = c.ExpectedSavedEntities, gpuSampledExternally = c.GpuSampledExternally,
                inspectAtReady = c.InspectAtReady, maxEntitiesForDetail = c.MaxEntitiesForDetail,
                diagnosticSmeltConflict = c.DiagnosticSmeltConflict,
                disableNativeCounters = c.DisableNativeCounters, disableMetricRead = c.DisableMetricRead, disableResources = c.DisableResources
            };
        }

        private static object WindowToObject(WindowResult w)
        {
            return new
            {
                name = w.Name, mode = w.Mode, scenario = w.Scenario, phase = w.Phase,
                startTick = w.StartTick, endTick = w.EndTick, startOffsetSeconds = w.StartOffsetSeconds,
                seconds = w.Seconds, frames = w.Frames, ticks = w.Ticks, fps = w.Fps, tps = w.Tps,
                ticksPerFrame = w.TicksPerFrame, frameMeanMs = w.FrameMeanMs, frameP50Ms = w.FrameP50Ms,
                frameP95Ms = w.FrameP95Ms, frameP99Ms = w.FrameP99Ms, frameMaxMs = w.FrameMaxMs,
                fracOver33 = w.FracOver33, fracOver50 = w.FracOver50, fracOver100 = w.FracOver100,
                tickMeanMs = w.TickMeanMs, tickP50Ms = w.TickP50Ms, tickP95Ms = w.TickP95Ms,
                tickP99Ms = w.TickP99Ms, tickMaxMs = w.TickMaxMs, feedEvents = w.FeedEvents, feedMs = w.FeedMs,
                checkEvents = w.CheckEvents, checkMs = w.CheckMs, eventFrames = w.EventFrames,
                normalFrames = w.NormalFrames, normalFrameP50Ms = w.NormalFrameP50Ms,
                eventFrameP50Ms = w.EventFrameP50Ms, overflow = w.Overflow, valid = w.Valid,
                validationError = w.ValidationError ?? "", managedStart = w.ManagedStart, managedEnd = w.ManagedEnd,
                gc0 = w.Gc0, gc1 = w.Gc1, gc2 = w.Gc2, usedNativeCounters = w.UsedNativeCounters,
                usedResources = w.UsedResources, workersStart = w.WorkersStart, workersMid = w.WorkersMid,
                workersEnd = w.WorkersEnd, metricsReady = w.MetricsReady,
                metricUnavailableReason = w.MetricUnavailableReason ?? "", resourceNotes = w.ResourceNotes ?? ""
            };
        }

        private static object FeedToObject(FeedRecord f)
        {
            return new
            {
                tick = f.Tick, readyTick = f.ReadyTick, plannedTick = f.PlannedTick, actualTick = f.ActualTick,
                phase = f.Phase, startOffsetMs = f.StartOffsetMs, endOffsetMs = f.EndOffsetMs,
                durationMs = f.DurationMs, affected = f.Affected, provided = f.Provided, output = f.Output, active = f.Active,
                action = f.Action, supplyEnabled = f.SupplyEnabled, clearEnabled = f.ClearEnabled,
                suppliedAssemblers = f.SuppliedAssemblers, suppliedChanged = f.SuppliedChanged,
                clearedAssemblers = f.ClearedAssemblers, clearedNonZero = f.ClearedNonZero,
                supplyMode = f.SupplyMode,
                earlyAffected = f.EarlyAffected, delayedAffected = f.DelayedAffected,
                earlyActive = f.EarlyActive, delayedActive = f.DelayedActive,
                earlySuppliedAssemblers = f.EarlySuppliedAssemblers, delayedSuppliedAssemblers = f.DelayedSuppliedAssemblers,
                earlyClearedAssemblers = f.EarlyClearedAssemblers, delayedClearedAssemblers = f.DelayedClearedAssemblers,
                earlyProvided = f.EarlyProvided, delayedProvided = f.DelayedProvided,
                earlyOutput = f.EarlyOutput, delayedOutput = f.DelayedOutput,
                earlyCycles = f.EarlyCycles, delayedCycles = f.DelayedCycles,
                earlyServed = f.EarlyServed, delayedServed = f.DelayedServed,
                earlyProducedStock = f.EarlyProducedStock, delayedProducedStock = f.DelayedProducedStock,
                earlyNeedsStock = f.EarlyNeedsStock, delayedNeedsStock = f.DelayedNeedsStock,
                earlyProgressHistogram = f.EarlyProgressHistogram ?? "",
                delayedProgressHistogram = f.DelayedProgressHistogram ?? ""
            };
        }

        private void Persist()
        {
            if (cfg == null || runDir == null) return;
            object report = new
            {
                schema = PerfMath.Schema,
                probeVersion = ProbeVersion,
                runId = cfg.RunId,
                build = cfg.Build,
                scenario = cfg.Scenario,
                mode = cfg.Mode,
                status,
                stage,
                failure,
                uploadGuardPassed,
                observersRemoved,
                config = ConfigObject(cfg),
                measurements,
                assertions,
                windows = WindowResults.Cast<WindowResult>().Select(WindowToObject).ToArray(),
                feedSummary = new { count = FeedRecords.Count, records = FeedRecords.Select(FeedToObject).ToArray() },
                checkpoints = CheckpointRows.Select(CheckpointToObject).ToArray(),
                checkpointScans = CheckpointScans.Select(ScanToObject).ToArray(),
                checkSum = BuildCheckpointFingerprint()
            };
            ProbeJson.WriteFile(Path.Combine(runDir, "run-probe-report.json"), report);
        }

        private static object ScanToObject(CheckpointScanRow r)
        {
            return new { scanId = r.ScanId, tick = r.Tick, phase = r.Phase, kind = r.Kind, windowName = r.WindowName,
                index = r.Index, scanMs = r.ScanMs, rowCount = r.RowCount };
        }

        private static object CheckpointToObject(CheckpointPlanetRow r)
        {
            return new
            {
                tick = r.Tick, phase = r.Phase, kind = r.Kind, index = r.Index, scanMs = r.ScanMs, scanId = r.ScanId,
                planetId = r.PlanetId, entities = r.Entities, assemblers = r.Assemblers, active = r.Active,
                belts = r.Belts, inserters = r.Inserters, stations = r.Stations, shipsInTransit = r.ShipsInTransit,
                storageBoxes = r.StorageBoxes, recipes = r.Recipes, cycles = r.Cycles, timeSum = r.TimeSum,
                extraTimeSum = r.ExtraTimeSum, servedSum = r.ServedSum, producedSum = r.ProducedSum,
                needsSum = r.NeedsSum, powerRequired = r.PowerRequired, powerEnergyRequired = r.PowerEnergyRequired,
                powerEnergyServed = r.PowerEnergyServed, powerEnergyCapacity = r.PowerEnergyCapacity,
                powerEnergyStored = r.PowerEnergyStored, stationEnergy = r.StationEnergy,
                stationStorage = r.StationStorage, boxStorage = r.BoxStorage, productRegister = r.ProductRegister,
                consumeRegister = r.ConsumeRegister, fingerprint = r.Fingerprint,
                tickCheckFingerprint = r.TickCheckFingerprint, boxSlots = r.BoxSlots,
                assemblerBuffers = r.AssemblerBuffers, powerRequiredW = r.PowerRequiredW,
                powerEnergyRequiredW = r.PowerEnergyRequiredW, powerEnergyServedW = r.PowerEnergyServedW,
                powerEnergyCapacityW = r.PowerEnergyCapacityW,
                boxCapacity = r.BoxCapacity, boxUsedSlots = r.BoxUsedSlots, boxFreeSlots = r.BoxFreeSlots,
                boxSlotDetail = r.BoxSlotDetail, stationCapacity = r.StationCapacity,
                stationUsedSlots = r.StationUsedSlots, stationFreeSlots = r.StationFreeSlots,
                stationSlotDetail = r.StationSlotDetail, stationInTransitItems = r.StationInTransitItems,
                assemblerBuffersByRecipe = r.AssemblerBuffersByRecipe, beltItems = r.BeltItems,
                inserterItems = r.InserterItems, structureFingerprint = r.StructureFingerprint,
                connectionsFingerprint = r.ConnectionsFingerprint,
                connectionsEntityFp = r.ConnectionsEntityFp, connectionsBeltFp = r.ConnectionsBeltFp,
                connectionsInserterFp = r.ConnectionsInserterFp, stationDemand = r.StationDemand,
                stationSupply = r.StationSupply, inventoryNotes = r.InventoryNotes
            };
        }

        private string BuildCheckpointFingerprint()
        {
            if (CheckpointRows.Count == 0) return null;
            long h = 17;
            unchecked
            {
                foreach (CheckpointPlanetRow r in CheckpointRows)
                {
                    h = h * 31 + r.Tick;
                    h = h * 31 + r.PlanetId;
                    h = h * 31 + r.Entities;
                    h = h * 31 + r.Cycles;
                    h = h * 31 + r.ProducedSum;
                    h = h * 31 + r.ServedSum;
                }
            }
            return "cp-" + h.ToString("x16");
        }

        private IEnumerator Run()
        {
            stage = "menu";
            yield return WaitMainMenu();
            ProbeJson.WriteFile(Path.Combine(runDir, "identity.json"), BuildIdentity());
            object auditStart = BuildFeatureAudit();
            bool initialProfiler = PerformanceMonitor.CpuProfilerOn;
            bool initialWatch = GetWatchEnabled();
            if (cfg.Mode == "M0" || cfg.Mode == "FIX") SetProfilerState(false);
            else if (cfg.DisableNativeCounters)
            {
                nativeCounterFrequency = PerformanceCounter.Frequency;
                SetProfilerState(false);
                nativeCountersEnabled = false;
            }
            else
            {
                nativeCounterFrequency = PerformanceCounter.Frequency;
                SetProfilerState(true);
                nativeCountersEnabled = true;
            }
            Record("cpuProfiler", new { initial = initialProfiler, initialWatch, requestedMode = cfg.Mode,
                afterCpuProfilerOn = PerformanceMonitor.CpuProfilerOn, afterWatchEnabled = GetWatchEnabled(),
                nativeCounterFrequency = cfg.Mode == "M0" ? 0 : PerformanceCounter.Frequency });
            CheckStartIdentity();
            Record("workers.menu", CaptureWorkers());
            string check = cfg.Mode == "FIX" ? File.ReadLines(Path.Combine(runDir, "fixture-spec.ini")).FirstOrDefault() : "";
            if (cfg.Mode == "FIX" && cfg.Scenario == "Archive") PrepareArchive(check);
            if (check == "acceptance=workers") InstallWorkerDiagnostic();
            if (cfg.DiagnosticSmeltConflict && (check == "acceptance=power-call" || check == "acceptance=power-consumer"))
                InstallPowerConflict(check == "acceptance=power-consumer");
            else if (cfg.DiagnosticSmeltConflict)
            {
                MethodInfo smelt = AccessTools.DeclaredMethod(typeof(GameLogic), "_assembler_parallel",
                    new[] { typeof(int), typeof(int), typeof(int), typeof(int) });
                if (smelt == null) throw new MissingMethodException("GameLogic._assembler_parallel");
                diagnosticConflictHarmony = new Harmony("local.perf115.diagnostic.smeltconflict");
                diagnosticConflictHarmony.Patch(smelt, new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(DiagnosticNoopPrefix)));
                Record("diagnosticSmeltConflict", new { owner = "local.perf115.diagnostic.smeltconflict", method = "GameLogic::_assembler_parallel" });
            }
            Record("featureAuditStart", auditStart);

            if (cfg.Mode == "M1" || cfg.Mode == "M2") InstallTimingPatchesAndLogicHook();
            else if (cfg.Mode == "M0" && (cfg.ExpectColdLoad || cfg.FeedMode != "none" || cfg.PrimeFeed || cfg.CheckPlan != "none")) InstallLogicHookOnly();
            Persist();

            stage = "load";
            if (cfg.Mode == "FIX" && cfg.Scenario == "New")
            {
                bool period = check == "acceptance=period4645";
                if (check != "acceptance=single" && check != "acceptance=central" && !period)
                    throw new InvalidDataException("Explicit new-world case required");
                stage = "new";
                yield return StartFromPreview(check == "acceptance=central" ? 4 : 1, period);
                stage = "complete";
                yield return new WaitForEndOfFrame();
                yield break;
            }
            yield return LoadSlotAndMeasure();
            featureAuditWorld = BuildFeatureAudit();
            Record("featureAuditWorld", featureAuditWorld);
            CheckWorldAudit();
            worldSummary = BuildWorldSummary();
            Record("world", worldSummary);
            Record("readyTick", readyTick);
            if (cfg.Scenario == "S2") CheckS2ReadyState();
            if (cfg.InspectAtReady) WriteInspect();
            if (cfg.Mode == "FIX")
            {
                yield return RunFixtureMode();
                stage = "complete";
                yield return new WaitForEndOfFrame();
                yield break;
            }
            ConfigureFeedSchedule();
            if (cfg.PrimeFeed && cfg.FeedMode != "none")
            {
                FeedControlled(readyTick, "prime", "all", true);
            }
            Persist();

            stage = "camera";
            yield return ApplyCamera();

            stage = "warmup";
            feedPhaseLabel = "warmup";
            TryRecord("workers.boundary.warmupStart", CaptureWorkerBoundary());
            double warmupStart = Now;
            double warmupDeadline = warmupStart + cfg.WarmupSeconds;
            while (Now < warmupDeadline) yield return null;
            Record("warmupSecondsActual", Now - warmupStart);

            stage = "windows";
            string[] names = string.IsNullOrEmpty(cfg.WindowNames)
                ? Enumerable.Range(0, cfg.WindowCount).Select(i => "window" + i).ToArray()
                : cfg.WindowNames.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (names.Length != cfg.WindowCount) throw new InvalidDataException("windowNames count mismatch");
            for (int i = 0; i < names.Length; i++)
            {
                feedPhaseLabel = names[i];
                yield return RunWindow(names[i], cfg.WindowSeconds);
                Persist();
            }

            if (cfg.ExtraObservationSeconds > 0)
            {
                stage = "long-observation";
                feedPhaseLabel = "long";
                yield return RunWindow("long" + cfg.ExtraObservationSeconds.ToString("0", CultureInfo.InvariantCulture),
                    cfg.ExtraObservationSeconds);
                Persist();
            }

            feedPhaseLabel = "outside";
            if (cfg.SaveAndFingerprint)
            {
                stage = "save";
                feedPhaseLabel = "outside";
                yield return SaveAndFingerprint();
                Persist();
            }
            if (cfg.ExpectColdLoad)
            {
                stage = "cold-load-check";
                feedPhaseLabel = "outside";
                yield return VerifyColdLoad();
                Persist();
            }
            if (cfg.Mode == "M2")
            {
                if (cfg.CheckPlan != "none") Check(m2CheckpointScanCount > 0, "M2 planned checkpoints produced", m2CheckpointScanCount.ToString());
                WriteCheckpointFiles();
            }
            if (cfg.Mode == "M2")
            {
                List<int> cpIds = new List<int>();
                if (cfg.Scenario == "S2") cpIds.AddRange(S2Planets);
                else if (GameMain.data != null && GameMain.data.factories != null)
                    for (int fi = 0; fi < GameMain.data.factoryCount; fi++)
                    {
                        PlanetFactory ff = GameMain.data.factories[fi];
                        if (ff != null && ff.planet != null) cpIds.Add(ff.planet.id);
                    }
                if (cpIds.Count > 0) Record("expectedCheckpointPlanetIds", cpIds.ToArray());
            }
            FeatureStateSnapshot("afterFinalize");
            stage = "complete";
            yield return new WaitForEndOfFrame();
        }

        private IEnumerator RunFixtureMode()
        {
            string specPath = Path.Combine(runDir, "fixture-spec.ini");
            if (!File.Exists(specPath)) throw new FileNotFoundException("fixture-spec.ini missing");
            string directive = File.ReadLines(specPath).FirstOrDefault();
            if (directive != null && directive.StartsWith("acceptance=", StringComparison.Ordinal))
            {
                yield return RunAcceptance(directive.Substring("acceptance=".Length).Split('|'));
                yield break;
            }
            List<Dictionary<string, object>> pasteRecords = new List<Dictionary<string, object>>();
            List<Dictionary<string, object>> actions = new List<Dictionary<string, object>>();
            Dictionary<string, int> boxMap = new Dictionary<string, int>();
            Dictionary<string, Tuple<PlanetFactory, int>> stationMap = new Dictionary<string, Tuple<PlanetFactory, int>>();
            List<int> newStars = new List<int>();
            try
            {
                int[] probeIds = { 2101, 2102, 2103, 2104, 2302, 2304, 2003, 2013, 2201, 2210, 2204 };
                List<object> prefabs = new List<object>();
                foreach (int id in probeIds)
                {
                    ItemProto it = LDB.items.Select(id);
                    PrefabDesc pd = it?.prefabDesc;
                    if (pd == null) continue;
                    prefabs.Add(new
                    {
                        id, it.ModelIndex, pd.modelIndex, pd.isStorage, pd.storageCol, pd.storageRow,
                        box = new { x = pd.blueprintBoxSize.x, y = pd.blueprintBoxSize.y },
                        pd.isInserter, pd.inserterSTT, pd.inserterDelay, pd.isBelt, pd.beltSpeed,
                        pd.isAssembler, pd.assemblerSpeed, pd.powerCoverRadius, pd.isPowerNode, pd.isPowerGen,
                        pd.genEnergyPerTick, pd.useFuelPerTick, pd.stationMaxShipCount, pd.stationMaxDroneCount,
                        portPoses = pd.portPoses == null ? null : pd.portPoses.Select(q => new { x = q.position.x, y = q.position.y, z = q.position.z }).ToArray(),
                        slotPoses = pd.slotPoses == null ? null : pd.slotPoses.Select(q => new { x = q.position.x, y = q.position.y, z = q.position.z, rx = q.rotation.x, ry = q.rotation.y, rz = q.rotation.z, rw = q.rotation.w }).ToArray()
                    });
                }
                ProbeJson.WriteFile(Path.Combine(runDir, "prefabs.json"), prefabs);
            }
            catch (Exception e) { Record("prefabDumpError", e.GetType().Name + ": " + e.Message); }
            int fuelCount = 40;
            foreach (string raw in File.ReadAllLines(specPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) throw new InvalidDataException("bad fixture line " + line);
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                if (key == "fuelCount") fuelCount = int.Parse(val, CultureInfo.InvariantCulture);
                else if (key == "planetId")
                {
                    int requiredPlanet = int.Parse(val, CultureInfo.InvariantCulture);
                    Check(GameMain.localPlanet != null && GameMain.localPlanet.id == requiredPlanet,
                        "fixture planet " + requiredPlanet, GameMain.localPlanet != null ? GameMain.localPlanet.id.ToString() : "null");
                }
                else if (key == "paste")
                {
                    string[] parts = val.Split('|');
                    string file = parts[0];
                    float lon = float.Parse(parts[1], CultureInfo.InvariantCulture);
                    float lat = parts.Length > 2 ? float.Parse(parts[2], CultureInfo.InvariantCulture) : 0f;
                    string full = Path.IsPathRooted(file) ? file : Path.Combine(runDir, file);
                    if (!File.Exists(full)) throw new FileNotFoundException("blueprint missing " + full);
                    Dictionary<string, object> rec = null;
                    yield return PasteBlueprint(full, lon, lat, r => rec = r);
                    pasteRecords.Add(rec);
                    if (rec.ContainsKey("storageBoxes"))
                    {
                        int[] boxes = (int[])rec["storageBoxes"];
                        int pidx = pasteRecords.Count - 1;
                        if (boxes.Length >= 2) { boxMap["p" + pidx + "in"] = boxes[0]; boxMap["p" + pidx + "out"] = boxes[1]; }
                    }
                    if (rec.ContainsKey("stars"))
                    {
                        foreach (int sid in (int[])rec["stars"]) newStars.Add(sid);
                    }
                    if (rec.ContainsKey("stationIds"))
                    {
                        int[] sids = (int[])rec["stationIds"];
                        int pidx = pasteRecords.Count - 1;
                        if (sids.Length > 0)
                        {
                            stationMap["p" + pidx] = Tuple.Create(GameMain.localPlanet.factory, sids[0]);
                            boxMap["p" + pidx + "station"] = sids[0];
                            actions.Add(new Dictionary<string, object> { { "action", "stationPasted" }, { "name", "p" + pidx }, { "stationId", sids[0] }, { "planet", GameMain.localPlanet.id } });
                        }
                    }
                    actions.Add(rec);
                    Record("fixturePastes", pasteRecords);
                    yield return null;
                }
                else if (key == "fuel")
                {
                    int stars = 0; int fueled = 0; int rod = 1803;
                    PlanetFactory f = GameMain.localPlanet.factory;
                    foreach (int ei in newStars)
                    {
                        if (ei <= 0 || ei >= f.entityPool.Length) continue;
                        EntityData e = f.entityPool[ei];
                        if (e.id != ei || e.protoId != 2210) continue;
                        if (e.powerGenId <= 0) continue;
                        stars++;
                        f.powerSystem.genPool[e.powerGenId].SetNewFuel(rod, (short)fuelCount, 0);
                        fueled++;
                    }
                    actions.Add(new Dictionary<string, object> { { "action", "fuel" }, { "stars", stars }, { "fueled", fueled }, { "rod", rod }, { "count", fuelCount } });
                    Record("fixtureActions", actions);
                    yield return null;
                }
                else if (key == "fillBoxes")
                {
                    // fillBoxes=itemId:amount,itemId:amount ; fills westernmost input boxes; outputs empty
                    // handled below with explicit syntax: fillBox=<east|west>|<slot>|<itemId>|<count>
                }
                else if (key == "fillBox")
                {
                    string[] parts = val.Split('|');
                    // fillBox=<select:firstNth|planetary first?>|<itemId>|<count>
                    string selector = parts[0];
                    int itemId = int.Parse(parts[1], CultureInfo.InvariantCulture);
                    int count = int.Parse(parts[2], CultureInfo.InvariantCulture);
                    PlanetFactory f = GameMain.localPlanet.factory;
                    List<EntityData> boxes = new List<EntityData>();
                    for (int i = 1; i < f.entityCursor; i++) { EntityData e = f.entityPool[i]; if (e.id == i && e.protoId == 2101) boxes.Add(e); }
                    // order by entity id for determinism; selector "box<k>" picks k-th newly created? use list sorted by id; supports box0, box1, ...
                    EntityData be;
                    if (boxMap.ContainsKey(selector))
                    {
                        int eid = boxMap[selector];
                        be = f.entityPool[eid];
                    }
                    else
                    {
                        int index = selector.StartsWith("box") ? int.Parse(selector.Substring(3), CultureInfo.InvariantCulture) : 0;
                        if (index < 0 || index >= boxes.Count) throw new InvalidOperationException("box index out of range " + selector + " count=" + boxes.Count);
                        be = boxes[index];
                    }
                    int remain = 0;
                    int added = f.factoryStorage.storagePool[be.storageId].AddItem(itemId, count, 0, out remain, false);
                    actions.Add(new Dictionary<string, object> { { "action", "fillBox" }, { "selector", selector }, { "entityId", be.id }, { "itemId", itemId }, { "requested", count }, { "added", added }, { "remain", remain } });
                    Record("fixtureActions", actions);
                    yield return null;
                }
                else if (key == "configureStation")
                {
                    Dictionary<string, object> rec = ConfigureStationAction(val, stationMap);
                    actions.Add(rec);
                    Record("fixtureActions", actions);
                    yield return null;
                }
                else if (key == "stationSnapshot")
                {
                    Dictionary<string, object> rec = StationSnapshotAction(val, stationMap);
                    actions.Add(rec);
                    Record("fixtureActions", actions);
                }
                else if (key == "powerDebug")
                {
                    List<object> ents = new List<object>();
                    PlanetFactory f = GameMain.localPlanet.factory;
                    for (int i = 1; i < f.entityCursor; i++)
                    {
                        EntityData e = f.entityPool[i];
                        if (e.id != i) continue;
                        if (e.protoId != 2104 && e.protoId != 2201 && e.protoId != 2210) continue;
                        string info = "eid=" + i + " proto=" + e.protoId + " pos=" + e.pos + " node=" + e.powerNodeId + " gen=" + e.powerGenId + " con=" + e.powerConId + " station=" + e.stationId;
                        try { if (e.powerNodeId > 0) { var nd = f.powerSystem.nodePool[e.powerNodeId]; info += " nodeNet=" + nd.networkId; } } catch { }
                        try { if (e.powerGenId > 0) { var gn = f.powerSystem.genPool[e.powerGenId]; info += " genNet=" + gn.networkId + " genCap=" + gn.genEnergyPerTick + " fuel=" + gn.fuelCount + " curFuel=" + gn.curFuelId; } } catch { }
                        try { if (e.powerConId > 0) { var pc = f.powerSystem.consumerPool[e.powerConId]; info += " conNet=" + pc.networkId + " req=" + pc.requiredEnergy + " plug=" + pc.plugPos; } } catch { }
                        ents.Add(info);
                    }
                    foreach (var kv in stationMap)
                    {
                        var st = kv.Value.Item1.transport.stationPool[kv.Value.Item2];
                        string info = "stationRef " + kv.Key + " planet=" + kv.Value.Item1.planet.id + " sid=" + st.id + " eid=" + st.entityId + " pc=" + st.pcId + " energy=" + st.energy;
                        if (st.pcId > 0 && kv.Value.Item1.powerSystem != null && st.pcId < kv.Value.Item1.powerSystem.consumerPool.Length)
                        {
                            var pc = kv.Value.Item1.powerSystem.consumerPool[st.pcId];
                            info += " net=" + pc.networkId + " plug=" + pc.plugPos + " req=" + pc.requiredEnergy;
                        }
                        ents.Add(info);
                    }
                    actions.Add(new Dictionary<string, object> { { "action", "powerDebug" }, { "entities", ents } });
                    Record("fixtureActions", actions);
                }
                else if (key == "saveSlot")
                {
                    string slot = val;
                    bool ok = GameSave.SaveCurrentGame(slot);
                    string main = GameSave.SavePath(slot);
                    string side = SaveMetadataStore.SidecarPath(main);
                    actions.Add(new Dictionary<string, object>
                    {
                        { "action", "save" }, { "slot", slot }, { "success", ok }, { "mainSha256", File.Exists(main) ? HashFile(main) : null },
                        { "sidecarSha256", File.Exists(side) ? HashFile(side) : null }, { "mainBytes", File.Exists(main) ? new FileInfo(main).Length : -1 },
                        { "tick", GameMain.gameTick }
                    });
                    Record("fixtureActions", actions);
                    yield return null;
                }
                else if (key == "sleepFrames")
                {
                    int n = int.Parse(val, CultureInfo.InvariantCulture);
                    for (int i = 0; i < n; i++) yield return null;
                }
                else if (key == "travelToPlanet")
                {
                    int targetId = int.Parse(val, CultureInfo.InvariantCulture);
                    PlanetData target = GameMain.galaxy.PlanetById(targetId);
                    if (target == null) throw new InvalidOperationException("missing travel target " + targetId);
                    var sail = GameMain.mainPlayer.controller.actionSail;
                    sail.StartFastTravelToPlanet(target);
                    double deadline = Now + 180;
                    while (GameMain.localPlanet != target || !target.factoryLoaded || sail.fastTravelling)
                    {
                        if (Now > deadline) throw new TimeoutException("fixture travel " + targetId);
                        yield return null;
                    }
                    for (int i = 0; i < 10; i++) yield return null;
                    actions.Add(new Dictionary<string, object> { { "action", "travel" }, { "planetId", target.id }, { "entities", target.factory.entityCount } });
                    Record("fixtureActions", actions);
                }
                else
                {
                    throw new InvalidDataException("unknown fixture key " + key);
                }
            }
            Persist();
        }

        private static Dictionary<string, object> ConfigureStationAction(string val, Dictionary<string, Tuple<PlanetFactory, int>> stationMap)
        {
            string[] parts = val.Split('|');
            string name = parts[0];
            if (!stationMap.ContainsKey(name)) throw new InvalidOperationException("unknown station " + name);
            Tuple<PlanetFactory, int> refs = stationMap[name];
            PlanetFactory f = refs.Item1; int sid = refs.Item2;
            if (sid <= 0 || sid >= f.transport.stationPool.Length || f.transport.stationPool[sid] == null || f.transport.stationPool[sid].id != sid)
                throw new InvalidOperationException("station component missing " + name + " id=" + sid);
            int itemId = int.Parse(parts[1], CultureInfo.InvariantCulture);
            int slot = int.Parse(parts[2], CultureInfo.InvariantCulture);
            int count = int.Parse(parts[3], CultureInfo.InvariantCulture);
            int maxCount = int.Parse(parts[4], CultureInfo.InvariantCulture);
            ELogisticStorage localLogic = (ELogisticStorage)Enum.Parse(typeof(ELogisticStorage), parts[5]);
            ELogisticStorage remoteLogic = (ELogisticStorage)Enum.Parse(typeof(ELogisticStorage), parts[6]);
            int ships = parts.Length > 7 ? int.Parse(parts[7], CultureInfo.InvariantCulture) : 0;
            int warpers = parts.Length > 8 ? int.Parse(parts[8], CultureInfo.InvariantCulture) : 0;
            f.transport.SetStationStorage(sid, slot, itemId, maxCount, localLogic, remoteLogic, GameMain.mainPlayer);
            int added = 0;
            if (count > 0) added = f.transport.stationPool[sid].AddItem(itemId, count, 0);
            if (ships > 0)
            {
                StationComponent copy = f.transport.stationPool[sid];
                copy.idleShipCount = ships;
                for (int si = 0; si < ships && si < 64; si++) copy.AddIdleShip(si);
                copy.deliveryShips = Math.Max(copy.deliveryShips, ships);
                f.transport.stationPool[sid] = copy;
            }
            if (warpers > 0)
            {
                StationComponent copy = f.transport.stationPool[sid];
                copy.warperCount = warpers;
                copy.warperMaxCount = Math.Max(copy.warperMaxCount, warpers);
                f.transport.stationPool[sid] = copy;
            }
            f.transport.RefreshStationTraffic(sid);
            StationComponent st = f.transport.stationPool[sid];
            return new Dictionary<string, object>
            {
                { "action", "configureStation" }, { "name", name }, { "stationId", sid }, { "itemId", itemId }, { "slot", slot },
                { "requested", count }, { "added", added }, { "maxCount", maxCount }, { "localLogic", localLogic.ToString() }, { "remoteLogic", remoteLogic.ToString() },
                { "ships", ships }, { "warpers", warpers }, { "energy", st.energy }, { "energyMax", st.energyMax }, { "idleShipCount", st.idleShipCount }, { "workShipCount", st.workShipCount },
                { "workShipDatasLength", st.workShipDatas == null ? -1 : st.workShipDatas.Length }, { "storageLength", st.storage == null ? -1 : st.storage.Length }
            };
        }

        private static Dictionary<string, object> StationSnapshotAction(string name, Dictionary<string, Tuple<PlanetFactory, int>> stationMap)
        {
            if (!stationMap.ContainsKey(name)) throw new InvalidOperationException("unknown station " + name);
            Tuple<PlanetFactory, int> refs = stationMap[name];
            StationComponent st = refs.Item1.transport.stationPool[refs.Item2];
            List<object> stor = new List<object>();
            if (st.storage != null) for (int si = 0; si < st.storage.Length; si++)
            {
                if (st.storage[si].itemId > 0 || st.storage[si].count > 0)
                    stor.Add(new { slot = si, itemId = st.storage[si].itemId, count = st.storage[si].count, max = st.storage[si].max, localLogic = st.storage[si].localLogic.ToString(), remoteLogic = st.storage[si].remoteLogic.ToString() });
            }
            int networkId = -1; long required = -1; float px = 0, py = 0, pz = 0;
            try
            {
                if (st.pcId > 0 && st.pcId < refs.Item1.powerSystem.consumerPool.Length)
                {
                    PowerConsumerComponent pc = refs.Item1.powerSystem.consumerPool[st.pcId];
                    networkId = pc.networkId; required = pc.requiredEnergy; px = pc.plugPos.x; py = pc.plugPos.y; pz = pc.plugPos.z;
                }
            }
            catch { }
            return new Dictionary<string, object>
            {
                { "action", "stationSnapshot" }, { "name", name }, { "stationId", refs.Item2 }, { "energy", st.energy }, { "energyMax", st.energyMax }, { "energyPerTick", st.energyPerTick },
                { "idleShipCount", st.idleShipCount }, { "workShipCount", st.workShipCount }, { "warperCount", st.warperCount }, { "storage", stor }, { "tick", GameMain.gameTick },
                { "pcId", st.pcId }, { "networkId", networkId }, { "requiredEnergy", required }, { "plugPos", new { x = px, y = py, z = pz } }
            };
        }

        private IEnumerator PasteBlueprint(string blueprintPath, float longitudeDeg, float latitudeDeg, Action<Dictionary<string, object>> onDone)
        {
            PlanetData p = GameMain.localPlanet;
            Player player = GameMain.mainPlayer;
            PlanetFactory f = p?.factory;
            Check(GameMain.isRunning && p != null && p.factoryLoaded && p.realRadius == 1000 && p.aux.mainGrid.segment == 500 && f != null, "fixture 5x planet ready");
            BlueprintData bp = BlueprintData.CreateFromFile(blueprintPath);
            if (bp == null || !bp.isValid) throw new InvalidDataException("invalid blueprint " + blueprintPath);
            Dictionary<int, int> items = new Dictionary<int, int>();
            foreach (BlueprintBuilding b in bp.buildings) { int c; items.TryGetValue(b.itemId, out c); items[b.itemId] = c + 1; }
            List<object> supplied = new List<object>();
            if (GameMain.history.blueprintLimit < bp.buildings.Length) GameMain.history.UnlockTechFunction(28, bp.buildings.Length, 1);
            if (player.package.size < 600) player.package.SetSize(600);
            foreach (KeyValuePair<int, int> it in items.OrderBy(k => k.Key))
            {
                int have = player.package.GetItemCount(it.Key);
                int missing = it.Value - have;
                if (missing > 0)
                {
                    int added = player.TryAddItemToPackage(it.Key, missing, 0, false);
                    supplied.Add(new { itemId = it.Key, requested = missing, added });
                    if (added != missing) throw new InvalidOperationException("could not supply blueprint item " + it.Key + " added=" + added + " need=" + missing);
                }
            }
            var act = player.controller.actionBuild;
            act.Close();
            player.controller.OpenBlueprintPasteMode(bp, "", false);
            var paste = act.blueprintPasteTool;
            double limit = Now + 10;
            while (!paste.active || paste.planet != p)
            {
                if (Now > limit) throw new TimeoutException("paste tool inactive");
                yield return null;
            }
            Vector3 dir = BlueprintUtils.GetDir(longitudeDeg * Mathf.Deg2Rad, latitudeDeg * Mathf.Deg2Rad) * p.realRadius;
            Vector3 target = p.aux.Snap(dir, true);
            HashSet<int> beforeIds = new HashSet<int>();
            for (int bi = 1; bi < f.entityCursor; bi++) if (f.entityPool[bi].id == bi && f.entityPool[bi].protoId > 0) beforeIds.Add(bi);
            HashSet<int> beforePrebuildIds = new HashSet<int>();
            for (int pi = 1; pi < f.prebuildCursor; pi++) if (f.prebuildPool[pi].id == pi && f.prebuildPool[pi].protoId > 0) beforePrebuildIds.Add(pi);
            int before = f.entityCursor;
            int countBefore = f.entityCount;
            bool ok = false;
            string errors = "";
            int buildingCount = bp.buildings.Length;
            int[] prebuildIds = new int[0];
            int buildFinallyCalls = 0, buildFinallySkipped = 0;
            string objIdSample = "";
            try
            {
                paste.yaw = 0;
                paste.cursorTarget = paste.castGroundPos = paste.castGroundPosSnapped = target;
                paste.cursorValid = paste.castGround = paste.castTerrain = true;
                paste.dotsSnapped[0] = BlueprintUtils.RecalculateCursorPos(target, 0, bp, paste.anchorType, paste.segment);
                paste.dotsCursor = 1;
                BlueprintUtils.SnapTropic(act, bp, paste.dotsSnapped, 1, 0, paste.segment);
                paste.GenerateBlueprintGratBoxes();
                bool prestage = paste.CheckBuildConditionsPrestage();
                string preErrors = paste._tmp_error_types == null ? "" : string.Join(",", paste._tmp_error_types.Select(x => x.ToString()));
                paste.DeterminePreviewsPrestage(true);
                player.controller.cmd.stage = 1;
                paste.ActiveColliders(act.model);
                try { Physics.SyncTransforms(); ok = paste.CheckBuildConditions(); }
                finally { paste.DeactiveColliders(act.model); }
                var checks = paste.bpPool.Take(paste.bpCursor).Where(v => v != null && v.bpgpuiModelId > 0).ToArray();
                errors = string.Join(",", checks.Where(v => v.condition != EBuildCondition.Ok)
                    .GroupBy(v => v.item.ID + ":" + v.condition).Select(g => g.Key + "=" + g.Count()).Take(12));
                string badSample = string.Join(" | ", checks.Select((v, idx) => new { v, idx }).Where(x => x.v.condition != EBuildCondition.Ok).Take(6)
                    .Select(x => "#" + x.idx + " item=" + x.v.item.ID + " cond=" + x.v.condition + " lpos=" + x.v.lpos + " lrot=" + x.v.lrot));
                int invalid = checks.Count(v => v.condition != EBuildCondition.Ok);
                if (!prestage || !ok || checks.Length != buildingCount || invalid != 0)
                {
                    onDone(new Dictionary<string, object>
                    {
                        { "action", "paste" }, { "blueprint", Path.GetFileName(blueprintPath) }, { "longitudeDeg", longitudeDeg }, { "latitudeDeg", latitudeDeg },
                        { "accepted", false }, { "prestage", prestage }, { "preErrors", preErrors }, { "ok", ok }, { "checks", checks.Length },
                        { "buildingCount", buildingCount }, { "invalid", invalid }, { "errors", errors }, { "supplied", supplied }
                    });
                    act.Close();
                    throw new InvalidOperationException("blueprint build check failed: " + errors + " pre=" + prestage + " ok=" + ok + " checks=" + checks.Length + "/" + buildingCount + " sample=" + badSample);
                }
                int beforeAll = f.prebuildCount + f.entityCount;
                paste.MoveToNextStage();
                List<int> newPrebuilds = new List<int>();
                for (int pi = 1; pi < f.prebuildCursor; pi++)
                    if (f.prebuildPool[pi].id == pi && f.prebuildPool[pi].protoId > 0 && !beforePrebuildIds.Contains(pi)) newPrebuilds.Add(pi);
                prebuildIds = newPrebuilds.ToArray();
                objIdSample = string.Join(",", prebuildIds.Take(6));
                if (f.prebuildCount + f.entityCount - beforeAll != checks.Length || prebuildIds.Length != checks.Length)
                    throw new InvalidOperationException("submit count mismatch delta=" + (f.prebuildCount + f.entityCount - beforeAll) + " prebuilds=" + prebuildIds.Length + " vs " + checks.Length);
                foreach (int i in prebuildIds)
                {
                    if (f.prebuildPool[i].id == i) { buildFinallyCalls++; f.BuildFinally(player, i); }
                    else buildFinallySkipped++;
                }
            }
            finally { act.Close(); }
            yield return null;
            double timeout = Now + 30;
            while (f.entityCount < countBefore + buildingCount && Now < timeout) yield return null;
            for (int settle = 0; settle < 5; settle++) yield return null;
            EntityData[] created = f.entityPool.Where((e, idx) => idx >= 1 && idx < f.entityCursor && e.id == idx && e.protoId > 0 && !beforeIds.Contains(e.id)).ToArray();
            if (created.Length != buildingCount)
                throw new InvalidOperationException("created count mismatch " + created.Length + " vs " + buildingCount + " entityDelta=" + (f.entityCount - countBefore) +
                    " prebuildIds=" + prebuildIds.Length + " calls=" + buildFinallyCalls + " skipped=" + buildFinallySkipped + " cursor=" + f.prebuildCursor + " objIds=" + objIdSample);
            foreach (EntityData ce in created) beforeIds.Add(ce.id); // keep unused warning away
            Dictionary<int, int> protoCounts = new Dictionary<int, int>();
            foreach (EntityData e in created) { int c; protoCounts.TryGetValue(e.protoId, out c); protoCounts[e.protoId] = c + 1; }
            int sorters = created.Count(e => e.inserterId > 0);
            int connected = 0;
            foreach (EntityData e in created)
            {
                if (e.inserterId <= 0) continue;
                InserterComponent ins = f.factorySystem.inserterPool[e.inserterId];
                if (ins.pickTarget > 0 && ins.insertTarget > 0) connected++;
            }
            var rec = new Dictionary<string, object>
            {
                { "action", "paste" }, { "blueprint", Path.GetFileName(blueprintPath) }, { "blueprintSha256", HashFile(blueprintPath) },
                { "longitudeDeg", longitudeDeg }, { "latitudeDeg", latitudeDeg }, { "accepted", true },
                { "buildingCount", buildingCount }, { "created", created.Length }, { "entityDelta", f.entityCount - countBefore },
                { "sorters", sorters }, { "sortersConnected", connected },
                { "protoCounts", protoCounts.OrderBy(k => k.Key).Select(k => k.Key + ":" + k.Value).ToArray() },
                { "storageBoxes", created.Where(e => e.protoId == 2101).OrderBy(e => e.id).Select(e => e.id).ToArray() },
                { "stars", created.Where(e => e.protoId == 2210).OrderBy(e => e.id).Select(e => e.id).ToArray() },
                { "stationIds", created.Where(e => e.protoId == 2104 && e.stationId > 0).OrderBy(e => e.id).Select(e => e.stationId).ToArray() },
                { "supplied", supplied },
                { "position", new { x = target.x, y = target.y, z = target.z } },
                { "newEntityFirst", before }, { "newEntityLast", created.Length > 0 ? created.Max(e => e.id) : before }
            };
            Record("fixturePastes", new List<object>());
            onDone(rec);
            Logger.LogInfo("TW_PERF_FIXTURE_PASTED " + Path.GetFileName(blueprintPath) + " created=" + created.Length + " connected=" + connected);
        }

        private void InstallTimingPatchesAndLogicHook()
        {
            if (probeHarmony != null) throw new InvalidOperationException("Already patched");
            probeHarmony = new Harmony(ProbeOwner);
            MethodInfo logic = AccessTools.DeclaredMethod(typeof(GameLogic), "LogicFrame", Type.EmptyTypes);
            if (logic == null) throw new MissingMethodException("GameLogic.LogicFrame");
            probeHarmony.Patch(logic, new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(LogicPrefix)),
                new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(LogicPostfix)));
            nativeCounterFrequency = PerformanceCounter.Frequency;
            HookTimed(typeof(GameSave), "LoadCurrentGame", new[] { typeof(string) });
            HookTimed(typeof(GameData), "Import", new[] { typeof(BinaryReader) });
            HookTimed(typeof(PlanetFactory), "Import", new[] { typeof(int), typeof(GameData), typeof(Stream), typeof(BinaryReader) });
            HookTimed(typeof(GameSave), "SaveCurrentGame", new[] { typeof(string) });
            HookTimed(typeof(GameData), "Export", new[] { typeof(BinaryWriter) });
            HookTimed(typeof(PlanetFactory), "Export", new[] { typeof(Stream), typeof(BinaryWriter) });
            HookTimed(typeof(SaveMetadataStore), "HashFile", new[] { typeof(string) });
            HookTimed(typeof(SaveMetadataStore), "Load", new[] { typeof(string), typeof(string) });
            loadTimingPatched = true;
            nativeCountersEnabled = true;
        }

        private void InstallLogicHookOnly()
        {
            if (probeHarmony != null) throw new InvalidOperationException("Already patched");
            probeHarmony = new Harmony(ProbeOwner);
            MethodInfo logic = AccessTools.DeclaredMethod(typeof(GameLogic), "LogicFrame", Type.EmptyTypes);
            if (logic == null) throw new MissingMethodException("GameLogic.LogicFrame");
            probeHarmony.Patch(logic, new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(LogicPrefix)),
                new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(LogicPostfix)));
        }

        private void HookTimed(Type type, string name, Type[] args)
        {
            MethodInfo m = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance, null, args, null);
            if (m == null) throw new MissingMethodException(type.FullName + "." + name);
            lock (TimedMethods) TimedMethods[m] = new MethodCounter();
            probeHarmony.Patch(m, new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(TimedPrefix)),
                new HarmonyMethod(typeof(PerformanceProbePlugin), nameof(TimedPostfix)));
        }

        private static void TimedPrefix(MethodBase __originalMethod, out long __state)
        {
            __state = 0;
            try
            {
                lock (TimedMethods)
                {
                    MethodCounter c;
                    if (TimedMethods.TryGetValue(__originalMethod, out c) && c.Active) __state = SW.GetTimestamp();
                }
            }
            catch { }
        }

        private static void TimedPostfix(MethodBase __originalMethod, long __state)
        {
            if (__state == 0) return;
            long delta = SW.GetTimestamp() - __state;
            try
            {
                lock (TimedMethods)
                {
                    MethodCounter c;
                    if (TimedMethods.TryGetValue(__originalMethod, out c))
                    {
                        c.Count++;
                        c.Ticks += delta;
                        TimedMethods[__originalMethod] = c;
                    }
                }
            }
            catch { }
        }

        private void SetTimingActive(bool active)
        {
            if (!loadTimingPatched) return;
            lock (TimedMethods)
            {
                foreach (MethodBase key in TimedMethods.Keys.ToList())
                {
                    MethodCounter c = TimedMethods[key];
                    c.Active = active;
                    TimedMethods[key] = c;
                }
            }
        }

        private void ResetTimingCounters()
        {
            if (!loadTimingPatched) return;
            lock (TimedMethods)
            {
                foreach (MethodBase key in TimedMethods.Keys.ToList()) TimedMethods[key] = new MethodCounter { Active = false };
            }
        }

        private object SnapshotTimingCounters()
        {
            if (!loadTimingPatched) return null;
            Dictionary<string, object> result = new Dictionary<string, object>();
            lock (TimedMethods)
            {
                foreach (KeyValuePair<MethodBase, MethodCounter> kv in TimedMethods)
                    result[kv.Key.DeclaringType.Name + "." + kv.Key.Name] = new { n = kv.Value.Count, ms = MsFromTicks(kv.Value.Ticks) };
            }
            return result;
        }

        private IEnumerator WaitMainMenu()
        {
            bool choseLanguage = false;
            double start = Now;
            while (true)
            {
                if (Now - start > 180) throw new TimeoutException("main menu");
                if (UIMessageBox.activeCount > 0)
                {
                    foreach (UIMessageBox box in UnityEngine.Object.FindObjectsOfType<UIMessageBox>())
                    {
                        if (box.m_TitleText != null && box.m_TitleText.text.Contains("Titan Worlds")) box.OnButton1Click();
                    }
                }
                var splash = UIRoot.instance?.launchSplash;
                if (!choseLanguage && splash != null && splash.languageSelectGroup != null &&
                    splash.languageSelectGroup.gameObject.activeInHierarchy && splash.languageSelectGroup.alpha > 0.05f)
                {
                    splash.SelectLanguageZHCN();
                    choseLanguage = true;
                }
                bool ready = UIRoot.instance != null && SteamManager.Initialized && VFPreload.done && VFPreload.dbDone &&
                             UIRoot.instance.galaxySelect != null && UIRoot.instance.galaxySelect.inited &&
                             (UIRoot.instance.launchSplash == null || !UIRoot.instance.launchSplash.gameObject.activeInHierarchy) &&
                             GameCamera.instance != null && UIDialogGroup.Instance != null && UIMessageBox.activeCount == 0 &&
                             UIRoot.instance.uiMainMenu != null && UIRoot.instance.uiMainMenu.active;
                if (ready) break;
                yield return null;
            }
            Localization.CurrentLanguageLCID = 2052;
            Check(TitanWorldsPlugin.IsActive, "product active at menu");
            Check(TitanWorldsPlugin.GameVersionVerified, "product runtime version verified");
            Record("pluginActivation", new
            {
                active = TitanWorldsPlugin.IsActive, versionVerified = TitanWorldsPlugin.GameVersionVerified,
                exactBuild = TitanWorldsPlugin.ExactBuildMatched,
                classification = TitanWorldsPlugin.IdentityClassification.ToString(),
                installedPatches = TitanWorldsPlugin.InstalledPatchCount,
                assemblySha256 = TitanWorldsPlugin.AssemblySha256, gameVersion = TitanWorldsPlugin.GameVersion
            });
        }

        private static bool GetWatchEnabled()
        {
            try
            {
                Type t = typeof(GameLogic).Assembly.GetType("DeepProfiler");
                FieldInfo f = t?.GetField("watchEnabled", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                return f != null && (bool)f.GetValue(null);
            }
            catch { return false; }
        }

        private static void SetProfilerState(bool on)
        {
            try { PerformanceMonitor.SetCpuProfilerActive(on); } catch { }
            try
            {
                PropertyInfo p = typeof(PerformanceMonitor).GetProperty("CpuProfilerOn", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (p != null && p.CanWrite) p.SetValue(null, on);
            }
            catch { }
            try
            {
                Type t = typeof(GameLogic).Assembly.GetType("DeepProfiler");
                FieldInfo f = t?.GetField("watchEnabled", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (f != null) f.SetValue(null, on);
            }
            catch { }
        }

        private static string HashFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string AssemblyMetadata(string key)
        {
            try
            {
                foreach (AssemblyMetadataAttribute a in typeof(PerformanceProbePlugin).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false))
                    if (a.Key == key) return a.Value;
            }
            catch { }
            return null;
        }

        private object BuildIdentity()
        {
            Assembly product = typeof(TitanWorldsPlugin).Assembly;
            Assembly loader = typeof(BaseUnityPlugin).Assembly;
            string productPath = Path.GetFullPath(product.Location);
            string diskAssembly = Path.Combine(Paths.ManagedPath, "Assembly-CSharp.dll");
            int actualWorkers = -1;
            string tmFields = "";
            try
            {
                if (GameMain.logic != null && GameMain.logic.threadController != null &&
                    GameMain.logic.threadController.threadManager != null)
                {
                    var tm = GameMain.logic.threadController.threadManager;
                    actualWorkers = tm.enabledWorkerThreadCount;
                    foreach (FieldInfo fi in tm.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        if (fi.FieldType == typeof(int)) tmFields += fi.Name + "=" + fi.GetValue(tm) + ";";
                    }
                }
            }
            catch { }
            string sourceCommit = AssemblyMetadata("ProbeSourceCommit") ?? "";
            string sourceSha = AssemblyMetadata("ProbeSourceSha256") ?? "";
            string sdkVersion = AssemblyMetadata("ProbeSdkVersion") ?? "";
            string treeAlg = AssemblyMetadata("ProbeSourceTreeAlgorithm") ?? "";
            string buildArgs = AssemblyMetadata("ProbeBuildArguments") ?? "";
            string probeAssemblyPath = Path.GetFullPath(typeof(PerformanceProbePlugin).Assembly.Location);
            string probeAssemblySha = HashFile(probeAssemblyPath);
            object deps = new Dictionary<string, object>
            {
                { "bepInExVersion", loader.GetName().Version.ToString() },
                { "bepInExAssemblySha256", HashFile(loader.Location) },
                { "harmonyXVersion", typeof(Harmony).Assembly.GetName().Version.ToString() },
                { "harmonyXAssemblySha256", HashFile(typeof(Harmony).Assembly.Location) },
                { "gameAssemblySha256", HashFile(diskAssembly) },
                { "productSha256", HashFile(productPath) },
                { "netstandard", "2.1" }
            };
            return new
            {
                probeVersion = ProbeVersion, probeSourceRevision = sourceCommit,
                probeSourceCommit = sourceCommit,
                probeSdkVersion = sdkVersion,
                probeSourceSha256 = sourceSha,
                probeSourceTreeAlgorithm = treeAlg,
                probeBuildArguments = buildArgs,
                probeBuildConfiguration = ProbeBuildConfiguration,
                probeAssemblyPath,
                probeAssemblySha256 = probeAssemblySha,
                probeDependencies = deps,
                probeConfigFields = typeof(ProbeConfig).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Length,
                runId = cfg.RunId, pid = Process.GetCurrentProcess().Id,
                startedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                build = cfg.Build, scenario = cfg.Scenario, mode = cfg.Mode,
                productVersion = ReadProductVersion(),
                loaderAssemblyVersion = loader.GetName().Version.ToString(),
                productPath, productSha256 = HashFile(productPath),
                diskAssemblySha256 = HashFile(diskAssembly),
                productAssemblySha256 = TitanWorldsPlugin.AssemblySha256,
                productAssemblyMvid = TitanWorldsPlugin.AssemblyMvid,
                loadedGameAssemblyMvid = typeof(GameMain).Assembly.ManifestModule.ModuleVersionId.ToString(),
                gameVersion = GameConfig.gameVersion.ToFullString(), unityVersion = Application.unityVersion,
                bepInExVersion = loader.GetName().Version.ToString(),
                harmonyVersion = typeof(Harmony).Assembly.GetName().Version.ToString(),
                productIdentity = Application.companyName + "/" + Application.productName,
                documentFolder = Path.GetFullPath(GameConfig.overrideDocumentFolder),
                saveFolder = Path.GetFullPath(GameConfig.gameSaveFolder),
                screenWidth = Screen.width, screenHeight = Screen.height, fullScreen = Screen.fullScreen,
                vsync = QualitySettings.vSyncCount, targetFrameRate = Application.targetFrameRate,
                fixedDeltaTime = Time.fixedDeltaTime, maximumDeltaTime = Time.maximumDeltaTime, timeScale = Time.timeScale,
                requestedWorkers = cfg.RequestedWorkers, actualWorkersAtMenu = actualWorkers, threadManagerFieldsAtMenu = tmFields,
                actualWorkers = actualWorkers,
                cpu = SystemInfo.processorType, logicalCores = SystemInfo.processorCount,
                gpu = SystemInfo.graphicsDeviceName, graphicsMemoryMb = SystemInfo.graphicsMemorySize,
                os = SystemInfo.operatingSystem, stopwatchFrequency = SW.Frequency,
                nativeCounterFrequency = cfg.Mode == "M0" ? 0 : PerformanceCounter.Frequency,
                probeOwner = ProbeOwner, config = ConfigObject(cfg)
            };
        }

        private void CheckStartIdentity()
        {
            string productPath = Path.GetFullPath(typeof(TitanWorldsPlugin).Assembly.Location);
            string expectedPath = Path.GetFullPath(Path.Combine(Paths.PluginPath, "TitanWorlds.dll"));
            Check(string.Equals(productPath, expectedPath, StringComparison.OrdinalIgnoreCase), "loaded product path", productPath);
            string productSha = HashFile(productPath);
            Check(productSha.Equals(cfg.ExpectedProductSha, StringComparison.OrdinalIgnoreCase), "product sha256", productSha);
            string productVersion = ReadProductVersion();
            Check(productVersion == cfg.ExpectedProductVersion, "product version", productVersion);
            string gameVersion = GameConfig.gameVersion.ToFullString();
            Check(gameVersion == cfg.ExpectedGameVersion, "game version", gameVersion);
            Check(Application.unityVersion == cfg.ExpectedUnityVersion, "unity version", Application.unityVersion);
            string assemblySha = HashFile(Path.Combine(Paths.ManagedPath, "Assembly-CSharp.dll"));
            Check(assemblySha.Equals(cfg.ExpectedAssemblySha, StringComparison.OrdinalIgnoreCase), "assembly sha256", assemblySha);
            Check(TitanWorldsPlugin.ExactBuildMatched, "product exact build matched");
            string doc = Path.GetFullPath(GameConfig.overrideDocumentFolder).TrimEnd('\\', '/');
            string expectedDoc = Path.GetFullPath(cfg.ExpectedProfileDir).TrimEnd('\\', '/');
            Check(string.Equals(doc, expectedDoc, StringComparison.OrdinalIgnoreCase), "isolated document folder", doc);
            Check(Path.GetFullPath(GameConfig.gameSaveFolder).StartsWith(doc + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "isolated save folder", GameConfig.gameSaveFolder);
            Check(Screen.width == cfg.ExpectedWidth && Screen.height == cfg.ExpectedHeight, "framebuffer",
                Screen.width + "x" + Screen.height + " expected " + cfg.ExpectedWidth + "x" + cfg.ExpectedHeight);
            string loader = typeof(BaseUnityPlugin).Assembly.GetName().Version.ToString();
            Check(loader == "5.4.17.0", "bepinex version", loader);
            Check(uploadGuardPassed, "upload guard active");
            Check(AudioListener.volume == 0f && DSPGame.globalOption.dataUploadToMilkyWay == EUploadDataToMilkyWay.Ban &&
                  PARTNER.willUploadDataToMilkyWay == EUploadDataToMilkyWay.Ban && !DSPGame.backgroundPause &&
                  GameSave.dontSaveToLastExit, "isolated mute/upload/save flags");
            if ((cfg.Mode == "M1" || cfg.Mode == "M2") && !cfg.DisableNativeCounters)
                Check(PerformanceMonitor.CpuProfilerOn && GetWatchEnabled() && nativeCountersEnabled, "native task counters enabled for " + cfg.Mode);
            if (cfg.Mode == "M0" || cfg.Mode == "FIX" || ((cfg.Mode == "M1" || cfg.Mode == "M2") && cfg.DisableNativeCounters))
                Check(!PerformanceMonitor.CpuProfilerOn && !GetWatchEnabled(), "cpu profiler disabled in " + cfg.Mode + (cfg.DisableNativeCounters ? "-diag" : ""));
        }

        private object BuildFeatureAudit()
        {
            CompatibilityReportSnapshot snap = null;
            string error = null;
            try { snap = CompatibilityReport.BuildSnapshot(); } catch (Exception e) { error = e.GetType().Name; }
            object rows = null;
            if (snap != null && snap.Rows != null)
            {
                rows = snap.Rows.Select(r => new
                {
                    feature = r.Feature.ToString(), stateKey = r.StateKey ?? "", reasonEn = r.ReasonEn ?? ""
                }).ToArray();
            }
            List<string> probeMethods = new List<string>();
            List<string> foreign = new List<string>();
            List<string> featureOwners = new List<string>();
            int patchedCount = 0;
            try
            {
                foreach (MethodBase m in Harmony.GetAllPatchedMethods())
                {
                    Patches p = Harmony.GetPatchInfo(m);
                    if (p == null) continue;
                    bool gameMethod = false;
                    try { gameMethod = m.DeclaringType != null && m.DeclaringType.Assembly == typeof(GameMain).Assembly; } catch { }
                    if (!gameMethod) continue;
                    patchedCount++;
                    string key = (m.DeclaringType?.Name ?? "?") + "::" + m.Name;
                    if (p.Owners != null && p.Owners.Contains(ProbeOwner)) probeMethods.Add(key);
                    if (p.Owners != null)
                    {
                        foreach (string owner in p.Owners.Distinct())
                        {
                            if (owner.StartsWith("net.titanworlds.plugin.feature.", StringComparison.Ordinal))
                            {
                                if (!featureOwners.Contains(owner)) featureOwners.Add(owner);
                            }
                            else if (!owner.StartsWith("net.titanworlds.plugin", StringComparison.Ordinal) && owner != ProbeOwner)
                                foreign.Add(owner + "@" + key);
                        }
                    }
                }
            }
            catch (Exception e) { error = (error == null ? "" : error + ";") + "harmony:" + e.GetType().Name; }
            return new
            {
                error, rows,
                conflictPlugins = snap?.ConflictPlugins ?? new string[0],
                residualBlocked = snap?.ResidualBlocked ?? false,
                probePatchedMethods = probeMethods.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                foreignOwners = foreign.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                productFeatureOwners = featureOwners.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                totalPatchedMethods = patchedCount
            };
        }

        private void CheckWorldAudit()
        {
            List<string> probeMethods = Harmony.GetAllPatchedMethods()
                .Where(m => { Patches p = Harmony.GetPatchInfo(m); return p != null && p.Owners != null && p.Owners.Contains(ProbeOwner); })
                .Select(m => (m.DeclaringType?.Name ?? "?") + "::" + m.Name).ToList();
            string[] forbidden =
            {
                "DrawInstancedBatches", "DrawMinimapBatches", "ModelingPlanetCoroutine", "LoadingPlanetFactoryMain",
                "MiniBlockContainer::Draw", "CreateEntityDisplayComponents", "LocalizeEntities", "FlattenTerrain",
                "_assembler_parallel", "FactorySystem::GameTick", "UpdateNeeds", "InternalUpdate", "GD_ProliferatorIncEffect::Determine"
            };
            foreach (string m in probeMethods)
            {
                int split = m.IndexOf("::", StringComparison.Ordinal);
                string typeName = split > 0 ? m.Substring(0, split) : "";
                string methodName = split > 0 ? m.Substring(split + 2) : m;
                Check(!forbidden.Contains(methodName, StringComparer.Ordinal) && !forbidden.Contains(typeName + "::" + methodName, StringComparer.Ordinal),
                    "probe patch does not touch protected method", m);
            }
            string[] allowed = { "GameLogic::LogicFrame", "GameSave::LoadCurrentGame", "GameData::Import", "PlanetFactory::Import",
                "GameSave::SaveCurrentGame", "GameData::Export", "PlanetFactory::Export", "SaveMetadataStore::HashFile", "SaveMetadataStore::Load" };
            Check(probeMethods.All(m => allowed.Contains(m, StringComparer.Ordinal) ||
                (workerDiagnostic && cfg.Mode == "FIX" && m == "GameLogic::OnGameLogicFrame")),
                "probe patch whitelist", string.Join(",", probeMethods));
            CompatibilityReportSnapshot snap = CompatibilityReport.BuildSnapshot();
            Check(!snap.ResidualBlocked, "no residual patch block");
            foreach (CompatibilityRow row in snap.Rows)
            {
                if (anchorFixture)
                {
                    Check(snap.WorldKey == "vanilla" && row.StateKey == "native", "anchor keeps native optimization path " + row.Feature);
                    continue;
                }
                if (row.Feature == FeatureId.CentralMultiStarPhysics) continue;
                if (cfg.DiagnosticSmeltConflict && row.Feature == FeatureId.SingleInputSmelt)
                {
                    Check(row.StateKey == "native" || row.StateKey == "blocked", "diagnostic smelt fallback active", row.StateKey + ":" + row.ReasonEn);
                    continue;
                }
                Check(row.StateKey != "native" && row.StateKey != "blocked" && row.StateKey != "pending",
                    "optional feature available " + row.Feature, row.StateKey + ":" + row.ReasonEn);
            }
            Record("probePatchAudit", new { probeMethods, rows = snap.Rows.Select(r => new { r.Feature, r.StateKey }).ToArray(), conflictPlugins = snap.ConflictPlugins,
                diagnosticSmeltConflict = cfg.DiagnosticSmeltConflict });
        }

        private void CheckEndAudit()
        {
            CompatibilityReportSnapshot snap = CompatibilityReport.BuildSnapshot();
            Check(!snap.ResidualBlocked, "end: no residual patch block");
            string[] remaining = Harmony.GetAllPatchedMethods()
                .Where(m => { Patches p = Harmony.GetPatchInfo(m); return p != null && p.Owners != null && p.Owners.Contains(ProbeOwner); })
                .Select(m => m.Name).ToArray();
            Check(remaining.Length == 0, "probe patches removed", string.Join(",", remaining));
            foreach (CompatibilityRow row in snap.Rows)
            {
                if (anchorFixture)
                {
                    Check(snap.WorldKey == "vanilla" && row.StateKey == "native", "end: anchor remains native " + row.Feature);
                    continue;
                }
                if (row.Feature == FeatureId.CentralMultiStarPhysics) continue;
                if (cfg.DiagnosticSmeltConflict && row.Feature == FeatureId.SingleInputSmelt) continue;
                Check(row.StateKey != "native" && row.StateKey != "blocked", "end: optional feature still available " + row.Feature,
                    row.StateKey + ":" + row.ReasonEn);
            }
        }

        private IEnumerator LoadSlotAndMeasure()
        {
            ResetTimingCounters();
            double firstFrame = -1, galaxyReady = -1, planetReady = -1, factoryReady = -1, ready = -1;
            string slot = cfg.Slot;
            int framesSeen = 0;
            yield return new WaitForEndOfFrame();
            SetTimingActive(true);
            bool nativeObservation = cfg.ExpectColdLoad && cfg.ColdLoadObservation == "native-first-frame";
            coldHoldLogic = cfg.ExpectColdLoad && !nativeObservation;
            coldHoldEngaged = false;
            coldHoldSkipCount = 0;
            coldHoldCompensatedCount = 0;
            coldHoldFirstRawTick = coldHoldFirstCompTick = -1;
            coldHoldLastRawTick = coldHoldLastCompTick = -1;
            coldNativeFirstFrameObserved = false;
            coldNativeFirstFrameTick = -1;
            ColdReadyRows.Clear();
            ColdNativeFirstFrameRows.Clear();
            coldNativePending = false;
            DSPGame.StartGame(slot);
            GameSave.dontSaveToLastExit = true;
            double launch = Now;
            int readyFrames = 0;
            bool pausedAtColdReady = false;
            while (true)
            {
                yield return new WaitForEndOfFrame();
                framesSeen++;
                double t = Now;
                if (firstFrame < 0) firstFrame = t - launch;
                try
                {
                    if (galaxyReady < 0 && GameMain.data != null && GameMain.data.galaxy != null && GameMain.localStar != null)
                        galaxyReady = t - launch;
                    if (planetReady < 0 && GameMain.localPlanet != null) planetReady = t - launch;
                    if (factoryReady < 0 && GameMain.localPlanet != null && GameMain.localPlanet.factoryLoaded)
                        factoryReady = t - launch;
                    bool ok = GameMain.isRunning && !DSPGame.IsMenuDemo && GameMain.localPlanet != null &&
                              GameMain.localPlanet.factoryLoaded && GameMain.data != null &&
                              GameMain.data.gameDesc != null && GameMain.data.gameDesc.galaxySeed == expectedSeed;
                    if (ok && ready < 0)
                    {
                        ready = t - launch;
                        readyTick = GameMain.gameTick;
                        if (!GameMain.data.guideComplete) Record("guideCompleteAtReady", false);
                        if (cfg.ExpectColdLoad)
                        {
                            if (nativeObservation)
                            {
                                ColdReadyRows.AddRange(ScanFactories("cold-ready", "cold"));
                                foreach (CheckpointPlanetRow cr in ColdReadyRows) cr.Tick = readyTick;
                                readyActivity = WriteActivity("ready-activity.bin", ColdReadyRows);
                                coldNativePending = true;
                            }
                            else
                            {
                                GameMain.Pause();
                                pausedAtColdReady = true;
                            }
                        }
                    }
                    if (ready >= 0 && !nativeObservation)
                    {
                        readyFrames++;
                        if (readyFrames >= 2) break;
                    }
                }
                catch when (!nativeObservation || ready < 0) { }
                if (nativeObservation && ready >= 0)
                {
                    if (coldNativeFirstFrameObserved) break;
                    if (GameMain.gameTick > readyTick)
                    {
                        coldNativePending = false;
                        Record("nativeCaptureMissedAt", GameMain.gameTick);
                        throw new InvalidOperationException("Native post-ready LogicFrame capture missing");
                    }
                }
                if (Now - launch > 240) throw new TimeoutException("load slot " + slot);
            }
            if (readyTick < 0) readyTick = GameMain.gameTick;
            if (cfg.ExpectColdLoad && !nativeObservation)
            {
                ColdReadyRows.Clear();
                ColdReadyRows.AddRange(ScanFactories("cold-ready", "cold"));
                foreach (CheckpointPlanetRow cr in ColdReadyRows) cr.Tick = readyTick;
                Record("coldHoldEngaged", coldHoldEngaged);
            }
            else if (nativeObservation)
            {
                Record("coldHoldEngaged", coldHoldEngaged);
                Record("coldNativeFirstFrameObserved", coldNativeFirstFrameObserved);
            }
            if (pausedAtColdReady) GameMain.Resume();
            coldHoldLogic = false;
            SetTimingActive(false);
            double total = Now - launch;
            loadTimingSummary = new
            {
                slot, seconds = total, firstFrameSeconds = firstFrame, galaxyReadySeconds = galaxyReady,
                planetReadySeconds = planetReady, factoryReadySeconds = factoryReady, readySeconds = ready,
                framesToReady = framesSeen, methods = SnapshotTimingCounters(),
                managedBytes = GC.GetTotalMemory(false), gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2),
                stopwatchFrequency = SW.Frequency
            };
            Record("load", loadTimingSummary);
            Record("workers.afterLoad", CaptureWorkers());
            FeatureStateSnapshot("afterLoad");
            yield return null;
        }

        private void WriteInspect()
        {
            try
            {
                List<object> items = new List<object>();
                foreach (ItemProto it in LDB.items.dataArray)
                {
                    if (it.ID >= 1000 && it.ID < 2300)
                        items.Add(new { it.ID, it.Name, it.name, it.SID, it.Type, it.StackSize, it.Grade, it.IsEntity, it.ModelIndex, it.ProduceFrom, it.MiningFrom });
                }
                List<object> recipes = new List<object>();
                foreach (RecipeProto r in LDB.recipes.dataArray)
                {
                    if (r == null) continue;
                    recipes.Add(new { r.ID, r.Name, r.name, r.SID, r.Type, r.TimeSpend, r.Items, r.ItemCounts, r.Results, r.ResultCounts, r.Handcraft });
                }
                List<object> factories = new List<object>();
                if (GameMain.data != null && GameMain.data.factories != null)
                {
                    for (int i = 0; i < GameMain.data.factoryCount; i++)
                    {
                        PlanetFactory f = GameMain.data.factories[i];
                        if (f == null) continue;
                        Dictionary<int, int> protos = new Dictionary<int, int>();
                        for (int e = 1; e < f.entityCursor; e++) { if (f.entityPool[e].id != e) continue; int pid = f.entityPool[e].protoId; int c; protos.TryGetValue(pid, out c); protos[pid] = c + 1; }
                        Dictionary<int, int> rec = new Dictionary<int, int>();
                        int asmCount = 0, active = 0;
                        for (int a = 1; a < f.factorySystem.assemblerCursor; a++)
                        {
                            ref AssemblerComponent ac = ref f.factorySystem.assemblerPool[a];
                            if (ac.id != a) continue;
                            asmCount++; if (ac.replicating) active++;
                            int c; rec.TryGetValue(ac.recipeId, out c); rec[ac.recipeId] = c + 1;
                        }
                        List<object> stations = new List<object>();
                        for (int st = 1; st < f.transport.stationCursor; st++)
                        {
                            ref StationComponent sc = ref f.transport.stationPool[st];
                            if (sc.id != st) continue;
                            object[] storage = null;
                            if (sc.storage != null)
                                storage = sc.storage.Where(x => x.itemId > 0 && x.count > 0).Select(x => (object)new { x.itemId, x.count, x.inc, x.localOrder, x.remoteOrder, x.localLogic, x.remoteLogic }).ToArray();
                            stations.Add(new { sc.id, sc.gid, sc.isStellar, sc.isCollector, sc.energy, sc.energyMax, sc.energyPerTick, sc.workShipCount, sc.idleShipCount, sc.workDroneCount, sc.idleDroneCount, storage });
                        }
                        long req = 0, served = 0, cap = 0, stored = 0;
                        for (int n = 1; n < f.powerSystem.netCursor; n++)
                        {
                            ref PowerNetwork pn = ref f.powerSystem.netPool[n];
                            if (pn.id != n) continue;
                            req += pn.energyRequired; served += pn.energyServed; cap += pn.energyCapacity; stored += pn.energyStored;
                        }
                        factories.Add(new
                        {
                            planetId = f.planet != null ? f.planet.id : i, factoryIndex = i, entities = f.entityCount,
                            assemblers = asmCount, active, belts = f.cargoTraffic.beltCursor, inserters = f.factorySystem.inserterCursor,
                            stations, protos = protos.OrderBy(k => k.Key).Select(k => k.Key + ":" + k.Value).ToArray(),
                            recipes = rec.OrderBy(k => k.Key).Select(k => k.Key + ":" + k.Value).ToArray(),
                            power = new { networks = f.powerSystem.netCursor, required = req, served = served, capacity = cap, stored = stored },
                            storageBoxes = f.factoryStorage.storageCursor
                        });
                    }
                }
                ProbeJson.WriteFile(Path.Combine(runDir, "inspect.json"), new
                {
                    scenario = cfg.Scenario, localPlanet = GameMain.localPlanet != null ? GameMain.localPlanet.id : -1,
                    gameTick = GameMain.gameTick, sandbox = GameMain.sandboxToolsEnabled,
                    goal = GoalSummary(), items, recipes, factories
                });
            }
            catch (Exception e) { Record("inspectError", e.GetType().Name + ": " + e.Message); }
        }

        private void FeatureStateSnapshot(string label)
        {
            try
            {
                CompatibilityReportSnapshot snap = CompatibilityReport.BuildSnapshot();
                Record("features." + label, snap.Rows.ToDictionary(r => r.Feature.ToString(),
                    r => (object)(r.StateKey + "|" + r.ReasonEn)));
                Record("goal." + label, GoalSummary());
            }
            catch (Exception e) { Record("features." + label + ".error", e.GetType().Name); }
        }

        private IEnumerator ApplyCamera()
        {
            string preset = cfg.CameraPreset ?? "surface";
            GameCamera camera = GameCamera.instance;
            if (camera != null && camera.rtsPoser != null)
            {
                var poser = camera.rtsPoser;
                if (preset == "surface")
                {
                    poser.pitchCoef = poser.pitchCoefWanted = 0.30f;
                    poser.yaw = poser.yawWanted = 0f;
                    poser.distCoef = poser.distCoefWanted = 0.73f;
                }
                else if (preset == "far")
                {
                    poser.pitchCoef = poser.pitchCoefWanted = 0.84f;
                    poser.yaw = poser.yawWanted = 0f;
                    poser.distCoef = poser.distCoefWanted = 1.0f;
                }
            }
            for (int i = 0; i < 14; i++) yield return null;
            Camera main = Camera.main;
            Record("camera", new
            {
                preset, cameraFound = main != null,
                position = main != null ? new { x = main.transform.position.x, y = main.transform.position.y, z = main.transform.position.z } : null,
                rotation = main != null ? new { x = main.transform.rotation.x, y = main.transform.rotation.y, z = main.transform.rotation.z, w = main.transform.rotation.w } : null,
                screenWidth = Screen.width, screenHeight = Screen.height
            });
        }

        private void CheckS2ReadyState()
        {
            long totalEntities = 0; int serviced = 0, active = 0, reservedRecipe = 0, factories = 0, ships = 0;
            foreach (int id in S2Planets)
            {
                PlanetData p = GameMain.galaxy.PlanetById(id);
                PlanetFactory f = p?.factory;
                if (f == null) { Record("s2.missingPlanet." + id, true); continue; }
                factories++; totalEntities += f.entityCount;
                FactorySystem s = f.factorySystem;
                for (int i = 1; i < s.assemblerCursor; i++)
                {
                    ref AssemblerComponent a = ref s.assemblerPool[i];
                    if (a.id != i || a.recipeId != 1) continue;
                    if (i < 257) { reservedRecipe++; continue; }
                    serviced++; if (a.replicating) active++;
                }
                try
                {
                    for (int i = 1; i < f.transport.stationCursor; i++) { ref StationComponent st = ref f.transport.stationPool[i]; if (st.id == i) ships += st.workShipCount; }
                }
                catch { }
            }
            Record("s2Ready", new { factories, totalEntities, serviced, active, reservedRecipe, shipsInTransit = ships });
            Check(factories == 4, "S2 four factories loaded", factories.ToString());
            Check(totalEntities == 1993717, "S2 total entities", totalEntities.ToString());
            Check(serviced == 1992602, "S2 serviced smelters", serviced.ToString());
            if (cfg.Slot == "stress-midflight")
                Check(active > 1900000, "S2 active smelters after load", active.ToString());
        }

        private object BuildWorldSummary()
        {
            PlanetData local = GameMain.localPlanet;
            long totalEntities = 0; int loadedFactories = 0;
            if (GameMain.data != null && GameMain.data.factories != null)
            {
                for (int i = 0; i < GameMain.data.factoryCount; i++)
                {
                    PlanetFactory f = GameMain.data.factories[i];
                    if (f == null) continue;
                    loadedFactories++; totalEntities += f.entityCount;
                }
            }
            object localSummary = null;
            if (local != null && local.factory != null)
            {
                PlanetFactory f = local.factory;
                localSummary = new
                {
                    planetId = local.id, realRadius = local.realRadius,
                    gridSegment = local.aux?.mainGrid?.segment ?? 0,
                    entityCount = f.entityCount, assemblerCursor = f.factorySystem.assemblerCursor,
                    beltCursor = f.cargoTraffic.beltCursor, inserterCursor = f.factorySystem.inserterCursor,
                    stationCursor = f.transport.stationCursor, powerNetCursor = f.powerSystem.netCursor,
                    seed = GameMain.data.gameDesc.galaxySeed, starCount = GameMain.galaxy.starCount,
                    planetCount = GameMain.galaxy.stars == null ? -1 : GameMain.galaxy.stars.Sum(s => s.planetCount), guideComplete = GameMain.data.guideComplete
                };
            }
            return new
            {
                local = localSummary, loadedFactories, totalEntitiesLoaded = totalEntities,
                factoryCount = GameMain.data != null ? GameMain.data.factoryCount : -1,
                gameTick = GameMain.gameTick, gameTime = GameMain.gameTime,
                sandbox = GameMain.sandboxToolsEnabled, running = GameMain.isRunning, goal = GoalSummary()
            };
        }

        private static string ReadProductVersion()
        {
            try
            {
                FieldInfo field = typeof(TitanWorldsPlugin).GetField("PluginVersion",
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                if (field != null)
                {
                    object raw = field.GetRawConstantValue();
                    if (raw is string constant && constant.Length > 0) return constant;
                    object value = field.GetValue(null);
                    if (value is string literal && literal.Length > 0) return literal;
                }
            }
            catch
            {
            }
            return "";
        }

        private static long[] GoalParameters(GoalDeterminator d)
        {
            try
            {
                FieldInfo f = typeof(DeterminatorBase).GetField("parameters", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                long[] p = f?.GetValue(d) as long[];
                if (p == null) return null;
                long[] copy = new long[Math.Min(8, p.Length)];
                Array.Copy(p, copy, copy.Length);
                return copy;
            }
            catch { return null; }
        }

        private object GoalSummary()
        {
            try
            {
                GameScenarioLogic scenario = GameMain.gameScenario;
                if (scenario == null || scenario.goalLogic == null) return null;
                GoalLogic gl = scenario.goalLogic;
                List<object> active = new List<object>();
                List<object> target2402 = new List<object>();
                if (gl.determinators != null)
                {
                    for (int i = 0; i < gl.determinators.Length; i++)
                    {
                        GoalDeterminator d = gl.determinators[i];
                        if (d == null) continue;
                        bool live; try { live = d.isInitedAndNotFinished; } catch { live = false; }
                        long[] parameters = GoalParameters(d);
                        if (d.protoId == 2402)
                            target2402.Add(new { index = i, type = d.GetType().Name, protoId = d.protoId,
                                parameters, active = live });
                        if (!live) continue;
                        active.Add(new { index = i, type = d.GetType().Name, protoId = d.protoId,
                            parameters });
                    }
                }
                return new { activeCount = active.Count, active, determinatorCursor = gl.determinatorCursor,
                    target2402 };
            }
            catch (Exception e) { return new { error = e.GetType().Name }; }
        }

        // ---------------- LogicFrame hooks ----------------
        private static bool DiagnosticNoopPrefix() { return true; }

        private static bool LogicPrefix(GameLogic __instance, out long __state)
        {
            __state = SW.GetTimestamp();
            if (workerRecords != null) BeginWorkerFrame();
            if (coldHoldLogic && GameMain.isRunning && GameMain.data != null && GameMain.localPlanet != null &&
                GameMain.localPlanet.factoryLoaded)
            {
                coldHoldEngaged = true;
                // GameMain.FixedUpdate increments timei before calling LogicFrame; compensate the
                // skipped first frame so cold-load ready stays at the saved logical tick.
                long rawTick = GameMain.gameTick;
                if (rawTick > 0) { GameMain.gameTick = rawTick - 1; coldHoldCompensatedCount++; }
                long compTick = GameMain.gameTick;
                coldHoldSkipCount++;
                if (coldHoldFirstRawTick < 0) { coldHoldFirstRawTick = rawTick; coldHoldFirstCompTick = compTick; }
                coldHoldLastRawTick = rawTick; coldHoldLastCompTick = compTick;
                return false;
            }
            return true;
        }

        private static void LogicPostfix(GameLogic __instance, long __state)
        {
            long endTimestamp = SW.GetTimestamp();
            try
            {
                PerformanceProbePlugin self = instance;
                if (self == null || self.cfg == null) return;
                long tick = GameMain.gameTick;
                if (self.fixtureStep != null) self.fixtureStep(tick);
                // A rendered frame may contain several logic ticks. Disarm before scanning
                // so neither re-entry nor a failed scan can replace the first observation.
                if (coldNativePending && tick > readyTick)
                {
                    coldNativePending = false;
                    coldNativeFirstFrameTick = tick;
                    bool onTime = PerfStateRules.IsFirstNativeTick(readyTick, tick);
                    string kind = onTime ? "cold-native-first-frame" : "cold-native-delayed";
                    ColdNativeFirstFrameRows.AddRange(self.ScanFactories(kind, "cold"));
                    foreach (CheckpointPlanetRow row in ColdNativeFirstFrameRows)
                    {
                        row.Tick = tick; row.Kind = kind; row.Phase = "cold-native";
                    }
                    self.firstActivity = self.WriteActivity("first-activity.bin", ColdNativeFirstFrameRows);
                    coldNativeFirstFrameObserved = true;
                }
                else if (coldNativeFirstFrameObserved) self.ObserveLaterRegisters(tick);
                if (recording && self.cfg.Mode != "M0")
                {
                    if (tickCursor < MaxTicks)
                    {
                        TickIds[tickCursor] = tick;
                        TickWall[tickCursor] = MsFromTicks(endTimestamp - __state);
                        TickFlags[tickCursor] = 0;
                        if (metricsReady && !self.cfg.DisableMetricRead)
                        {
                            for (int m = 0; m < MetricTasks.Length; m++)
                            {
                                int idx = metricIndices[m];
                                if (idx < 0) { TickMetrics[m][tickCursor] = double.NaN; continue; }
                                long b, e;
                                if (MetricIsWorker[m]) { b = cachedWorkerBegin[idx]; e = cachedWorkerEnd[idx]; }
                                else { b = cachedMainBegin[idx]; e = cachedMainEnd[idx]; }
                                double ms = (b > 0 && e > 0) ? (e - b) * 1000.0 / (nativeCounterFrequency > 0 ? nativeCounterFrequency : 10000000.0) : double.NaN;
                                if (!double.IsNaN(ms) && ms < 0) ms = -1.0;
                                TickMetrics[m][tickCursor] = ms;
                            }
                        }
                        tickCursor++;
                    }
                    else sampleOverflow = true;
                }
                if (readyTick >= 0 && self.feedSchedule != null)
                {
                    bool supplyDue = self.feedSchedule.FeedEnabled(tick);
                    bool clearDue = self.feedSchedule.ClearEnabled(tick);
                    bool splitDue = self.feedSchedule.SplitDue(tick);
                    if (supplyDue || clearDue || splitDue)
                    {
                        string supplyMode;
                        bool clearEnabled;
                        if (splitDue)
                        {
                            supplyMode = self.feedSchedule.DelayedResume ? "delayed" : "none";
                            clearEnabled = false;
                        }
                        else
                        {
                            bool atResume = supplyDue && self.feedSchedule.DelayedResume &&
                                self.feedSchedule.ResumeTick >= 0 && tick == self.feedSchedule.ResumeTick;
                            supplyMode = supplyDue ? (atResume ? "early" : "all") : "none";
                            clearEnabled = clearDue;
                        }
                        self.FeedControlled(tick, recording ? activeWindowName : "outside", supplyMode, clearEnabled);
                        if (recording)
                        {
                            frameEventFlags |= 1;
                            if (tickCursor > 0) TickFlags[tickCursor - 1] |= 1;
                        }
                    }
                }
                if (readyTick >= 0 && self.cfg.Mode == "M2" && self.CheckDue(tick))
                {
                    if (recording)
                    {
                        frameEventFlags |= 2;
                        if (tickCursor > 0) TickFlags[tickCursor - 1] |= 2;
                    }
                    self.RunCheckpoint(tick);
                }
            }
            catch (Exception e)
            {
                if (instance != null)
                {
                    instance.failure = "logic postfix: " + e;
                    instance.status = "FAIL";
                    recording = false;
                }
            }
        }

        private void ConfigureFeedSchedule()
        {
            feedSchedule = new FeedSchedulePlan
            {
                Mode = cfg.FeedMode,
                IntervalTicks = cfg.FeedIntervalTicks,
                AbsoluteModulo = cfg.FeedMode == "interval" ? 0 : -1,
                Remainder = cfg.FeedRemainder,
                StopAfterReadyTicks = cfg.FeedStopAfterReadyTicks,
                ResumeAfterReadyTicks = cfg.FeedResumeAfterReadyTicks,
                StopTick = cfg.FeedStopTick,
                ResumeTick = cfg.FeedResumeTick,
                ClearDuringPause = cfg.FeedClearDuringPause,
                SplitTick = cfg.FeedSplitTick,
                DelayedResume = cfg.FeedDelayedResume,
                ReadyTick = readyTick
            };
            if (cfg.CheckPlan == "relative7")
            {
                m2AnchorTick = readyTick + cfg.CheckIntervalTicks;
                m2CheckpointCount = 0;
            }
        }

        private void FeedControlled(long tick, string phase, string supplyMode, bool clearEnabled)
        {
            double start = Now;
            int affected = 0, active = 0;
            int suppliedAssemblers = 0, suppliedChanged = 0, clearedAssemblers = 0, clearedNonZero = 0;
            int earlyAffected = 0, delayedAffected = 0, earlyActive = 0, delayedActive = 0;
            int earlySupplied = 0, delayedSupplied = 0, earlyCleared = 0, delayedCleared = 0;
            long used = 0, output = 0, earlyProvided = 0, delayedProvided = 0, earlyOutput = 0, delayedOutput = 0;
            long earlyCycles = 0, delayedCycles = 0, earlyServed = 0, delayedServed = 0;
            long earlyProducedStock = 0, delayedProducedStock = 0, earlyNeedsStock = 0, delayedNeedsStock = 0;
            bool splitStats = cfg.FeedSplitTick >= 0 || cfg.FeedDelayedResume;
            bool needHist = splitStats && cfg.Mode == "M2";
            int[] earlyHist = needHist ? new int[10] : null;
            int[] delayedHist = needHist ? new int[10] : null;
            bool supplyEnabled = supplyMode != "none";
            foreach (int id in S2Planets)
            {
                PlanetData p = GameMain.galaxy.PlanetById(id);
                PlanetFactory f = p?.factory;
                if (f == null) continue;
                FactorySystem s = f.factorySystem;
                int cursor = s.assemblerCursor;
                for (int i = 257; i < cursor; i++)
                {
                    ref AssemblerComponent a = ref s.assemblerPool[i];
                    if (a.id != i || a.recipeId != 1) continue;
                    affected++;
                    bool early = ((id + a.id) & 1) == 0;
                    if (splitStats)
                    {
                        if (early) earlyAffected++; else delayedAffected++;
                    }
                    if (a.replicating)
                    {
                        active++;
                        if (splitStats)
                        {
                            if (early) earlyActive++; else delayedActive++;
                        }
                        if (needHist)
                        {
                            int ts = a.recipeExecuteData != null ? a.recipeExecuteData.timeSpend : 0;
                            int bucket = ts > 0 ? (int)((long)a.time * 10L / ts) : 0;
                            if (bucket < 0) bucket = 0;
                            if (bucket > 9) bucket = 9;
                            if (early) earlyHist[bucket]++; else delayedHist[bucket]++;
                        }
                    }
                    if (splitStats)
                    {
                        long cyc = a.cycleCount;
                        int srv = (a.served != null && a.served.Length > 0) ? a.served[0] : 0;
                        int pstock = (a.produced != null && a.produced.Length > 0) ? a.produced[0] : 0;
                        int nstock = (a.needs != null && a.needs.Length > 0) ? a.needs[0] : 0;
                        if (early) { earlyCycles += cyc; earlyServed += srv; earlyProducedStock += pstock; earlyNeedsStock += nstock; }
                        else { delayedCycles += cyc; delayedServed += srv; delayedProducedStock += pstock; delayedNeedsStock += nstock; }
                    }
                    bool supplyThis = supplyMode == "all" || (supplyMode == "early" && early) ||
                        (supplyMode == "delayed" && !early);
                    if (supplyThis)
                    {
                        int deficit = 8 - a.served[0];
                        used += deficit;
                        if (splitStats) { if (early) earlyProvided += deficit; else delayedProvided += deficit; }
                        if (deficit > 0) suppliedChanged++;
                        a.served[0] = 8;
                        suppliedAssemblers++;
                        if (splitStats) { if (early) earlySupplied++; else delayedSupplied++; }
                    }
                    if (clearEnabled)
                    {
                        int outCount = a.produced[0];
                        output += outCount;
                        if (splitStats) { if (early) earlyOutput += outCount; else delayedOutput += outCount; }
                        if (outCount != 0) clearedNonZero++;
                        a.produced[0] = 0;
                        clearedAssemblers++;
                        if (splitStats) { if (early) earlyCleared++; else delayedCleared++; }
                    }
                }
            }
            double end = Now;
            long actualTick = GameMain.gameTick;
            string action;
            if (supplyMode == "all") action = clearEnabled ? "supply+clear" : "supply-only";
            else if (supplyMode == "early") action = clearEnabled ? "supply-early+clear" : "supply-early-only";
            else if (supplyMode == "delayed") action = clearEnabled ? "supply-delayed+clear" : "supply-delayed-only";
            else action = clearEnabled ? "clear-only" : "traverse-only";
            string earlyHistStr = needHist ? string.Join(",", earlyHist) : "";
            string delayedHistStr = needHist ? string.Join(",", delayedHist) : "";
            FeedRecord r = new FeedRecord
            {
                ReadyTick = readyTick, PlannedTick = tick, ActualTick = actualTick,
                Tick = (phase == "prime" ? actualTick : tick), Phase = phase, StartOffsetMs = (start - windowStartSeconds) * 1000.0,
                EndOffsetMs = (end - windowStartSeconds) * 1000.0, DurationMs = (end - start) * 1000.0,
                Affected = affected, Provided = used, Output = output, Active = active,
                Action = action, SupplyEnabled = supplyEnabled, ClearEnabled = clearEnabled,
                SuppliedAssemblers = suppliedAssemblers, SuppliedChanged = suppliedChanged,
                ClearedAssemblers = clearedAssemblers, ClearedNonZero = clearedNonZero,
                SupplyMode = supplyMode,
                EarlyAffected = earlyAffected, DelayedAffected = delayedAffected,
                EarlyActive = earlyActive, DelayedActive = delayedActive,
                EarlySuppliedAssemblers = earlySupplied, DelayedSuppliedAssemblers = delayedSupplied,
                EarlyClearedAssemblers = earlyCleared, DelayedClearedAssemblers = delayedCleared,
                EarlyProvided = earlyProvided, DelayedProvided = delayedProvided,
                EarlyOutput = earlyOutput, DelayedOutput = delayedOutput,
                EarlyCycles = earlyCycles, DelayedCycles = delayedCycles,
                EarlyServed = earlyServed, DelayedServed = delayedServed,
                EarlyProducedStock = earlyProducedStock, DelayedProducedStock = delayedProducedStock,
                EarlyNeedsStock = earlyNeedsStock, DelayedNeedsStock = delayedNeedsStock,
                EarlyProgressHistogram = earlyHistStr, DelayedProgressHistogram = delayedHistStr
            };
            FeedRecords.Add(r);
        }

        private bool CheckDue(long tick)
        {
            if (cfg.CheckPlan == "none") return false;
            if (cfg.CheckPlan == "s2-historical")
                return tick >= cfg.CheckStartTick && tick <= cfg.CheckEndTick &&
                       (tick - cfg.CheckStartTick) % cfg.CheckIntervalTicks == 0;
            if (cfg.CheckPlan == "relative7")
            {
                if (m2AnchorTick < 0) return false;
                if (m2CheckpointCount >= 7) return false;
                return tick == m2AnchorTick + (long)m2CheckpointCount * cfg.CheckIntervalTicks;
            }
            return false;
        }

        private void RunCheckpoint(long tick)
        {
            string phase = feedPhaseLabel;
            string scanWindow = recording ? activeWindowName : "outside";
            double start = Now;
            int componentStart = ComponentRows.Count;
            int scanId = nextScanId++;
            List<CheckpointPlanetRow> rows = ScanFactories("checkpoint", "cp" + (m2CheckpointCount + 1));
            double ms = (Now - start) * 1000.0;
            CheckpointScans.Add(new CheckpointScanRow {
                ScanId = scanId, Tick = tick, Phase = phase, Kind = "checkpoint", WindowName = scanWindow,
                Index = m2CheckpointCount + 1, ScanMs = ms, RowCount = rows.Count
            });
            foreach (CheckpointPlanetRow row in rows) { row.Tick = tick; row.Phase = phase; row.ScanMs = 0; row.ScanId = scanId; row.Index = m2CheckpointCount + 1; CheckpointRows.Add(row); }
            for (int i = componentStart; i < ComponentRows.Count; i++)
            {
                ComponentRows[i].Tick = tick; ComponentRows[i].ScanId = scanId;
                ComponentRows[i].Phase = phase; ComponentRows[i].Kind = "checkpoint";
            }
            m2CheckpointCount++;
            m2CheckpointScanCount++;
        }

        private List<CheckpointPlanetRow> ScanFactories(string kind, string label)
        {
            List<CheckpointPlanetRow> rows = new List<CheckpointPlanetRow>();
            List<PlanetFactory> factories = new List<PlanetFactory>();
            List<int> ids = new List<int>();
            if (cfg.Scenario == "S2")
            {
                foreach (int id in S2Planets)
                {
                    PlanetFactory f = GameMain.galaxy.PlanetById(id)?.factory;
                    if (f != null) { factories.Add(f); ids.Add(id); }
                }
            }
            else
            {
                if (GameMain.data != null && GameMain.data.factories != null)
                {
                    for (int i = 0; i < GameMain.data.factoryCount; i++)
                    {
                        PlanetFactory f = GameMain.data.factories[i];
                        if (f == null) continue;
                        factories.Add(f); ids.Add(f.planet != null ? f.planet.id : i);
                    }
                }
            }
            for (int k = 0; k < factories.Count; k++)
                rows.Add(ScanPlanet(factories[k], ids[k], kind, label));
            if (rows.Count == 0)
                rows.Add(new CheckpointPlanetRow { Kind = kind, PlanetId = -1, Recipes = "", StationStorage = "", ProductRegister = "", ConsumeRegister = "", Fingerprint = "0" });
            return rows;
        }

        private static int[] AllItemIds()
        {
            if (allItemIds != null) return allItemIds;
            List<int> ids = new List<int>();
            try { foreach (ItemProto it in LDB.items.dataArray) if (it != null && it.ID > 0) ids.Add(it.ID); } catch { }
            if (ids.Count == 0) ids.AddRange(new[] { 1001, 1002, 1101, 1104, 1201, 1301 });
            allItemIds = ids.Distinct().OrderBy(x => x).ToArray();
            return allItemIds;
        }

        private CheckpointPlanetRow ScanPlanet(PlanetFactory f, int planetId, string kind, string label)
        {
            CheckpointPlanetRow row = new CheckpointPlanetRow { Kind = kind, PlanetId = planetId };
            if (f == null) return row;
            int belts = 0, inserters = 0, stations = 0, storageBoxes = 0, ships = 0;
            long boxCapacity = 0; int boxUsedSlots = 0, boxFreeSlots = 0;
            long stationCapacity = 0; int stationUsedSlots = 0, stationFreeSlots = 0;
            var boxSlotSb = new StringBuilder();
            var stationSlotSb = new StringBuilder();
            var stationDemandSb = new StringBuilder();
            var stationSupplySb = new StringBuilder();
            var stationTransitByItem = new Dictionary<int, long>();
            var assemblerRecipeBuffers = new Dictionary<int, long[]>();
            var inventoryNotes = new List<string>();
            EntityData[] ep = f.entityPool;
            int ec = f.entityCursor;
            for (int i = 1; i < ec; i++)
            {
                if (ep[i].id != i) continue;
                if (ep[i].beltId > 0) belts++;
                if (ep[i].inserterId > 0) inserters++;
                if (ep[i].storageId > 0) storageBoxes++;
            }
            FactorySystem fs = f.factorySystem;
            Dictionary<int, int> recipeCounts = new Dictionary<int, int>();
            long cycles = 0, timeSum = 0, extraTimeSum = 0, servedSum = 0, producedSum = 0, needsSum = 0, powerRequired = 0;
            long fp = 7;
            long tickFp = 7;
            int assemblers = 0, active = 0;
            long[] bufServed = new long[8], bufProduced = new long[8], bufNeeds = new long[8];
            bool detail = cfg.ComponentDetail;
            for (int i = 1; i < fs.assemblerCursor; i++)
            {
                ref AssemblerComponent a = ref fs.assemblerPool[i];
                if (a.id != i) continue;
                assemblers++;
                if (a.replicating) active++;
                int rc;
                recipeCounts.TryGetValue(a.recipeId, out rc);
                recipeCounts[a.recipeId] = rc + 1;
                cycles += a.cycleCount;
                timeSum += a.time;
                extraTimeSum += a.extraTime;
                int s0 = a.served != null && a.served.Length > 0 ? a.served[0] : 0;
                int p0 = a.produced != null && a.produced.Length > 0 ? a.produced[0] : 0;
                int n0 = a.needs != null && a.needs.Length > 0 ? a.needs[0] : 0;
                servedSum += s0; producedSum += p0; needsSum += n0;
                if (a.served != null) for (int k = 0; k < a.served.Length && k < bufServed.Length; k++) bufServed[k] += a.served[k];
                if (a.produced != null) for (int k = 0; k < a.produced.Length && k < bufProduced.Length; k++) bufProduced[k] += a.produced[k];
                if (a.needs != null) for (int k = 0; k < a.needs.Length && k < bufNeeds.Length; k++) bufNeeds[k] += a.needs[k];
                long req = 0;
                try { if (a.pcId > 0 && a.pcId < f.powerSystem.consumerPool.Length) req = f.powerSystem.consumerPool[a.pcId].requiredEnergy; } catch { }
                powerRequired += req;
                unchecked
                {
                    fp = fp * 31 + a.id + a.recipeId * 3L + (a.replicating ? 43 : 0) + a.time * 7L + a.extraTime * 11L +
                         a.cycleCount * 13L + s0 * 17L + p0 * 19L + n0 * 23L + req * 29L;
                    if (a.recipeId == 1)
                        tickFp = tickFp * 31 + a.id + s0 * 3L + p0 * 7L + a.time * 13L + a.cycleCount * 17L + n0 * 19L + (a.replicating ? 43 : 0);
                }
                long[] rb;
                if (!assemblerRecipeBuffers.TryGetValue(a.recipeId, out rb))
                {
                    rb = new long[25];
                    assemblerRecipeBuffers[a.recipeId] = rb;
                }
                rb[24]++;
                if (a.served != null) for (int k = 0; k < a.served.Length && k < 8; k++) rb[k] += a.served[k];
                if (a.produced != null) for (int k = 0; k < a.produced.Length && k < 8; k++) rb[8 + k] += a.produced[k];
                if (a.needs != null) for (int k = 0; k < a.needs.Length && k < 8; k++) rb[16 + k] += a.needs[k];
                if (detail)
                {
                    ComponentRows.Add(new CheckpointComponentRow
                    {
                        PlanetId = planetId, AssemblerId = i, EntityId = a.entityId, RecipeId = a.recipeId,
                        Replicating = a.replicating, Time = a.time, ExtraTime = a.extraTime,
                        CycleCount = a.cycleCount, ExtraCycleCount = a.extraCycleCount,
                        Served0 = s0, Produced0 = p0, Needs0 = n0, RequiredEnergy = req,
                        ServedAll = a.served != null ? string.Join(",", a.served) : "",
                        ProducedAll = a.produced != null ? string.Join(",", a.produced) : "",
                        NeedsAll = a.needs != null ? string.Join(",", a.needs) : "",
                        Kind = kind
                    });
                }
            }
            long energyRequired = 0, energyServed = 0, energyCapacity = 0, energyStored = 0;
            StringBuilder bufSb = new StringBuilder();
            for (int k = 0; k < bufServed.Length; k++) { if (k > 0) bufSb.Append(','); bufSb.Append(bufServed[k]); }
            bufSb.Append(';');
            for (int k = 0; k < bufProduced.Length; k++) { if (k > 0) bufSb.Append(','); bufSb.Append(bufProduced[k]); }
            bufSb.Append(';');
            for (int k = 0; k < bufNeeds.Length; k++) { if (k > 0) bufSb.Append(','); bufSb.Append(bufNeeds[k]); }
            row.AssemblerBuffers = bufSb.ToString();
            var recipeBufSb = new StringBuilder();
            foreach (var kv in assemblerRecipeBuffers.OrderBy(k => k.Key))
            {
                if (recipeBufSb.Length > 0) recipeBufSb.Append('|');
                recipeBufSb.Append(kv.Key).Append(':').Append(kv.Value[24]).Append(':');
                for (int k = 0; k < 8; k++) { if (k > 0) recipeBufSb.Append(','); recipeBufSb.Append(kv.Value[k]); }
                recipeBufSb.Append(':');
                for (int k = 0; k < 8; k++) { if (k > 0) recipeBufSb.Append(','); recipeBufSb.Append(kv.Value[8 + k]); }
                recipeBufSb.Append(':');
                for (int k = 0; k < 8; k++) { if (k > 0) recipeBufSb.Append(','); recipeBufSb.Append(kv.Value[16 + k]); }
            }
            row.AssemblerBuffersByRecipe = recipeBufSb.ToString();
            try
            {
                PowerSystem ps = f.powerSystem;
                for (int i = 1; i < ps.netCursor; i++)
                {
                    ref PowerNetwork n = ref ps.netPool[i];
                    if (n.id != i) continue;
                    energyRequired += n.energyRequired;
                    energyServed += n.energyServed;
                    energyCapacity += n.energyCapacity;
                    energyStored += n.energyStored;
                }
            }
            catch { }
            long stationEnergy = 0;
            Dictionary<int, long> storageByItem = new Dictionary<int, long>();
            StringBuilder boxSb = new StringBuilder();
            StringBuilder boxSlotsDetailSb = new StringBuilder();
            long boxSlots = 0;
            try
            {
                for (int bi = 1; bi < f.entityCursor; bi++)
                {
                    EntityData be = f.entityPool[bi];
                    if (be.id != bi || (be.protoId != 2101 && be.protoId != 2102) || be.storageId <= 0) continue;
                    if (be.storageId >= f.factoryStorage.storagePool.Length) continue;
                    StorageComponent sc = f.factoryStorage.storagePool[be.storageId];
                    if (sc.id != be.storageId) continue;
                    boxSlots += sc.size;
                    boxCapacity += sc.size;
                    if (sc.grids != null)
                    {
                        for (int si = 0; si < sc.grids.Length; si++)
                        {
                            var g = sc.grids[si];
                            if (boxSlotsDetailSb.Length > 0) boxSlotsDetailSb.Append(';');
                            boxSlotsDetailSb.Append(be.id).Append(':').Append(si).Append(':').Append(g.itemId)
                                .Append(':').Append(g.count).Append(':').Append(g.stackSize);
                            if (g.itemId > 0 && g.count > 0)
                            {
                                boxUsedSlots++;
                                long prev; storageByItem.TryGetValue(g.itemId, out prev);
                                storageByItem[g.itemId] = prev + g.count;
                            }
                            else boxFreeSlots++;
                        }
                    }
                    unchecked { fp = fp * 31 + be.id + be.protoId * 3L + sc.size * 5L; }
                }
                foreach (var kv in storageByItem.OrderBy(k => k.Key))
                {
                    if (boxSb.Length > 0) boxSb.Append(';');
                    boxSb.Append(kv.Key).Append(':').Append(kv.Value);
                }
            }
            catch (Exception e) { inventoryNotes.Add("box_storage=error:" + e.GetType().Name); }
            try
            {
                for (int i = 1; i < f.transport.stationCursor; i++)
                {
                    ref StationComponent st = ref f.transport.stationPool[i];
                    if (st.id != i) continue;
                    stations++;
                    ships += st.workShipCount;
                    stationEnergy += st.energy;
                    if (st.storage != null)
                    {
                        stationCapacity += st.storage.Length;
                        for (int k = 0; k < st.storage.Length; k++)
                        {
                            var sslot = st.storage[k];
                            if (stationSlotSb.Length > 0) stationSlotSb.Append(';');
                            stationSlotSb.Append(st.id).Append(':').Append(k).Append(':').Append(sslot.itemId)
                                .Append(':').Append(sslot.count).Append(':').Append(sslot.max).Append(':')
                                .Append((int)sslot.localLogic).Append(':').Append((int)sslot.remoteLogic);
                            if (sslot.itemId > 0 && sslot.count > 0)
                            {
                                stationUsedSlots++;
                                long prev; storageByItem.TryGetValue(sslot.itemId, out prev);
                                storageByItem[sslot.itemId] = prev + sslot.count;
                            }
                            else stationFreeSlots++;
                            if (sslot.itemId > 0 && (sslot.localOrder > 0 || sslot.remoteOrder > 0 || sslot.keepMode > 0))
                            {
                                var sb = sslot.localOrder > 0 ? stationDemandSb : stationSupplySb;
                                if (sb.Length > 0) sb.Append(';');
                                sb.Append(st.id).Append(':').Append(k).Append(':').Append(sslot.itemId).Append(':')
                                    .Append(sslot.localOrder).Append(':').Append(sslot.remoteOrder).Append(':')
                                    .Append(sslot.keepMode).Append(':').Append((int)sslot.localLogic).Append(':').Append((int)sslot.remoteLogic);
                            }
                        }
                    }
                    if (st.workShipDatas != null)
                        for (int k = 0; k < st.workShipDatas.Length; k++)
                        {
                            var sd = st.workShipDatas[k];
                            if (sd.itemId > 0 && sd.itemCount > 0)
                            {
                                long prev; stationTransitByItem.TryGetValue(sd.itemId, out prev);
                                stationTransitByItem[sd.itemId] = prev + sd.itemCount;
                            }
                        }
                    if (st.workDroneDatas != null)
                        for (int k = 0; k < st.workDroneDatas.Length; k++)
                        {
                            var dd = st.workDroneDatas[k];
                            if (dd.itemId > 0 && dd.itemCount > 0)
                            {
                                long prev; stationTransitByItem.TryGetValue(dd.itemId, out prev);
                                stationTransitByItem[dd.itemId] = prev + dd.itemCount;
                            }
                        }
                    unchecked
                    {
                        fp = fp * 31 + st.id + st.gid * 3L + st.energy * 5L + st.workShipCount * 7L + st.workDroneCount * 11L;
                        if (st.storage != null)
                            for (int k = 0; k < st.storage.Length; k++)
                                fp = fp * 31 + st.storage[k].itemId * 7L + st.storage[k].count * 13L + st.storage[k].inc * 17L +
                                     st.storage[k].max * 19L + (long)st.storage[k].localLogic * 23L + (long)st.storage[k].remoteLogic * 29L;
                    }
                }
            }
            catch (Exception e) { inventoryNotes.Add("station_storage=error:" + e.GetType().Name); }
            // inserter held items and belt cargo (all cargo; skipped visibly on huge worlds)
            var inserterByItem = new Dictionary<int, long>();
            var beltByItem = new Dictionary<int, long>();
            bool detailedCargo = cfg.MaxEntitiesForDetail <= 0 || f.entityCursor <= cfg.MaxEntitiesForDetail;
            if (detailedCargo)
            {
                try
                {
                    int ic = f.factorySystem.inserterCursor;
                    for (int i = 1; i < ic; i++)
                    {
                        ref InserterComponent ins = ref f.factorySystem.inserterPool[i];
                        if (ins.id != i) continue;
                        if (ins.itemId > 0 && ins.itemCount > 0)
                        {
                            long prev; inserterByItem.TryGetValue(ins.itemId, out prev);
                            inserterByItem[ins.itemId] = prev + ins.itemCount;
                        }
                    }
                    var container = f.cargoTraffic.container;
                    if (container != null && container.cargoPool != null)
                    {
                        for (int ci = 0; ci < container.cargoPool.Length; ci++)
                        {
                            var cargo = container.cargoPool[ci];
                            if (cargo.item > 0 && cargo.stack > 0)
                            {
                                long prev; beltByItem.TryGetValue(cargo.item, out prev);
                                beltByItem[cargo.item] = prev + cargo.stack;
                            }
                        }
                    }
                }
                catch (Exception e) { inventoryNotes.Add("belt_inserter_cargo=error:" + e.GetType().Name); }
            }
            else
            {
                inventoryNotes.Add("belt_cargo=skipped:entityCursor>maxEntitiesForDetail");
                inventoryNotes.Add("inserter_holding=skipped:entityCursor>maxEntitiesForDetail");
            }
            // Structure and connection fingerprints cover entities, belt links and inserter endpoints.
            long structureFp = 17, connectionsFp = 17, connEntityFp = 17, connBeltFp = 17, connInserterFp = 17;
            unchecked
            {
                for (int i = 1; i < f.entityCursor; i++)
                {
                    EntityData e = f.entityPool[i];
                    if (e.id != i) continue;
                    long px = (long)Math.Round((double)e.pos.x * 100.0);
                    long py = (long)Math.Round((double)e.pos.y * 100.0);
                    long pz = (long)Math.Round((double)e.pos.z * 100.0);
                    structureFp = structureFp * 31 + e.protoId + e.modelIndex * 3L + px * 5L + py * 7L + pz * 11L;
                    connEntityFp = connEntityFp * 31 + e.beltId * 3L + e.inserterId * 5L + e.stationId * 7L +
                        e.storageId * 11L + e.powerNodeId * 13L + e.powerConId * 17L + e.powerGenId * 19L;
                }
                var traffic = f.cargoTraffic;
                if (traffic != null && traffic.beltPool != null)
                {
                    int bc = Math.Min(traffic.beltCursor, traffic.beltPool.Length);
                    for (int i = 1; i < bc; i++)
                    {
                        ref BeltComponent b = ref traffic.beltPool[i];
                        if (b.id != i) continue;
                        connBeltFp = connBeltFp * 31 + b.outputId + b.backInputId * 3L + b.leftInputId * 5L +
                            b.rightInputId * 7L + b.segPathId * 11L + b.segIndex * 13L + b.segLength * 17L;
                    }
                }
                int insCursor = f.factorySystem.inserterCursor;
                for (int i = 1; i < insCursor; i++)
                {
                    ref InserterComponent ins = ref f.factorySystem.inserterPool[i];
                    if (ins.id != i) continue;
                    connInserterFp = connInserterFp * 31 + ins.pickTarget + ins.insertTarget * 3L +
                        (ins.bidirectional ? 5L : 0L);
                }
                connectionsFp = connEntityFp;
                connectionsFp = connectionsFp * 31 + connBeltFp;
                connectionsFp = connectionsFp * 31 + connInserterFp;
            }
            var transitSb = new StringBuilder();
            foreach (var kv in stationTransitByItem.OrderBy(k => k.Key)) { if (transitSb.Length > 0) transitSb.Append(';'); transitSb.Append(kv.Key).Append(':').Append(kv.Value); }
            var beltSb = new StringBuilder();
            if (detailedCargo) foreach (var kv in beltByItem.OrderBy(k => k.Key)) { if (beltSb.Length > 0) beltSb.Append(';'); beltSb.Append(kv.Key).Append(':').Append(kv.Value); }
            var inserterSb = new StringBuilder();
            if (detailedCargo) foreach (var kv in inserterByItem.OrderBy(k => k.Key)) { if (inserterSb.Length > 0) inserterSb.Append(';'); inserterSb.Append(kv.Key).Append(':').Append(kv.Value); }
            inventoryNotes.Add("targetAcceptCapacity=not_exposed");
            inventoryNotes.Add("assemblerBufferItemLimits=not_exposed");
            row.BoxCapacity = boxCapacity; row.BoxUsedSlots = boxUsedSlots; row.BoxFreeSlots = boxFreeSlots;
            row.BoxSlotDetail = boxSlotsDetailSb.ToString();
            row.StationCapacity = stationCapacity; row.StationUsedSlots = stationUsedSlots; row.StationFreeSlots = stationFreeSlots;
            row.StationSlotDetail = stationSlotSb.ToString();
            row.StationInTransitItems = transitSb.ToString();
            row.BeltItems = beltSb.ToString(); row.InserterItems = inserterSb.ToString();
            row.StructureFingerprint = structureFp.ToString("x16");
            row.ConnectionsFingerprint = connectionsFp.ToString("x16");
            row.ConnectionsEntityFp = connEntityFp.ToString("x16");
            row.ConnectionsBeltFp = connBeltFp.ToString("x16");
            row.ConnectionsInserterFp = connInserterFp.ToString("x16");
            row.StationDemand = stationDemandSb.ToString(); row.StationSupply = stationSupplySb.ToString();
            row.InventoryNotes = string.Join(";", inventoryNotes);
            string products = "", consumes = "";
            try
            {
                int fi = f.index;
                if (fi >= 0 && fi < GameMain.data.statistics.production.factoryStatPool.Length)
                {
                    FactoryProductionStat stat = GameMain.data.statistics.production.factoryStatPool[fi];
                    if (stat != null && stat.productRegister != null && stat.consumeRegister != null)
                    {
                        StringBuilder psb = new StringBuilder(), csb = new StringBuilder();
                        for (int item = 1; item < stat.productRegister.Length; item++)
                        {
                            if (stat.productRegister[item] != 0) { if (psb.Length > 0) psb.Append(';'); psb.Append(item).Append(':').Append(stat.productRegister[item]); }
                            if (stat.consumeRegister[item] != 0) { if (csb.Length > 0) csb.Append(';'); csb.Append(item).Append(':').Append(stat.consumeRegister[item]); }
                        }
                        products = psb.ToString(); consumes = csb.ToString();
                    }
                }
            }
            catch { }
            StringBuilder recipeSb = new StringBuilder();
            foreach (KeyValuePair<int, int> kv in recipeCounts.OrderBy(k => k.Key))
            {
                if (recipeSb.Length > 0) recipeSb.Append(';');
                recipeSb.Append(kv.Key).Append(':').Append(kv.Value);
            }
            StringBuilder storageSb = new StringBuilder();
            foreach (KeyValuePair<int, long> kv in storageByItem.OrderBy(k => k.Key))
            {
                if (storageSb.Length > 0) storageSb.Append(';');
                storageSb.Append(kv.Key).Append(':').Append(kv.Value);
            }
            row.Entities = f.entityCount;
            row.Assemblers = assemblers; row.Active = active; row.Belts = belts; row.Inserters = inserters;
            row.Stations = stations; row.ShipsInTransit = ships; row.StorageBoxes = storageBoxes;
            row.Recipes = recipeSb.ToString();
            row.Cycles = cycles; row.TimeSum = timeSum; row.ExtraTimeSum = extraTimeSum;
            row.ServedSum = servedSum; row.ProducedSum = producedSum; row.NeedsSum = needsSum;
            row.PowerRequired = powerRequired; row.PowerEnergyRequired = energyRequired;
            row.PowerEnergyServed = energyServed; row.PowerEnergyCapacity = energyCapacity;
            row.PowerEnergyStored = energyStored; row.StationEnergy = stationEnergy;
            row.StationStorage = storageSb.ToString(); row.BoxStorage = boxSb.ToString(); row.ProductRegister = products; row.ConsumeRegister = consumes;
            row.BoxSlots = boxSlots;
            row.PowerRequiredW = powerRequired * 60L;
            row.PowerEnergyRequiredW = energyRequired * 60L;
            row.PowerEnergyServedW = energyServed * 60L;
            row.PowerEnergyCapacityW = energyCapacity * 60L;
            row.Fingerprint = fp.ToString("x16");
            row.TickCheckFingerprint = tickFp;
            return row;
        }

        // ---------------- Window measurement ----------------
        private void EnsureMetrics()
        {
            if (metricsReady) return;
            if (!nativeCountersEnabled && cfg.Mode != "M0") return;
            try
            {
                ThreadManager tm = GameMain.logic?.threadController?.threadManager;
                if (tm == null) return;
                long[] mb = tm.performanceCountersOnTaskBegin;
                long[] me = tm.performanceCountersOnTaskEnd;
                long[] wb = tm.performanceCountersOnWorkersTaskBegin;
                long[] we = tm.performanceCountersOnWorkersTaskEnd;
                if (mb == null || me == null || wb == null || we == null) return;
                int[] indices = new int[MetricTasks.Length];
                for (int m = 0; m < MetricTasks.Length; m++)
                {
                    int idx = tm.GetTaskIndexByEnumValue((int)MetricTasks[m]);
                    if (idx < 0 || idx >= mb.Length || idx >= me.Length || idx >= wb.Length || idx >= we.Length)
                    {
                        Record("metricMissing." + MetricNames[m], idx);
                        indices[m] = -1;
                        continue;
                    }
                    indices[m] = idx;
                }
                metricIndices = indices;
                cachedMainBegin = mb; cachedMainEnd = me; cachedWorkerBegin = wb; cachedWorkerEnd = we;
                metricsReady = true;
            }
            catch (Exception e) { Record("metricInitError", e.GetType().Name + ": " + e.Message); }
        }

        private void SampleResource(double offsetSeconds, bool first)
        {
            if (resourceCursor >= MaxResources) { sampleOverflow = true; return; }
            if (cachedProcess == null) return;
            try
            {
                cachedProcess.Refresh();
                if (first) resourceCpuBaseMs = cachedProcess.TotalProcessorTime.TotalMilliseconds;
                ResourceOffsets[resourceCursor] = offsetSeconds;
                ResourceCpuMs[resourceCursor] = cachedProcess.TotalProcessorTime.TotalMilliseconds - resourceCpuBaseMs;
                long ws = cachedProcess.WorkingSet64;
                long pv = cachedProcess.PrivateMemorySize64;
                ResourceWorkingSetValid[resourceCursor] = ws > 0;
                ResourcePrivateValid[resourceCursor] = pv > 0;
                ResourceWorkingSet[resourceCursor] = ws;
                ResourcePrivate[resourceCursor] = pv;
                ResourceManaged[resourceCursor] = GC.GetTotalMemory(false);
                ResourceGc0[resourceCursor] = GC.CollectionCount(0);
                ResourceGc1[resourceCursor] = GC.CollectionCount(1);
                ResourceGc2[resourceCursor] = GC.CollectionCount(2);
                resourceCursor++;
            }
            catch { }
        }

        private object CaptureWorkerBoundary()
        {
            try
            {
                ThreadManager tm = GameMain.logic?.threadController?.threadManager;
                if (tm == null) return null;
                List<object> ws = new List<object>();
                FieldInfo wtField = typeof(ThreadManager).GetField("workerThreads", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Array arr = wtField == null ? null : wtField.GetValue(tm) as Array;
                FieldInfo fThreadIndex = typeof(WorkerThread).GetField("threadIndex", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fParticipant = typeof(WorkerThread).GetField("participantIndex", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fRunning = typeof(WorkerThread).GetField("running", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fProc = typeof(WorkerThread).GetField("runningProcessorIndex", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        object w = arr.GetValue(i);
                        if (w == null) continue;
                        ws.Add(new
                        {
                            index = i,
                            threadIndex = fThreadIndex == null ? -1 : Convert.ToInt32(fThreadIndex.GetValue(w)),
                            participantIndex = fParticipant == null ? -1 : Convert.ToInt32(fParticipant.GetValue(w)),
                            running = fRunning == null ? -1 : Convert.ToInt32(fRunning.GetValue(w)),
                            runningProcessor = fProc == null ? -1 : Convert.ToInt32(fProc.GetValue(w))
                        });
                    }
                }
                return new
                {
                    enabledWorkerThreadCount = tm.enabledWorkerThreadCount,
                    workerThreadCount = arr == null ? 0 : arr.Length,
                    taskCount = tm.taskCount,
                    samplePerformanceCounters = tm.samplePerformanceCounters,
                    threadAffinityStrategy = tm.threadAffinityStrategy.ToString(),
                    workers = ws.ToArray()
                };
            }
            catch (Exception e) { return new { error = e.GetType().Name }; }
        }

        private IEnumerator RunWindow(string name, double seconds)
        {
            WaitForEndOfFrame eof = new WaitForEndOfFrame();
            yield return eof;
            // Any M2 checkpoint due at this boundary would have run in the previous LogicFrame.
            if (!cfg.DisableMetricRead && !cfg.DisableNativeCounters) EnsureMetrics();
            frameCursor = 0; tickCursor = 0; sampleOverflow = false; frameEventFlags = 0;
            resourceCursor = 0;
            double start = Now;
            long startTick = GameMain.gameTick;
            int workersStart = CaptureWorkers();
            TryRecord("workers.boundary." + name + ".start", CaptureWorkerBoundary());
            int workersMid = -1;
            activeWindowName = name;
            windowStartSeconds = start;
            resourceStartSeconds = start;
            recording = true;
            bool useResources = (cfg.Mode == "M1" || cfg.Mode == "M2") && !cfg.DisableResources;
            if (useResources) SampleResource(0, true);
            double lastBoundary = start;
            long lastTick = startTick;
            int feedStartCount = FeedRecords.Count;
            int checkStartScan = CheckpointScans.Count;
            double managedStart = useResources ? GC.GetTotalMemory(false) : 0;
            int gc0Start = useResources ? GC.CollectionCount(0) : 0;
            int gc1Start = useResources ? GC.CollectionCount(1) : 0;
            int gc2Start = useResources ? GC.CollectionCount(2) : 0;
            while (true)
            {
                yield return eof;
                double now = Now;
                long tickNow = GameMain.gameTick;
                if (frameCursor < MaxFrames)
                {
                    FrameIntervals[frameCursor] = (now - lastBoundary) * 1000.0;
                    FrameTicks[frameCursor] = (int)(tickNow - lastTick);
                    FrameFlags[frameCursor] = (byte)frameEventFlags;
                    frameCursor++;
                }
                else sampleOverflow = true;
                frameEventFlags = 0;
                lastBoundary = now;
                lastTick = tickNow;
                if (useResources && now - start - (resourceCursor > 0 ? ResourceOffsets[resourceCursor - 1] : 0) >= 0.5)
                    SampleResource(now - start, false);
                if (workersMid < 0 && now - start >= seconds * 0.5) workersMid = CaptureWorkers();
                if (now - start >= seconds) break;
            }
            recording = false;
            double end = lastBoundary;
            long endTick = lastTick;
            int workersEnd = CaptureWorkers();
            TryRecord("workers.boundary." + name + ".end", CaptureWorkerBoundary());
            if (useResources) SampleResource(end - start, false);
            double managedEnd = useResources ? GC.GetTotalMemory(false) : 0;
            int gc0End = useResources ? GC.CollectionCount(0) : 0;
            int gc1End = useResources ? GC.CollectionCount(1) : 0;
            int gc2End = useResources ? GC.CollectionCount(2) : 0;

            WindowResult wr = new WindowResult
            {
                Name = name, Mode = cfg.Mode, Scenario = cfg.Scenario, Phase = feedPhaseLabel,
                StartTick = startTick, EndTick = endTick, StartOffsetSeconds = start - sessionStartSeconds,
                Seconds = end - start, Frames = frameCursor, Ticks = endTick - startTick,
                UsedNativeCounters = cfg.Mode != "M0" && !cfg.DisableNativeCounters,
                UsedResources = useResources,
                Overflow = sampleOverflow,
                ManagedStart = managedStart, ManagedEnd = managedEnd,
                Gc0 = gc0End - gc0Start, Gc1 = gc1End - gc1Start, Gc2 = gc2End - gc2Start,
                WorkersStart = workersStart, WorkersMid = workersMid, WorkersEnd = workersEnd,
                MetricsReady = cfg.Mode != "M0" && !cfg.DisableNativeCounters && !cfg.DisableMetricRead && metricsReady,
                MetricUnavailableReason = (cfg.Mode == "M0" || cfg.DisableNativeCounters) ? "native counters disabled"
                    : (cfg.DisableMetricRead ? "metric read disabled" : (!metricsReady ? "metric indices unavailable" : "")),
                ResourceNotes = useResources ? "working_set_bytes/private_bytes blank when Process API returns 0 under Mono; managed/GC preserved" : "resource sampling disabled"
            };
            try
            {
                wr.Fps = PerfMath.Rate(wr.Frames, wr.Seconds);
                wr.Tps = PerfMath.Rate(wr.Ticks, wr.Seconds);
                wr.TicksPerFrame = PerfMath.Ratio(wr.Ticks, wr.Frames);
                if (wr.Frames <= 0 || wr.Seconds <= 0) throw new InvalidOperationException("zero duration or frames");
                if (wr.Overflow) throw new InvalidOperationException("sample buffer overflow");
                double[] intervals = new double[wr.Frames];
                Array.Copy(FrameIntervals, intervals, wr.Frames);
                int bad; string why;
                if (!PerfMath.ValidateFrameIntervals(intervals, out bad, out why))
                    throw new InvalidOperationException("frame validation: " + why + " at " + bad);
                wr.FrameMeanMs = PerfMath.Mean(intervals);
                wr.FrameP50Ms = PerfMath.Median(intervals);
                wr.FrameP95Ms = PerfMath.PercentileNearestRank(intervals, 0.95);
                wr.FrameP99Ms = PerfMath.PercentileNearestRank(intervals, 0.99);
                wr.FrameMaxMs = intervals.Max();
                wr.FracOver33 = PerfMath.FractionAbove(intervals, PerfMath.Threshold33);
                wr.FracOver50 = PerfMath.FractionAbove(intervals, PerfMath.Threshold50);
                wr.FracOver100 = PerfMath.FractionAbove(intervals, PerfMath.Threshold100);
                double normalSum = 0, eventSum = 0; List<double> normalList = new List<double>(), eventList = new List<double>();
                for (int i = 0; i < frameCursor; i++)
                {
                    if (FrameFlags[i] != 0) { eventList.Add(FrameIntervals[i]); eventSum += FrameIntervals[i]; }
                    else { normalList.Add(FrameIntervals[i]); normalSum += FrameIntervals[i]; }
                }
                wr.EventFrames = eventList.Count; wr.NormalFrames = normalList.Count;
                wr.EventFrameP50Ms = eventList.Count > 0 ? PerfMath.Median(eventList.ToArray()) : double.NaN;
                wr.NormalFrameP50Ms = normalList.Count > 0 ? PerfMath.Median(normalList.ToArray()) : double.NaN;
                if (cfg.Mode != "M0")
                {
                    if (tickCursor != wr.Ticks) throw new InvalidOperationException("tick sample count " + tickCursor + " != tick delta " + wr.Ticks);
                    long[] ids = new long[wr.Ticks];
                    Array.Copy(TickIds, ids, (int)Math.Min(wr.Ticks, MaxTicks));
                    if (!PerfMath.ValidateTicks(ids, out bad, out why))
                        throw new InvalidOperationException("tick validation: " + why + " at " + bad);
                    double[] walls = new double[wr.Ticks];
                    Array.Copy(TickWall, walls, (int)Math.Min(wr.Ticks, MaxTicks));
                    wr.TickMeanMs = PerfMath.Mean(walls);
                    wr.TickP50Ms = PerfMath.Median(walls);
                    wr.TickP95Ms = PerfMath.PercentileNearestRank(walls, 0.95);
                    wr.TickP99Ms = PerfMath.PercentileNearestRank(walls, 0.99);
                    wr.TickMaxMs = walls.Max();
                }
                for (int i = feedStartCount; i < FeedRecords.Count; i++)
                {
                    if (FeedRecords[i].Tick >= startTick && FeedRecords[i].Tick <= endTick)
                    {
                        wr.FeedEvents++; wr.FeedMs += FeedRecords[i].DurationMs;
                    }
                }
                for (int i = checkStartScan; i < CheckpointScans.Count; i++)
                {
                    CheckpointScanRow scan = CheckpointScans[i];
                    if (scan.WindowName == name && scan.Tick >= startTick && scan.Tick <= endTick)
                    {
                        wr.CheckEvents++; wr.CheckMs += scan.ScanMs;
                    }
                }
                int frameTickSum = 0;
                for (int i = 0; i < frameCursor; i++) frameTickSum += FrameTicks[i];
                if (frameTickSum != wr.Ticks)
                    wr.ValidationError = "frame tick sum " + frameTickSum + " != tick delta " + wr.Ticks;
            }
            catch (Exception e)
            {
                wr.Valid = false;
                wr.ValidationError = e.Message;
            }
            WriteWindowFiles(name, wr);
            WindowResults.Add(wr);
        }

        private static string Csv(string s)
        {
            if (s == null) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private void WriteWindowFiles(string stem, WindowResult wr)
        {
            using (StreamWriter w = new StreamWriter(Path.Combine(runDir, stem + ".frames.csv"), false, new UTF8Encoding(false)))
            {
                w.WriteLine("frame_index,time_ms,interval_ms,ticks_in_frame,event");
                double t = 0;
                for (int i = 0; i < frameCursor; i++)
                {
                    t += FrameIntervals[i];
                    string ev = FrameFlags[i] == 0 ? "" : ((FrameFlags[i] & 1) != 0 ? (FrameFlags[i] & 2) != 0 ? "feed;check" : "feed" : "check");
                    w.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0},{1:F6},{2:F6},{3},{4}", i, t, FrameIntervals[i], FrameTicks[i], ev));
                }
            }
            if (wr.UsedNativeCounters || cfg.Mode == "M1" || cfg.Mode == "M2")
            {
                using (StreamWriter w = new StreamWriter(Path.Combine(runDir, stem + ".ticks.csv"), false, new UTF8Encoding(false)))
                {
                    w.Write("tick,wall_ms");
                    for (int m = 0; m < MetricNames.Length; m++) w.Write("," + MetricNames[m]);
                    w.WriteLine(",event");
                    for (int i = 0; i < tickCursor; i++)
                    {
                        StringBuilder sb = new StringBuilder(160);
                        sb.Append(TickIds[i].ToString(CultureInfo.InvariantCulture));
                        sb.Append(',').Append(TickWall[i].ToString("F6", CultureInfo.InvariantCulture));
                        for (int m = 0; m < MetricNames.Length; m++)
                        {
                            sb.Append(',');
                            double v = TickMetrics[m][i];
                            if (!double.IsNaN(v)) sb.Append(v.ToString("F6", CultureInfo.InvariantCulture));
                        }
                        byte fl = TickFlags[i];
                        string ev = fl == 0 ? "" : ((fl & 1) != 0 ? (fl & 2) != 0 ? "feed;check" : "feed" : "check");
                        sb.Append(',').Append(ev);
                        w.WriteLine(sb.ToString());
                    }
                }
            }
            if (wr.UsedResources)
            {
                using (StreamWriter w = new StreamWriter(Path.Combine(runDir, stem + ".resources.csv"), false, new UTF8Encoding(false)))
                {
                    w.WriteLine("offset_ms,cpu_ms_total,working_set_bytes,private_bytes,managed_bytes,gc0,gc1,gc2,working_set_available,private_available");
                    for (int i = 0; i < resourceCursor; i++)
                        w.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3},{2},{3},{4},{5},{6},{7},{8},{9}",
                            ResourceOffsets[i] * 1000.0, ResourceCpuMs[i],
                            ResourceWorkingSetValid[i] ? ResourceWorkingSet[i].ToString(CultureInfo.InvariantCulture) : "",
                            ResourcePrivateValid[i] ? ResourcePrivate[i].ToString(CultureInfo.InvariantCulture) : "",
                            ResourceManaged[i], ResourceGc0[i], ResourceGc1[i], ResourceGc2[i],
                            ResourceWorkingSetValid[i] ? "true" : "false", ResourcePrivateValid[i] ? "true" : "false"));
                }
            }
            if (cfg.Mode == "M2" && CheckpointRows.Count > 0)
                WriteCheckpointFiles();
        }

        private static readonly HashSet<string> WrittenM2 = new HashSet<string>();

        private void WriteCheckpointFiles()
        {
            if (CheckpointRows.Count == 0 && CheckpointScans.Count == 0) return;
            using (StreamWriter w = new StreamWriter(Path.Combine(runDir, "m2-scans.csv"), false, new UTF8Encoding(false)))
            {
                w.WriteLine("scan_id,tick,phase,kind,window_name,index,scan_ms,row_count");
                foreach (CheckpointScanRow r in CheckpointScans)
                    w.WriteLine(string.Join(",", new[] {
                        r.ScanId.ToString(CultureInfo.InvariantCulture), r.Tick.ToString(CultureInfo.InvariantCulture),
                        Csv(r.Phase), Csv(r.Kind), Csv(r.WindowName), r.Index.ToString(CultureInfo.InvariantCulture),
                        r.ScanMs.ToString("F3", CultureInfo.InvariantCulture), r.RowCount.ToString(CultureInfo.InvariantCulture)
                    }));
            }
            using (StreamWriter w = new StreamWriter(Path.Combine(runDir, "m2-checkpoints.csv"), false, new UTF8Encoding(false)))
            {
                w.WriteLine("tick,phase,kind,index,scan_ms,planet_id,entities,assemblers,active,belts,inserters,stations,ships_in_transit,storage_boxes,recipes,cycles,time_sum,extra_time_sum,served_sum,produced_sum,needs_sum,power_required,power_energy_required,power_energy_served,power_energy_capacity,power_energy_stored,station_energy,station_storage,box_storage,product_register,consume_register,fingerprint,tickcheck_fingerprint,scan_id,box_slots,assembler_buffers,power_required_w,power_energy_required_w,power_energy_served_w,power_energy_capacity_w,box_capacity,box_used_slots,box_free_slots,box_slot_detail,station_capacity,station_used_slots,station_free_slots,station_slot_detail,station_in_transit_items,assembler_buffers_by_recipe,belt_items,inserter_items,structure_fingerprint,connections_fingerprint,station_demand,station_supply,inventory_notes");
                foreach (CheckpointPlanetRow r in CheckpointRows)
                {
                    w.WriteLine(string.Join(",", new[]
                    {
                        r.Tick.ToString(CultureInfo.InvariantCulture), Csv(r.Phase), Csv(r.Kind), r.Index.ToString(CultureInfo.InvariantCulture),
                        "", r.PlanetId.ToString(CultureInfo.InvariantCulture),
                        r.Entities.ToString(CultureInfo.InvariantCulture), r.Assemblers.ToString(CultureInfo.InvariantCulture),
                        r.Active.ToString(CultureInfo.InvariantCulture), r.Belts.ToString(CultureInfo.InvariantCulture),
                        r.Inserters.ToString(CultureInfo.InvariantCulture), r.Stations.ToString(CultureInfo.InvariantCulture),
                        r.ShipsInTransit.ToString(CultureInfo.InvariantCulture), r.StorageBoxes.ToString(CultureInfo.InvariantCulture),
                        Csv(r.Recipes), r.Cycles.ToString(CultureInfo.InvariantCulture), r.TimeSum.ToString(CultureInfo.InvariantCulture),
                        r.ExtraTimeSum.ToString(CultureInfo.InvariantCulture), r.ServedSum.ToString(CultureInfo.InvariantCulture),
                        r.ProducedSum.ToString(CultureInfo.InvariantCulture), r.NeedsSum.ToString(CultureInfo.InvariantCulture),
                        r.PowerRequired.ToString(CultureInfo.InvariantCulture), r.PowerEnergyRequired.ToString(CultureInfo.InvariantCulture),
                        r.PowerEnergyServed.ToString(CultureInfo.InvariantCulture), r.PowerEnergyCapacity.ToString(CultureInfo.InvariantCulture),
                        r.PowerEnergyStored.ToString(CultureInfo.InvariantCulture), r.StationEnergy.ToString(CultureInfo.InvariantCulture),
                        Csv(r.StationStorage), Csv(r.BoxStorage), Csv(r.ProductRegister), Csv(r.ConsumeRegister), Csv(r.Fingerprint),
                        r.TickCheckFingerprint.ToString(CultureInfo.InvariantCulture), r.ScanId.ToString(CultureInfo.InvariantCulture),
                        r.BoxSlots.ToString(CultureInfo.InvariantCulture), Csv(r.AssemblerBuffers),
                        r.PowerRequiredW.ToString(CultureInfo.InvariantCulture), r.PowerEnergyRequiredW.ToString(CultureInfo.InvariantCulture),
                        r.PowerEnergyServedW.ToString(CultureInfo.InvariantCulture), r.PowerEnergyCapacityW.ToString(CultureInfo.InvariantCulture),
                        r.BoxCapacity.ToString(CultureInfo.InvariantCulture), r.BoxUsedSlots.ToString(CultureInfo.InvariantCulture),
                        r.BoxFreeSlots.ToString(CultureInfo.InvariantCulture), Csv(r.BoxSlotDetail),
                        r.StationCapacity.ToString(CultureInfo.InvariantCulture), r.StationUsedSlots.ToString(CultureInfo.InvariantCulture),
                        r.StationFreeSlots.ToString(CultureInfo.InvariantCulture), Csv(r.StationSlotDetail),
                        Csv(r.StationInTransitItems), Csv(r.AssemblerBuffersByRecipe), Csv(r.BeltItems),
                        Csv(r.InserterItems), Csv(r.StructureFingerprint), Csv(r.ConnectionsFingerprint),
                        Csv(r.StationDemand), Csv(r.StationSupply), Csv(r.InventoryNotes)
                    }));
                }
            }
            if (cfg.ComponentDetail && ComponentRows.Count > 0)
            {
                using (StreamWriter w = new StreamWriter(Path.Combine(runDir, "m2-components.csv"), false, new UTF8Encoding(false)))
                {
                    w.WriteLine("tick,planet_id,assembler_id,entity_id,recipe_id,replicating,time,extra_time,cycle_count,extra_cycle_count,served0,produced0,needs0,required_energy,served_all,produced_all,needs_all,scan_id,phase,kind");
                    foreach (CheckpointComponentRow r in ComponentRows)
                        w.WriteLine(string.Join(",", new[]
                        {
                            r.Tick.ToString(CultureInfo.InvariantCulture),
                            r.PlanetId.ToString(CultureInfo.InvariantCulture), r.AssemblerId.ToString(CultureInfo.InvariantCulture),
                            r.EntityId.ToString(CultureInfo.InvariantCulture), r.RecipeId.ToString(CultureInfo.InvariantCulture),
                            r.Replicating ? "1" : "0", r.Time.ToString(CultureInfo.InvariantCulture), r.ExtraTime.ToString(CultureInfo.InvariantCulture),
                            r.CycleCount.ToString(CultureInfo.InvariantCulture), r.ExtraCycleCount.ToString(CultureInfo.InvariantCulture),
                            r.Served0.ToString(CultureInfo.InvariantCulture), r.Produced0.ToString(CultureInfo.InvariantCulture),
                            r.Needs0.ToString(CultureInfo.InvariantCulture), r.RequiredEnergy.ToString(CultureInfo.InvariantCulture),
                            Csv(r.ServedAll), Csv(r.ProducedAll), Csv(r.NeedsAll),
                            r.ScanId.ToString(CultureInfo.InvariantCulture), Csv(r.Phase), Csv(r.Kind)
                        }));
                }
            }
        }

        // ---------------- M2 save / cold load ----------------
        private IEnumerator SaveAndFingerprint()
        {
            string slot = string.IsNullOrEmpty(cfg.SaveSlot) ? cfg.RunId + "-save" : cfg.SaveSlot;
            ResetTimingCounters();
            bool trace = cfg.RunId.StartsWith("trace-save-", StringComparison.Ordinal);
            if (trace) StartSaveTrace();
            double start = Now;
            SetTimingActive(true);
            bool ok;
            double end;
            try
            {
                ok = GameSave.SaveCurrentGame(slot);
            }
            finally
            {
                SetTimingActive(false);
                end = Now;
                if (trace) FinishSaveTrace();
            }
            string main = GameSave.SavePath(slot);
            string side = SaveMetadataStore.SidecarPath(main);
            string mainSha = File.Exists(main) ? HashFile(main) : null;
            string sideSha = File.Exists(side) ? HashFile(side) : null;
            long mainBytes = File.Exists(main) ? new FileInfo(main).Length : -1;
            string sideMainSha = null; string sideContractSha = null; string sideError = null;
            long sideMainBytes = -1; bool contractValid = false;
            if (File.Exists(side))
            {
                try
                {
                    string sideJson = File.ReadAllText(side);
                    sideMainSha = ProbeJson.ExtractJsonString(sideJson, "mainSaveSha256");
                    sideMainBytes = ProbeJson.ExtractJsonLong(sideJson, "mainSaveBytes");
                    JsonValue sd = JsonValue.Parse(sideJson);
                    sideContractSha = sd.Get("contractSha256").AsString();
                    P2Contract contract = P2ContractJson.FromJson(sd.Get("contract"));
                    contractValid = P2ContractJson.ComputeContractSha256(contract) == sideContractSha;
                }
                catch (Exception e) { sideError = e.GetType().Name + ": " + e.Message; }
            }
            bool sidecarMatches = mainSha != null && mainSha == sideMainSha && mainBytes == sideMainBytes;
            int componentStart = ComponentRows.Count;
            List<CheckpointPlanetRow> rows = ScanFactories("save", "save");
            long saveTick = GameMain.gameTick;
            foreach (CheckpointPlanetRow row in rows) { row.Tick = saveTick; row.Phase = "save"; row.Kind = "save"; }
            for (int i = componentStart; i < ComponentRows.Count; i++)
            {
                ComponentRows[i].Tick = saveTick; ComponentRows[i].ScanId = 0;
                ComponentRows[i].Phase = "save"; ComponentRows[i].Kind = "save";
            }
            long totalEntities = rows.Sum(r => r.Entities);
            long cycles = rows.Sum(r => r.Cycles);
            long produced = rows.Sum(r => r.ProducedSum);
            long assemblersTotal = rows.Sum(r => (long)r.Assemblers);
            long beltsTotal = rows.Sum(r => (long)r.Belts);
            long insertersTotal = rows.Sum(r => (long)r.Inserters);
            long stationsTotal = rows.Sum(r => (long)r.Stations);
            long boxesTotal = rows.Sum(r => (long)r.StorageBoxes);
            long boxSlotsTotal = rows.Sum(r => r.BoxSlots);
            string fingerprint = AggregateRowFingerprint(rows);
            string structureFp = string.Join("|", rows.OrderBy(r => r.PlanetId).Select(r => r.StructureFingerprint));
            string connectionsFp = string.Join("|", rows.OrderBy(r => r.PlanetId).Select(r => r.ConnectionsFingerprint));
            string boxStorage = string.Join("|", rows.OrderBy(r => r.PlanetId).Select(r => r.BoxStorage));
            string stationStorage = string.Join("|", rows.OrderBy(r => r.PlanetId).Select(r => r.StationStorage));
            saveSummary = new
            {
                slot, mainPath = main, sidecarPath = side, success = ok, seconds = end - start,
                mainSha256 = mainSha, sidecarSha256 = sideSha, mainBytes, sidecarMainSha256 = sideMainSha,
                sidecarMainBytes = sideMainBytes, sidecarMatches, sidecarContractSha256 = sideContractSha,
                contractSha256 = sideContractSha, sidecarContractValid = contractValid, sidecarError = sideError,
                tick = saveTick, entities = totalEntities, cycles, producedSum = produced, fingerprint,
                structureFingerprint = structureFp, connectionsFingerprint = connectionsFp,
                boxStorage, stationStorage, boxSlots = boxSlotsTotal,
                methods = SnapshotTimingCounters()
            };
            Record("save", saveSummary);
            Check(ok && File.Exists(main) && File.Exists(side), "save wrote main and sidecar");
            Check(mainSha != null && mainSha == sideMainSha && mainBytes == sideMainBytes, "save sidecar matches main hash and size");
            Check(contractValid, "save sidecar frozen contract valid", sideError ?? "contract hash mismatch");
            ProbeJson.WriteFile(Path.Combine(runDir, "saved-fingerprint.json"), new
            {
                runId = cfg.RunId, slot, mainSha256 = mainSha, sidecarSha256 = sideSha, mainBytes,
                sidecarMainSha256 = sideMainSha, sidecarMainBytes = sideMainBytes,
                contractSha256 = sideContractSha, sidecarContractValid = contractValid, sidecarError = sideError,
                tick = saveTick, entities = totalEntities, assemblers = assemblersTotal, belts = beltsTotal,
                inserters = insertersTotal, stations = stationsTotal, storageBoxes = boxesTotal,
                boxSlots = boxSlotsTotal, cycles, producedSum = produced, fingerprint,
                structureFingerprint = structureFp, connectionsFingerprint = connectionsFp,
                boxStorage, stationStorage, rows
            });
            FeatureStateSnapshot("afterSave");
            yield return null;
        }

        private static string AggregateRowFingerprint(List<CheckpointPlanetRow> rows)
        {
            return rows.Aggregate(17L, (h, r) => unchecked(h * 31 + r.PlanetId + r.Entities * 3 + r.Assemblers * 7 + r.Cycles * 11 + r.ProducedSum * 13)).ToString("x16");
        }

        private static object TickOrNull(long value) { return value >= 0 ? (object)value : null; }

        private IEnumerator VerifyColdLoad()
        {
            string slot = cfg.Slot;
            string main = GameSave.SavePath(slot);
            string side = SaveMetadataStore.SidecarPath(main);
            string sha = File.Exists(main) ? HashFile(main) : null;
            long mainBytes = File.Exists(main) ? new FileInfo(main).Length : -1;
            string sideSha = File.Exists(side) ? HashFile(side) : null;
            string sideMainSha = null; long sideMainBytes = -1; string sideContractSha = null; bool contractValid = false;
            if (File.Exists(side))
            {
                try
                {
                    string sideJson = File.ReadAllText(side);
                    sideMainSha = ProbeJson.ExtractJsonString(sideJson, "mainSaveSha256");
                    sideMainBytes = ProbeJson.ExtractJsonLong(sideJson, "mainSaveBytes");
                    JsonValue sd = JsonValue.Parse(sideJson);
                    sideContractSha = sd.Get("contractSha256").AsString();
                    P2Contract contract = P2ContractJson.FromJson(sd.Get("contract"));
                    contractValid = P2ContractJson.ComputeContractSha256(contract) == sideContractSha;
                }
                catch { contractValid = false; }
            }
            bool sidecarMatches = sha != null && sha == sideMainSha && mainBytes == sideMainBytes;
            Check(sidecarMatches, "cold load sidecar matches main hash and size", sidecarMatches + " " + sha + " " + sideMainSha + " " + mainBytes + " " + sideMainBytes);
            Check(contractValid, "cold load frozen contract valid", sideContractSha ?? "missing");
            List<CheckpointPlanetRow> atReady = new List<CheckpointPlanetRow>(ColdReadyRows);
            long atReadyTick = readyTick;
            List<CheckpointPlanetRow> rows = ScanFactories("cold", "cold");
            foreach (CheckpointPlanetRow row in rows) { row.Tick = GameMain.gameTick; row.Phase = "cold"; row.Kind = "cold"; }
            long entities = rows.Sum(r => r.Entities);
            long cycles = rows.Sum(r => r.Cycles);
            long produced = rows.Sum(r => r.ProducedSum);
            string fingerprint = AggregateRowFingerprint(rows);
            string readyFp = AggregateRowFingerprint(atReady);
            string readyStructureFp = string.Join("|", atReady.OrderBy(r => r.PlanetId).Select(r => r.StructureFingerprint));
            string readyConnectionsFp = string.Join("|", atReady.OrderBy(r => r.PlanetId).Select(r => r.ConnectionsFingerprint));
            long readyEntities = atReady.Sum(r => r.Entities);
            long readyAssemblers = atReady.Sum(r => (long)r.Assemblers);
            long readyBelts = atReady.Sum(r => (long)r.Belts);
            long readyInserters = atReady.Sum(r => (long)r.Inserters);
            long readyStations = atReady.Sum(r => (long)r.Stations);
            long readyBoxes = atReady.Sum(r => (long)r.StorageBoxes);
            long readyCycles = atReady.Sum(r => r.Cycles);
            long readyProduced = atReady.Sum(r => r.ProducedSum);
            string expectedPath = Path.Combine(runDir, "expected-saved-fingerprint.json");
            string expectedFp = null; long expectedEnt = -1, expectedAsm = -1, expectedBelts = -1, expectedIns = -1, expectedSt = -1, expectedBox = -1, expectedCycles = -1;
            long expectedPowReq = 0, expectedPowServed = 0, expectedPowCap = 0; bool expectedHasRegisters = false;
            string expectedMainSha = null, expectedSidecarSha = null, expectedContractSha = null;
            long expectedTick = -1;
            bool structureMatches = false, sameTickCompared = false, sameTickStateMatches = false, expectedRowsPresent = false;
            bool readyMatchesExpected = false;
            bool nativeObservation = cfg.ExpectColdLoad && cfg.ColdLoadObservation == "native-first-frame";
            if (File.Exists(expectedPath))
            {
                try
                {
                    string ej = File.ReadAllText(expectedPath);
                    var exactChecks = ExactColdChecks.Read(ej);
                    expectedFp = ProbeJson.ExtractJsonString(ej, "fingerprint");
                    expectedEnt = ProbeJson.ExtractJsonLong(ej, "entities");
                    expectedAsm = ProbeJson.ExtractJsonLong(ej, "assemblers");
                    expectedBelts = ProbeJson.ExtractJsonLong(ej, "belts");
                    expectedIns = ProbeJson.ExtractJsonLong(ej, "inserters");
                    expectedSt = ProbeJson.ExtractJsonLong(ej, "stations");
                    expectedBox = ProbeJson.ExtractJsonLong(ej, "storageBoxes");
                    expectedCycles = ProbeJson.ExtractJsonLong(ej, "cycles");
                    expectedMainSha = ProbeJson.ExtractJsonString(ej, "mainSha256");
                    expectedSidecarSha = ProbeJson.ExtractJsonString(ej, "sidecarSha256");
                    expectedContractSha = ProbeJson.ExtractJsonString(ej, "contractSha256");
                    expectedTick = ProbeJson.ExtractJsonLong(ej, "tick");
                    JsonValue edoc = JsonValue.Parse(ej);
                    JsonValue erowsVal;
                    bool rowsOk = edoc.TryGet("rows", out erowsVal) && erowsVal.Type == JsonValue.Kind.Array;
                    structureMatches = expectedEnt >= 0 && readyEntities == expectedEnt &&
                        readyAssemblers == expectedAsm && readyBelts == expectedBelts &&
                        readyInserters == expectedIns && readyStations == expectedSt && readyBoxes == expectedBox;
                    if (rowsOk && erowsVal.Items.Count > 0)
                    {
                        expectedRowsPresent = true;
                        var expectedRows = new Dictionary<int, JsonValue>();
                        bool dupExpected = false, expectedHasTick = true, expectedAllTicks = true;
                        foreach (JsonValue rv in erowsVal.Items)
                        {
                            JsonValue pv;
                            if (!rv.TryGet("PlanetId", out pv)) { structureMatches = false; continue; }
                            int pid = pv.AsInt();
                            if (expectedRows.ContainsKey(pid)) dupExpected = true;
                            expectedRows[pid] = rv;
                            JsonValue tv;
                            if (rv.TryGet("Tick", out tv)) { if (tv.AsLong() != expectedTick) expectedAllTicks = false; }
                            else expectedHasTick = false;
                            JsonValue ep;
                            if (rv.TryGet("PowerEnergyRequired", out ep)) expectedPowReq += ep.AsLong();
                            if (rv.TryGet("PowerEnergyServed", out ep)) expectedPowServed += ep.AsLong();
                            if (rv.TryGet("PowerEnergyCapacity", out ep)) expectedPowCap += ep.AsLong();
                            if ((rv.TryGet("ProductRegister", out ep) && !string.IsNullOrEmpty(ep.AsString())) ||
                                (rv.TryGet("ConsumeRegister", out ep) && !string.IsNullOrEmpty(ep.AsString())))
                                expectedHasRegisters = true;
                            CheckpointPlanetRow got;
                            if (!atReady.ToDictionary(r => r.PlanetId, r => r).TryGetValue(pid, out got)) { structureMatches = false; continue; }
                            JsonValue v;
                            if (rv.TryGet("Entities", out v) && v.AsLong() != got.Entities) structureMatches = false;
                            if (rv.TryGet("Assemblers", out v) && v.AsInt() != got.Assemblers) structureMatches = false;
                            if (rv.TryGet("Belts", out v) && v.AsInt() != got.Belts) structureMatches = false;
                            if (rv.TryGet("Inserters", out v) && v.AsInt() != got.Inserters) structureMatches = false;
                            if (rv.TryGet("Stations", out v) && v.AsInt() != got.Stations) structureMatches = false;
                            if (rv.TryGet("StorageBoxes", out v) && v.AsInt() != got.StorageBoxes) structureMatches = false;
                            if (rv.TryGet("BoxSlots", out v) && v.AsLong() != got.BoxSlots) structureMatches = false;
                            if (rv.TryGet("StructureFingerprint", out v) && v.Type == JsonValue.Kind.String &&
                                !string.IsNullOrEmpty(v.AsString()) && v.AsString() != got.StructureFingerprint) structureMatches = false;
                            // ConnectionsFingerprint can legitimately change after one logical tick
                            // (inserter targets), so keep it in same-tick state comparison only.
                        }
                        var gotRows = new Dictionary<int, CheckpointPlanetRow>();
                        bool dupGot = false, readyAllTicks = true;
                        foreach (CheckpointPlanetRow gr in atReady)
                        {
                            if (gotRows.ContainsKey(gr.PlanetId)) dupGot = true;
                            gotRows[gr.PlanetId] = gr;
                            if (gr.Tick != atReadyTick) readyAllTicks = false;
                        }
                        if (dupExpected || dupGot || expectedRows.Count == 0 || gotRows.Count == 0) structureMatches = false;
                        if (expectedRows.Count != gotRows.Count) structureMatches = false;
                        readyMatchesExpected = expectedEnt >= 0 && structureMatches &&
                            (expectedMainSha == null || expectedMainSha == sha) &&
                            (expectedSidecarSha == null || expectedSidecarSha == sideSha) &&
                            (expectedContractSha == null || expectedContractSha == sideContractSha) &&
                            (expectedTick < 0 || readyTick >= 0);
                        sameTickCompared = expectedRowsPresent && expectedRows.Count > 0 && gotRows.Count > 0 &&
                            expectedRows.Count == gotRows.Count && !dupExpected && !dupGot &&
                            expectedTick >= 0 && atReadyTick == expectedTick && expectedHasTick && expectedAllTicks &&
                            readyAllTicks && expectedRows.Keys.All(k => gotRows.ContainsKey(k));
                        if (sameTickCompared)
                        {
                            sameTickStateMatches = true;
                            foreach (CheckpointPlanetRow got in atReady)
                            {
                                JsonValue rv; if (!expectedRows.TryGetValue(got.PlanetId, out rv)) { sameTickStateMatches = false; continue; }
                                JsonValue v;
                                if (!rv.TryGet("BoxStorage", out v) || v.AsString() != (got.BoxStorage ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("StationStorage", out v) || v.AsString() != (got.StationStorage ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("AssemblerBuffers", out v) || v.AsString() != (got.AssemblerBuffers ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("AssemblerBuffersByRecipe", out v) || v.AsString() != (got.AssemblerBuffersByRecipe ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("BeltItems", out v) || v.AsString() != (got.BeltItems ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("InserterItems", out v) || v.AsString() != (got.InserterItems ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("Fingerprint", out v) || v.AsString() != (got.Fingerprint ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("StructureFingerprint", out v) || v.AsString() != (got.StructureFingerprint ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("ConnectionsFingerprint", out v) || v.AsString() != (got.ConnectionsFingerprint ?? "")) sameTickStateMatches = false;
                                if (!rv.TryGet("Entities", out v) || v.AsLong() != got.Entities) sameTickStateMatches = false;
                                if (!rv.TryGet("Assemblers", out v) || v.AsInt() != got.Assemblers) sameTickStateMatches = false;
                                if (!rv.TryGet("Active", out v) || v.AsInt() != got.Active) sameTickStateMatches = false;
                                if (!rv.TryGet("Belts", out v) || v.AsInt() != got.Belts) sameTickStateMatches = false;
                                if (!rv.TryGet("Inserters", out v) || v.AsInt() != got.Inserters) sameTickStateMatches = false;
                                if (!rv.TryGet("Stations", out v) || v.AsInt() != got.Stations) sameTickStateMatches = false;
                                if (!rv.TryGet("StorageBoxes", out v) || v.AsInt() != got.StorageBoxes) sameTickStateMatches = false;
                                if (!rv.TryGet("BoxSlots", out v) || v.AsLong() != got.BoxSlots) sameTickStateMatches = false;
                                if (!rv.TryGet("Cycles", out v) || v.AsLong() != got.Cycles) sameTickStateMatches = false;
                                if (!rv.TryGet("ProducedSum", out v) || v.AsLong() != got.ProducedSum) sameTickStateMatches = false;
                                if (!exactChecks.TryGetValue(got.PlanetId, out long value) ||
                                    value != got.TickCheckFingerprint) sameTickStateMatches = false;
                            }
                        }
                    }
                    else structureMatches = structureMatches && expectedEnt >= 0;
                }
                catch (Exception e) { Record("coldExpectedError", e.GetType().Name + ": " + e.Message); structureMatches = false; readyMatchesExpected = false; }
            }
            string readyRowsJson = ProbeJson.Serialize(atReady.OrderBy(r => r.PlanetId).Select(r => new
            {
                r.PlanetId, r.Entities, r.Assemblers, r.Belts, r.Inserters, r.Stations, r.StorageBoxes,
                r.BoxSlots, r.StructureFingerprint, r.ConnectionsFingerprint, r.BoxStorage, r.StationStorage,
                r.AssemblerBuffers, r.Fingerprint, r.Tick, r.ScanId, r.Phase
            }).ToArray());
            object freezeSummary = new
            {
                enabled = cfg.ExpectColdLoad,
                mode = nativeObservation ? "native-first-frame" : "same-tick",
                engaged = coldHoldEngaged,
                skippedFrames = coldHoldSkipCount,
                compensatedTicks = coldHoldCompensatedCount,
                firstRawTick = TickOrNull(coldHoldFirstRawTick),
                firstCompensatedTick = TickOrNull(coldHoldFirstCompTick),
                lastRawTick = TickOrNull(coldHoldLastRawTick),
                lastCompensatedTick = TickOrNull(coldHoldLastCompTick),
                readyTick = atReadyTick,
                savedTick = expectedTick
            };
            object nativeFirstFrameSummary = null;
            if (nativeObservation)
            {
                List<CheckpointPlanetRow> firstRows = new List<CheckpointPlanetRow>(ColdNativeFirstFrameRows);
                nativeFirstFrameSummary = new
                {
                    capturePoint = "LogicFrame.postfix",
                    qualification = PerfStateRules.IsFirstNativeTick(atReadyTick, coldNativeFirstFrameTick)
                        ? "native-first-frame-observation" : "native-delayed-observation",
                    observed = coldNativeFirstFrameObserved && firstRows.Count > 0,
                    readyTick = atReadyTick,
                    firstLogicTick = coldNativeFirstFrameTick,
                    tickAdvance = coldNativeFirstFrameTick - atReadyTick,
                    freezeSkippedFrames = coldHoldSkipCount,
                    activity = new { readyActivity, firstActivity, laterRegisterTick, laterPlanet,
                        laterItem, laterProduct, laterConsumption },
                    entities = firstRows.Sum(r => r.Entities),
                    powerEnergyRequired = firstRows.Sum(r => r.PowerEnergyRequired),
                    powerEnergyServed = firstRows.Sum(r => r.PowerEnergyServed),
                    powerEnergyCapacity = firstRows.Sum(r => r.PowerEnergyCapacity),
                    registerNonEmptyPlanets = firstRows.Count(r => !string.IsNullOrEmpty(r.ProductRegister) || !string.IsNullOrEmpty(r.ConsumeRegister)),
                    rows = firstRows.OrderBy(r => r.PlanetId).ToArray()
                };
            }
            coldLoadSummary = new
            {
                slot, mainPath = main, mainSha256 = sha, expectedSavedSha = cfg.ExpectedSavedSha,
                mainBytes, sidecarSha256 = sideSha, sidecarMatches, contractSha256 = sideContractSha,
                sidecarContractValid = contractValid,
                observationMode = nativeObservation ? "native-first-frame" : "same-tick",
                freeze = freezeSummary,
                nativeFirstFrame = nativeFirstFrameSummary,
                atReady = new
                {
                    tick = atReadyTick, savedTick = expectedTick, entities = readyEntities, assemblers = readyAssemblers,
                    belts = readyBelts, inserters = readyInserters, stations = readyStations, storageBoxes = readyBoxes,
                    cycles = readyCycles, producedSum = readyProduced, fingerprint = readyFp,
                    structureFingerprint = readyStructureFp, connectionsFingerprint = readyConnectionsFp,
                    matchesExpected = readyMatchesExpected, structureMatches,
                    sameTickCompared, sameTickStateMatches, expectedRowsPresent,
                    expectedFingerprint = expectedFp, expectedEntities = expectedEnt,
                    expectedAssemblers = expectedAsm, expectedBelts = expectedBelts, expectedInserters = expectedIns,
                    expectedStations = expectedSt, expectedStorageBoxes = expectedBox, expectedCycles,
                    rows = atReady.OrderBy(r => r.PlanetId).ToArray()
                },
                tick = atReadyTick, entities, expectedEntities = cfg.ExpectedSavedEntities, cycles, expectedCycles,
                continuedCycles = expectedCycles >= 0 ? cycles - expectedCycles : (long?)null,
                continuedCyclesAfterReady = cycles - readyCycles,
                producedSum = produced, continuedProduced = expectedCycles >= 0 ? produced - readyProduced : (long?)null,
                fingerprint, structureFingerprint = readyStructureFp, connectionsFingerprint = readyConnectionsFp,
                readyRowsJson, rows
            };
            Record("coldLoad", coldLoadSummary);
            Check(cfg.ExpectedSavedSha.Length > 0 && string.Equals(sha, cfg.ExpectedSavedSha, StringComparison.OrdinalIgnoreCase),
                "cold load main save sha", sha ?? "missing");
            Check(cfg.ExpectedSavedEntities < 0 || entities == cfg.ExpectedSavedEntities,
                "cold load entity count", entities + " expected " + cfg.ExpectedSavedEntities);
            Check(File.Exists(expectedPath), "cold load expected saved fingerprint present", "expected-saved-fingerprint.json");
            if (File.Exists(expectedPath))
                Check(readyMatchesExpected, "cold load at-ready structure matches saved", readyFp + " expected " + expectedFp + " entities=" + readyEntities + " assemblers=" + readyAssemblers + " belts=" + readyBelts + " inserters=" + readyInserters + " stations=" + readyStations + " boxes=" + readyBoxes);
            if (nativeObservation)
            {
                Check(!coldHoldEngaged && coldHoldSkipCount == 0 && coldHoldCompensatedCount == 0,
                    "cold load native observation did not freeze/compensate",
                    "engaged=" + coldHoldEngaged + " skipped=" + coldHoldSkipCount + " compensated=" + coldHoldCompensatedCount);
                Check(coldNativeFirstFrameObserved && ColdNativeFirstFrameRows.Count > 0,
                    "cold load native first frame observed", "observed=" + coldNativeFirstFrameObserved + " rows=" + ColdNativeFirstFrameRows.Count);
                Check(PerfStateRules.IsFirstNativeTick(atReadyTick, coldNativeFirstFrameTick) &&
                      ColdNativeFirstFrameRows.All(row => row.Tick == coldNativeFirstFrameTick),
                    "cold load native first logic tick must be readyTick + 1",
                    "first=" + coldNativeFirstFrameTick + " ready=" + atReadyTick);
                long firstReq = ColdNativeFirstFrameRows.Sum(r => r.PowerEnergyRequired);
                long firstServed = ColdNativeFirstFrameRows.Sum(r => r.PowerEnergyServed);
                long firstCap = ColdNativeFirstFrameRows.Sum(r => r.PowerEnergyCapacity);
                int firstReg = ColdNativeFirstFrameRows.Count(r =>
                    !string.IsNullOrEmpty(r.ProductRegister) || !string.IsNullOrEmpty(r.ConsumeRegister));
                Check(firstServed > 0 || firstCap > 0 || firstReg > 0,
                    "cold load native first frame transient fields populated",
                    "served=" + firstServed + " cap=" + firstCap + " reg=" + firstReg);
                Check(expectedPowServed <= 0 || firstServed > 0,
                    "cold load native first frame powerEnergyServed repopulated",
                    "first=" + firstServed + " expected=" + expectedPowServed);
                Check(expectedPowReq <= 0 || firstReq > 0,
                    "cold load native first frame powerEnergyRequired repopulated",
                    "first=" + firstReq + " expected=" + expectedPowReq);
                Check(expectedPowCap <= 0 || firstCap > 0,
                    "cold load native first frame powerEnergyCapacity repopulated",
                    "first=" + firstCap + " expected=" + expectedPowCap);
                bool noActivity = readyActivity != null && firstActivity == readyActivity;
                Check(firstReg > 0 || (noActivity && (!expectedHasRegisters || laterRegisterTick > coldNativeFirstFrameTick)),
                    "first native registers present or no machine event with independent evidence",
                    "first=" + firstReg + " expectedRegisters=" + expectedHasRegisters);
            }
            else
            {
                Check(expectedRowsPresent, "cold load expected saved rows present", "rows=" + atReady.Count);
                Check(sameTickCompared, "cold load same-tick compared",
                    "ready=" + atReadyTick + " saved=" + expectedTick + " expectedRows=" + expectedRowsPresent);
                Check(sameTickStateMatches, "cold load same-tick state matches", "ready=" + atReadyTick + " saved=" + expectedTick);
                Check(PerfStateRules.SameTickQualified(expectedTick, expectedTick, atReadyTick, expectedRowsPresent,
                        sameTickCompared, sameTickStateMatches),
                    "cold load same-tick qualification", "ready=" + atReadyTick + " saved=" + expectedTick);
                Check(coldHoldEngaged && coldHoldSkipCount >= 1 && coldHoldCompensatedCount == coldHoldSkipCount,
                    "cold load first-frame freeze compensated",
                    "engaged=" + coldHoldEngaged + " skipped=" + coldHoldSkipCount + " compensated=" + coldHoldCompensatedCount);
                Check(PerfStateRules.FreezeCompensationValid(coldHoldEngaged, coldHoldSkipCount, coldHoldCompensatedCount,
                        expectedTick, coldHoldFirstRawTick, coldHoldFirstCompTick, coldHoldLastRawTick, coldHoldLastCompTick),
                    "cold load freeze tick compensation valid",
                    "first=" + coldHoldFirstRawTick + "->" + coldHoldFirstCompTick + " last=" + coldHoldLastRawTick + "->" + coldHoldLastCompTick);
            }
            ProbeJson.WriteFile(Path.Combine(runDir, "cold-load-fingerprint.json"), coldLoadSummary);
            FeatureStateSnapshot("afterColdLoad");
            yield return null;
        }
    }
}

