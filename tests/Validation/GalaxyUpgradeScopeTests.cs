using System;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static NewGameSettings UpgradeDraft(GenerationMode mode, int revision, bool astro)
        {
            var settings = Draft();
            settings.Mode = mode;
            settings.Expanded = true;
            settings.AstrophysicalRules = astro;
            var layout = PlanetaryLayout.CreatePeripheral(revision >= 2, revision >= 3, revision == 4);
            if (revision == 4) layout.BirthSizeSteps = 6;
            settings.Layout.PlanetaryLayout = layout;
            if (mode != GenerationMode.Master) settings.Master = null;
            else settings.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(layout);
            return settings;
        }

        private static void UpgradeSingleStars()
        {
            foreach (var mode in new[] { GenerationMode.Simple, GenerationMode.Expert })
            foreach (bool combat in new[] { false, true })
            {
                var settings = UpgradeDraft(mode, 4, mode == GenerationMode.Expert);
                var source = Generate(settings, null, combat);
                string original = P2ContractJson.ToCanonicalJson(source);
                Require(source.Master == null && source.Galactic == null &&
                    P2ContractJson.FromRoundTrip(source).Get("schemaVersion").AsInt() == 5);
                var plan = PlanFor(source);
                var stellar = plan.Current(2);
                stellar.Resize(2);
                InvalidUpgrade(() => plan.Select(stellar));
                var target = Changed(plan, 2);
                Require(P2ContractJson.FromRoundTrip(target).Get("schemaVersion").AsInt() == 12);
                var copy = MigrationPlan.Clone(target);
                plan.Verify(copy);
                Require(copy.Master == null && copy.Galactic == null && copy.Central == null &&
                    copy.NaturalBirthProfile.ToJson().ToStorageJson() == source.NaturalBirthProfile.ToJson().ToStorageJson() &&
                    copy.Stars[0].Bodies[2].ActualRadius == 600 && !copy.NeedsCentralMultiStar);
                Require(HostWorldSync.FromContract(copy).Kind == HostWorldSync.Kind.Unsupported);
                Require(Generate(settings, copy, combat).ContractSha256 == target.ContractSha256);
                Require(P2ContractJson.ToCanonicalJson(source) == original);
                var again = Changed(PlanFor(copy), 3);
                Require(again.Upgrades.Hosts.Count == 2 && again.Edits.For(2) != null);
                var bad = MigrationPlan.Clone(copy);
                bad.NaturalBirthProfile.Name += " changed";
                InvalidUpgrade(() => plan.Verify(bad));
                bad = MigrationPlan.Clone(copy);
                bad.Edits.For(2).Resize(1);
                InvalidUpgrade(() => bad.ValidateStructure());
                settings.Edits = copy.Edits.Clone();
                InvalidUpgrade(() => settings.Validate());
            }
        }

        private static void UpgradeHistoricalRules()
        {
            var first = PlanFor(Generate(UpgradeDraft(GenerationMode.Expert, 1, false), null));
            var outer = first.Current(2);
            outer.Planets = new PlanetTree();
            var parent = outer.Planets.Add(0, false, 6);
            var moon = outer.Planets.Add(parent.Key, false, first.NewMoonSteps(parent));
            Require(first.FixedMoonSize && moon.Steps == 2 && !first.AllowStellarEdits);
            first.Select(outer);
            moon.Steps = 4;
            InvalidUpgrade(() => first.Select(outer));
            Require(first.Current(2).Planets.Find(moon.Key).Steps == 2);

            var second = PlanFor(Generate(UpgradeDraft(GenerationMode.Simple, 2, false), null));
            var oversized = second.Index.Hosts.Where(h => (h.Reasons & Protection.LegacyMoon) != 0).ToArray();
            Require(oversized.Length > 0 && oversized.All(h => h.Classify(false) == Eligibility.Protected));
            var batch = second.PreviewMineral(second.Index.Hosts.Select(h => h.Id), 7, false);
            Require(batch.Hits.Count > 0 && batch.Hits.All(hit => oversized.All(h => h.Id != hit.Host)));
            var legacy = Generate(UpgradeDraft(GenerationMode.Master, 4, true), null);
            legacy.UsesUndampedVeinScreening = false;
            Stamp(legacy);
            var old = MigrationPlan.Clone(legacy);
            var plan = PlanFor(old);
            var copy = MigrationPlan.Clone(Changed(plan, 2));
            Require(copy.Upgrades.Extended && !copy.ScreenVeinsFor(2) && !copy.ScreenVeinsFor(3));
            plan.Verify(copy);
            copy.UsesUndampedVeinScreening = true;
            InvalidUpgrade(() => plan.Verify(copy));
        }

        private static void UpgradeSchemaIsolation()
        {
            var source = Generate(UpgradeDraft(GenerationMode.Simple, 4, true), null);
            var upgraded = Changed(PlanFor(source), 2);
            var master = Changed(PlanFor(Generate(Draft(), null)), 2);
            void Reject(P2Contract world, Action<JsonValue> change)
            {
                var doc = P2ContractJson.FromRoundTrip(world);
                change(doc);
                InvalidUpgrade(() => P2ContractJson.FromJson(doc));
            }
            void Replace(JsonValue doc, string name, JsonValue value)
            {
                doc.Members.RemoveAll(m => m.Key == name);
                doc.Add(name, value);
            }
            foreach (int version in new[] { 5, 9, 10, 11 })
                Reject(upgraded, d => Replace(d, "schemaVersion", JsonValue.Number(version)));
            Reject(upgraded, d => Replace(d, "upgrades", master.Upgrades.ToJson()));
            Reject(master, d => Replace(d, "upgrades", upgraded.Upgrades.ToJson()));
            Reject(upgraded, d => d.Members.RemoveAll(m => m.Key == "birthLayout"));
            Reject(upgraded, d => d.Add("unexpected", JsonValue.Number(1)));
            Reject(upgraded, d => d.Add("galactic", master.Galactic.ToJson()));
            Reject(upgraded, d => d.Add("dysonClearance", JsonValue.String("titanworlds-designer-dyson-1")));
            Reject(upgraded, d => d.Add("birthLayout", d.Get("birthLayout")));
            Reject(upgraded, d => Replace(d.Get("upgrades").Get("hosts").Items[0], "host", JsonValue.Number(3)));
            var bad = MigrationPlan.Clone(upgraded);
            bad.Edits.Hosts.Add(3, PlanFor(source).Current(3));
            InvalidUpgrade(() => bad.ValidateStructure());
            bad = MigrationPlan.Clone(upgraded);
            bad.Upgrades.Hosts.Add(3, new SystemUpgrades.Rule(false, false));
            InvalidUpgrade(() => bad.ValidateStructure());
            bad = MigrationPlan.Clone(upgraded);
            bad.Upgrades.Hosts[2] = new SystemUpgrades.Rule(false, true);
            InvalidUpgrade(() => bad.ValidateStructure());
            Require(!SystemUpgrades.Supports(null) && !SystemUpgrades.Supports(new P2Contract()));
            source.Input.IsPeaceMode = false;
            Require(!SystemUpgrades.Supports(source));
            InvalidUpgrade(() => PlanFor(source));
        }

        private static void UpgradeOlderLayouts()
        {
            foreach (var mode in new[] { GenerationMode.Simple, GenerationMode.Expert, GenerationMode.Master })
            for (int rev = 1; rev <= 3; rev++)
            foreach (bool astro in new[] { false, true })
            {
                var settings = UpgradeDraft(mode, rev, astro);
                bool combat = rev != 2;
                var source = Generate(settings, null, combat);
                var plan = PlanFor(source);
                int id = plan.Index.Hosts.First(h => h.Classify() == Eligibility.Full).Id;
                var target = Changed(plan, id);
                Require(P2ContractJson.FromRoundTrip(target).Get("schemaVersion").AsInt() == 12);
                var restored = MigrationPlan.Clone(target);
                plan.Verify(restored);
                Require(restored.GeneratorVersion == source.GeneratorVersion && restored.UsesCombatLayout == combat &&
                    restored.ScreenVeinsFor(id) == source.ScreenVeinsFor(id) && !restored.UsesUndampedVeinScreening);
                Require(Generate(settings, restored, combat).ContractSha256 == target.ContractSha256);
            }
        }

        private static NewGameSettings FixedDraft(GenerationMode mode, bool astro, int stars = 1)
        {
            var settings = NewGameSettings.CreateNewGeneration(astro);
            settings.Seed = 12345678;
            settings.StarCount = 20;
            settings.Mode = mode;
            settings.Expanded = true;
            settings.Layout.TerrestrialSizeSteps = 5;
            settings.Layout.GiantSizeSteps = 3;
            if (mode == GenerationMode.Master)
                settings.Master = MasterDesign.CreateGalacticTemplate(stars);
            return settings;
        }

        private static void UpgradeFixedIdentities()
        {
            foreach (var master in new[] { MasterDesign.CreateNewTemplate(1), MasterDesign.CreateCentralTemplate(2),
                MasterDesign.CreateGalacticTemplate(2), MasterDesign.CreateVariedSurfaceTemplate(2) })
            {
                var settings = FixedDraft(GenerationMode.Master, false);
                settings.Master = master;
                var source = Generate(settings, null);
                var plan = PlanFor(source);
                var edited = MigrationPlan.Clone(Changed(plan, 2));
                plan.Verify(edited);
                Require(edited.Master.IsCentral == source.Master.IsCentral &&
                    edited.HasGalacticMultiplicity == source.HasGalacticMultiplicity &&
                    edited.Central?.ToJson().ToStorageJson() == source.Central?.ToJson().ToStorageJson() &&
                    edited.Galactic?.ToJson().ToStorageJson() == source.Galactic?.ToJson().ToStorageJson());
                Require(Generate(settings, edited).ContractSha256 == edited.ContractSha256);
            }
            var single = Generate(FixedDraft(GenerationMode.Expert, false), null);
            single.GeneratorVersion = single.Profile.GeneratorVersionStamp = P2Profile.GeneratorVersion;
            Stamp(single);
            var old = MigrationPlan.Clone(single);
            var updated = MigrationPlan.Clone(Changed(PlanFor(old), 2));
            Require(updated.GeneratorVersion == P2Profile.GeneratorVersion && !updated.UsesRefinedSurface);
            foreach (string gen in new[] { P2Profile.ScaledGeneratorVersion, P2Profile.LegacyGeneratorVersion, "unknown" })
            {
                single.GeneratorVersion = single.Profile.GeneratorVersionStamp = gen;
                Require(!SystemUpgrades.Supports(single));
                InvalidUpgrade(() => PlanFor(single));
            }
        }

        private static void UpgradeFixedLayouts()
        {
            foreach (var mode in new[] { GenerationMode.Simple, GenerationMode.Expert, GenerationMode.Master })
            foreach (bool astro in new[] { false, true })
            foreach (bool combat in new[] { false, true })
            {
                var settings = FixedDraft(mode, astro);
                var source = Generate(settings, null, combat);
                Require(!source.UsesNaturalLayout && source.UsesSizeMultipliers && !source.UsesWideSystems);
                var plan = PlanFor(source);
                var editor = new UpgradeEditor(plan);
                editor.Pick(2);
                Require(editor.State == Eligibility.Limited && !plan.AllowStellarEdits);
                string old = plan.Intent();
                InvalidUpgrade(() => editor.Edit(e => e.Resize(1)));
                InvalidUpgrade(() => editor.Edit(e => e.Planets.Add(0, false, 2)));
                InvalidUpgrade(() => editor.Edit(e => e.Planets.Nodes[0].Steps++));
                InvalidUpgrade(() => editor.Edit(e => e.Planets.Nodes[0].ThemeId = 1));
                Require(old == plan.Intent());
                var copy = Changed(plan, 2);
                var persisted = MigrationPlan.Clone(copy);
                plan.Verify(persisted);
                Require(copy.Upgrades.Extended && !copy.UsesDesignerDysonLimitsFor(2) &&
                    copy.GeneratorVersion == source.GeneratorVersion && copy.TotalBodies == source.TotalBodies);
                var next = PlanFor(copy);
                var batch = next.PreviewMineral(new[] { 1, 3 }, 7, false);
                Require(next.ApplyBatch(batch) == 1 && batch.Protected == 1);
                var prepared = next.Prepare();
                next.Verify(prepared);
                Stamp(prepared);
                var loaded = MigrationPlan.Clone(prepared);
                next.Verify(loaded);
                Require(loaded.Stars[2].Bodies.Any(b => b.ExcludeVeins != 0) &&
                    loaded.Edits.Hosts.Count == 2 && !loaded.UsesDesignerDysonLimitsFor(3));
                Require(Generate(settings, loaded, combat).ContractSha256 == prepared.ContractSha256);
                var invalid = MigrationPlan.Clone(prepared);
                invalid.Edits.For(2).Planets.Nodes[0].Steps++;
                InvalidUpgrade(() => invalid.ValidateStructure());
                invalid = MigrationPlan.Clone(prepared);
                invalid.Upgrades.Hosts[2] = new SystemUpgrades.Rule(true, false);
                InvalidUpgrade(() => invalid.ValidateStructure());
            }
        }
    }
}
