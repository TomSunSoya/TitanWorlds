using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class MasterSurfaceContractTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("new Master templates alone opt in and profile v8 retains independent 1x and 5x settings", DraftScope);
            run("Master varied contracts freeze sizes and moons across rocky classification and restore every host",
                P5DysonUiTests.WithReferences(FreezeAndRestore));
        }

        private static void DraftScope()
        {
            foreach (int stars in new[] { 1, 2, 3, 4 })
            {
                var draft = NewGameSettings.CreateNewGeneration(astrophysicalRules: null);
                draft.Mode = GenerationMode.Master;
                draft.Master = MasterDesign.CreateVariedSurfaceTemplate(stars);
                var birth = draft.Master.Stars[0].Layout;
                Check(birth.BodiesPerSystem == (stars == 1 ? 14 : 15) && birth.MoonsPerSystem == (stars == 1 ? 5 : 6),
                    "template defaults");
                birth.TerrestrialSizeSteps = 2;
                draft.Layout.TerrestrialSizeSteps = 10;
                draft.Layout.BodiesPerSystem = 11;
                draft.Layout.MoonsPerSystem = 3;
                draft.Layout.MaxMoonsPerParent = 1;
                var read = UserProfileJson.Parse(UserProfileJson.Serialize(draft));
                P2Contract world = P2Runtime.PrepareNewSurfaceContract(read.Layout, read.Master);
                Check(world.UsesVariedSurface == (stars > 1) && world.UsesRefinedSurface, "only the multi-star templates opt in");
                Check(world.LayoutFor(0).TerrestrialSizeSteps == 2 && world.LayoutFor(1).TerrestrialSizeSteps == 10 &&
                    world.LayoutFor(1).BodiesPerSystem == 11 && world.LayoutFor(1).MoonsPerSystem == 3 &&
                    world.LayoutFor(1).MaxMoonsPerParent == 1, "round-trip layout values and explicit 1×");
                draft.Master = MasterDesign.CreateGalacticTemplate(stars);
                var old = UserProfileJson.Parse(UserProfileJson.Serialize(draft));
                Check(P2Runtime.PrepareNewSurfaceContract(old.Layout, old.Master).GeneratorVersion == P2Profile.SurfaceGeneratorVersion,
                    "profile v7 retains fixed gen-5 rules even with multiple stars");
            }
            Check(!P2Runtime.PrepareNewSurfaceContract(P2Profile.CreateNewGeneration(), null).UsesVariedSurface,
                "ordinary expanded profiles have no opt-in");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FreezeAndRestore()
        {
            var draft = NewGameSettings.CreateNewGeneration(astrophysicalRules: null);
            draft.Mode = GenerationMode.Master;
            draft.Master = MasterDesign.CreateVariedSurfaceTemplate(3);
            draft.Master.Stars[0].Layout.TerrestrialSizeSteps = 10;
            draft.Layout.TerrestrialSizeSteps = 4;
            MasterDesign.ApplyVariedSurfaceDefaults(draft.Layout);
            var fixture = GalacticCentralContractTests.Generate(12345678, 20, 3, settings: draft);
            try
            {
                P2Contract world = fixture.World;
                Check(world.Galactic.Systems.Any(row => !row.IsBirth && row.Count == 1), "single-star peripheral host in fixture");
                string before = P2ContractJson.ToCanonicalJson(world);
                foreach (StarContract star in world.Stars)
                {
                    var rocky = star.Bodies.Where(p => !p.Gas && !p.IsMoon).ToArray();
                    Check(rocky.Max(p => p.ActualRadius) == (star.Index == 0 ? 1000 : 400) &&
                        rocky.Select(p => p.ActualRadius).Distinct().Count() > 1, "frozen extent and spread");
                    foreach (BodyContract body in rocky)
                        ContractFactory.ResolveSize(body, world.LayoutFor(star.Index), PlanetSizeCategory.Rocky);
                }
                Check(before == P2ContractJson.ToCanonicalJson(world), "second native classification keeps the exact contract");
                P2Contract restored = P2ContractJson.FromJson(JsonValue.Parse(before));
                var regenerated = GalacticCentralContractTests.Generate(12345678, 20, 3, restored: restored);
                try
                {
                    Check(restored.UsesVariedSurface && P2ContractJson.ToCanonicalJson(restored) == before,
                        "fresh reconstruction keeps serialized sizes, parentage and orbits");
                }
                finally { CentralMultiStarRuntime.Unregister(regenerated.Galaxy); }

                var smallest = restored.Stars[0].Bodies.First(p => !p.Gas && !p.IsMoon);
                smallest.Radius = 275;
                smallest.ActualRadius = 275;
                try { restored.ValidateStructure(); }
                catch (TitanWorldsGenerationException error) when (error.DataPath.EndsWith(".actualRadius")) { return; }
                throw new InvalidOperationException("Expected an off-step radius to fail validation.");
            }
            finally { CentralMultiStarRuntime.Unregister(fixture.Galaxy); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ArchivedGenFive(string mainSave)
        {
            string sidecar = SaveMetadataStore.SidecarPath(mainSave);
            string mainHash = SaveMetadataStore.HashFile(mainSave);
            Check(mainHash == "b681f082446b27eacfe139f4dc776158f8ed96b997cdc563c49e5bd23533b90b" &&
                SaveMetadataStore.HashFile(sidecar) == "e6a5e93e130bd0af6416831c94260c880042a5cce30ede85f1a674dcfc698412",
                "pinned 0.9.0 release Expert combat archive");
            // The file hashes pin the Unity Mono bytes. Exercise the production contract
            // parser directly because hashing reserialized numbers in .NET differs from Mono.
            JsonValue envelope = JsonValue.Parse(File.ReadAllText(sidecar));
            Check(envelope.Get("mainSaveSha256").AsString() == mainHash &&
                envelope.Get("mainSaveBytes").AsLong() == new FileInfo(mainSave).Length &&
                envelope.Get("pluginVersion").AsString() == "0.9.0", "main save pairing and archive provenance");
            P2Contract loaded = P2ContractJson.FromJson(envelope.Get("contract"));
            Check(loaded.Master == null && loaded.GeneratorVersion == P2Profile.SurfaceGeneratorVersion && loaded.UsesRefinedSurface &&
                !loaded.UsesVariedSurface && loaded.UsesCombatLayout && loaded.BirthPlanetId == 102 &&
                loaded.Stars[0].Bodies[1].ParentIndex == 0, "legacy birth moon and generator policy");
            StarContract outer = loaded.Stars[1];
            BodyContract archived = outer.Bodies[0];
            Check(outer.Bodies.Where(body => !body.Gas && !body.IsMoon).All(body => body.ActualRadius == 1000) &&
                outer.Bodies.Where(body => body.IsMoon).Select(body => body.ParentIndex)
                    .SequenceEqual(new[] { 0, 2, 4, 6, 8, 10, 12, 14, 16 }) &&
                archived.ThemeId == 12 && archived.OrbitRadiusAu == 0.3607373535633087 &&
                outer.HiveOrbits.Length == 8, "legacy outer topology");
            var inputs = outer.Bodies.Select(body => new SizeOrbitBody(201 + body.Index,
                body.IsMoon ? body.ParentIndex : -1, body.ActualRadius, (float)body.OrbitRadiusAu)).ToArray();
            Check(SizeOrbitPlanner.Settle(2, 1200, inputs, restore: true)
                .SequenceEqual(inputs.Select(body => body.OrbitRadiusAu)), "legacy frozen orbits survive restoration");
            var planet = new PlanetData { galaxy = new GalaxyData(), type = EPlanetType.Desert, id = 201 };
            SizePatches.ApplyExpandedPlanetSize(planet, archived, loaded.UsesSizeMultipliers);
            ScaledVeinClusters.Register(planet, loaded.UsesVariedSurface);
            Check(planet.realRadius == 1000 && ScaledVeinClusters.UsesCompactClusters(planet) &&
                !ScaledVeinClusters.UsesAreaVeins(planet), "legacy lazy generation keeps compact-only resources");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
