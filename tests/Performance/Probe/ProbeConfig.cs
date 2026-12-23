using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace TitanWorlds.Performance
{
    internal sealed class ProbeConfig
    {
        internal string RunId = "";
        internal string Build = "";
        internal string Scenario = "";
        internal string Mode = "M0";
        internal string Slot = "";
        internal string SaveSlot = "";
        internal string ColdSourceRun = "";
        internal double WarmupSeconds = 10.0;
        internal double WindowSeconds = 20.0;
        internal int WindowCount = 3;
        internal string WindowNames = "";
        internal double ExtraObservationSeconds = 0;
        internal int RequestedWorkers = 15;
        internal int ExpectedWidth = 3840;
        internal int ExpectedHeight = 2160;
        internal string ExpectedGameVersion = "0.10.35.29659";
        internal string ExpectedUnityVersion = "2022.3.62f3c1";
        internal string ExpectedAssemblySha = "";
        internal string ExpectedProductSha = "";
        internal string ExpectedProductVersion = "1.1.4";
        internal string ExpectedGameRoot = "";
        internal string ExpectedProfileDir = "";
        internal string FeedMode = "none";
        internal int FeedIntervalTicks = 160;
        internal int FeedRemainder = 0;
        internal long FeedStopAfterReadyTicks = -1;
        internal long FeedResumeAfterReadyTicks = -1;
        internal long FeedStopTick = -1;
        internal long FeedResumeTick = -1;
        internal bool FeedClearDuringPause = false;
        internal long FeedSplitTick = -1;
        internal bool FeedDelayedResume = false;
        internal bool PrimeFeed = false;
        internal string CheckPlan = "none"; // none, s2-historical, relative7
        internal long CheckStartTick = 10320;
        internal long CheckEndTick = 11040;
        internal int CheckIntervalTicks = 120;
        internal bool ComponentDetail = false;
        internal string CameraPreset = "surface";
        internal string WindowAction = "steady"; // steady, pause-test, starmap-test
        internal bool SaveAndFingerprint = false;
        internal bool ExpectColdLoad = false;
        internal string ColdLoadObservation = "same-tick"; // same-tick, native-first-frame
        internal string ExpectedSavedSha = "";
        internal long ExpectedSavedEntities = -1;
        internal bool GpuSampledExternally = false;
        internal bool InspectAtReady = false;
        internal bool DiagnosticSmeltConflict = false;
        internal bool DisableNativeCounters = false;
        internal bool DisableMetricRead = false;
        internal bool DisableResources = false;
        internal int MaxEntitiesForDetail = 200000;

        internal static ProbeConfig Load(string path)
        {
            ProbeConfig c = new ProbeConfig();
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) throw new InvalidDataException("Malformed config line: " + line);
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                switch (key)
                {
                    case "runId": c.RunId = value; break;
                    case "build": c.Build = value; break;
                    case "scenario": c.Scenario = value; break;
                    case "mode": c.Mode = value; break;
                    case "slot": c.Slot = value; break;
                    case "saveSlot": c.SaveSlot = value; break;
                    case "coldSourceRun": c.ColdSourceRun = value; break;
                    case "warmupSeconds": c.WarmupSeconds = D(value); break;
                    case "windowSeconds": c.WindowSeconds = D(value); break;
                    case "windowCount": c.WindowCount = I(value); break;
                    case "windowNames": c.WindowNames = value; break;
                    case "extraObservationSeconds": c.ExtraObservationSeconds = D(value); break;
                    case "requestedWorkers": c.RequestedWorkers = I(value); break;
                    case "expectedWidth": c.ExpectedWidth = I(value); break;
                    case "expectedHeight": c.ExpectedHeight = I(value); break;
                    case "expectedGameVersion": c.ExpectedGameVersion = value; break;
                    case "expectedUnityVersion": c.ExpectedUnityVersion = value; break;
                    case "expectedAssemblySha": c.ExpectedAssemblySha = value; break;
                    case "expectedProductSha": c.ExpectedProductSha = value; break;
                    case "expectedProductVersion": c.ExpectedProductVersion = value; break;
                    case "expectedGameRoot": c.ExpectedGameRoot = value; break;
                    case "expectedProfileDir": c.ExpectedProfileDir = value; break;
                    case "feedMode": c.FeedMode = value; break;
                    case "feedIntervalTicks": c.FeedIntervalTicks = I(value); break;
                    case "feedRemainder": c.FeedRemainder = I(value); break;
                    case "feedStopAfterReadyTicks": c.FeedStopAfterReadyTicks = L(value); break;
                    case "feedResumeAfterReadyTicks": c.FeedResumeAfterReadyTicks = L(value); break;
                    case "feedStopTick": c.FeedStopTick = L(value); break;
                    case "feedResumeTick": c.FeedResumeTick = L(value); break;
                    case "feedClearDuringPause": c.FeedClearDuringPause = B(value); break;
                    case "feedSplitTick": c.FeedSplitTick = L(value); break;
                    case "feedDelayedResume": c.FeedDelayedResume = B(value); break;
                    case "primeFeed": c.PrimeFeed = B(value); break;
                    case "checkPlan": c.CheckPlan = value; break;
                    case "checkStartTick": c.CheckStartTick = L(value); break;
                    case "checkEndTick": c.CheckEndTick = L(value); break;
                    case "checkIntervalTicks": c.CheckIntervalTicks = I(value); break;
                    case "componentDetail": c.ComponentDetail = B(value); break;
                    case "cameraPreset": c.CameraPreset = value; break;
                    case "windowAction": c.WindowAction = value; break;
                    case "saveAndFingerprint": c.SaveAndFingerprint = B(value); break;
                    case "expectColdLoad": c.ExpectColdLoad = B(value); break;
                    case "coldLoadObservation": c.ColdLoadObservation = value; break;
                    case "expectedSavedSha": c.ExpectedSavedSha = value; break;
                    case "expectedSavedEntities": c.ExpectedSavedEntities = L(value); break;
                    case "gpuSampledExternally": c.GpuSampledExternally = B(value); break;
                    case "maxEntitiesForDetail": c.MaxEntitiesForDetail = I(value); break;
                    case "inspectAtReady": c.InspectAtReady = B(value); break;
                    case "diagnosticSmeltConflict": c.DiagnosticSmeltConflict = B(value); break;
                    case "disableNativeCounters": c.DisableNativeCounters = B(value); break;
                    case "disableMetricRead": c.DisableMetricRead = B(value); break;
                    case "disableResources": c.DisableResources = B(value); break;
                    default: throw new InvalidDataException("Unknown config key: " + key);
                }
            }
            if (string.IsNullOrEmpty(c.RunId) || string.IsNullOrEmpty(c.Scenario) || string.IsNullOrEmpty(c.Slot))
                throw new InvalidDataException("runId, scenario and slot are required");
            if (c.Mode != "M0" && c.Mode != "M1" && c.Mode != "M2" && c.Mode != "FIX")
                throw new InvalidDataException("Unsupported mode " + c.Mode);
            if (c.WindowCount < 1 || c.WindowSeconds <= 0 || c.WarmupSeconds < 0)
                throw new InvalidDataException("Invalid window configuration");
            if (c.ColdLoadObservation != "same-tick" && c.ColdLoadObservation != "native-first-frame")
                throw new InvalidDataException("Unsupported coldLoadObservation " + c.ColdLoadObservation);
            if (c.ComponentDetail && c.Scenario == "S2")
                throw new InvalidDataException("componentDetail is unsupported for scenario S2");
            if (c.FeedMode != "none" && c.FeedMode != "interval" && c.FeedMode != "phases")
                throw new InvalidDataException("Unsupported feedMode " + c.FeedMode);
            if (c.FeedStopTick < -1 || c.FeedResumeTick < -1)
                throw new InvalidDataException("Invalid negative feedStopTick/feedResumeTick");
            if (c.FeedStopTick >= 0 && c.FeedMode != "phases")
                throw new InvalidDataException("feedStopTick requires feedMode=phases");
            if (c.FeedResumeTick >= 0 && c.FeedStopTick < 0)
                throw new InvalidDataException("feedResumeTick requires feedStopTick");
            if (c.FeedResumeTick >= 0 && c.FeedResumeTick <= c.FeedStopTick)
                throw new InvalidDataException("feedResumeTick must be after feedStopTick");
            if (c.FeedClearDuringPause && (c.FeedMode != "phases" || c.FeedStopTick < 0))
                throw new InvalidDataException("feedClearDuringPause requires phases with absolute feedStopTick");
            if (c.FeedSplitTick < -1)
                throw new InvalidDataException("Invalid negative feedSplitTick");
            if (c.FeedSplitTick >= 0)
            {
                if (c.FeedMode != "phases" || c.FeedStopTick < 0 || c.FeedResumeTick < 0)
                    throw new InvalidDataException("feedSplitTick requires phases with feedStopTick and feedResumeTick");
                if (c.FeedSplitTick <= c.FeedResumeTick)
                    throw new InvalidDataException("feedSplitTick must be after feedResumeTick");
                if (c.FeedIntervalTicks > 0 && c.FeedSplitTick % c.FeedIntervalTicks == c.FeedRemainder)
                    throw new InvalidDataException("feedSplitTick must not coincide with a feed cadence tick");
            }
            if (c.FeedDelayedResume && c.FeedSplitTick < 0)
                throw new InvalidDataException("feedDelayedResume requires feedSplitTick");
            return c;
        }

        private static double D(string v) => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture);
        private static int I(string v) => int.Parse(v, NumberStyles.Integer, CultureInfo.InvariantCulture);
        private static long L(string v) => long.Parse(v, NumberStyles.Integer, CultureInfo.InvariantCulture);
        private static bool B(string v) => v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
    }
}
