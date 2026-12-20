using System;
using System.IO;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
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
            Run("v11 and v12 Master profiles retain their exact size policies and reject mixed revisions", RandomSizeUserProfile);
            Run("layout-1 and layout-2 replay byte-identical profiles and whole-galaxy contracts",
                P5DysonUiTests.WithReferences(LegacyNaturalReplay));
            Run("layout-3 astrophysical contracts round-trip and reject oversized rocky moons",
                P5DysonUiTests.WithReferences(OrderedNaturalContract));
            Run("layout-4 vein screening survives cold load, legacy resaves and sidecar integrity checks",
                P5DysonUiTests.WithReferences(VeinScreeningContract));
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
            PopulateNaturalContract(world);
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

        private static void PopulateNaturalContract(P2Contract world, int hostCount = 20)
        {
            world.Input = new GenerationInput
            {
                Seed = 12, RequestedStarCount = hostCount, IsPeaceMode = true,
                AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm, EffectiveThemeIds = new[] { 1, 2, 11 }
            };
            world.EffectiveThemeIds = world.Input.EffectiveThemeIds;
            world.BirthStarId = 1;
            world.Stars = Enumerable.Range(0, hostCount).Select(index =>
                ContractFactory.CreateStar(index, 8101 + index, world.LayoutFor(index), world.Input.Seed)).ToArray();
            foreach (StarContract system in world.Stars)
            foreach (BodyContract body in system.Bodies)
            {
                if (body.Gas)
                    ContractFactory.ResolveSize(body, world.LayoutFor(system.Index), PlanetSizeCategory.GasGiant);
                body.ThemeId = body.Birth ? 1 : body.Gas ? 2 : 11;
                body.OrbitRadiusAu = body.IsMoon ? (float)(0.2 * body.MoonSlot) : body.OrbitIndex;
                body.OrbitalPeriodSeconds = 1200 + body.Index;
                if (world.UsesAstrophysicalRules)
                    body.Surface = !body.Gas && body.ActualRadius > 200
                        ? new AstrophysicalSurface(1, 1.5f, 1.5f, .5f, .5f)
                        : new AstrophysicalSurface(1, 1, 1, 1, 1);
            }
            world.BirthPlanetId = ContractFactory.BirthPlanetId(world.Stars[0]);
            world.ValidateStructure();
            world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
            world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
        }

        private static void VeinScreeningContract()
        {
            string main = Path.GetTempFileName();
            string sidecar = SaveMetadataStore.SidecarPath(main);
            try
            {
                File.WriteAllText(main, "vein screening fixture");
                string hash = SaveMetadataStore.HashFile(main);
                long length = new FileInfo(main).Length;
                P2Contract Reload(string text)
                {
                    File.WriteAllText(sidecar, text);
                    var loaded = SaveMetadataStore.Load(main, hash);
                    True(loaded.Error == null, loaded.Error);
                    return loaded.Contract;
                }

                foreach (GenerationMode mode in new[] { GenerationMode.Simple, GenerationMode.Expert, GenerationMode.Master })
                {
                    var draft = NewGameSettings.CreateNaturalGeneration();
                    draft.Seed = 12;
                    draft.StarCount = 20;
                    GenerationPresets.Apply(draft, GenerationPreset.Mixed);
                    draft.Mode = mode;
                    if (mode == GenerationMode.Master)
                    {
                        draft.Master = MasterDesign.CreateCentralTemplate(1);
                        draft.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(draft.Layout.PlanetaryLayout);
                    }
                    var settings = draft.Freeze();
                    var world = P2Runtime.PrepareNewSurfaceContract(settings.CopyLayout(), settings.CopyMaster(), settings.UsesAstrophysicalRules);
                    True(world.UsesUndampedVeinScreening, "new astrophysical layout-4");
                    PopulateNaturalContract(world);
                    string json = SaveMetadataStore.SerializeScaledFactory(world, hash, length, "1.1.1");
                    var restored = Reload(json);
                    True(restored.UsesUndampedVeinScreening, "cold load lost the screening rule");
                    var envelope = JsonValue.Parse(json);
                    var contract = envelope.Get("contract");
                    var version = contract.Get("veinScreening");
                    Equal("titanworlds-vein-screening-1", version.AsString(), "frozen screening version");
                    contract.Add("veinScreening", version);
                    Throws<TitanWorldsGenerationException>(() => P2ContractJson.FromJson(contract));
                    contract.Members.RemoveAll(field => field.Key == "veinScreening");
                    File.WriteAllText(sidecar, envelope.ToJson());
                    True(SaveMetadataStore.Load(main, hash).Error != null, "stripping the screening rule must invalidate the hashes");
                    contract.Add("veinScreening", JsonValue.String("unknown"));
                    Throws<TitanWorldsGenerationException>(() => P2ContractJson.FromJson(contract));

                    // Golden JSON digests captured before the optional field was introduced.
                    world.UsesUndampedVeinScreening = false;
                    True(P2ContractJson.ComputeContractSha256(world) != restored.ContractSha256, "contract hash includes screening");
                    world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
                    True(world.InputFingerprint != restored.InputFingerprint, "preview fingerprint includes screening");
                    world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
                    var old = Reload(SaveMetadataStore.Serialize(world, hash, length, "1.1.0"));
                    var resaved = Reload(SaveMetadataStore.SerializeScaledFactory(old, hash, length, "1.1.1"));
                    True(!resaved.UsesUndampedVeinScreening, "resaving cannot change existing resource scans");
                    Equal(mode == GenerationMode.Master
                            ? "d9e28cd9699dfc72ac986efa2781fe33e9c651c0b19a74d5c4b5e7a8d5fa6d98"
                            : "96aa174684411540b2ea4350c4004c88d6797818316ee48e36d35934c574335a",
                        P2ContractJson.Sha256(P2ContractJson.ToCanonicalJson(resaved)), "legacy layout-4 bytes");

                    var plain = P2Runtime.PrepareNewSurfaceContract(settings.CopyLayout(), settings.CopyMaster(), false);
                    True(!plain.UsesUndampedVeinScreening, "opt-out must retain the original rules");
                    PopulateNaturalContract(plain);
                    var invalid = P2ContractJson.FromRoundTrip(plain).Add("veinScreening", version);
                    Throws<TitanWorldsGenerationException>(() => P2ContractJson.FromJson(invalid));
                }
            }
            finally
            {
                File.Delete(sidecar);
                File.Delete(main);
            }
        }

        private static void RandomSizeUserProfile()
        {
            foreach (bool ordered in new[] { false, true })
                CheckMasterProfile(ordered);
        }

        private static void CheckMasterProfile(bool ordered)
        {
            var settings = NewGameSettings.CreateNaturalGeneration();
            settings.Mode = GenerationMode.Master;
            settings.Master = MasterDesign.CreateVariedSurfaceTemplate(4);
            settings.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(true, ordered);
            settings.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(true, ordered);
            settings.Master.Stars[0].Layout.PlanetaryLayout.RockySizes = new WeightedCount(9, 10);
            settings.Layout.PlanetaryLayout.RockySizes = new WeightedCount(3, 4);
            string json = UserProfileJson.Serialize(settings);
            var restored = UserProfileJson.Parse(json);
            int schema = ordered ? 12 : 11;
            Equal(schema, JsonValue.Parse(json).Get("schemaVersion").AsInt(), "Master profile schema");
            foreach (int other in new[] { 10, 11, 12 }.Where(n => n != schema))
                Throws<UserProfileFormatException>(() => UserProfileJson.Parse(json.Replace(
                    $"\"schemaVersion\": {schema}", $"\"schemaVersion\": {other}")));
            Equal(json, UserProfileJson.Serialize(restored), "random size profile round-trip");
            var world = P2Runtime.PrepareNewSurfaceContract(restored.Layout, restored.Master, true);
            Equal(ordered ? "titanworlds-layout-3-astro" : "titanworlds-layout-2-astro", world.GeneratorVersion,
                "exact generator version");
            True(world.LayoutFor(0).PlanetaryLayout.RockySizes.Allows(10) && !world.LayoutFor(1).PlanetaryLayout.RockySizes.Allows(10),
                "birth and outside sizes retained");
            settings.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(true, !ordered);
            Throws<TitanWorldsGenerationException>(settings.Validate);
        }

        private static void LegacyNaturalReplay()
        {
            // UTF-8 SHA-256 of the profile and complete 20-system fixture from the pre-layout-3 product DLL.
            foreach (var fixture in new[]
            {
                (RandomSizes: false, Profile: "cc436e14f139c9a6be6c262ff149b9953b01b4cde1bb77f32e8355d1ff78b61b",
                    Contract: "a8d22c4512efa11c6127540b5132ff1852520ba3f7e50ab116c327b6848388cc"),
                (RandomSizes: true, Profile: "4f08419c202c81a89ae481d33eaa83dd3c365568ebd3cda258dd3b946e5276a1",
                    Contract: "31262c7c82b3c8b0a092e107cbdcdb8de2461dd2ee8e993a0510037309623c20")
            })
            {
                var settings = NewGameSettings.CreateNaturalGeneration();
                settings.Seed = 12;
                settings.StarCount = 20;
                settings.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(fixture.RandomSizes, false);
                GenerationPresets.Apply(settings, GenerationPreset.Mixed);
                Equal((GenerationPreset?)GenerationPreset.Mixed, GenerationPresets.Match(settings), "legacy preset match");
                string profile = UserProfileJson.Serialize(settings);
                Equal(fixture.Profile, P2ContractJson.Sha256(profile), "legacy profile bytes");
                var restored = UserProfileJson.Parse(profile);
                Equal(profile, UserProfileJson.Serialize(restored), "legacy profile round-trip");
                var world = P2Runtime.PrepareNewSurfaceContract(restored.Layout, null, true);
                PopulateNaturalContract(world);
                string contract = P2ContractJson.ToCanonicalJson(world);
                Equal(fixture.Contract, P2ContractJson.Sha256(contract), "legacy generated contract bytes");
                var reload = P2ContractJson.FromJson(JsonValue.Parse(contract));
                reload.ValidateStructure();
                Equal(contract, P2ContractJson.ToCanonicalJson(reload), "legacy contract round-trip");
            }
        }

        private static void OrderedNaturalContract()
        {
            var settings = NewGameSettings.CreateNaturalGeneration();
            settings.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(true, true, usesBirthSize: false);
            GenerationPresets.Apply(settings, GenerationPreset.LargeWorlds);
            Equal((GenerationPreset?)GenerationPreset.LargeWorlds, GenerationPresets.Match(settings), "ordered preset");
            var world = P2Runtime.PrepareNewSurfaceContract(settings.Layout, null, true);
            Equal("titanworlds-layout-3-astro", world.GeneratorVersion, "ordered generator");
            Equal("titanworlds-planetary-layout-3", world.LayoutFor(0).PlanetaryLayout.VersionStamp, "birth revision");
            PopulateNaturalContract(world);
            string contract = P2ContractJson.ToCanonicalJson(world);
            var reload = P2ContractJson.FromJson(JsonValue.Parse(contract));
            reload.ValidateStructure();
            Equal(contract, P2ContractJson.ToCanonicalJson(reload), "ordered contract round-trip");

            // Both radii are allowed, and both bodies keep valid enlarged-rock surface fields.
            var pair = (from star in reload.Stars
                        from moon in star.Bodies
                        where moon.IsMoon && moon.ActualRadius > 200
                        let parent = star.Bodies[moon.ParentIndex]
                        where !parent.Gas
                        select (moon, parent)).First();
            pair.parent.ActualRadius = pair.parent.Radius = 300;
            pair.moon.ActualRadius = pair.moon.Radius = 1000;
            try
            {
                reload.ValidateStructure();
            }
            catch (TitanWorldsGenerationException error)
            {
                True(error.DataPath.EndsWith(".actualRadius", StringComparison.Ordinal) &&
                    error.Reason.Contains("rocky parent"), "Expected the rocky-parent size check: " + error.Message);
                return;
            }
            throw new InvalidOperationException("Accepted a 1000 m moon around a 300 m rocky primary.");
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
