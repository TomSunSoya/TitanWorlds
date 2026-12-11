using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.UI;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class SeedHuntUiTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("seed hunter slices across frames, skips rejected seeds and queues an authoritative target",
                P5DysonUiTests.WithReferences(Match));
            run("seed hunter cancellation and exhaustion retain the exact previous preview and settings",
                P5DysonUiTests.WithReferences(StopWithoutMatch));
            run("seed hunter escape, draft edits and panel navigation cancel through the normal handlers",
                P5DysonUiTests.WithReferences(PanelLifecycle));
        }

        private static void Match()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Expanded = true;
            draft.Seed = 81;
            draft.Layout.PlanetaryLayout.BirthSizeSteps = 10;
            var previews = Authorized(draft, out var previous, out var previousSettings);
            var criteria = new SeedHuntCriteria { MinRockyHalfSteps = 10, ExcludeBirthBody = true, Theme = SeedHuntThemeFilter.Lava };
            var session = new SeedHuntSession();
            var template = draft.Freeze();
            template.CentralPreviewFingerprint = "original";
            session.Start(draft.Seed, criteria);
            var probed = new List<FrozenNewGameSettings>();
            GalaxySnapshot Probe(FrozenNewGameSettings candidate)
            {
                Check(candidate.Seed == draft.Seed + probed.Count + 1, "consecutive probe");
                Check(candidate.CentralPreviewFingerprint == null && candidate.CopyLayout().PlanetaryLayout.BirthSizeSteps == 10,
                    "independent candidate from the frozen template");
                candidate.CentralPreviewFingerprint = "probe only";
                probed.Add(candidate);
                if (probed.Count == 1) throw new TitanWorldsGenerationException("Master", "seed", "rejected");
                if (probed.Count == 2) return new GalaxySnapshot { MasterStartBlockReason = "blocked" };
                return Snapshot(probed.Count == 4);
            }

            for (int tick = 1; tick <= 4; tick++)
            {
                GalaxySetupPanel.ScanHuntFrame(session, template, Probe, 0);
                Check(session.Attempts == tick && session.IsRunning == (tick < 4), "one seed at a zero frame budget");
                Check(draft.Seed == 81 && ReferenceEquals(previous, previews.Result) &&
                    previews.TryGetStart(out var current) && ReferenceEquals(previousSettings, current),
                    "probing cannot replace the previously authorized layout");
            }
            Check(session.MatchedSeed == 85 && session.SkippedFailures == 2 && template.CentralPreviewFingerprint == "original",
                "two normal misses/rejections before the matching candidate");
            var text = new Dictionary<GalaxySetupPanel.Number, string> { [GalaxySetupPanel.Number.Seed] = "00081" };
            var errors = new Dictionary<GalaxySetupPanel.Number, string> { [GalaxySetupPanel.Number.Seed] = "old" };
            var target = GalaxySetupPanel.BeginMatchedPreview(session, template, draft, text, errors, previews);
            Check(draft.Seed == 85 && text.Count == 0 && errors.Count == 0 && target.Star == 2 && target.Body == 201 &&
                target.Attempts == 4, "apply exact matched seed and record the target");
            Check(previews.Status == PreviewStatus.Computing && !previews.TryGetStart(out _) &&
                target.Request.Settings.Seed == 85 && target.Request.Settings.CentralPreviewFingerprint == null &&
                !ReferenceEquals(target.Request.Settings, probed[3]), "full preview starts immediately with independent settings");
            var full = GalaxyPreview.FromSnapshot(Snapshot(true));
            Check(previews.Complete(target.Request, full) && previews.TryGetStart(out var ready) &&
                ReferenceEquals(ready, target.Request.Settings) && ReferenceEquals(full, previews.Result),
                "only full preview completion authorizes the hunted seed");
            var nav = new PreviewNavigationState();
            Check(nav.JumpTo(previews.Result.Systems, target.Star, target.Body) && nav.SubView == PreviewSubView.Detail &&
                nav.MatchesBody(2, 201), "authoritative matched body highlight");
        }

        private static void StopWithoutMatch()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Seed = 7284;
            var previews = Authorized(draft, out var previous, out var originalSettings);
            var hunt = new SeedHuntSession();
            var criteria = new SeedHuntCriteria { Theme = SeedHuntThemeFilter.Barren, MaxAttempts = 10 };
            foreach (bool cancel in new[] { true, false })
            {
                hunt.Start(draft.Seed, criteria);
                GalaxySetupPanel.ScanHuntFrame(hunt, draft.Freeze(), _ => Snapshot(false), cancel ? 0 : long.MaxValue);
                if (cancel) hunt.Cancel();
                Check(cancel ? hunt.Cancelled && hunt.Attempts == 1 : hunt.Exhausted && hunt.Attempts == 10,
                    "budget permits multiple seeds and honors the exact limit");
                GalaxySetupPanel.ScanHuntFrame(hunt, draft.Freeze(), _ => throw new Exception("probe after stop"), 0);
                Check(draft.Seed == 7284 && ReferenceEquals(previous, previews.Result) &&
                    previews.TryGetStart(out var settings) && ReferenceEquals(originalSettings, settings),
                    "stopping retained the original authorized seed and preview");
            }
        }

        private static void PanelLifecycle()
        {
            // Unity Input and UI controls are native. Check the actual handler wiring
            // in addition to exercising the scanner, authorization and navigation above.
            foreach (string handler in new[] { "Close", "ChangeMode", "LoadDraft", "ShowProfiles", "ApplyPreset",
                "SchedulePreview", "RefreshNumericPreview" })
                Check(Calls(handler).Contains("CancelHunt"), handler + " must stop a scan");
            string[] tick = Calls("Tick");
            Check(Array.IndexOf(tick, "CancelHunt") >= 0 && Array.IndexOf(tick, "CancelHunt") < Array.IndexOf(tick, "Close") &&
                tick.Contains("TickHunt") && tick.Contains("ComputePreview"), "Escape cancels first and Tick dispatches the full preview");
            Check(Calls("CancelHunt").Contains("Cancel") && Calls("CancelHunt").Contains("FinishHunt"), "cancellation finalizes once");
            Check(Calls("Start").Contains("get_IsRunning") && Calls("RenderStatus").Contains("get_IsRunning"),
                "Start and its button both guard an active scan");
            Check(Calls("TickHunt").Contains("ScanHuntFrame") && Calls("FinishHunt").Contains("BeginMatchedPreview") &&
                Calls("ComputePreview").Contains("JumpToHighlight"), "match dispatch and authoritative auto-jump");
        }

        private static string[] Calls(string handler)
        {
            MethodInfo method = typeof(GalaxySetupPanel).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic);
            var il = P5DysonUiTests.OriginalInstructions(method);
            FieldInfo operand = il[0].GetType().GetField("operand");
            return il.Cast<object>().Select(i => operand.GetValue(i)).OfType<MethodInfo>().Select(m => m.Name).ToArray();
        }

        private static PreviewRequests Authorized(NewGameSettings draft, out GalaxyPreview result, out FrozenNewGameSettings frozen)
        {
            var previews = new PreviewRequests();
            previews.Schedule(draft, 0);
            Check(previews.TryTake(1, out var request), "original preview starts");
            result = GalaxyPreview.FromSnapshot(Snapshot(false));
            Check(previews.Complete(request, result), "original preview completes");
            Check(previews.TryGetStart(out frozen), "original preview authorizes");
            return previews;
        }

        private static GalaxySnapshot Snapshot(bool match) => new GalaxySnapshot
        {
            BirthStarId = 1, BirthPlanetId = 101, StarCount = 2, Stars = new[]
            {
                new StarSnapshot { Id = 1, Planets = new[] { new PlanetSnapshot { Id = 101, Type = "Ocean", Theme = 9, RealRadius = 1000 } } },
                new StarSnapshot { Id = 2, Planets = new[] { new PlanetSnapshot { Id = 201, Type = "Desert", Theme = match ? 9 : 0, RealRadius = 1000 } } }
            }
        };

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
