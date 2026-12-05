using System;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static partial class Program
    {
        private static void RegisterNaturalLayouts()
        {
            NaturalLayoutPlannerTests.Register(Run);
            NaturalLayoutEditorTests.Register(Run);
            Run("layout profile v10 preserves exact birth and weighted outside controls", NaturalUserProfile);
            Run("v11 profiles round-trip independent random sizes in the birth and outer systems", RandomSizeUserProfile);
            Run("layout contract freezes per-host counts and validates the selected size distribution", NaturalSaveContract);
            Run("layout orbit compaction preserves moon envelopes and rejects insufficient space", NaturalOrbitCompact);
        }

        private static void NaturalUserProfile()
        {
            var settings = NewGameSettings.CreateNaturalGeneration();
            settings.Seed = 12;
            settings.StarCount = 20;
            settings.Mode = GenerationMode.Master;
            settings.Master = MasterDesign.CreateVariedSurfaceTemplate(4);
            settings.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(randomizeAllSizes: false);
            var birth = PlanetaryLayout.CreateBirth(randomizeAllSizes: false);
            birth.Primaries = new WeightedCount(10, 10);
            birth.Giants = new WeightedCount(3, 3);
            birth.Moons = new WeightedCount(14, 14);
            birth.GiantSizes = new WeightedCount(10, 10);
            settings.Master.Stars[0].Layout.PlanetaryLayout = birth;
            settings.Layout.PlanetaryLayout.Moons.Weights[0] = 87;

            string json = UserProfileJson.Serialize(settings);
            Equal(UserProfileJson.NaturalLayoutSchemaVersion, JsonValue.Parse(json).Get("schemaVersion").AsInt(), "Expected the exact frozen layout value.");
            NewGameSettings restored = UserProfileJson.Parse(json);
            Equal(json, UserProfileJson.Serialize(restored), "Expected the exact frozen layout value.");
            Equal(14, restored.Master.Stars[0].Layout.PlanetaryLayout.Moons.Minimum, "Expected the exact frozen layout value.");
            Equal(87, restored.Layout.PlanetaryLayout.Moons.Weights[0], "Expected the exact frozen layout value.");
            restored.Layout.PlanetaryLayout.Moons.Weights[0] = 0;
            Equal(87, settings.Layout.PlanetaryLayout.Moons.Weights[0], "Expected the exact frozen layout value.");
            restored.Master.Stars[0].Layout.PlanetaryLayout.GiantSizes = new WeightedCount(2, 10);
            Throws<TitanWorldsGenerationException>(restored.Validate);
        }

        private static void NaturalSaveContract()
        {
            var profile = P2Profile.CreateNewGeneration();
            profile.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(randomizeAllSizes: false);
            profile.PlanetaryLayout.Primaries = new WeightedCount(1, 1);
            profile.PlanetaryLayout.Giants = new WeightedCount(0, 0);
            profile.PlanetaryLayout.Moons = new WeightedCount(0, 0);
            profile.PlanetaryLayout.RockySizes = new WeightedCount(10, 10);
            var world = P2Runtime.PrepareNewSurfaceContract(profile, null, false);
            world.Input = new GenerationInput
            {
                Seed = 12, RequestedStarCount = 20, IsPeaceMode = true,
                AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm, EffectiveThemeIds = new[] { 1, 2, 11 }
            };
            world.EffectiveThemeIds = world.Input.EffectiveThemeIds;
            world.BirthStarId = 1;
            world.Stars = Enumerable.Range(0, 20).Select(index =>
                ContractFactory.CreateStar(index, 8101 + index, world.LayoutFor(index), world.Input.Seed)).ToArray();
            foreach (StarContract system in world.Stars)
            foreach (BodyContract body in system.Bodies)
            {
                if (body.Gas)
                    ContractFactory.ResolveSize(body, world.LayoutFor(system.Index), PlanetSizeCategory.GasGiant);
                body.ThemeId = body.Birth ? 1 : body.Gas ? 2 : 11;
                body.OrbitRadiusAu = body.IsMoon ? (float)(0.2 * body.MoonSlot) : body.OrbitIndex;
                body.OrbitalPeriodSeconds = 1200 + body.Index;
            }
            world.BirthPlanetId = ContractFactory.BirthPlanetId(world.Stars[0]);
            world.ValidateStructure();
            world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
            world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
            string json = P2ContractJson.ToCanonicalJson(world);
            P2Contract reload = P2ContractJson.FromJson(JsonValue.Parse(json));
            Equal(json, P2ContractJson.ToCanonicalJson(reload), "Expected the exact frozen layout value.");
            Equal(world.ContractSha256, P2ContractJson.ComputeContractSha256(reload), "Expected the exact frozen layout value.");
            Equal(15, reload.Stars[0].Bodies.Length, "Expected the exact frozen layout value.");
            Equal(1, reload.Stars[19].Bodies.Length, "Expected the exact frozen layout value.");
            Equal(1000d, reload.Stars[19].Bodies[0].ActualRadius, "Expected the exact frozen layout value.");
            Equal(103, reload.BirthPlanetId, "Expected the exact frozen layout value.");
            var wrong = reload.Stars[19].Bodies[0];
            wrong.Radius = 800;
            wrong.ActualRadius = 800;
            Throws<TitanWorldsGenerationException>(reload.ValidateStructure);
        }

        private static void RandomSizeUserProfile()
        {
            var settings = NewGameSettings.CreateNaturalGeneration();
            settings.Mode = GenerationMode.Master;
            settings.Master = MasterDesign.CreateVariedSurfaceTemplate(4);
            settings.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth();
            settings.Master.Stars[0].Layout.PlanetaryLayout.RockySizes = new WeightedCount(9, 10);
            settings.Layout.PlanetaryLayout.RockySizes = new WeightedCount(3, 4);
            string json = UserProfileJson.Serialize(settings);
            var restored = UserProfileJson.Parse(json);
            Equal(UserProfileJson.RandomSizeSchemaVersion, JsonValue.Parse(json).Get("schemaVersion").AsInt(), "v11");
            Equal(json, UserProfileJson.Serialize(restored), "random size profile round-trip");
            var world = P2Runtime.PrepareNewSurfaceContract(restored.Layout, restored.Master, true);
            Equal(P2Profile.RandomSizeAstrophysicalGeneratorVersion, world.GeneratorVersion, "new generator");
            True(world.LayoutFor(0).PlanetaryLayout.RockySizes.Allows(10) && !world.LayoutFor(1).PlanetaryLayout.RockySizes.Allows(10),
                "birth and outside sizes retained");
            settings.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(randomizeAllSizes: false);
            Throws<TitanWorldsGenerationException>(settings.Validate);
        }

        private static void NaturalOrbitCompact()
        {
            var preferred = new[]
            {
                new SizeOrbitBody(101, -1, 800, 12), new SizeOrbitBody(102, 0, 200, 0.05f),
                new SizeOrbitBody(103, -1, 400, 25), new SizeOrbitBody(104, -1, 400, 110)
            };
            double limit = 40 * SizeOrbitPlanner.UnitsPerAu;
            float[] settled = SizeOrbitPlanner.Settle(1, 1200, preferred, false, limit);
            Equal(preferred[1].OrbitRadiusAu, settled[1], "Expected the exact frozen layout value.");
            True(settled[3] * SizeOrbitPlanner.UnitsPerAu + 400 <= limit, "The outer orbit has to fit.");
            var frozen = preferred.Select((body, i) => new SizeOrbitBody(body.Id, body.ParentIndex,
                body.SurfaceRadius, settled[i])).ToArray();
            True(settled.SequenceEqual(SizeOrbitPlanner.Settle(1, 1200, frozen, true, limit)),
                "A cold load retains exact orbit radii.");
            Throws<TitanWorldsGenerationException>(() => SizeOrbitPlanner.Settle(1, 1200, preferred, false, 4000));
        }
    }
}
