using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class FastProbeTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("seed probes preserve start authorization and release temporary descriptors on success and failure",
                P5DysonUiTests.WithReferences(Authorization));
            run("fast and full finalization agree on valid and rejected Master, combat and layout candidates",
                P5DysonUiTests.WithReferences(ValidationParity));
        }

        private static void Authorization()
        {
            var native = new GameDesc { galaxySeed = 41, isPeaceMode = true, savedThemeIds = new[] { 1, 2 } };
            var setup = new GalaxySetupHooks.Setup();
            var draft = new NewGameSettings { Seed = 42, StarCount = 20 };
            FrozenNewGameSettings original = draft.Freeze();
            var snapshot = new GalaxySnapshot();
            GameDesc working = null;
            GalaxyData scratch = null;
            bool probing = false, reject = false;
            GalaxyData Generate(GameDesc descriptor)
            {
                working = descriptor;
                var selected = GalaxySetupHooks.PanelPreviewFor(working, GenerationContext.Current);
                Check(selected != null && selected.FastProbe == probing && working.galaxySeed == selected.Settings.Seed &&
                    working.starCount == 20 && !ReferenceEquals(working, native), "isolated preview selection");
                if (reject) throw new TitanWorldsGenerationException("Generation", "test", "rejected seed");
                selected.Preview = snapshot;
                scratch = new GalaxyData { stars = Array.Empty<StarData>() };
                return scratch;
            }
            GalaxySnapshot Run(FrozenNewGameSettings settings, GalaxySetupHooks.Setup authorize) =>
                GalaxySetupHooks.GeneratePreview(native, settings, authorize, null, Generate);

            Check(ReferenceEquals(Run(original, setup), snapshot), "authoritative preview result");
            GameDesc authorized = setup.PreviewDescriptor;
            Check(ReferenceEquals(setup.Previewed, original) && authorized.galaxySeed == 42, "original authorization");
            draft.Seed++;
            FrozenNewGameSettings candidate = draft.Freeze();
            probing = true;
            Check(ReferenceEquals(Run(candidate, null), snapshot) && scratch.stars == null, "probe returns snapshot and frees galaxy");
            Check(!GalaxySetupHooks.TryGetSelection(working, out _), "completed probe descriptor released");
            reject = true;
            Rejection(() => Run(candidate, null));
            Check(!GalaxySetupHooks.TryGetSelection(working, out _) && GenerationContext.Current == GenerationContext.Vanilla,
                "failed probe descriptor and generation scope released");
            Check(ReferenceEquals(original, setup.Previewed) && ReferenceEquals(authorized, setup.PreviewDescriptor) &&
                authorized.galaxySeed == 42 && native.galaxySeed == 41, "probes preserve both authorized objects and native seed");
            probing = false;
            Rejection(() => Run(candidate, setup));
            Check(setup.Previewed == null && setup.PreviewDescriptor == null, "failed authoritative replacement revokes start");
        }

        private static void ValidationParity()
        {
            var (galaxy, world) = GalacticCentralContractTests.Generate(12345678, 20, 3);
            try
            {
                // The fixture uses the managed DSP star factories and production contract planner.
                P2Runtime.Mode = P2Runtime.ModeExpandedPreview;
                P2Runtime.BuildingContract = world;
                typeof(P2Runtime).GetField("_buildingStars", BindingFlags.Static | BindingFlags.NonPublic)
                    .SetValue(null, new List<StarContract>(world.Stars));
                void CheckRejected(string expectedPath)
                {
                    var probe = Rejection(() => P2Runtime.FinishGeneration(galaxy, true));
                    var preview = Rejection(() => P2Runtime.FinishGeneration(galaxy, false));
                    Check(probe.DataPath.Contains(expectedPath) && probe.DataPath == preview.DataPath &&
                        probe.Reason == preview.Reason, "both paths must reject at " + expectedPath + ", got " + probe.DataPath);
                }
                string fingerprint = world.InputFingerprint, contractHash = world.ContractSha256;
                world.InputFingerprint = world.ContractSha256 = null;
                Check(ReferenceEquals(P2Runtime.FinishGeneration(galaxy, true), world) && world.InputFingerprint == null &&
                    world.ContractSha256 == null, "successful probe omits both canonical hashes");
                P2Runtime.FinishGeneration(galaxy, false);
                Check(world.InputFingerprint == fingerprint && world.ContractSha256 == contractHash, "full preview hashes restored");

                int index = world.Stars[0].Index;
                world.Stars[0].Index = -1;
                CheckRejected("stars[0].index");
                world.Stars[0].Index = index;
                var location = galaxy.stars[1].uPosition;
                galaxy.stars[1].uPosition = galaxy.stars[0].uPosition;
                CheckRejected("galactic.host[1]");
                galaxy.stars[1].uPosition = location;

                world.Input.IsPeaceMode = false;
                world.Input.Combat = new CombatSnapshot { Aggressiveness = 1 };
                world.UsesCombatLayout = true;
                foreach (StarContract star in world.Stars)
                {
                    star.HiveOrbits = Enumerable.Range(0, 8)
                        .Select(i => new CombatHiveOrbit(2 + i, 6, 25, 33, 1000 + i)).ToArray();
                    galaxy.stars[star.Index].hiveAstroOrbits = Array.ConvertAll(star.HiveOrbits,
                        orbit => new AstroOrbitData { orbitRadius = orbit.RadiusAu });
                }
                P2Runtime.FinishGeneration(galaxy, true);
                P2Runtime.FinishGeneration(galaxy, false);
                galaxy.stars[0].hiveAstroOrbits[7].orbitRadius = 10_000;
                CheckRejected("host 1, hive slot 8");
            }
            finally
            {
                CentralMultiStarRuntime.Unregister(galaxy);
                P2Runtime.ResetPerGeneration();
            }
        }

        private static TitanWorldsGenerationException Rejection(Action generate)
        {
            try { generate(); }
            catch (TitanWorldsGenerationException error) { return error; }
            throw new InvalidOperationException("Expected generation to reject this candidate.");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
