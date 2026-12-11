using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TitanWorlds.Configuration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.UI;

namespace TitanWorlds.ValidationTests
{
    internal static class NaturalLayoutEditorTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("natural preset settings replace displayed ranges without changing the birth layout",
                P5DysonUiTests.WithReferences(Presets));
            run("both Master entry points preserve a 5× layout-4 draft when creating the birth layout",
                P5DysonUiTests.WithReferences(MasterBirthLayout));
            run("birth selector mirrors all nine sizes across Simple, Expert and Master",
                P5DysonUiTests.WithReferences(BirthSizeSelection));
            run("birth selector preserves all three imported legacy schemas and hides on vanilla and Rogue starts",
                P5DysonUiTests.WithReferences(BirthSizeGuards));
            run("birth giant hint follows positive weights in the current mode's birth layout",
                P5DysonUiTests.WithReferences(BirthGiantHint));
            run("layout editor range and weight edits commit only valid distributions",
                P5DysonUiTests.WithReferences(Weights));
            run("only active natural layout inputs can invalidate a preview",
                P5DysonUiTests.WithReferences(VisibleErrors));
            run("coupled range edits resolve pending opposite bounds and clear both errors",
                P5DysonUiTests.WithReferences(CoupledRangeEdits));
            run("coupled weight edits resolve pending zero weights and preserve sibling syntax errors",
                P5DysonUiTests.WithReferences(CoupledWeightEdits));
            run("selected host preview exposes generated counts, moon parents and inclinations", Preview);
            run("natural layout preview exposes rocky primary distribution without astrophysical rules and marks zero-rocky hosts",
                PreviewWithoutAstrophysicalRules);
        }

        private static void MasterBirthLayout()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Layout.PlanetaryLayout.BirthSizeSteps = 10;
            draft.Mode = GenerationMode.Master;
            foreach (string handler in new[] { "ChangeMode", "ReplaceMasterTemplate" })
            {
                MethodInfo method = typeof(GalaxySetupPanel).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic);
                var code = P5DysonUiTests.OriginalInstructions(method);
                FieldInfo operand = code[0].GetType().GetField("operand");
                Check(code.Cast<object>().Select(i => operand.GetValue(i)).OfType<MethodInfo>()
                    .Any(m => m.DeclaringType == typeof(GalaxySetupPanel) && m.Name == nameof(GalaxySetupPanel.PrepareMasterBirthLayout)),
                    handler + " must initialize its birth layout from the current draft");
                draft.Master = handler == "ChangeMode" ? MasterDesign.CreateGalacticTemplate(1) :
                    MasterDesign.CreateVariedSurfaceTemplate(2);
                GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
                var birth = draft.Freeze().CopyMaster().Stars[0].Layout.PlanetaryLayout;
                Check(birth.UsesBirthSize && birth.BirthSizeSteps == 10, handler + " lost the 5× birth size");
            }
            var customized = draft.Master.Stars[0].Layout.PlanetaryLayout;
            customized.Moons = new WeightedCount(2, 2);
            customized.BirthSizeSteps = 3;
            GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
            Check(ReferenceEquals(customized, draft.Master.Stars[0].Layout.PlanetaryLayout) &&
                customized.Moons.Minimum == 2 && customized.BirthSizeSteps == 10,
                "Returning to an existing Master design must retain its other birth layout edits.");
        }

        private static void BirthSizeSelection()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            GenerationPresets.Apply(draft, GenerationPreset.LargeWorlds);
            Check(GalaxySetupPanel.SetBirthSize(draft, 9) && draft.Master == null,
                "Simple edits must also work before Master has been opened.");
            draft.Master = MasterDesign.CreateGalacticTemplate(1);
            GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
            PlanetaryLayout outside = draft.Layout.PlanetaryLayout;
            PlanetaryLayout masterBirth = draft.Master.Stars[0].Layout.PlanetaryLayout;
            foreach (GenerationMode mode in new[] { GenerationMode.Expert, GenerationMode.Master, GenerationMode.Simple })
            {
                draft.Mode = mode;
                Check(ReferenceEquals(GalaxySetupPanel.ActiveBirthLayout(draft), mode == GenerationMode.Master ? masterBirth : outside),
                    "The selector must display the active mode's layout.");
                foreach (int steps in SizeChoices.SupportedHalfSteps)
                {
                    GalaxySetupPanel.SetBirthSize(draft, steps);
                    Check(masterBirth.BirthSizeSteps == steps && outside.BirthSizeSteps == steps, mode + " lost step " + steps);
                    Check(!GalaxySetupPanel.SetBirthSize(draft, steps), "Selecting the current size is a no-op.");
                    draft.Freeze();
                }
                Check(!GalaxySetupPanel.SetBirthSize(draft, 1) && !GalaxySetupPanel.SetBirthSize(draft, 11) &&
                    masterBirth.BirthSizeSteps == 10 && outside.BirthSizeSteps == 10, "Unsupported steps changed the draft.");
            }
            var legacy = draft.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(true, true);
            Check(GalaxySetupPanel.SetBirthSize(draft, 4) && legacy.BirthSizeSteps == 2 && !legacy.UsesBirthSize,
                "Editing the outside layout wrote through to a legacy Master layout.");
            draft.Mode = GenerationMode.Master;
            draft.Master.Stars[0].Layout.PlanetaryLayout = masterBirth;
            legacy = draft.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(true, true);
            Check(GalaxySetupPanel.SetBirthSize(draft, 5) && legacy.BirthSizeSteps == 2 && !legacy.UsesBirthSize,
                "Editing Master wrote through to a legacy outside layout.");
        }

        private static void BirthSizeGuards()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            Check(GalaxySetupPanel.ActiveBirthLayout(draft) == null && !GalaxySetupPanel.SetBirthSize(draft, 10),
                "Vanilla must hide the selector.");
            draft.Expanded = true;
            draft.VirtualAnchor = true;
            Check(GalaxySetupPanel.ActiveBirthLayout(draft) == null && !GalaxySetupPanel.SetBirthSize(draft, 10),
                "Rogue start must hide the selector.");
            draft.VirtualAnchor = false;
            for (int revision = 1; revision <= 3; revision++)
            {
                foreach (GenerationMode mode in Enum.GetValues(typeof(GenerationMode)))
                {
                    draft.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(revision >= 2, revision >= 3);
                    draft.Mode = mode;
                    draft.Master = MasterDesign.CreateGalacticTemplate(1);
                    GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
                    string json = UserProfileJson.Serialize(draft);
                    NewGameSettings imported = UserProfileJson.Parse(json);
                    Check(GalaxySetupPanel.ActiveBirthLayout(imported)?.UsesBirthSize == false &&
                        !GalaxySetupPanel.SetBirthSize(imported, 10) && UserProfileJson.Serialize(imported) == json,
                        $"Changing birth size altered the imported layout-{revision} {mode} profile.");
                }
            }
        }

        private static void BirthGiantHint()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Master = MasterDesign.CreateGalacticTemplate(1);
            GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
            draft.Expanded = true;
            draft.Layout.PlanetaryLayout.GiantSizes = new WeightedCount(2, 5, new[] { 1, 0, 0, 1 });
            draft.Master.Stars[0].Layout.PlanetaryLayout.GiantSizes = new WeightedCount(2, 5, new[] { 1, 0, 0, 0 });
            foreach (int steps in new[] { 9, 10 })
            {
                draft.Mode = GenerationMode.Expert;
                GalaxySetupPanel.SetBirthSize(draft, steps);
                Check(GalaxySetupPanel.CanFloorBirthGiant(GalaxySetupPanel.ActiveBirthLayout(draft)),
                    "A positive higher giant tier permits the floor even when 1.5× has weight zero.");
                draft.Mode = GenerationMode.Master;
                Check(!GalaxySetupPanel.CanFloorBirthGiant(GalaxySetupPanel.ActiveBirthLayout(draft)),
                    "Master's birth giants are locked to 1× even though the outside layout enables larger giants.");
            }
        }

        private static void Presets()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Mode = GenerationMode.Master;
            draft.Master = MasterDesign.CreateGalacticTemplate(1);
            draft.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth();
            var numbers = new Dictionary<GalaxySetupPanel.Number, string>();
            var errors = new Dictionary<GalaxySetupPanel.Number, string>();
            var masterText = new Dictionary<string, string>
            {
                ["outside.planetary.primaries.minimum"] = "",
                ["star.1.planetary.primaries.exact"] = "9"
            };
            var masterErrors = new Dictionary<string, string> { ["outside.planetary.primaries.minimum"] = "invalid" };
            PlanetaryLayout birth = draft.Master.Stars[0].Layout.PlanetaryLayout;
            foreach (GenerationPreset preset in Enum.GetValues(typeof(GenerationPreset)))
            {
                GalaxySetupPanel.ApplyPresetInputs(draft, preset, numbers, errors, masterText, masterErrors);
                draft.Layout.PlanetaryLayout.Validate(false);
                Check(ReferenceEquals(birth, draft.Master.Stars[0].Layout.PlanetaryLayout) &&
                    !masterText.ContainsKey("outside.planetary.primaries.minimum") &&
                    !masterErrors.ContainsKey("outside.planetary.primaries.minimum") &&
                    masterText["star.1.planetary.primaries.exact"] == "9",
                    "A preset replaces only the outside layout and its input cache.");
            }
            Check(draft.Layout.PlanetaryLayout.RockySizes.Allows(10), "The displayed Mixed profile includes 5×.");
            GenerationPresets.Apply(draft, GenerationPreset.MorePlanets);
            Check(draft.Layout.PlanetaryLayout.Primaries.Minimum == 8 && draft.Layout.PlanetaryLayout.Primaries.Maximum == 13,
                "More Planets exposes the preset's actual weighted count range.");
        }

        private static void Weights()
        {
            var distribution = new WeightedCount(2, 4, new[] { 1, 0, 0 });
            Check(!GalaxySetupPanel.UpdateCountBounds(distribution, 3, 4) && distribution.Allows(2),
                "Removing the only positive option leaves the committed distribution intact.");
            Check(GalaxySetupPanel.UpdateCountBounds(distribution, 3, 5) &&
                !distribution.Allows(3) && !distribution.Allows(4) && distribution.Weight(5) == 1,
                "Newly entered values receive weight 1 and overlapping weights are retained.");
            Check(!GalaxySetupPanel.ChangePlanetaryWeight(distribution, 3, 5, 5, 0) && distribution.Weight(5) == 1,
                "Zero weight on the last active option is rejected without altering generation.");
            Check(GalaxySetupPanel.ChangePlanetaryWeight(distribution, 2, 10, 10, 5) &&
                distribution.Weight(10) == 5 && distribution.Weight(2) == 0,
                "Adding the highest multiplier does not permit hidden lower bins.");
        }

        private static void VisibleErrors()
        {
            var draft = NewGameSettings.CreateNaturalGeneration();
            draft.Expanded = true;
            var numbers = new Dictionary<GalaxySetupPanel.Number, string> { [GalaxySetupPanel.Number.Bodies] = "legacy" };
            var errors = new Dictionary<string, string>
            {
                ["star.1.planetary.primaries.exact"] = "birth",
                ["outside.planetary.primaries.minimum"] = "outside"
            };
            string Error() => GalaxySetupPanel.FindActiveInputError(draft, GalaxySetupPanel.ShowsOutsideLayoutFor(draft), numbers, errors, false);
            Check(Error() == null, "Simple does not validate hidden Expert or Master text.");
            draft.Mode = GenerationMode.Expert;
            Check(Error() == "outside", "Outside inputs are active in Expert.");
            draft.Mode = GenerationMode.Master;
            Check(Error() == "birth", "Birth inputs are active in Master.");
            draft.Mode = GenerationMode.Expert;
            draft.Expanded = false;
            Check(Error() == null, "Unexpanded mode hides all layout-only inputs.");
        }

        private static void CoupledRangeEdits()
        {
            const string key = "outside.planetary.primaries.";
            const string rangeError = "range error";

            // Upward shift past previous maximum: 2..12 -> min=13 (fails) -> max=16 (commits 13..16, clears both).
            var up = new WeightedCount(2, 12);
            var text = new Dictionary<string, string>();
            var errors = new Dictionary<string, string>();
            Check(!GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, true, "13", false, 1, 16, up, text, errors,
                "Minimum", rangeError, false, out bool changed) && !changed && errors.ContainsKey(key + "minimum"),
                "Pending minimum edit should defer until blur.");
            Check(!GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, true, "13", true, 1, 16, up, text, errors,
                "Minimum", rangeError, false, out changed) && !changed && up.Minimum == 2 &&
                errors[key + "minimum"] == rangeError && text[key + "minimum"] == "13",
                "Minimum above committed maximum should report range error while keeping pending text.");
            Check(GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, false, "16", true, 1, 16, up, text, errors,
                "Maximum", rangeError, false, out changed) && changed &&
                up.Minimum == 13 && up.Maximum == 16 && errors.Count == 0,
                "Raising maximum should resolve the pending minimum and clear both errors.");

            // Downward shift past previous minimum: 8..13 -> max=5 (fails) -> min=2 (commits 2..5, clears both).
            var down = new WeightedCount(8, 13);
            text.Clear();
            errors.Clear();
            Check(!GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, false, "5", true, 1, 16, down, text, errors,
                "Maximum", rangeError, false, out changed) && !changed && down.Maximum == 13 &&
                errors.ContainsKey(key + "maximum"),
                "Maximum below committed minimum should wait for matching minimum.");
            Check(GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, true, "2", true, 1, 16, down, text, errors,
                "Minimum", rangeError, false, out changed) && changed &&
                down.Minimum == 2 && down.Maximum == 5 && errors.Count == 0,
                "Lowering minimum should resolve the pending maximum and clear both errors.");

            // Inverted pending partner still fails cleanly until corrected.
            Check(!GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, true, "13", true, 1, 16, down, text, errors,
                "Minimum", rangeError, false, out _), "13 >= 5 must fail against pending maximum.");
            Check(!GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, false, "10", true, 1, 16, down, text, errors,
                "Maximum", rangeError, false, out _) && errors.ContainsKey(key + "maximum"),
                "13 >= 10 must reject against pending minimum.");

            // Partner syntax error stays preserved while valid side commits against committed partner, then recovers.
            var syntax = new WeightedCount(2, 12);
            text.Clear();
            errors.Clear();
            Check(!GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, true, "", true, 1, 16, syntax, text, errors,
                "Minimum", rangeError, false, out _) && errors.ContainsKey(key + "minimum"),
                "Empty minimum must fail with syntax error.");
            Check(GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, false, "16", true, 1, 16, syntax, text, errors,
                "Maximum", rangeError, false, out changed) && changed &&
                syntax.Minimum == 2 && syntax.Maximum == 16 &&
                errors.ContainsKey(key + "minimum") && !errors.ContainsKey(key + "maximum"),
                "Partner syntax error must remain active until fixed.");
            Check(GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, true, "13", true, 1, 16, syntax, text, errors,
                "Minimum", rangeError, false, out changed) && changed &&
                syntax.Minimum == 13 && syntax.Maximum == 16 && errors.Count == 0,
                "Fixing partner syntax error should commit against the new maximum.");

            // Zero-weight range recovery: 2..5 [0,0,1,1] -> max=3 fails -> min=1 commits [1,0,0] and clears both errors.
            var weighted = new WeightedCount(2, 5, new[] { 0, 0, 1, 1 });
            text.Clear();
            errors.Clear();
            Check(!GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, false, "3", true, 1, 16, weighted, text, errors,
                "Maximum", rangeError, false, out _) && errors[key + "maximum"] == rangeError,
                "Shrinking weighted range onto all-zero bins must fail.");
            Check(GalaxySetupPanel.ApplyPlanetaryBoundsEdit(key, true, "1", true, 1, 16, weighted, text, errors,
                "Minimum", rangeError, false, out changed) && changed &&
                weighted.Minimum == 1 && weighted.Maximum == 3 &&
                weighted.Weight(1) == 1 && weighted.Weight(2) == 0 && weighted.Weight(3) == 0 && errors.Count == 0,
                "Widening the other end should commit [1, 0, 0] and clear both range errors.");
        }

        private static void CoupledWeightEdits()
        {
            const string key = "outside.planetary.primaries.";
            const string zeroError = "zero weights";
            var counts = new WeightedCount(2, 3, new[] { 1, 0 });
            var text = new Dictionary<string, string>();
            var errors = new Dictionary<string, string>();

            Check(!GalaxySetupPanel.ApplyPlanetaryWeightEdit(key, 2, 3, 2, "0", counts, text, errors,
                "2", zeroError, false) && counts.Weight(2) == 1 && errors[key + "weight.2"] == zeroError,
                "Zeroing the last active weight should wait until another bin is positive.");
            Check(GalaxySetupPanel.ApplyPlanetaryWeightEdit(key, 2, 3, 3, "5", counts, text, errors,
                "3", zeroError, false) && counts.Weight(2) == 0 && counts.Weight(3) == 5 && errors.Count == 0,
                "Enabling another weight should commit the pending zero and clear both weight errors.");

            // Sibling syntax error stays untouched while valid weight commits, then both recover.
            Check(!GalaxySetupPanel.ApplyPlanetaryWeightEdit(key, 2, 3, 2, "", counts, text, errors,
                "2", zeroError, false) && errors.ContainsKey(key + "weight.2"),
                "Invalid weight text should record a syntax error.");
            Check(!GalaxySetupPanel.ApplyPlanetaryWeightEdit(key, 2, 3, 3, "0", counts, text, errors,
                "3", zeroError, false) && errors.ContainsKey(key + "weight.2") && errors[key + "weight.3"] == zeroError,
                "Zeroing remaining committed bin while sibling has syntax error must reject.");
            Check(GalaxySetupPanel.ApplyPlanetaryWeightEdit(key, 2, 3, 2, "4", counts, text, errors,
                "2", zeroError, false) && counts.Weight(2) == 4 && counts.Weight(3) == 0 && errors.Count == 0,
                "Fixing sibling syntax error should commit both pending weights and clear both errors.");
        }

        private static void PreviewWithoutAstrophysicalRules()
        {
            var giantOnly = new StarSnapshot
            {
                Id = 1,
                Planets = new[]
                {
                    new PlanetSnapshot { Id = 101, Type = "Gas", RealRadius = 800, GasItems = new[] { 1120, 1121 } }
                }
            };
            var mixedRocky = new StarSnapshot
            {
                Id = 2,
                Planets = new[]
                {
                    new PlanetSnapshot { Id = 201, Type = "Desert", RealRadius = 400 },
                    new PlanetSnapshot { Id = 202, Type = "Ice", RealRadius = 600 },
                    new PlanetSnapshot { Id = 203, Type = "Ocean", RealRadius = 200, OrbitAround = 1, ParentPlanetId = 201 }
                }
            };
            var snapshot = new GalaxySnapshot
            {
                StarCount = 2,
                UsesNaturalLayout = true,
                AstrophysicalSystems = null,
                Stars = new[] { giantOnly, mixedRocky }
            };
            GalaxyPreview preview = GalaxyPreview.FromSnapshot(snapshot);
            Check(preview.UsesNaturalLayout && !preview.UsesAstrophysicalRules,
                "Natural layout without astrophysical rules should still expose UsesNaturalLayout.");
            Check(GalaxySetupPanel.FormatRockySizeDistribution(preview.Systems[0], false) == "Rocky primaries in this system  ·  none" &&
                GalaxySetupPanel.FormatRockySizeDistribution(preview.Systems[0], true) == "本系岩质主行星  ·  无",
                "Zero rocky primary system should display an explicit none label instead of a dangling heading.");
            Check(GalaxySetupPanel.FormatRockySizeDistribution(preview.Systems[1], false) == "Rocky primaries in this system  ·  2× × 1  ·  3× × 1" &&
                GalaxySetupPanel.FormatRockySizeDistribution(preview.Systems[1], true) == "本系岩质主行星  ·  2× × 1  ·  3× × 1",
                "Mixed rocky system should format per-multiplier counts excluding moons.");
        }

        private static void Preview()
        {
            var snapshot = new GalaxySnapshot
            {
                StarCount = 1,
                Stars = new[] { new StarSnapshot { Id = 1, Planets = new[]
                {
                    new PlanetSnapshot { Id = 101, Type = "Desert", RealRadius = 1000 },
                    new PlanetSnapshot { Id = 102, Type = "Gas", RealRadius = 800, GasItems = new[] { 1120, 1121 } },
                    new PlanetSnapshot { Id = 103, Type = "Ocean", RealRadius = 200,
                        OrbitAround = 2, ParentPlanetId = 102, OrbitInclination = 13.5 }
                } } }
            };
            SystemPreview result = GalaxyPreview.FromSnapshot(snapshot).Systems[0];
            Check(result.RockyPrimaries == 1 && result.Giants == 1 && result.Moons == 1 &&
                result.MoonsOf(101) == 0 && result.MoonsOf(102) == 1 && result.Bodies[2].Inclination == 13.5,
                "The host summary comes from the generated bodies, including their true parent and tilt.");
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
