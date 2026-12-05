using System;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class P3SettingsTests
    {
        public static void Register(Action<string, Action> run)
        {
            run("p3 presets are valid and preserve the seed and star count", PresetsAreValid);
            run("p3 switches modes without changing the expert layout", ModeSwitchPreservesLayout);
            run("p3 rejects invalid seed, count, mode and backend settings", InvalidSettingsRejected);
            run("p3 preview debounces edits and refuses stale results", PreviewDebouncesEdits);
            run("p3 cancels preview and allows retry after failure", PreviewCancellationAndRetry);
            run("p3 failed edit clears the accepted preview before a reopen", InvalidEditAndReopen);
            run("p3 rapid presets and modes preserve seed and reject superseded callbacks", RapidPresetChanges);
            run("p3 preview and start use the same immutable settings", PreviewAndStartShareFrozenInput);
            run("p3 preview shows effective sizes, counts, parent IDs and orbit slots", PreviewShowsLayout);
            run("preview distinguishes gas, ice giants and rocky moons using actual native resources", PreviewShowsSizeCategories);
            run("p3 preview timing separates debounce, frame wait and synchronous stages", PreviewTimingPhases);
            run("p3 preview timing preserves tick precision and validates input", PreviewTimingValidation);
        }

        private static void PresetsAreValid()
        {
            var settings = new NewGameSettings { Seed = 24681357, StarCount = 20, Mode = GenerationMode.Expert };
            foreach (GenerationPreset preset in Enum.GetValues<GenerationPreset>())
            {
                GenerationPresets.Apply(settings, preset);
                settings.Validate();
                Assert(settings.Mode == GenerationMode.Expert && settings.Seed == 24681357 && settings.StarCount == 20,
                    "applying a preset preserves the mode, seed, and number of stars");
                Assert(settings.Expanded == (preset != GenerationPreset.Vanilla), "vanilla preset uses stock generation");
                if (!settings.Expanded) continue;
                foreach (int star in new[] { 0, 1 })
                {
                    StarContract plan = ContractFactory.CreateStar(star, 87654, settings.Layout);
                    Assert(plan.Bodies.Length == settings.Layout.BodiesPerSystem, "actual planner accepts the preset");
                }
            }

            GenerationPresets.Apply(settings, GenerationPreset.MoonRich);
            settings.Layout.MoonsPerSystem = 1;
            GenerationPresets.Apply(settings, GenerationPreset.MoonRich);
            Assert(settings.Layout.MoonsPerSystem == 13, "editing a preset's copy does not change the built-in preset");
        }

        private static void ModeSwitchPreservesLayout()
        {
            var settings = new NewGameSettings { Mode = GenerationMode.Expert, Seed = 0 };
            GenerationPresets.Apply(settings, GenerationPreset.Mixed);
            string layout = settings.Layout.ToJson().ToJson(false);
            settings.Mode = GenerationMode.Simple;
            Assert(settings.Freeze().CopyLayout().ToJson().ToJson(false) == layout, "Simple retains Expert settings");
            settings.Mode = GenerationMode.Expert;
            Assert(settings.Freeze().CopyLayout().ToJson().ToJson(false) == layout && settings.Seed == 0,
                "returning to Expert retains the settings including seed zero");
        }

        private static void InvalidSettingsRejected()
        {
            ExpectInvalid(s => s.Seed = -1, "seed");
            ExpectInvalid(s => s.Seed = NewGameSettings.MaxSeed + 1, "seed");
            ExpectInvalid(s => s.StarCount = NewGameSettings.MinStarCount - 1, "starCount");
            ExpectInvalid(s => s.StarCount = NewGameSettings.MaxStarCount + 1, "starCount");
            ExpectInvalid(s => s.Mode = (GenerationMode)99, "mode");
            ExpectInvalid(s => s.Layout.TerrestrialRadius = 510, "profile.terrestrialRadius");
            ExpectInvalid(s => s.Layout.MoonsPerSystem = 3, "profile.primaries");
            ExpectInvalid(s => s.Layout.MoonRadius = 200, "profile.moonRadius");
            ExpectInvalid(s => s.Layout.GasGiantScale = 12, "profile.gasGiantScale");
            ExpectInvalid(s => s.Layout.GeneratorVersionStamp = P2Profile.LegacyGeneratorVersion, "profile.generatorVersion");
        }

        private static void PreviewDebouncesEdits()
        {
            var queue = new PreviewRequests();
            var settings = new NewGameSettings();
            queue.Schedule(settings, 0);
            settings.Seed = 123;
            queue.Schedule(settings, 0.2);
            Assert(!queue.TryTake(0.3, out _), "the quiet period restarts on every edit");
            Assert(queue.TryTake(0.5, out PreviewRequest old) && old.Settings.Seed == 123, "latest seed was taken");
            Assert(queue.Status == PreviewStatus.Computing && !queue.TryGetStart(out _), "in-progress preview cannot start");

            settings.Seed = 456;
            queue.Schedule(settings, 0.6);
            Assert(!queue.Complete(old, MakePreview()) && !queue.Fail(old, "obsolete"), "superseded results are discarded");
            Assert(queue.TryTake(0.9, out PreviewRequest latest) && latest.Settings.Seed == 456, "next edit was taken");
            Assert(queue.Complete(latest, MakePreview()) && queue.Status == PreviewStatus.Succeeded, "newest result published");
            Assert(!queue.Complete(old, MakePreview()) && queue.TryGetStart(out FrozenNewGameSettings input) && input.Seed == 456,
                "stale preview cannot displace the start input");
        }

        private static void PreviewCancellationAndRetry()
        {
            var queue = new PreviewRequests();
            var settings = new NewGameSettings();
            queue.Schedule(settings, 0);
            Assert(queue.TryTake(1, out PreviewRequest request), "preview was taken");
            queue.Cancel();
            Assert(!queue.Complete(request, MakePreview()) && !queue.TryGetStart(out _) && queue.Status == PreviewStatus.Idle,
                "closing the preview invalidates pending work");

            settings.Seed = -1;
            queue.Schedule(settings, 2);
            Assert(queue.Status == PreviewStatus.Failed && queue.Error.Contains("seed") && !queue.TryTake(3, out _),
                "invalid input fails without scheduling generation");
            settings.Seed = 42;
            queue.Schedule(settings, 3);
            Assert(queue.TryTake(4, out request) && queue.Fail(request, "Generation failed."), "runtime failure is reported");
            Assert(queue.Error == "Generation failed." && !queue.TryGetStart(out _), "failure prevents starting");
            queue.Schedule(settings, 5);
            Assert(queue.TryTake(6, out request) && queue.Complete(request, MakePreview()) && queue.TryGetStart(out _),
                "a valid retry can succeed");
        }

        private static void PreviewAndStartShareFrozenInput()
        {
            var queue = new PreviewRequests();
            var settings = new NewGameSettings { Seed = NewGameSettings.MaxSeed, StarCount = 80 };
            GenerationPresets.Apply(settings, GenerationPreset.Mixed);
            queue.Schedule(settings, 0);
            settings.Seed = 1;
            settings.Layout.MoonsPerSystem = 1;
            Assert(queue.TryTake(1, out PreviewRequest request), "valid preview was scheduled");
            P2Profile previewLayout = request.Settings.CopyLayout();
            StarContract previewPlan = ContractFactory.CreateStar(0, 42, previewLayout);
            previewLayout.MoonsPerSystem = 1;
            Assert(queue.Complete(request, MakePreview()) && queue.TryGetStart(out _), "successful preview permits starting");
            queue.TryGetStart(out FrozenNewGameSettings startInput);
            Assert(ReferenceEquals(request.Settings, startInput) && startInput.Seed == NewGameSettings.MaxSeed && startInput.StarCount == 80,
                "start consumes the exact frozen input even after editable settings change");
            StarContract startPlan = ContractFactory.CreateStar(0, 42, startInput.CopyLayout());
            Assert(previewPlan.Bodies.Length == startPlan.Bodies.Length &&
                previewPlan.Bodies.Zip(startPlan.Bodies).All(pair => pair.First.Index == pair.Second.Index &&
                pair.First.ParentOrdinal == pair.Second.ParentOrdinal && pair.First.OrbitIndex == pair.Second.OrbitIndex &&
                pair.First.Radius == pair.Second.Radius), "same P2 body identities, parents, orbits and radii");
        }

        private static void InvalidEditAndReopen()
        {
            var queue = new PreviewRequests();
            var draft = new NewGameSettings { Seed = 24681357, StarCount = 20 };
            GenerationPresets.Apply(draft, GenerationPreset.LargeWorlds);
            queue.Schedule(draft, 0);
            Assert(queue.TryTake(1, out PreviewRequest accepted) && queue.Complete(accepted, MakePreview()) &&
                queue.TryGetStart(out _), "the current valid draft can start");

            draft.Layout.MoonsPerSystem = 1;
            queue.Schedule(draft, 2);
            Assert(queue.Status == PreviewStatus.Failed && queue.Error != null && queue.Result == null &&
                !queue.TryGetStart(out _) && !queue.TryTake(3, out _), "invalid draft revokes the old result and start input");
            Assert(!queue.Fail(accepted, "obsolete") && !queue.Complete(accepted, MakePreview()),
                "stale callbacks cannot replace the current validation failure");

            queue.Cancel();
            Assert(queue.Status == PreviewStatus.Idle && queue.Error == null && queue.Result == null,
                "closing clears the current request, result, and error");
            Assert(draft.Seed == 24681357 && draft.Layout.MoonsPerSystem == 1,
                "closing keeps the edited draft for a later reopen");
            queue.Schedule(draft, 4);
            Assert(queue.Status == PreviewStatus.Failed && !queue.TryGetStart(out _),
                "reopening revalidates the retained invalid draft");
            draft.Layout.MoonsPerSystem = 5;
            queue.Schedule(draft, 5);
            Assert(queue.TryTake(6, out PreviewRequest retry) && queue.Complete(retry, MakePreview()) &&
                queue.TryGetStart(out FrozenNewGameSettings recovered) && ReferenceEquals(retry.Settings, recovered),
                "editing the retained draft restores a fresh, frozen start input");
        }

        private static void RapidPresetChanges()
        {
            var queue = new PreviewRequests();
            var draft = new NewGameSettings { Seed = 12345678, StarCount = 80 };
            GenerationPresets.Apply(draft, GenerationPreset.MorePlanets);
            queue.Schedule(draft, 0);
            Assert(queue.TryTake(0.25, out PreviewRequest first), "first request reaches its debounce boundary");

            draft.Mode = GenerationMode.Expert;
            GenerationPresets.Apply(draft, GenerationPreset.LargeWorlds);
            queue.Schedule(draft, 0.3);
            draft.Mode = GenerationMode.Simple;
            GenerationPresets.Apply(draft, GenerationPreset.MoonRich);
            queue.Schedule(draft, 0.4);
            Assert(!queue.TryTake(0.64, out _), "rapid presets use the most recent quiet interval");
            Assert(queue.TryTake(0.66, out PreviewRequest latest), "latest preset is ready");
            P2Profile layout = latest.Settings.CopyLayout();
            Assert(latest.Settings.Mode == GenerationMode.Simple && latest.Settings.Seed == 12345678 &&
                latest.Settings.StarCount == 80 && layout.BodiesPerSystem == 18 && layout.MoonsPerSystem == 13,
                "latest preview sees only the final mode and preset, preserving the seed and count");
            GalaxyPreview expected = MakePreview();
            Assert(queue.Complete(latest, expected), "latest preset result was accepted");
            Assert(!queue.Complete(first, MakePreview()) && !queue.Fail(first, "obsolete"),
                "superseded success and failure cannot overwrite a newer success");
            Assert(queue.Status == PreviewStatus.Succeeded && queue.Error == null && ReferenceEquals(queue.Result, expected) &&
                queue.TryGetStart(out FrozenNewGameSettings start) && ReferenceEquals(start, latest.Settings),
                "the newer result and identical frozen start input survive stale callbacks");
        }

        private static void PreviewTimingPhases()
        {
            // A nonzero unaccounted interval represents descriptor preparation,
            // cleanup, and callback work included in synchronous wall time.
            PreviewTimings timing = PreviewTimings.Measure(100000, 125500, 127200,
                450, 325, 25, 250, 128600, 100000);
            Near(255, timing.DebounceMilliseconds, "debounce wait");
            Near(17, timing.FrameWaitMilliseconds, "next-frame wait");
            Near(4.5, timing.TopologyMilliseconds, "topology");
            Near(3.25, timing.ValidationMilliseconds, "validation");
            Near(0.25, timing.DisplayModelMilliseconds, "display model");
            Near(3.5, timing.ValidationAndDisplayMilliseconds, "validation and display combined");
            Near(2.5, timing.ControlsRefreshMilliseconds, "controls");
            Near(14, timing.SynchronousWorkMilliseconds, "whole synchronous work");
            Near(286, timing.TotalMilliseconds, "total request latency");
            Assert(timing.UnityFrameMilliseconds == null, "missing Unity frame sample stays absent");
            PreviewTimings withFrame = timing.WithUnityFrame(33.3);
            Assert(withFrame.UnityFrameMilliseconds == 33.3 && timing.UnityFrameMilliseconds == null,
                "optional Unity frame sample leaves the earlier timing immutable");
            Near(timing.TotalMilliseconds, withFrame.TotalMilliseconds, "Unity frame sample does not alter elapsed latency");
        }

        private static void PreviewTimingValidation()
        {
            const long uptime = long.MaxValue - 4;
            PreviewTimings timing = PreviewTimings.Measure(uptime, uptime + 1, uptime + 2,
                1, 0, 0, 0, uptime + 4, 1000, 0);
            Near(1, timing.DebounceMilliseconds, "duration preserves one tick late in a long uptime");
            Near(4, timing.TotalMilliseconds, "total preserves four ticks late in a long uptime");
            Assert(timing.UnityFrameMilliseconds == 0, "zero-length synthetic Unity frame is representable");
            ExpectArgumentError(() => PreviewTimings.Measure(0, 1, 2, 0, 0, 0, 0, 3, 0));
            ExpectArgumentError(() => PreviewTimings.Measure(0, 2, 1, 0, 0, 0, 0, 3, 1000));
            ExpectArgumentError(() => PreviewTimings.Measure(0, 1, 2, 0, -1, 0, 0, 3, 1000));
            ExpectArgumentError(() => timing.WithUnityFrame(double.NaN));
            ExpectArgumentError(() => timing.WithUnityFrame(double.PositiveInfinity));
            ExpectArgumentError(() => timing.WithUnityFrame(-1));
        }

        private static void PreviewShowsLayout()
        {
            GalaxyPreview preview = MakePreview();
            Assert(preview.StarCount == 1 && preview.TotalBodies == 3 && preview.TerrestrialPrimaries == 1 &&
                preview.GasGiants == 1 && preview.Moons == 1, "classification counts include all bodies exactly once");
            Assert(preview.Sizes.Select(s => s.Radius).SequenceEqual(new double[] { 100, 260, 880 }),
                "effective radius histogram groups nominal values without exposing float roundoff");
            OrbitPreview moon = preview.Systems[0].Bodies[2];
            Assert(moon.IsMoon && moon.IsBirth && moon.ParentId == 102 && moon.OrbitIndex == 2 && moon.OrbitRadius == 0.02,
                "orbit display retains parent, local orbit index and actual orbital distance");
        }

        private static GalaxyPreview MakePreview()
        {
            return GalaxyPreview.FromSnapshot(new GalaxySnapshot
            {
                StarCount = 1,
                BirthPlanetId = 103,
                Stars = new[]
                {
                    new StarSnapshot
                    {
                        Id = 1,
                        Planets = new[]
                        {
                            new PlanetSnapshot { Id = 101, Type = "Desert", OrbitIndex = 1, RealRadius = 259.999985 },
                            new PlanetSnapshot { Id = 102, Type = "Gas", OrbitIndex = 2, RealRadius = 880,
                                GasItems = new[] { 1120, 1121 } },
                            new PlanetSnapshot { Id = 103, Type = "Ocean", OrbitAround = 2, ParentPlanetId = 102,
                                OrbitIndex = 2, OrbitRadius = 0.02, RealRadius = 100 }
                        }
                    }
                }
            });
        }

        private static void PreviewShowsSizeCategories()
        {
            GalaxyPreview preview = GalaxyPreview.FromSnapshot(new GalaxySnapshot
            {
                StarCount = 1, BirthPlanetId = 101,
                Stars = new[]
                {
                    new StarSnapshot { Id = 1, Planets = new[]
                    {
                        new PlanetSnapshot { Id = 101, Type = "Ocean", RealRadius = 200,
                            OrbitAround = 2, ParentPlanetId = 102 },
                        new PlanetSnapshot { Id = 102, Type = "Gas", RealRadius = 1600, GasItems = new[] { 1120, 1121 } },
                        new PlanetSnapshot { Id = 103, Type = "Gas", RealRadius = 1600, GasItems = new[] { 1011, 1120 } },
                        new PlanetSnapshot { Id = 104, Type = "Desert", RealRadius = 500 },
                        new PlanetSnapshot { Id = 105, Type = "Ice", RealRadius = 200,
                            OrbitAround = 3, ParentPlanetId = 104 }
                    } }
                }
            });
            Assert(preview.TotalBodies == 5 && preview.GasGiants == 2 && preview.GasGiantBodies == 1 && preview.IceGiantBodies == 1,
                "the native Gas type is split into actual gas and ice resources without changing total counts");
            Assert(preview.CategorySizes.Sum(size => size.Count) == 5 &&
                preview.CategorySizes.Count(size => size.Radius == 1600) == 2,
                "equal giant radii retain distinct gas and ice category distributions");
            OrbitPreview[] bodies = preview.Systems[0].Bodies.ToArray();
            Assert(bodies[0].IsBirth && bodies[0].SizeMultiplier == 1 && bodies[4].IsMoon && bodies[4].SizeMultiplier == 1,
                "birth and rocky moon display their actual fixed native size");
            Assert(bodies[4].SizeCategory == PlanetSizeCategory.Rocky && bodies[3].SizeMultiplier == 2.5,
                "a rocky Ice theme is not an ice giant and rocky primary multiplier uses the rocky baseline");
        }

        private static void ExpectInvalid(Action<NewGameSettings> change, string path)
        {
            var settings = new NewGameSettings { Expanded = true };
            change(settings);
            try { settings.Freeze(); }
            catch (TitanWorldsGenerationException e) when (e.DataPath == path) { return; }
            throw new InvalidOperationException("Expected validation to reject " + path + ".");
        }

        private static void Assert(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }

        private static void ExpectArgumentError(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Expected the timing model to reject invalid timestamps or durations.");
        }

        private static void Near(double expected, double actual, string description)
        {
            Assert(Math.Abs(expected - actual) < 0.000001, description + " differs from the expected milliseconds");
        }
    }
}
