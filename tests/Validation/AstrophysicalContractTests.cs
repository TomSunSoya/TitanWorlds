using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.UI;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class AstrophysicalContractTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("astrophysical fresh drafts opt in across Simple, Expert and Master 1–4", DraftScope);
            run("astrophysical mode limits retain 1×, 2×, 4× and 5× for every host", SizeLimits);
            run("astrophysical contract freezes effective surface parameters in both hashes",
                P5DysonUiTests.WithReferences(FreezeSurface));
            run("astrophysical radius valley, wind and independent volcanism draws", ThemeRules);
            run("astrophysical theme patch finds the single draw in the original assembly",
                P5DysonUiTests.WithReferences(NativeThemeDraw));
            run("astrophysical coeval pairing conditions on spectrum, mass and evolution",
                P5DysonUiTests.WithReferences(CoevalPairing));
            run("preview exposes the completed rules, radius, wind and host's frozen evolution", PreviewData);
            run("astrophysical Master single-star layout inputs sync with presets, Expert edits and hidden errors",
                MasterSingleStarLayoutCache);
            run("deferred inner moons retain native parent distance and the last-body system radius",
                P5DysonUiTests.WithReferences(DeferredBirthMoonOrder));
        }

        private static void DraftScope()
        {
            var draft = NewGameSettings.CreateNewGeneration();
            Check(!draft.Freeze().UsesAstrophysicalRules, "Simple vanilla-equivalent is dormant");
            GenerationPresets.Apply(draft, GenerationPreset.LargeWorlds);
            Check(draft.Freeze().UsesAstrophysicalRules, "stock expanded Simple preset opts in");
            draft.VirtualAnchor = true;
            Check(!draft.Freeze().UsesAstrophysicalRules, "P5 ignores the suspended expanded draft");
            draft.VirtualAnchor = false;
            draft.Mode = GenerationMode.Expert;
            Check(draft.Freeze().UsesAstrophysicalRules, "Expert opts in");
            draft.AstrophysicalRules = false;
            Check(UserProfileJson.Parse(UserProfileJson.Serialize(draft)).AstrophysicalRules == false,
                "explicit opt-out round-trips");
            draft.AstrophysicalRules = null;
            Check(UserProfileJson.Parse(UserProfileJson.Serialize(draft)).AstrophysicalRules == null,
                "legacy settings omit the switch and preserve their semantics");
            draft.AstrophysicalRules = true;
            foreach (int count in new[] { 1, 2, 3, 4 })
            {
                draft.Mode = GenerationMode.Master;
                draft.Master = MasterDesign.CreateVariedSurfaceTemplate(count);
                string text = UserProfileJson.Serialize(draft);
                var copy = UserProfileJson.Parse(text);
                Check(copy.Freeze().UsesAstrophysicalRules && UserProfileJson.Serialize(copy) == text &&
                    JsonValue.Parse(text).Get("schemaVersion").AsInt() == 9 &&
                    copy.Master.UsesVariedSurface == (count > 1), "v9 canonical Master draft");
            }
        }

        private static void SizeLimits()
        {
            for (int count = -1; count <= 4; count++)
            foreach (int steps in new[] { 2, 4, 8, 10 })
            {
                var draft = NewGameSettings.CreateNewGeneration();
                draft.Mode = count < 0 ? GenerationMode.Simple : count == 0 ? GenerationMode.Expert : GenerationMode.Master;
                draft.Expanded = true;
                draft.Layout.TerrestrialSizeSteps = steps;
                if (count > 0)
                {
                    draft.Master = MasterDesign.CreateVariedSurfaceTemplate(count);
                    draft.Master.Stars[0].Layout.TerrestrialSizeSteps = steps;
                }
                var frozen = draft.Freeze();
                var contract = P2Runtime.PrepareNewSurfaceContract(frozen.CopyLayout(), frozen.CopyMaster(), frozen.UsesAstrophysicalRules);
                foreach (int host in new[] { 0, 1, 19, 79 })
                {
                    var bodies = ContractFactory.CreateStar(host, 87225 + host, contract.LayoutFor(host)).Bodies;
                    var rocky = bodies.Where(b => !b.IsMoon && !b.Gas).ToArray();
                    double upper = SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, steps);
                    Check(rocky.Max(b => b.ActualRadius) == upper && rocky.All(b => b.ActualRadius >= 200),
                        "the chosen upper radius is reached in the system");
                    if (steps > 2)
                        Check(rocky.Any(b => b.ActualRadius < upper), "a second rocky primary is smaller");
                    Check(bodies.Where(b => b.IsMoon).All(b => b.ActualRadius == 200), "rocky moons stay at 1×");
                    Check(bodies.Where(b => b.IsMoon).GroupBy(b => b.ParentIndex).Any(g => g.Count() > 1),
                        "the configured multi-moon parent exists");
                }
            }
        }

        private static void FreezeSurface()
        {
            var layout = P2Profile.CreateNewGeneration();
            layout.GeneratorVersionStamp = P2Profile.AstrophysicalGeneratorVersion;
            layout.TerrestrialSizeSteps = 10;
            var world = SizeMultiplierTests.CreateContract(layout, false, false);
            foreach (StarContract star in world.Stars)
            foreach (BodyContract body in star.Bodies)
            {
                if (body.Gas) ContractFactory.ResolveSize(body, layout, PlanetSizeCategory.GasGiant);
                body.ThemeId = body.Gas ? 2 : 1;
                body.OrbitRadiusAu = body.IsMoon ? 0.125 : 0.75;
                body.OrbitalPeriodSeconds = 1234;
                body.Surface = AstrophysicalThemeRules.FreezeSurface(body, body.Gas ? 0f : 0.7f);
            }
            world.ValidateStructure();
            StarContract remnant = world.Stars[0];
            remnant.Evolution = StellarEvolution.Remnant;
            BodyContract reserve = remnant.Bodies.First(b => !b.Birth && !b.Gas && !b.IsMoon);
            reserve.EvolutionVeins = new[] { new EvolutionVeinGoal(EVeinType.Mag, 2, true) };
            string text = P2ContractJson.ToCanonicalJson(world);
            var parsed = P2ContractJson.FromJson(JsonValue.Parse(text));
            Check(P2ContractJson.ToCanonicalJson(parsed) == text && parsed.UsesAstrophysicalRules &&
                JsonValue.Parse(text).Get("schemaVersion").AsInt() == 4, "canonical astrophysical P2 round-trip");
            Check(parsed.Stars[0].Evolution == StellarEvolution.Remnant &&
                parsed.Stars[0].Bodies[reserve.Index].EvolutionVeins.Single().Type == EVeinType.Mag,
                "frozen emergence and reserve flags round-trip");

            BodyContract large = parsed.Stars[0].Bodies.First(b => b.ActualRadius == 1000 && !b.Gas);
            string before = P2ContractJson.ComputeInputFingerprint(parsed);
            string beforeContract = P2ContractJson.ComputeContractSha256(parsed);
            Check(large.Surface.GeothermalFactor == 2f && large.Surface.WindStrength == 1.12f,
                "frozen 5× heat and wind use the selected formula");
            large.Surface = AstrophysicalThemeRules.FreezeSurface(large, 1.6f);
            Check(before != P2ContractJson.ComputeInputFingerprint(parsed) &&
                beforeContract != P2ContractJson.ComputeContractSha256(parsed), "both fingerprints include effective wind");
            large.Surface = null;
            try { parsed.ValidateStructure(); }
            catch (TitanWorldsGenerationException error) when (error.DataPath.EndsWith(".surface")) { return; }
            throw new InvalidOperationException("The new generator must require its frozen parameters.");
        }

        private static void ThemeRules()
        {
            Check(AstrophysicalThemeRules.ThemeWeight(11, 0, 1) == 2.5 &&
                AstrophysicalThemeRules.ThemeWeight(11, 0, 2) == 0 &&
                AstrophysicalThemeRules.ThemeWeight(11, 0, 5) == 0 &&
                AstrophysicalThemeRules.ThemeWeight(22, 1.1f, 5) == 3 &&
                AstrophysicalThemeRules.ThemeWeight(19, 1.6f, 5) == 2.5, "theme tier weights");
            int heat = 0, tide = 0;
            for (int seed = 1; seed <= 1000; seed++)
            {
                bool selected = AstrophysicalThemeRules.SelectVolcanism(seed, 102, 4, false);
                heat += selected ? 1 : 0;
                tide += AstrophysicalThemeRules.SelectVolcanism(seed, 103, 1, true) ? 1 : 0;
                Check(selected == AstrophysicalThemeRules.SelectVolcanism(seed, 102, 4, false) &&
                    !AstrophysicalThemeRules.SelectVolcanism(seed, 103, 1, false), "deterministic independent eligibility");
            }
            Check(heat > 130 && heat < 230 && tide > 170 && tide < 270, $"isolated draw frequency {heat}/{tide}");
        }

        private static void NativeThemeDraw()
        {
            var original = P5DysonUiTests.OriginalInstructions(typeof(PlanetGen).GetMethod(nameof(PlanetGen.SetPlanetTheme)));
            MethodInfo transform = typeof(AstrophysicalThemePatches).GetMethod("Transpile", BindingFlags.Static | BindingFlags.NonPublic);
            var instructions = (System.Collections.IEnumerable)transform.Invoke(null, new object[] { original });
            int sites = 0;
            foreach (object code in instructions)
                if (code.GetType().GetField("operand").GetValue(code) is MethodInfo m && m.Name == "SelectTheme") sites++;
            Check(sites == 1, "replace one candidate lookup and keep original RNG calls");
        }

        private static void CoevalPairing()
        {
            var early = new int[3];
            var late = new int[3];
            var evolved = new int[3];
            for (int seed = 1; seed <= 10000; seed++)
            {
                Count(early, GalacticMultiplicity.SampleCompanion(seed, 7, 1, EStarType.MainSeqStar, ESpectrType.B, 12f));
                Count(late, GalacticMultiplicity.SampleCompanion(seed, 7, 1, EStarType.MainSeqStar, ESpectrType.G, 1f));
                Count(evolved, GalacticMultiplicity.SampleCompanion(seed, 7, 1, EStarType.BlackHole, ESpectrType.X, 8f));
            }
            Check(early[0] > late[0] && late[1] > early[1] && evolved[2] > late[2],
                "early companions favor early and middle stars, solar hosts favor late stars, evolved hosts favor remnants");
            Check(StellarEvolutionRules.ThemeWeight(StellarEvolution.Remnant, 14) == 0.05 &&
                StellarEvolutionRules.ThemeWeight(StellarEvolution.Exposed, 14) == 0.20,
                "fixed stripping weights for water worlds");
            Check((StellarEvolutionRules.ForHost(EStarType.BlackHole, null) & StellarEvolution.Remnant) != 0 &&
                (int)EVeinType.Bamboo == 13 && (int)EVeinType.Mag == 14,
                "native host evolution and enum contract");

            var desc = new GameDesc { starNameLCID = 2052 };
            var galaxy = new GalaxyData { starCount = 20, stars = new StarData[20] };
            StarData dwarfPrimary = StarGen.CreateStar(galaxy, new VectorLF3(10, 0, 0), desc, 18, 47062,
                EStarType.WhiteDwarf, ESpectrType.X);
            galaxy.stars[17] = dwarfPrimary;
            MasterDesign doubleDwarf = MasterDesign.CreateGalacticTemplate(2);
            doubleDwarf.Stars[1].StellarType = MasterStellarType.WhiteDwarf;
            doubleDwarf.Stars[1].Spectrum = MasterSpectrum.Vanilla;
            StarData dwarfCompanion = CentralStarFactory.GenerateCompanion(galaxy, dwarfPrimary, desc,
                doubleDwarf.Stars[1], 2468);
            var contract = new CentralMultiStarContract(doubleDwarf, 12345678,
                new[] { new CentralStarMember(CentralStarFactory.CopyPrimary(dwarfPrimary)), new CentralStarMember(dwarfCompanion) },
                adaptOrbits: true, externalHost: true);
            StellarEvolution doubleDwarfFlags = StellarEvolutionRules.ForHost(dwarfPrimary.type, contract);
            Check((doubleDwarfFlags & (StellarEvolution.Exposed | StellarEvolution.WhiteDwarfCompanion)) ==
                (StellarEvolution.Exposed | StellarEvolution.WhiteDwarfCompanion),
                "double white dwarf host keeps white dwarf companion reserve eligibility");
            var probeHost = new StarContract
            {
                Evolution = doubleDwarfFlags,
                Bodies = new[]
                {
                    new BodyContract
                    {
                        Index = 0, Radius = 200, ActualRadius = 200,
                        EvolutionVeins = new[] { new EvolutionVeinGoal(EVeinType.Diamond, 2, true) }
                    }
                }
            };
            StellarEvolutionRules.Validate(probeHost, "doubleDwarf");
        }

        private static void MasterSingleStarLayoutCache()
        {
            var draft = NewGameSettings.CreateNewGeneration(true);
            draft.Mode = GenerationMode.Master;
            draft.Master = MasterDesign.CreateVariedSurfaceTemplate(1);
            var numberText = new Dictionary<GalaxySetupPanel.Number, string>();
            var numberErrors = new Dictionary<GalaxySetupPanel.Number, string>();
            var masterText = new Dictionary<string, string>();
            var masterErrors = new Dictionary<string, string>();

            masterText["outside.bodies"] = "13";
            GalaxySetupPanel.CommitMasterNumberEdit("outside.bodies", 13,
                value => draft.Layout.BodiesPerSystem = (int)value,
                sharesOutsideLayout: true, masterErrors, numberText, numberErrors);
            Check(draft.Layout.BodiesPerSystem == 13, "master single-star edit updates shared layout");

            draft.Mode = GenerationMode.Expert;
            GalaxySetupPanel.ApplyPresetInputs(draft, GenerationPreset.MorePlanets,
                numberText, numberErrors, masterText, masterErrors);
            draft.Mode = GenerationMode.Master;
            Check(draft.Layout.BodiesPerSystem == 14 && !masterText.ContainsKey("outside.bodies") &&
                !masterErrors.ContainsKey("outside.bodies"),
                "preset resets stale master outside text instead of showing 13 when 14 is generated");

            numberText[GalaxySetupPanel.Number.Bodies] = "99";
            numberErrors[GalaxySetupPanel.Number.Bodies] = "Total bodies requires 10-18.";
            masterText["outside.bodies"] = "15";
            GalaxySetupPanel.CommitMasterNumberEdit("outside.bodies", 15,
                value => draft.Layout.BodiesPerSystem = (int)value,
                sharesOutsideLayout: true, masterErrors, numberText, numberErrors);
            Check(draft.Layout.BodiesPerSystem == 15 &&
                !numberText.ContainsKey(GalaxySetupPanel.Number.Bodies) &&
                !numberErrors.ContainsKey(GalaxySetupPanel.Number.Bodies),
                "master outside edit clears stale Expert text and errors on the shared layout");

            masterText["outside.bodies"] = "99";
            masterErrors["outside.bodies"] = "Outside error.";
            numberText[GalaxySetupPanel.Number.Bodies] = "12";
            GalaxySetupPanel.CommitLayoutNumberEdit(GalaxySetupPanel.Number.Bodies, 12,
                value => draft.Layout.BodiesPerSystem = value,
                sharesOutsideLayout: true, numberErrors, masterText, masterErrors);
            Check(draft.Layout.BodiesPerSystem == 12 && !masterText.ContainsKey("outside.bodies") &&
                !masterErrors.ContainsKey("outside.bodies"),
                "Expert layout edit clears stale master single-star outside text and errors");

            masterText["outside.bodies"] = "15";
            GalaxySetupPanel.CommitLayoutNumberEdit(GalaxySetupPanel.Number.Bodies, 16,
                value => draft.Layout.BodiesPerSystem = value,
                sharesOutsideLayout: false, numberErrors, masterText, masterErrors);
            Check(masterText["outside.bodies"] == "15",
                "multi-star master keeps its separate outside layout input cache");

            masterText["outside.bodies"] = "";
            masterErrors["outside.bodies"] = "Total bodies requires 10-18.";
            Check(GalaxySetupPanel.FindActiveInputError(draft, GalaxySetupPanel.ShowsOutsideLayoutFor(draft),
                numberErrors, masterErrors, false) == "Total bodies requires 10-18.",
                "visible outside error blocks preview while enabled");
            Check(GalaxySetupPanel.FindActiveInputError(draft, showsOutsideLayout: false,
                numberErrors, masterErrors, false) == null,
                "hidden outside error is ignored when outside fields are hidden");
            masterErrors["star.1.bodies"] = "Birth error.";
            Check(GalaxySetupPanel.FindActiveInputError(draft, showsOutsideLayout: false,
                numberErrors, masterErrors, false) == "Birth error.",
                "visible starting-system errors remain active when outside fields are hidden");
            masterErrors.Remove("star.1.bodies");

            GalaxySetupPanel.ToggleAstrophysicalRulesInputs(draft, masterText, masterErrors);
            Check(draft.AstrophysicalRules == false && !GalaxySetupPanel.ShowsOutsideLayoutFor(draft) &&
                !masterText.ContainsKey("outside.bodies") && !masterErrors.ContainsKey("outside.bodies") &&
                GalaxySetupPanel.FindActiveInputError(draft, false, numberErrors, masterErrors, false) == null,
                "disabling astrophysical rules clears hidden outside inputs and unblocks preview");

            GalaxySetupPanel.ToggleAstrophysicalRulesInputs(draft, masterText, masterErrors);
            Check(draft.AstrophysicalRules == true && !masterText.ContainsKey("outside.bodies") &&
                GalaxySetupPanel.FindActiveInputError(draft, true, numberErrors, masterErrors, false) == null,
                "re-enabling astrophysical rules stays clean and renders from the backing layout");
        }

        private static void Count(int[] tally, (MasterStellarType Type, MasterSpectrum Spectrum) companion)
        {
            if (companion.Type == MasterStellarType.Vanilla)
            {
                if (companion.Spectrum == MasterSpectrum.O || companion.Spectrum == MasterSpectrum.B ||
                    companion.Spectrum == MasterSpectrum.A || companion.Spectrum == MasterSpectrum.F) tally[0]++;
                else tally[1]++;
            }
            else if (companion.Type == MasterStellarType.WhiteDwarf || companion.Type == MasterStellarType.NeutronStar ||
                companion.Type == MasterStellarType.BlackHole) tally[2]++;
        }

        private static void PreviewData()
        {
            var star = new StarContract { Index = 0, Evolution = StellarEvolution.Remnant };
            var snapshot = new GalaxySnapshot
            {
                Expanded = true,
                StarCount = 1,
                Stars = new[]
                {
                    new StarSnapshot { Id = 1, Planets = new[]
                    {
                        new PlanetSnapshot { Id = 101, Type = "Desert", RealRadius = 1000, WindStrength = 2.56f }
                    } }
                },
                AstrophysicalSystems = new[] { star }
            };
            GalaxyPreview preview = GalaxyPreview.FromSnapshot(snapshot);
            Check(preview.Expanded && preview.UsesAstrophysicalRules &&
                preview.Systems[0].Astrophysical.Evolution == StellarEvolution.Remnant &&
                preview.Systems[0].Bodies[0].SizeMultiplier == 5 &&
                preview.Systems[0].Bodies[0].WindStrength == 2.56f, "the preview reads the completed native result");
            snapshot.AstrophysicalSystems = null;
            preview = GalaxyPreview.FromSnapshot(snapshot);
            Check(preview.Expanded && !preview.UsesAstrophysicalRules &&
                preview.Systems[0].Astrophysical == null, "legacy expanded preview has no evolution hints");
        }

        private static void DeferredBirthMoonOrder()
        {
            var profile = P2Profile.CreateNewGeneration();
            profile.GeneratorVersionStamp = P2Profile.AstrophysicalGeneratorVersion;
            var world = SizeMultiplierTests.CreateContract(profile, false, false);
            StarContract star = Enumerable.Range(1, 64).Select(seed => ContractFactory.CreateStar(0, seed, profile))
                .First(plan => plan.Bodies.Count(body => body.IsMoon && body.ParentOrdinal == 1) == 1);
            world.Stars = new[] { star };
            world.BirthPlanetId = ContractFactory.BirthPlanetId(star);
            BodyContract deferred = star.Bodies.Last(body => body.IsMoon && body.ParentOrdinal == 1);
            foreach (BodyContract body in star.Bodies)
            {
                if (body.Gas) ContractFactory.ResolveSize(body, profile, PlanetSizeCategory.GasGiant);
                body.ThemeId = body.Gas ? 2 : 1;
                body.OrbitRadiusAu = body.IsMoon ? 0.1f : body.PrimaryOrdinal;
                body.OrbitalPeriodSeconds = 1234;
                body.Surface = AstrophysicalThemeRules.FreezeSurface(body, 0.7f);
            }
            GalaxySnapshot snapshot = MakeSnapshot();
            PlanetSnapshot innerMoon = snapshot.Stars[0].Planets[deferred.Index];
            Check(innerMoon.SunDistance < snapshot.Stars[0].Planets[deferred.Index - 1].SunDistance,
                "fixture reproduces the deferred moon's backwards distance in body order");
            var validate = typeof(GalaxyValidator).GetMethod("ValidateExpanded", BindingFlags.Static | BindingFlags.NonPublic)
                .CreateDelegate<Action<GalaxySnapshot, P2Contract>>();
            validate(snapshot, world);
            innerMoon.SunDistance += 0.001;
            Reject(snapshot, deferred.Index, "parent's heliocentric distance");

            // The same parent-before-child relationship is unsafe if the moon
            // finishes the array and therefore supplies the native system radius.
            BodyContract[] reordered = star.Bodies.Where(body => !ReferenceEquals(body, deferred)).Append(deferred).ToArray();
            int[] oldIndices = reordered.Select(body => body.Index).ToArray();
            for (int index = 0; index < reordered.Length; index++)
            {
                BodyContract body = reordered[index];
                if (body.IsMoon) body.ParentIndex = Array.IndexOf(oldIndices, body.ParentIndex);
                body.Index = index;
            }
            star.Bodies = reordered;
            Reject(MakeSnapshot(), deferred.Index, "outer StarData.systemRadius");

            GalaxySnapshot MakeSnapshot() => new GalaxySnapshot
            {
                StarCount = 1,
                BirthPlanetId = world.BirthPlanetId,
                Stars = new[] { new StarSnapshot
                {
                    Id = 1, Seed = star.Seed,
                    Planets = star.Bodies.Select(body => new PlanetSnapshot
                    {
                        Id = 101 + body.Index, Index = body.Index, InfoSeed = body.InfoSeed, Seed = body.GenSeed,
                        OrbitIndex = body.OrbitIndex, OrbitAround = body.IsMoon ? body.ParentOrdinal : 0,
                        Number = body.IsMoon ? body.MoonSlot : body.PrimaryOrdinal,
                        ParentPlanetId = body.IsMoon ? 101 + body.ParentIndex : 0,
                        Theme = body.ThemeId, Type = body.Gas ? "Gas" : "Ocean",
                        GasItems = body.Gas ? new[] { 1120, 1121 } : null,
                        RealRadius = body.ActualRadius, Radius = body.Gas ? 80 : 200,
                        Scale = body.Gas ? body.GasScale : body.ActualRadius / 200,
                        WindStrength = body.Surface.WindStrength,
                        Precision = body.Gas ? 64 : 200, Segment = body.Gas ? 2 : 5,
                        OrbitRadius = body.OrbitRadiusAu, OrbitalPeriod = body.OrbitalPeriodSeconds,
                        SunDistance = star.Bodies[body.IsMoon ? body.ParentIndex : body.Index].OrbitRadiusAu
                    }).ToArray()
                } }
            };

            void Reject(GalaxySnapshot candidate, int index, string reason)
            {
                try { validate(candidate, world); }
                catch (TitanWorldsGenerationException failure) when (
                    failure.DataPath == $"p2.stars[0].bodies[{index}].sunDistance" && failure.Reason.Contains(reason)) { return; }
                throw new InvalidOperationException("Expected the native sun-distance invariant to reject the fixture.");
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
