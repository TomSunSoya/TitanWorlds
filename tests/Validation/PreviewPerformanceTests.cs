using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Preview;
using TitanWorlds.UI;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static partial class Program
    {
        private static void RegisterPreviewPerformance()
        {
            Run("preview shared suffix matches both checked digests on a 2,560-body contract",
                P5DysonUiTests.WithReferences(PreviewDigestParity));
            Run("preview keeps computation and request authorization separate across replacement and cancellation",
                P5DysonUiTests.WithReferences(PreviewOwnership));
            Run("preview handoff rejects revoked and altered native descriptors after generation",
                P5DysonUiTests.WithReferences(PreviewDescriptorLifetime));
            Run("preview errors retain the body path and never authorize a start",
                P5DysonUiTests.WithReferences(PreviewFailures));
            Run("preview lists preserve all system and tied-body targets at every scroll extent",
                P5DysonUiTests.WithReferences(PreviewRows));
            Run("preview timing excludes background waits from synchronous work", PreviewWaitTiming);
            Run("disposable panel scope keeps grid checks and cannot suppress gameplay registration",
                P5DysonUiTests.WithReferences(PreviewSurfaceLifetime));
            Run("verified number cache preserves canonical text on hits and after saturation", PreviewNumberCache);
            Run("edited and combat preview digests keep their generation fields",
                P5DysonUiTests.WithReferences(DesignerTests.PreviewDigests));
            Run("designer integrates cleanly with 1.1.6 digests, Nebula sync, Dyson gating and preview reflection",
                P5DysonUiTests.WithReferences(DesignerTests.IntegrationWith116));
            Run("designer opens to auto-detected 0.10.x builds while gating central physics and birth flyby",
                P5DysonUiTests.WithReferences(DesignerTests.AutoDetectedCompatibilityMatrix));
            Run("designer edits coexist with wide multi-star sun spans, parallel saves and Dyson limits",
                P5DysonUiTests.WithReferences(DesignerTests.MixedWideDesignerLifecycle));
            Run("designer Nebula sync covers wide contracts, lobby pre-checks, deferred previews and LobbyStart",
                P5DysonUiTests.WithReferences(DesignerTests.NebulaSyncWithDesignerAndWide));
        }

        internal static P2Contract DenseWorld(int count = 20, bool astro = true)
        {
            var settings = NewGameSettings.CreateNaturalGeneration();
            var world = P2Runtime.PrepareNewSurfaceContract(settings.Layout, null, astro);
            foreach (var layout in new[] { world.Profile.PlanetaryLayout, world.NaturalBirthProfile.PlanetaryLayout })
            {
                layout.Primaries = new WeightedCount(16, 16);
                layout.Giants = new WeightedCount(2, 2);
                layout.Moons = new WeightedCount(16, 16);
                layout.RockySizes = new WeightedCount(2, 3);
                layout.GiantSizes = new WeightedCount(2, 2);
            }
            PopulateNaturalContract(world, count);
            Assert(world.TotalBodies == count * 32, "dense contract shape");
            return world;
        }

        private static void PreviewDigestParity()
        {
            foreach (bool astro in new[] { false, true })
            {
                var world = DenseWorld(80, astro);
                world.GameVersion = "preview \U0001F680 \"版本\"\n\\";
                world.Stars[14].Bodies[12].OrbitalPeriodSeconds = BitConverter.Int64BitsToDouble(0x40D4EDC0D746A353);
                void Original()
                {
                    world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
                    world.ContractSha256 = P2ContractJson.ComputeNewWorldHash(world);
                }
                Original();
                string fingerprint = world.InputFingerprint, digest = world.ContractSha256;
                void Shared()
                {
                    world.InputFingerprint = world.ContractSha256 = null;
                    P2ContractJson.ComputePreviewDigests(world, CancellationToken.None);
                    Assert(world.InputFingerprint == fingerprint && world.ContractSha256 == digest, "canonical mismatch");
                }
                Shared();
                // Diagnostic only. Measure both writers on the same thread, after JIT.
                long before = GC.GetAllocatedBytesForCurrentThread();
                Original();
                long split = GC.GetAllocatedBytesForCurrentThread();
                Shared();
                long after = GC.GetAllocatedBytesForCurrentThread();
                Console.WriteLine($"preview digest bytes astro={astro} original={split - before} shared={after - split}");
                Assert(after - split < split - before, "shared writer allocated more than both original writers");

                var stop = new CancellationToken(true);
                Throws<OperationCanceledException>(() => P2ContractJson.ComputePreviewDigests(world, stop));
                Assert(world.InputFingerprint == fingerprint && world.ContractSha256 == digest, "cancelled writer changed world");
                var last = world.Stars.Last().Bodies.Last();
                double period = last.OrbitalPeriodSeconds;
                last.OrbitalPeriodSeconds = double.PositiveInfinity;
                Throws<TitanWorldsGenerationException>(() => P2ContractJson.ComputePreviewDigests(world, CancellationToken.None));
                Assert(world.InputFingerprint == fingerprint && world.ContractSha256 == digest, "partial digest");
                last.OrbitalPeriodSeconds = period;
                Shared();

                // Codec-only stress for the trailing block. Real profile names
                // remain ASCII and are checked separately on import.
                world.NaturalBirthProfile.Name = "测试 \U0001F680 \"A\"";
                Original();
                fingerprint = world.InputFingerprint;
                digest = world.ContractSha256;
                Shared();
            }
        }

        internal static void WaitForAnalysis(PreviewRequest request)
        {
            Assert(SpinWait.SpinUntil(() => request.Analysis.Ready, TimeSpan.FromSeconds(10)), "preview worker timeout");
        }

        private static void PreviewOwnership()
        {
            var queue = new PreviewRequests();
            var template = NewGameSettings.CreateNaturalGeneration();
            template.Expanded = true;
            template.Seed = 12;
            template.StarCount = 20;
            int committed = 0, thread = Environment.CurrentManagedThreadId;
            var old = queue.BeginImmediate(template.Freeze());
            var original = DenseWorld();
            var first = BirthSizeSnapshot(original);
            old.BeginAnalysis(first, original, () => committed += 10);
            Assert(!queue.Complete(old, GalaxyPreview.FromSnapshot(first)) && !queue.TryGetStart(out _),
                "cannot bypass the detached checks");
            queue.Cancel();
            Assert(old.Analysis == null && !queue.CompleteAnalysis(old) && !queue.TryGetStart(out _), "cancelled");
            var readyButStale = queue.BeginImmediate(template.Freeze());
            var second = DenseWorld();
            readyButStale.BeginAnalysis(BirthSizeSnapshot(second), second, () => committed += 10);
            WaitForAnalysis(readyButStale);
            var current = queue.BeginImmediate(template.Freeze());
            Assert(!queue.CompleteAnalysis(readyButStale) && readyButStale.Settings.CentralPreviewFingerprint == null,
                "a superseded result was accepted");
            var world = DenseWorld();
            var snapshot = BirthSizeSnapshot(world);
            string input = world.InputFingerprint, digest = world.ContractSha256;
            world.InputFingerprint = world.ContractSha256 = null;
            current.BeginAnalysis(snapshot, world, () =>
            {
                Assert(thread == Environment.CurrentManagedThreadId, "authorization off the main thread");
                committed++;
            });
            WaitForAnalysis(current);
            Assert(committed == 0 && !queue.TryGetStart(out _), "task completion alone granted start");
            Assert(queue.CompleteAnalysis(current) && queue.TryGetStart(out var frozen) &&
                ReferenceEquals(frozen, current.Settings) && frozen.CentralPreviewFingerprint == input &&
                world.ContractSha256 == digest && queue.Result.TotalBodies == 640 && committed == 1, "wrong completion");
            Assert(!queue.CompleteAnalysis(current) && !queue.Fail(old, "old") && committed == 1,
                "late completion or failure changed a valid result");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PreviewDescriptorLifetime()
        {
            foreach (int scenario in new[] { 0, 1, 2 })
            {
                var original = new GameDesc { galaxySeed = 2, isPeaceMode = true, savedThemeIds = new[] { 1, 2 } };
                var setup = new GalaxySetupHooks.Setup();
                var queue = new PreviewRequests();
                var draft = NewGameSettings.CreateNaturalGeneration();
                draft.Seed = 12;
                draft.StarCount = 20;
                draft.Expanded = true;
                var request = queue.BeginImmediate(draft.Freeze());
                GameDesc scratch = null;
                GalaxySetupHooks.GeneratePreviewForRequest(original, request.Settings, setup, null, descriptor =>
                {
                    scratch = descriptor;
                    var selected = GalaxySetupHooks.PanelPreviewFor(scratch, GenerationContext.Current);
                    Assert(selected.AllowDeferredAnalysis && !selected.FastProbe, "panel selection");
                    selected.DeferredContract = DenseWorld();
                    selected.Preview = BirthSizeSnapshot(selected.DeferredContract);
                    return new GalaxyData { stars = Array.Empty<StarData>() };
                }, request);
                Assert(!GalaxySetupHooks.TryGetSelection(scratch, out _) && GenerationContext.Current == GenerationContext.Vanilla &&
                    setup.Previewed == null && ReferenceEquals(setup.PreviewSource, original), "active scope or early handoff");
                if (scenario == 1) original.isPeaceMode = false;
                if (scenario == 2) setup.ForgetPreview();
                WaitForAnalysis(request);
                if (scenario == 0)
                {
                    Assert(queue.CompleteAnalysis(request) && ReferenceEquals(setup.Previewed, request.Settings) &&
                        queue.TryGetStart(out _), "valid handoff not published");
                }
                else
                {
                    Throws<InvalidOperationException>(() => queue.CompleteAnalysis(request));
                    Assert(queue.Fail(request, "changed") && !queue.TryGetStart(out _) && setup.Previewed == null &&
                        request.Settings.CentralPreviewFingerprint == null, "invalid handoff published");
                }
            }
        }

        private static void PreviewFailures()
        {
            foreach (string suffix in new[] { "orbitRadius", "modX", "seeds" })
            {
                var world = DenseWorld();
                var snapshot = BirthSizeSnapshot(world);
                var body = snapshot.Stars[19].Planets[31];
                if (suffix == "orbitRadius") body.OrbitRadius = 0;
                if (suffix == "modX") body.ModX = double.NaN;
                if (suffix == "seeds") body.InfoSeed++;
                var queue = new PreviewRequests();
                var request = queue.BeginImmediate(NewGameSettings.CreateNaturalGeneration().Freeze());
                request.BeginAnalysis(snapshot, world, () => throw new Exception("failed snapshot authorized"));
                WaitForAnalysis(request);
                try { queue.CompleteAnalysis(request); throw new Exception("invalid preview accepted"); }
                catch (TitanWorldsGenerationException e)
                {
                    string location = suffix == "seeds" ? "p2.stars[19].bodies[31]." : "stars[19].planets[31].";
                    Assert(e.DataPath == location + suffix && queue.Fail(request, e.Reason), "wrong error " + e.DataPath);
                }
                Assert(!queue.TryGetStart(out _) && queue.Status == PreviewStatus.Failed &&
                    request.Settings.CentralPreviewFingerprint == null && request.Analysis == null, "failed result retained");
            }
        }

        private static void PreviewRows()
        {
            var world = DenseWorld(80);
            var snapshot = BirthSizeSnapshot(world);
            // Force a display-only worst case without relaxing the legal generation profile.
            foreach (var planet in snapshot.Stars.SelectMany(s => s.Planets))
                if (planet.Type != "Gas") planet.RealRadius = planet.AstroRadius = 300;
            var preview = GalaxyPreview.FromSnapshot(snapshot);
            var all = new PreviewList(preview, SystemListFilter.All);
            Assert(all.Count == 80 && all[79] == (79, -1), "system addressing");
            Assert(new PreviewList(preview, SystemListFilter.LargeRocky3x).Count == 0, "empty filter");
            var ties = new PreviewList(preview, SystemListFilter.GalaxyLargestRocky);
            var home = new PreviewList(preview, SystemListFilter.BirthLargestRocky);
            Assert(home.Count == 30 && ties.Count == 2400 && ties[0].System == 0 && ties[2399].System == 79,
                "tied targets");
            foreach (var list in new[] { all, ties, home })
            {
                foreach (int height in new[] { 92, 420, 680 })
                {
                    var visited = new bool[list.Count];
                    for (int top = -height - 60; top <= list.Height + height; top += 31)
                    {
                        var (first, end) = list.Visible(top, height);
                        Assert(first >= 0 && first <= end && end <= list.Count &&
                            (end - first) <= 6 + height / list.Stride, "unbounded visible range");
                        for (int i = first; i < end; i++) visited[i] = true;
                        Assert((first == 0 || (first - 1) * list.Stride + list.RowHeight <= top) &&
                            (end == list.Count || end * list.Stride >= top + height), "visible row omitted");
                    }
                    Assert(visited.All(x => x) && list.Visible(list.Height - height, height).End == list.Count,
                        "scrolling dropped a target");
                }
            }
        }

        private static void PreviewNumberCache()
        {
            var numbers = new JsonValue.VerifiedNumbers();
            foreach (double value in new[] { 0.0, -0.0, 1.5, BitConverter.Int64BitsToDouble(0x40D4EDC0D746A353L) })
            {
                string expected = JsonValue.Number(value).ToVerifiedCanonicalJson();
                Assert(numbers.Format(value) == expected && numbers.Format(value) == expected, "cache hit changed spelling");
            }
            for (int i = 0; i < 400; i++)
                Assert(numbers.Format(i / 11.0) == JsonValue.Number(i / 11.0).ToVerifiedCanonicalJson(),
                    "cache capacity changed spelling");
            Throws<FormatException>(() => numbers.Format(double.NaN));
            Throws<FormatException>(() => numbers.Format(double.NegativeInfinity));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PreviewSurfaceLifetime()
        {
            var mode = P2Runtime.Mode;
            var source = new GameDesc { galaxySeed = 1, isPeaceMode = true, savedThemeIds = new[] { 1, 2 } };
            try
            {
                P2Runtime.Mode = P2Runtime.ModeExpandedPreview;
                var settings = NewGameSettings.CreateNaturalGeneration();
                settings.Expanded = true;
                var request = new PreviewRequests().BeginImmediate(settings.Freeze());
                foreach (bool panel in new[] { false, true })
                {
                    GalaxySetupHooks.GeneratePreviewForRequest(source, request.Settings, new GalaxySetupHooks.Setup(), null, scratch =>
                    {
                        var selected = GalaxySetupHooks.PanelPreviewFor(scratch, GenerationContext.Current);
                        Assert(ExpandedSystemGenerator.CanSkipRegistration(scratch, StellarEvolution.None) == panel &&
                            !ExpandedSystemGenerator.CanSkipRegistration(source, StellarEvolution.None), "descriptor-specific panel scope");
                        foreach (var flag in new[] { StellarEvolution.Remnant, StellarEvolution.WhiteDwarfCompanion,
                            StellarEvolution.GiantCompanion, StellarEvolution.Exposed | StellarEvolution.WhiteDwarfCompanion })
                            Assert(!ExpandedSystemGenerator.CanSkipRegistration(scratch, flag),
                                "terrain probe must retain registration for " + flag);
                        P2Runtime.Mode = P2Runtime.ModeExpandedNew;
                        Assert(!ExpandedSystemGenerator.CanSkipRegistration(scratch, StellarEvolution.None), "new game must register");
                        P2Runtime.Mode = P2Runtime.ModeExpandedLoad;
                        Assert(!ExpandedSystemGenerator.CanSkipRegistration(scratch, StellarEvolution.None), "load must register");
                        P2Runtime.Mode = P2Runtime.ModeExpandedPreview;
                        selected.Preview = new GalaxySnapshot();
                        return new GalaxyData { stars = Array.Empty<StarData>() };
                    }, panel ? request : null);
                }

                var planet = (PlanetData)RuntimeHelpers.GetUninitializedObject(typeof(PlanetData));
                planet.type = EPlanetType.Desert;
                planet.radius = 200;
                planet.scale = 1.1f;
                Throws<TitanWorldsGenerationException>(() =>
                    RockyBuildGridPatches.Register(planet, allowMoon: true, validateOnly: true));
                planet.scale = 1.5f;
                RockyBuildGridPatches.Register(planet, allowMoon: true, validateOnly: true);
                Assert(!RockyBuildGridPatches.UsesRefinedGrid(planet), "temporary planet still registered");
                RockyBuildGridPatches.Register(planet, allowMoon: true);
                Assert(RockyBuildGridPatches.UsesRefinedGrid(planet), "runtime grid not registered");
            }
            finally { P2Runtime.Mode = mode; }
        }

        private static void PreviewWaitTiming()
        {
            var time = PreviewTimings.MeasurePhases(0, 250, 260, 30, 3, 2, 20, 380, 1000, 60);
            Assert(time.TotalMilliseconds == 380 && time.SynchronousWorkMilliseconds == 60 &&
                time.DebounceMilliseconds == 250 && time.FrameWaitMilliseconds == 10, "background counted as UI work");
            Throws<ArgumentOutOfRangeException>(() => PreviewTimings.MeasurePhases(0, 250, 260, 0, 0, 0, 0, 280, 1000, 21));
        }
    }

    internal static partial class DesignerTests
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void PreviewDigests()
        {
            foreach (bool astro in new[] { true, false })
            foreach (bool combat in new[] { true, false })
            {
                var world = Generate(DysonDraft(astro), null, combat);
                string input = world.InputFingerprint, digest = world.ContractSha256;
                world.InputFingerprint = world.ContractSha256 = null;
                P2ContractJson.ComputePreviewDigests(world, CancellationToken.None);
                Require(world.InputFingerprint == input && world.ContractSha256 == digest);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void IntegrationWith116()
        {
            // 1. Canonical digest parity for v10 designer contracts (including dysonClearance) with UsesWideSystems false/true.
            foreach (bool wide in new[] { false, true })
            {
                var world = Generate(DysonDraft(true), null, true);
                if (wide)
                {
                    world.Master = MasterDesign.CreateGalacticTemplate(2);
                    world.Master.UsesWideSystems = true;
                    world.Master.Stars[0].Layout = world.Profile;
                    world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
                    world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
                    Require(P2ContractJson.ToCanonicalJson(world).Contains("\"wideLayout\":\"titanworlds-wide-1\""));
                }
                Require(world.UsesDesignerDysonLimits && world.Edits != null);
                string input = world.InputFingerprint, digest = world.ContractSha256;
                P2ContractJson.ComputeStoredDigests(world, out string storedInput, out string storedDigest);
                Require(storedInput == input && storedDigest == digest);
                world.InputFingerprint = world.ContractSha256 = null;
                P2ContractJson.ComputePreviewDigests(world, CancellationToken.None);
                Require(world.InputFingerprint == input && world.ContractSha256 == digest);
            }

            // 2. HostWorldSync.FromSettings + Write/Read round-trips designer Edits cleanly.
            HostWorldSyncTests.Verified(() =>
            {
                var draft = DysonDraft(true);
                var frozen = draft.Freeze();
                var desc = Desc(draft);
                var exported = HostWorldSync.FromSettings(frozen, desc);
                Require(exported.Kind == HostWorldSync.Kind.Settings);
                HostWorldSync.HostWorld restored;
                using (var stream = new MemoryStream())
                {
                    using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true))
                        HostWorldSync.Write(w, exported);
                    stream.Position = 0;
                    using (var r = new BinaryReader(stream))
                        restored = HostWorldSync.Read(r);
                }
                Require(restored.Kind == HostWorldSync.Kind.Settings && restored.Frozen.HasEdits &&
                    restored.Frozen.CopyEdits().ToJson().ToJson() == frozen.CopyEdits().ToJson().ToJson());
            });

            // 3. CentralDysonIntegration.FinishInitialization skips both ApplySystem and ApplyDesignedSingle
            //    for taken-over or wide central hosts even when UsesDesignerDysonLimitsFor(hostId) is true.
            var takenDraft = Draft(2);
            var hostDesc = Desc(takenDraft);
            GalaxyData galaxy = GalacticCentralContractTests.NativeHosts(hostDesc);
            var takenWorld = P2Runtime.PrepareNewSurfaceContract(takenDraft.Layout, takenDraft.Master, false);
            takenWorld.AttachEdits(new GalaxyEdits(takenDraft.Seed, takenDraft.StarCount));
            takenWorld.Edits.Hosts.Add(1, Edit(galaxy.stars[0], StarChoice.F, StarChoice.M));
            takenWorld.Input = new GenerationInput
            {
                AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm,
                Seed = takenDraft.Seed, RequestedStarCount = takenDraft.StarCount,
                ResourceMultiplier = 1, IsPeaceMode = true
            };
            takenWorld.EffectiveThemeIds = new[] { 1, 2 };
            takenWorld.Stars = new StarContract[galaxy.starCount];
            takenWorld.BirthStarId = 1;
            takenWorld.BirthPlanetId = 103;
            try
            {
                var system = CentralMultiStarRuntime.Prepare(galaxy, galaxy.stars[0], hostDesc, takenWorld, false);
                Require(system != null && takenWorld.UsesDesignerDysonLimitsFor(1));
                system.TakenOver = true;
                CentralMultiStarRuntime.Register(galaxy, system);
                P2Runtime.RegisterWorld(galaxy, takenWorld);
                var sphere = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
                sphere.starData = galaxy.stars[0];
                CentralDysonIntegration.FinishInitialization(sphere);
                Require(sphere.minOrbitRadius == 0f && sphere.maxOrbitRadius == 0f && sphere.defOrbitRadius == 0f);

                // Also verify a wide (non-shared sphere) system skips both ApplySystem and ApplyDesignedSingle.
                var wideContract = (CentralMultiStarContract)RuntimeHelpers.GetUninitializedObject(typeof(CentralMultiStarContract));
                typeof(CentralMultiStarContract).GetField("<IsWide>k__BackingField",
                    BindingFlags.Instance | BindingFlags.NonPublic).SetValue(wideContract, true);
                typeof(CentralMultiStarContract).GetField("<Members>k__BackingField",
                    BindingFlags.Instance | BindingFlags.NonPublic).SetValue(wideContract, system.Contract.Members);
                var wideSystem = new CentralMultiStarSystem(galaxy.stars[1], system.VisualMembers, wideContract);
                takenWorld.Edits.Hosts.Add(2, Edit(galaxy.stars[1], StarChoice.G, StarChoice.M));
                Require(!wideSystem.SharesSphere && takenWorld.UsesDesignerDysonLimitsFor(2));
                CentralMultiStarRuntime.Register(galaxy, wideSystem);
                var wideSphere = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
                wideSphere.starData = galaxy.stars[1];
                CentralDysonIntegration.FinishInitialization(wideSphere);
                Require(wideSphere.minOrbitRadius == 0f && wideSphere.maxOrbitRadius == 0f && wideSphere.defOrbitRadius == 0f);
            }
            finally
            {
                P2Runtime.UnregisterWorld(galaxy);
                CentralMultiStarRuntime.Unregister(galaxy);
            }

            // 4. GalaxySetupHooks.GeneratePreview resolves unambiguously with exact 5 parameters for reflection callers.
            MethodInfo method = typeof(GalaxySetupHooks).GetMethod("GeneratePreview",
                BindingFlags.Static | BindingFlags.NonPublic);
            Require(method != null && method.GetParameters().Length == 5);
        }
    }
}
