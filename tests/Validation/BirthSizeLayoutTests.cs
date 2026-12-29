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
        private static void RegisterBirthSizes()
        {
            Run("layouts 1–3 retain baseline layout JSON, profile, input and complete contract hashes",
                P5DysonUiTests.WithReferences(LegacyBirthHashes));
            Run("profiles v10–13 enforce exact versioned fields and retain canonical Master settings", BirthProfileSchemas);
            Run("Master birth and outer distributions retain their shared birth size on reload",
                P5DysonUiTests.WithReferences(MasterBirthSize));
            Run("expanded preset switches preserve birth size and selection, Vanilla resets to 1×", BirthSizePresets);
            Run("birth giant floor uses the smallest enabled step before allocating satellites", BirthGiantFloor);
            Run("birth size survives ordering around a smaller locked parent", BirthLockedParent);
            foreach (int steps in SizeChoices.SupportedHalfSteps)
                Run($"birth size {steps}/2 survives planning, surface, contract and galaxy validation",
                    P5DysonUiTests.WithReferences(() => CheckBirthSize(steps)));
        }

        private static void LegacyBirthHashes()
        {
            // Independently generated with main at 9a4ea3a and the Mixed 20-star fixture.
            var fixtures = new[]
            {
                (Revision: 1, Layout: "91657ec7ebbab5d5d71c0129b918c1b09e37809a91ecffc03c96b81bf4ec4ad7",
                    Profile: "cc436e14f139c9a6be6c262ff149b9953b01b4cde1bb77f32e8355d1ff78b61b",
                    Input: "33e6dab8bd82f47db4e5c5c437e5e3ccb6cd277bb521ce6692a969ee0e1175f9",
                    Contract: "bbbc6bfb08d3346dc0758761555bde62e7ae0fbd837a35da5cd843e86b9ff750",
                    Json: "a8d22c4512efa11c6127540b5132ff1852520ba3f7e50ab116c327b6848388cc"),
                (Revision: 2, Layout: "998cc2eb1ab5cf6cc81176797dcbcb2e909520f15b492fdacc5c82bdb900730a",
                    Profile: "4f08419c202c81a89ae481d33eaa83dd3c365568ebd3cda258dd3b946e5276a1",
                    Input: "c45f2a139383506597d89673601ec8e2fa5e31a66255bb0ce0703382190bec80",
                    Contract: "fea0cfb89b99c20d3eaf2df7162988cfc1150bfd878139ba7670f9d7775c2633",
                    Json: "31262c7c82b3c8b0a092e107cbdcdb8de2461dd2ee8e993a0510037309623c20"),
                (Revision: 3, Layout: "307c6af2279b8eb8ccc75722bc48753d1f4d6f439fb977a3605c4c48bdfb0346",
                    Profile: "c7a309258a6f303c709fe24ae479b05864ba343ac05502c46cb3409e74a8c510",
                    Input: "bdaaa843e2f7428b60b89f420b6cf4adaacf19c225cf64764376ed6c420ae9bb",
                    Contract: "0a3ab191c23647c44d7ffa551e75340acdcee81759cf92736a6d6da678de0b9e",
                    Json: "e48da22032a965e38bcf3e73f1a8ca59ddc7f4a414d5b296211e3a1db3af9c64")
            };
            foreach (var f in fixtures)
            {
                var settings = NewGameSettings.CreateNaturalGeneration();
                settings.Seed = 12;
                settings.StarCount = 20;
                settings.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(f.Revision >= 2, f.Revision >= 3, false);
                GenerationPresets.Apply(settings, GenerationPreset.Mixed);
                Equal(f.Layout, P2ContractJson.Sha256(settings.Layout.PlanetaryLayout.ToJson().ToJson()), "layout bytes");
                string json = UserProfileJson.Serialize(settings);
                Equal(f.Profile, P2ContractJson.Sha256(json), "profile bytes");
                var world = P2Runtime.PrepareNewSurfaceContract(UserProfileJson.Parse(json).Layout, null, true);
                PopulateNaturalContract(world);
                Equal(f.Input, world.InputFingerprint, "input fingerprint");
                Equal(f.Contract, world.ContractSha256, "frozen contract digest");
                Equal(f.Json, P2ContractJson.Sha256(P2ContractJson.ToCanonicalJson(world)), "complete sidecar bytes");
                var birth = world.Stars[0].Bodies.Single(b => b.Birth);
                Equal(200d, birth.ActualRadius, "legacy birth radius");
                birth.Radius = 300;
                birth.ActualRadius = 300;
                Throws<TitanWorldsGenerationException>(world.ValidateStructure);
            }
        }

        private static void BirthProfileSchemas()
        {
            for (int rev = 1; rev <= 4; rev++)
            {
                var draft = NewGameSettings.CreateNaturalGeneration();
                draft.Mode = GenerationMode.Master;
                draft.Master = MasterDesign.CreateVariedSurfaceTemplate(1);
                var outside = PlanetaryLayout.CreatePeripheral(rev >= 2, rev >= 3, rev == 4);
                outside.BirthSizeSteps = rev == 4 ? 9 : 2;
                draft.Layout.PlanetaryLayout = outside;
                draft.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(outside);
                string json = UserProfileJson.Serialize(draft);
                var doc = JsonValue.Parse(json);
                Equal(9 + rev, doc.Get("schemaVersion").AsInt(), "profile schema");
                var restored = UserProfileJson.Parse(json);
                Equal(outside.VersionStamp, restored.Layout.PlanetaryLayout.VersionStamp, "restored revision");
                Equal(outside.BirthSizeSteps, restored.Master.Stars[0].Layout.PlanetaryLayout.BirthSizeSteps, "restored birth steps");
                Equal(json, UserProfileJson.Serialize(restored), "Master round-trip");
                if (rev == 4)
                {
                    restored.Master.Stars[0].Layout.PlanetaryLayout.BirthSizeSteps--;
                    Throws<TitanWorldsGenerationException>(restored.Validate);
                    GenerationPresets.Apply(draft, GenerationPreset.Vanilla);
                    Equal(2, draft.Master.Stars[0].Layout.PlanetaryLayout.BirthSizeSteps, "Master Vanilla birth reset");
                    draft.Validate();
                }
                var layout = doc.Get("layout").Get("planetaryLayout");
                Equal(rev == 4, layout.Has("birthSizeSteps"), "versioned field presence");
                if (rev == 4)
                {
                    layout.Members.RemoveAll(x => x.Key == "birthSizeSteps");
                    Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(doc.ToJson()));
                    foreach (JsonValue invalid in new[] { JsonValue.Null(), JsonValue.String("9"), JsonValue.Number(2.5) })
                    {
                        layout.Add("birthSizeSteps", invalid);
                        Throws<UserProfileFormatException>(() => UserProfileJson.Parse(doc.ToJson()));
                        layout.Members.RemoveAll(x => x.Key == "birthSizeSteps");
                    }
                    foreach (int invalid in new[] { 1, 11 })
                    {
                        layout.Add("birthSizeSteps", JsonValue.Number(invalid));
                        Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(doc.ToJson()));
                        layout.Members.RemoveAll(x => x.Key == "birthSizeSteps");
                    }
                    layout.Add("birthSizeSteps", JsonValue.Number(9)).Add("birthSizeSteps", JsonValue.Number(2));
                    Throws<UserProfileFormatException>(() => UserProfileJson.Parse(doc.ToJson()));
                }
                else
                {
                    layout.Add("birthSizeSteps", JsonValue.Number(2));
                    Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(doc.ToJson()));
                }
                int wrongSchema = rev == 4 ? 12 : 13;
                Throws<UserProfileFormatException>(() => UserProfileJson.Parse(json.Replace(
                    $"\"schemaVersion\": {9 + rev}", $"\"schemaVersion\": {wrongSchema}")));
            }
        }

        private static void BirthSizePresets()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Layout.PlanetaryLayout.BirthSizeSteps = 10;
            foreach (GenerationPreset preset in new[] { GenerationPreset.MorePlanets, GenerationPreset.LargeWorlds,
                GenerationPreset.MoonRich, GenerationPreset.Mixed })
            {
                GenerationPresets.Apply(draft, preset);
                Equal(10, draft.Layout.PlanetaryLayout.BirthSizeSteps, "retained 5×");
                Equal((GenerationPreset?)preset, GenerationPresets.Match(draft), "highlighted preset");
            }
            GenerationPresets.Apply(draft, GenerationPreset.Vanilla);
            True(!draft.Expanded && draft.Layout.PlanetaryLayout.BirthSizeSteps == 2, "vanilla-equivalent 1×");
        }

        private static void MasterBirthSize()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Layout.PlanetaryLayout.BirthSizeSteps = 10;
            draft.Layout.PlanetaryLayout.RockySizes = new WeightedCount(2, 3);
            draft.Mode = GenerationMode.Master;
            draft.Master = MasterDesign.CreateCentralTemplate(1);
            var home = PlanetaryLayout.CreateBirth(draft.Layout.PlanetaryLayout);
            home.RockySizes = new WeightedCount(5, 6);
            home.GiantSizes = new WeightedCount(2, 2);
            draft.Master.Stars[0].Layout.PlanetaryLayout = home;
            var settings = UserProfileJson.Parse(UserProfileJson.Serialize(draft)).Freeze();
            var world = P2Runtime.PrepareNewSurfaceContract(settings.CopyLayout(), settings.CopyMaster(), true);
            PopulateNaturalContract(world);
            var reload = P2ContractJson.FromJson(JsonValue.Parse(P2ContractJson.ToCanonicalJson(world)));
            var moon = reload.Stars[0].Bodies.Single(body => body.Birth);
            Equal(1000d, moon.ActualRadius, "independent Master birth size");
            Equal(800d, reload.Stars[0].Bodies[moon.ParentIndex].ActualRadius, "Master giant lock");
            Equal(5, reload.LayoutFor(0).PlanetaryLayout.RockySizes.Minimum, "starting system distribution");
            Equal(2, reload.LayoutFor(1).PlanetaryLayout.RockySizes.Minimum, "outer distribution");
            GalaxyValidator.Validate(BirthSizeSnapshot(reload), reload);
        }

        private static void BirthGiantFloor()
        {
            foreach (int steps in new[] { 9, 10 })
            foreach (int minimumAllowed in new[] { 3, 5 })
            {
                var layout = PlanetaryLayout.CreateBirth();
                layout.BirthSizeSteps = steps;
                var weights = new int[minimumAllowed - 1];
                weights[0] = 1000;
                weights[weights.Length - 1] = 1;
                layout.GiantSizes = new WeightedCount(2, minimumAllowed, weights);
                var control = layout.Clone();
                control.GiantSizes = new WeightedCount(minimumAllowed, minimumAllowed);
                for (int seed = 0; seed < 48; seed++)
                {
                    var rolled = NaturalLayoutPlanner.PlanStar(seed, 0, 8101, layout);
                    var fixedSize = NaturalLayoutPlanner.PlanStar(seed, 0, 8101, control);
                    var moon = rolled.Single(b => b.Birth);
                    Equal(minimumAllowed, rolled[moon.ParentIndex].SizeSteps, "smallest positive compatible giant step");
                    True(rolled.Select(b => b.ParentIndex).SequenceEqual(fixedSize.Select(b => b.ParentIndex)),
                        "satellite draws use the raised giant radius");
                }
            }
        }

        private static void BirthLockedParent()
        {
            var layout = PlanetaryLayout.CreateBirth();
            layout.BirthSizeSteps = 10;
            layout.GiantSizes = new WeightedCount(2, 2);
            var plan = NaturalLayoutPlanner.PlanStar(12, 0, 8101, layout);
            var moon = plan.Single(b => b.Birth);
            Equal(800, plan[moon.ParentIndex].GasScale * 80, "locked giant");
            Equal(10, moon.SizeSteps, "birth excluded from size swaps");
            Equal(1000, moon.TerrestrialRadius, "explicit birth radius");
        }

        private static void CheckBirthSize(int steps)
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Layout.PlanetaryLayout.BirthSizeSteps = steps;
            // Make the birth size independent of all other rocky draws.
            draft.Layout.PlanetaryLayout.RockySizes = new WeightedCount(2, 3);
            foreach (bool astro in new[] { false, true })
            {
                var world = P2Runtime.PrepareNewSurfaceContract(draft.Layout, null, astro);
                Equal(astro ? P2Profile.BirthSizeAstrophysicalGeneratorVersion : P2Profile.BirthSizeGeneratorVersion,
                    world.GeneratorVersion, "generator");
                Equal(steps, world.LayoutFor(0).PlanetaryLayout.BirthSizeSteps, "frozen start size");
                PopulateNaturalContract(world);
                var birth = world.Stars[0].Bodies.Single(b => b.Birth);
                int radius = steps * 100;
                Equal((double)radius, birth.ActualRadius, "effective birth radius");
                Equal(radius, birth.Radius, "stored birth radius");
                var surface = AstrophysicalThemeRules.FreezeSurface(birth, 1f);
                True(surface.IsValid(steps > 2), "valid wind, geothermal and terrain factors");
                Equal((float)Math.Round(1f + 0.15f * (steps / 2f - 1f), 2), surface.WindStrength, "scaled wind");
                Equal(1f + 0.25f * (steps / 2f - 1f), surface.GeothermalFactor, "scaled geothermal");
                if (astro) birth.Surface = surface;
                world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
                world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
                string json = P2ContractJson.ToCanonicalJson(world);
                Equal(json, P2ContractJson.ToCanonicalJson(P2ContractJson.FromJson(JsonValue.Parse(json))), "sidecar round-trip");
                GalaxySnapshot galaxy = BirthSizeSnapshot(world);
                GalaxyValidator.Validate(galaxy, world);
                world.Profile.PlanetaryLayout.BirthSizeSteps = steps == 2 ? 3 : 2;
                Throws<TitanWorldsGenerationException>(world.ValidateStructure);
                world.Profile.PlanetaryLayout.BirthSizeSteps = steps;
                PlanetSnapshot native = galaxy.Stars[0].Planets[birth.Index];
                native.RealRadius = native.AstroRadius = steps == 2 ? 300 : 200;
                Throws<TitanWorldsGenerationException>(() => GalaxyValidator.Validate(galaxy, world));
                if (astro && steps > 2)
                {
                    birth.Surface = new AstrophysicalSurface(1, 1, 1, 1, 1);
                    Throws<TitanWorldsGenerationException>(world.ValidateStructure);
                    birth.Surface = surface;
                }
                birth.Radius = radius + 1;
                Throws<TitanWorldsGenerationException>(world.ValidateStructure);
                birth.Radius = (int)native.RealRadius;
                birth.ActualRadius = native.RealRadius;
                Throws<TitanWorldsGenerationException>(world.ValidateStructure);
            }
        }

        internal static GalaxySnapshot BirthSizeSnapshot(P2Contract world)
        {
            var galaxy = MakeGalaxy(world.Input.RequestedStarCount, world.Stars.Length);
            galaxy.Input.AlgorithmVersion = world.Input.AlgorithmVersion;
            galaxy.Input.EffectiveThemeIds = galaxy.Input.RequestedThemeIds = world.EffectiveThemeIds;
            galaxy.BirthPlanetId = world.BirthPlanetId;
            foreach (StarContract star in world.Stars)
            {
                var system = galaxy.Stars[star.Index];
                system.Seed = star.Seed;
                var template = system.Planets[0];
                system.PlanetCount = star.Bodies.Length;
                system.Planets = star.Bodies.Select(body =>
                {
                    var p = ClonePlanet(template);
                    p.Id = p.AstroRecordId = system.AstroId + body.Index + 1;
                    p.Index = body.Index;
                    p.Seed = body.GenSeed;
                    p.InfoSeed = body.InfoSeed;
                    p.Type = body.Gas ? "Gas" : body.Birth ? "Ocean" : "Desert";
                    p.Theme = body.ThemeId;
                    p.RealRadius = p.AstroRadius = body.ActualRadius;
                    p.Radius = body.Gas ? 80 : 200;
                    p.Scale = p.RealRadius / p.Radius;
                    p.Precision = body.Gas ? 64 : 200;
                    p.Segment = body.Gas ? 2 : 5;
                    p.WindStrength = body.Surface?.WindStrength ?? 0;
                    if (body.Gas)
                    {
                        p.GasItems = new[] { 1120, 1121 };
                        p.GasHeatValues = new double[2];
                        p.GasSpeeds = new double[2];
                    }
                    p.ParentPlanetReferenceNull = !body.IsMoon;
                    p.ParentPlanetId = body.IsMoon ? system.AstroId + body.ParentIndex + 1 : 0;
                    p.OrbitAround = body.IsMoon ? body.ParentOrdinal : 0;
                    p.Number = body.IsMoon ? body.MoonSlot : body.PrimaryOrdinal;
                    p.OrbitIndex = body.OrbitIndex;
                    p.OrbitRadius = body.OrbitRadiusAu;
                    p.OrbitalPeriod = body.OrbitalPeriodSeconds;
                    p.SunDistance = body.IsMoon ? star.Bodies[body.ParentIndex].OrbitRadiusAu : body.OrbitRadiusAu;
                    return p;
                }).ToArray();
            }
            return galaxy;
        }
    }
}
