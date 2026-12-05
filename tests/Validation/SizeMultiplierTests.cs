using System;
using System.IO;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class SizeMultiplierTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("size: all nine effective radius multipliers for all three categories", RadiusSteps);
            run("size: native gas and ice giant resource sets stay distinct", Giants);
            run("size: invalid half-steps cannot freeze or import", InvalidSteps);
            run("size: new presets keep 1x moons and birth worlds", PresetsAndMoons);
            run("size: frozen central profiles separate birth and outside layouts and P5 uses vanilla", FrozenHosts);
            run("size: legacy 100/260/320/400 and 720/880 designs do not get rounded", LegacyProfiles);
            run("size: legacy and multiplier sidecars retain exact planet sizes and orbits", SidecarRoundTrip);
            run("size: unfinished giant category and mismatched contract versions are rejected", UnfinishedContractsFail);
        }

        private static void RadiusSteps()
        {
            int[] rocks = { 200, 300, 400, 500, 600, 700, 800, 900, 1000 };
            int[] giants = { 800, 1200, 1600, 2000, 2400, 2800, 3200, 3600, 4000 };
            foreach (PlanetSizeCategory category in new[] { PlanetSizeCategory.Rocky, PlanetSizeCategory.GasGiant, PlanetSizeCategory.IceGiant })
            {
                int[] expected = category == PlanetSizeCategory.Rocky ? rocks : giants;
                for (int i = 0; i < expected.Length; i++)
                {
                    Assert(SizeChoices.EffectiveRadius(category, i + 2) == expected[i], $"{category} half-step {i + 2}");
                    Assert(SizeChoices.TryGetHalfSteps(category, expected[i], out int steps) && steps == i + 2,
                        $"exact reverse lookup for {category}/{expected[i]}");
                }
            }
            Assert(!SizeChoices.TryGetHalfSteps(PlanetSizeCategory.Rocky, 510, out _), "510 must not map to 2.5x");
            Assert(!SizeChoices.TryGetHalfSteps(PlanetSizeCategory.GasGiant, 880, out _), "old giant size is not rounded");
        }

        private static void Giants()
        {
            Assert(SizeChoices.Classify(true, new[] { 1120, 1121 }) == PlanetSizeCategory.GasGiant,
                "historical Player theme 2 yields hydrogen and deuterium");
            Assert(SizeChoices.Classify(true, new[] { 1011, 1120 }) == PlanetSizeCategory.IceGiant,
                "historical Player theme 4 yields fire ice and hydrogen");
            Assert(SizeChoices.Classify(false, null) == PlanetSizeCategory.Rocky, "landable ice belongs to the rocky category");
            Throws<TitanWorldsGenerationException>(() => SizeChoices.Classify(true, new[] { 1120 }));
            Throws<TitanWorldsGenerationException>(() => SizeChoices.Classify(true, new[] { 1120, 1121, 1011 }));
        }

        private static void InvalidSteps()
        {
            foreach (int tier in new[] { int.MinValue, 0, 1, 11, int.MaxValue })
            {
                NewGameSettings settings = NewGameSettings.CreateNewGeneration();
                settings.Expanded = true;
                settings.Layout.TerrestrialSizeSteps = tier;
                Throws<TitanWorldsGenerationException>(() => settings.Freeze());
                settings.Layout.TerrestrialSizeSteps = 2;
                settings.Layout.GiantSizeSteps = tier;
                Throws<TitanWorldsGenerationException>(() => settings.Freeze());
            }

            var layout = P2Profile.CreateNewGeneration();
            string encoded = layout.ToJson().ToJson(false);
            Throws<TitanWorldsGenerationException>(() => P2Profile.FromJson(JsonValue.Parse(
                encoded.Replace("\"terrestrialSizeSteps\":2", "\"terrestrialSizeSteps\":11"))));
        }

        private static void PresetsAndMoons()
        {
            foreach (GenerationPreset preset in Enum.GetValues<GenerationPreset>())
            {
                NewGameSettings settings = NewGameSettings.CreateNewGeneration();
                GenerationPresets.Apply(settings, preset);
                FrozenNewGameSettings frozen = settings.Freeze();
                Assert(frozen.Expanded == (preset != GenerationPreset.Vanilla), "vanilla path stays vanilla");
                P2Profile snapshot = frozen.CopyLayout();
                Assert(snapshot.UsesSizeMultipliers, "new design has a versioned size policy");
                if (!frozen.Expanded) continue;
                foreach (int host in new[] { 0, 1, 79 })
                {
                    StarContract plan = ContractFactory.CreateStar(host, 40013, snapshot);
                    StarContract repeated = ContractFactory.CreateStar(host, 40013, snapshot);
                    Assert(plan.Bodies.Select(b => b.InfoSeed).SequenceEqual(repeated.Bodies.Select(b => b.InfoSeed)),
                        "repeat preserves body seeds");
                    Assert(plan.Bodies.Count(b => b.IsMoon) == snapshot.MoonsPerSystem, "moons remain in the layout");
                    Assert(plan.Bodies.Where(b => b.IsMoon).All(b => b.ActualRadius == 200 && b.ParentIndex < b.Index),
                        "rocky moons keep the 1x baseline and their parent links");
                    if (host == 0)
                        Assert(plan.Bodies.Single(b => b.Birth).ActualRadius == 200, "birth is fixed to 1x");
                }
            }
        }

        private static void FrozenHosts()
        {
            NewGameSettings settings = NewGameSettings.CreateNewGeneration();
            settings.Mode = GenerationMode.Master;
            settings.Expanded = true;
            settings.StarCount = 20;
            settings.Seed = 12345678;
            settings.Master = MasterDesign.CreateCentralTemplate(2);
            settings.Master.Stars[0].Layout.TerrestrialSizeSteps = 10;
            settings.Master.Stars[0].Layout.GiantSizeSteps = 3;
            settings.Layout.TerrestrialSizeSteps = 5;
            settings.Layout.GiantSizeSteps = 10;
            string encoded = UserProfileJson.Serialize(settings);
            FrozenNewGameSettings frozen = UserProfileJson.Parse(encoded).Freeze();
            Assert(UserProfileJson.Serialize(UserProfileJson.Parse(encoded)) == encoded, "new Master design is canonical");
            MasterDesign design = frozen.CopyMaster();
            settings.Master.Stars[0].Layout.TerrestrialSizeSteps = 2;
            design.Stars[0].Layout.GiantSizeSteps = 2;
            design = frozen.CopyMaster();
            var contract = new P2Contract { Master = design, Profile = frozen.CopyLayout() };
            P2Profile starting = contract.LayoutFor(0);
            P2Profile outside = contract.LayoutFor(1);
            StarContract a = ContractFactory.CreateStar(0, 500, starting);
            StarContract b = ContractFactory.CreateStar(1, 501, outside);
            BodyContract ag = a.Bodies.First(body => body.Gas);
            BodyContract bg = b.Bodies.First(body => body.Gas);
            ContractFactory.ResolveSize(ag, starting, PlanetSizeCategory.GasGiant);
            ContractFactory.ResolveSize(bg, outside, PlanetSizeCategory.IceGiant);
            Assert(a.Bodies.First(body => !body.IsMoon && !body.Gas).ActualRadius == 1000 && ag.ActualRadius == 1200,
                "the birth system uses its frozen primary and giant sizes");
            Assert(b.Bodies.First(body => !body.IsMoon && !body.Gas).ActualRadius == 500 && bg.ActualRadius == 4000,
                "the second real system uses the frozen outside multipliers");

            settings.Mode = GenerationMode.Simple;
            settings.VirtualAnchor = true;
            settings.Layout.TerrestrialSizeSteps = 10;
            FrozenNewGameSettings anchor = settings.Freeze();
            Assert(anchor.VirtualAnchor && !anchor.Expanded && anchor.CopyMaster() == null &&
                !anchor.CopyLayout().UsesSizeMultipliers && settings.Layout.TerrestrialSizeSteps == 10,
                "P5 freezes the vanilla layout and leaves the active size draft intact");
        }

        private static void LegacyProfiles()
        {
            foreach (int radius in new[] { 200, 260, 320, 400 })
            foreach (int giantScale in new[] { 9, 10, 11 })
            {
                var old = new P2Profile { TerrestrialRadius = radius, GasGiantScale = giantScale };
                JsonValue serialized = old.ToJson();
                P2Profile restored = P2Profile.FromJson(serialized);
                StarContract plan = ContractFactory.CreateStar(0, 895, restored);
                Assert(serialized.Get("schemaVersion").AsInt() == 1 && !restored.UsesSizeMultipliers &&
                    restored.ToJson().ToJson(false) == serialized.ToJson(false), "legacy JSON keeps its format and numbers");
                Assert(plan.Bodies.First(body => !body.Gas && !body.IsMoon).Radius == radius, "exact old terrestrial radius");
                Assert(plan.Bodies.First(body => !body.Birth && body.IsMoon).Radius == 100, "exact old moon radius");
                Assert(plan.Bodies.First(body => body.Gas).GasScale * 80 == giantScale * 80, "exact old giant radius");
            }
        }

        private static void SidecarRoundTrip()
        {
            string folder = Path.Combine(Path.GetTempPath(), "tw-sizes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string main = Path.Combine(folder, "fixture.dsv");
            string sidecar = SaveMetadataStore.SidecarPath(main);
            try
            {
                File.WriteAllText(main, "synthetic main save for pairing");
                string hash = SaveMetadataStore.HashFile(main);
                var layouts = new[]
                {
                    new P2Profile { TerrestrialRadius = 260, GasGiantScale = 9 },
                    new P2Profile { TerrestrialRadius = 320, GasGiantScale = 11 },
                    new P2Profile { TerrestrialRadius = 400, GasGiantScale = 10 },
                    P2Profile.CreateNewGeneration()
                };
                layouts[3].TerrestrialSizeSteps = 10;
                layouts[3].GiantSizeSteps = 10;
                foreach (P2Profile layout in layouts)
                foreach (bool useMaster in new[] { false, true })
                {
                    P2Contract contract = CreateContract(layout, useMaster, true);
                    SaveMetadataStore.WriteAtomic(sidecar, SaveMetadataStore.Serialize(contract, hash, new FileInfo(main).Length, "0.6.0"));
                    var read = SaveMetadataStore.Load(main, hash);
                    Assert(read.Error == null && read.Contract.ContractSha256 == contract.ContractSha256,
                        read.Error ?? "the paired main and metadata match");
                    string canonical = P2ContractJson.ToCanonicalJson(read.Contract);
                    Assert(canonical == P2ContractJson.ToCanonicalJson(contract), "exact contract canonical encoding after load");
                    Assert(SaveMetadataStore.Load(main, "mismatched-main").Error != null, "metadata belongs only to the same main save");
                    BodyContract actualGiant = read.Contract.Stars[0].Bodies.First(b => b.Gas);
                    BodyContract actualMoon = read.Contract.Stars[0].Bodies.First(b => b.IsMoon && !b.Birth);
                    BodyContract actualRocky = read.Contract.Stars[0].Bodies.First(b => !b.Gas && !b.IsMoon);
                    if (layout.UsesSizeMultipliers)
                    {
                        Assert(actualGiant.ThemeId == 4 && actualGiant.SizeCategory == PlanetSizeCategory.IceGiant &&
                            actualGiant.ActualRadius == 4000 && actualGiant.OrbitRadiusAu == (double)0.75f &&
                            actualGiant.OrbitalPeriodSeconds == 1234.5 && actualMoon.ActualRadius == 200 && actualRocky.ActualRadius == 1000,
                            "new frozen category, theme, radius and orbit survive a paired load");
                    }
                    else
                    {
                        Assert(actualRocky.Radius == layout.TerrestrialRadius && actualMoon.Radius == 100 &&
                            actualGiant.GasScale == layout.GasGiantScale, "legacy widths are preserved without rounding");
                        Assert(!canonical.Contains("actualRadius"), "legacy contract bytes omit multiplier fields");
                    }
                }
                Assert(SaveMetadataStore.HashFile(main) == hash, "opening metadata never rewrites the main save");
            }
            finally
            {
                foreach (string file in Directory.EnumerateFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
        }

        private static void UnfinishedContractsFail()
        {
            var layout = P2Profile.CreateNewGeneration();
            P2Contract pending = CreateContract(layout, false, false);
            pending.ValidateStructure(true);
            Throws<TitanWorldsGenerationException>(pending.ValidateStructure);
            P2Contract complete = CreateContract(layout, false, true);
            string canonical = P2ContractJson.ToCanonicalJson(complete);
            Throws<TitanWorldsGenerationException>(() => P2ContractJson.FromJson(JsonValue.Parse(
                canonical.Replace("titanworlds-gen-4", "titanworlds-gen-3"))));
            complete.Stars[0].Bodies.First(body => body.Gas).ActualRadius = 880;
            Throws<TitanWorldsGenerationException>(complete.ValidateStructure);
        }

        internal static P2Contract CreateContract(P2Profile layout, bool useMaster, bool resolve)
        {
            MasterDesign master = useMaster
                ? (layout.UsesSizeMultipliers ? MasterDesign.CreateNewTemplate(2) : MasterDesign.CreateTemplate(2))
                : null;
            if (useMaster) foreach (MasterStar star in master.Stars) star.Layout = layout.Clone();
            var contract = new P2Contract
            {
                Profile = layout,
                Master = master,
                GeneratorVersion = layout.GeneratorVersionStamp,
                Input = new GenerationInput
                {
                    AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm, Seed = 12345678, RequestedStarCount = 20,
                    ResourceMultiplier = 1, CreationVersion = "0.10.35.29151", IsPeaceMode = true, IsSandboxMode = true
                },
                EffectiveThemeIds = new[] { 1, 2, 4 },
                BirthStarId = 1,
                Stars = new StarContract[20]
            };
            for (int i = 0; i < contract.Stars.Length; i++)
            {
                contract.Stars[i] = ContractFactory.CreateStar(i, 1000 + i, contract.LayoutFor(i));
                if (!resolve || !layout.UsesSizeMultipliers) continue;
                foreach (BodyContract body in contract.Stars[i].Bodies)
                {
                    if (body.Gas)
                        ContractFactory.ResolveSize(body, layout, i == 0 ? PlanetSizeCategory.IceGiant : PlanetSizeCategory.GasGiant);
                    body.ThemeId = body.Gas ? i == 0 ? 4 : 2 : 1;
                    body.OrbitRadiusAu = body.IsMoon ? 0.125f : 0.75f;
                    body.OrbitalPeriodSeconds = body.IsMoon ? 967.25 : 1234.5;
                }
            }
            contract.BirthPlanetId = ContractFactory.BirthPlanetId(contract.Stars[0]);
            if (resolve)
            {
                contract.ValidateStructure();
                contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
                contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);
            }
            return contract;
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("expected " + typeof(T).Name);
        }

        private static void Assert(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
