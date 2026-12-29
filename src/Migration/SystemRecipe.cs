using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    internal enum RecipeKind { Industry, Mining, Dyson, Moons, Twin, Supply, Rebuild, Layout }
    internal enum SkipReason { Protected, Planned, InheritedDesign, Limited, Incompatible, NoChange, Capacity }

    // A recipe is a proposal in the source's generation format. It never
    // switches generators, rerolls a galaxy seed or changes a protected host.
    internal sealed class SystemRecipe
    {
        internal RecipeKind Kind;
        internal int Quantity = 2, Size = 8, Mineral = 4;
        internal uint SupplyMask = (1u << 1) | (1u << 2) | (1u << 3) | (1u << 4);
        internal StarChoice Primary = StarChoice.G, Companion = StarChoice.K;
        internal int MinPlanets = 6, MaxPlanets = 10, MinMoons = 1, MaxMoons = 5;
        internal int MinSize = 2, MaxSize = 10, Giants = 20, Double = 20, Triple = 10;
        internal int Theme, ThemePercent = 50, RotationPercent = 20, Variation;
        internal BodyRotationChoice Rotation;
        internal bool ChangeStars;
        internal string Layout;

        internal SystemRecipe Copy() => (SystemRecipe)MemberwiseClone();

        internal void Validate()
        {
            Require(Enum.IsDefined(typeof(RecipeKind), Kind) && Quantity >= 1 && Quantity <= 8 &&
                Size >= 2 && Size <= 10 && Mineral >= 1 && Mineral <= 14 &&
                (SupplyMask & ~0x7ffeu) == 0 && (Kind != RecipeKind.Supply || SupplyMask != 0),
                "Invalid template options.");
            Require(Enum.IsDefined(typeof(StarChoice), Primary) && Primary <= StarChoice.BlackHole &&
                Enum.IsDefined(typeof(StarChoice), Companion), "Invalid template stars.");
            Require(MinPlanets >= 1 && MinPlanets <= MaxPlanets && MaxPlanets <= PlanetaryLayout.MaximumPrimaries &&
                MinMoons >= 0 && MinMoons <= MaxMoons && MaxMoons <= MinPlanets * PlanetaryLayout.MaximumMoonsPerParent &&
                MaxMoons + MaxPlanets <= PlanetaryLayout.MaximumBodies && MinSize >= 2 && MinSize <= MaxSize && MaxSize <= 10,
                "Invalid planet or moon range.");
            Require(Percent(Giants) && Percent(Double) && Percent(Triple) && Double + Triple <= 100 &&
                Percent(ThemePercent) && Percent(RotationPercent) && Theme >= 0 &&
                Enum.IsDefined(typeof(BodyRotationChoice), Rotation) && Variation >= 0 && Variation <= 999,
                "Invalid generation settings.");
            if (Kind == RecipeKind.Layout) ReadLayout(Layout);
        }

        private static bool Percent(int value) => value >= 0 && value <= 100;

        // Export choices only. There is no save name, original planet ID, host
        // seed, lock state, world identity or path in a shareable template.
        private const string Revision = "titanworlds-local-layout-1";

        internal static string ExportLayout(HostEdit original)
        {
            Require(original?.Planets != null, "Select a designed system.");
            var tree = new PlanetTree();
            CopyBodies(original.Planets, tree);
            var members = JsonValue.Array(null);
            foreach (var choice in original.Members) members.Items.Add(JsonValue.String(choice.ToString()));
            return JsonValue.Object(null).Add("version", JsonValue.String(Revision)).Add("stars", members)
                .Add("planets", tree.ToJson()).ToJson();
        }

        internal static HostEdit ReadLayout(string text)
        {
            Require(!string.IsNullOrWhiteSpace(text) && text.Length <= 32768, "Invalid shared layout.");
            var doc = JsonValue.Parse(text, 12);
            PlanetaryLayout.RequireFields(doc, "layout", "version", "stars", "planets");
            Require(doc.Get("version").AsString() == Revision, "Invalid shared layout.");
            var stars = doc.Get("stars").AsArray();
            Require(stars.Count <= MasterDesign.MaxStars, "Invalid shared stars.");
            var template = new HostEdit { HostId = 2, Planets = PlanetTree.Read(doc.Get("planets")) };
            if (stars.Count != 0) template.Resize(stars.Count);
            for (int i = 0; i < stars.Count; i++)
            {
                string token = stars[i].AsString();
                Require(Enum.TryParse(token, out StarChoice choice) && choice.ToString() == token, "Invalid shared star type.");
                template.Members[i] = choice;
            }
            template.Validate(2);
            Require(template.Planets.Nodes.All(n => !n.Fixed && !n.GroupLocked && n.Roll == 0),
                "A shared layout cannot set protection flags.");
            return template;
        }

        private static void CopyBodies(PlanetTree original, PlanetTree target)
        {
            var keys = new Dictionary<int, int> { [0] = 0 };
            foreach (var n in original.EmissionOrder(false))
            {
                var item = target.Add(keys[n.Parent], n.Giant, n.Steps);
                keys.Add(n.Key, item.Key);
                item.Rotation = n.Rotation;
                item.ThemeId = n.ThemeId;
                item.IncludeVeins = n.IncludeVeins;
                item.ExcludeVeins = n.ExcludeVeins;
            }
        }

        internal SkipReason? ApplyTo(MigrationPlan plan, HostEdit edit, HostEdit pattern)
        {
            var tree = edit.Planets;
            int id = edit.HostId;
            bool stellar = Kind == RecipeKind.Twin || Kind == RecipeKind.Dyson ||
                Kind == RecipeKind.Rebuild && ChangeStars || pattern?.Members.Length > 0;
            if (stellar && !plan.AllowStellarEdits) return SkipReason.Incompatible;
            if (Kind != RecipeKind.Mining && Kind != RecipeKind.Supply &&
                plan.Index.Get(id).Classify(plan.ProtectMarks) != Eligibility.Full) return SkipReason.Limited;

            var rocky = tree.EmissionOrder(false).Where(n => !n.Giant && !n.Fixed && !tree.Protected(n)).ToArray();
            switch (Kind)
            {
                case RecipeKind.Industry:
                    var primaries = rocky.Where(n => n.Parent == 0).OrderByDescending(n => n.Steps).Take(Quantity).ToList();
                    while (primaries.Count < Quantity)
                    {
                        if (!UpgradeEditor.CanAddPrimary(tree)) return SkipReason.Capacity;
                        primaries.Add(tree.Add(0, false, Size));
                    }
                    foreach (var p in primaries) p.Steps = Math.Max(p.Steps, Size);
                    break;
                case RecipeKind.Mining:
                    uint mineral = 1u << Mineral;
                    foreach (var n in rocky.Where(n => ((n.IncludeVeins | n.ExcludeVeins) & mineral) == 0)
                        .OrderByDescending(n => n.Steps).Take(Quantity)) n.IncludeVeins |= mineral;
                    break;
                case RecipeKind.Supply:
                    if (rocky.Length == 0) return SkipReason.Capacity;
                    int next = 0;
                    for (int type = 1; type <= 14; type++)
                    {
                        uint bit = 1u << type;
                        if ((SupplyMask & bit) == 0 || rocky.Any(n => (n.IncludeVeins & bit) != 0)) continue;
                        var candidates = rocky.Where(n => (n.ExcludeVeins & bit) == 0).ToArray();
                        if (candidates.Length == 0) return SkipReason.Incompatible;
                        candidates[next++ % candidates.Length].IncludeVeins |= bit;
                    }
                    break;
                case RecipeKind.Moons:
                    var parent = tree.Children(0).FirstOrDefault(n => n.Giant && tree.Children(n.Key).Count + Quantity <= 8);
                    if (parent == null)
                    {
                        if (!UpgradeEditor.CanAddPrimary(tree)) return SkipReason.Capacity;
                        parent = tree.Add(0, true, 2);
                    }
                    if (tree.Nodes.Count + Quantity > PlanetaryLayout.MaximumBodies) return SkipReason.Capacity;
                    for (int i = 0; i < Quantity; i++)
                        tree.Add(parent.Key, false, plan.FixedMoonSize ? 2 : Size);
                    break;
                case RecipeKind.Twin:
                    if (plan.Source.Galactic.ForHost(id).Count != 1) return SkipReason.Incompatible;
                    edit.Resize(2);
                    UpgradeEditor.SetMember(edit, 0, Primary);
                    UpgradeEditor.SetMember(edit, 1, Companion);
                    break;
                case RecipeKind.Dyson:
                    edit.Resize(plan.Source.Galactic.ForHost(id).Count);
                    UpgradeEditor.SetMember(edit, 0, Primary);
                    var receiver = rocky.FirstOrDefault(n => n.Parent == 0);
                    if (receiver == null)
                    {
                        if (!UpgradeEditor.CanAddPrimary(tree)) return SkipReason.Capacity;
                        receiver = tree.Add(0, false, Size);
                    }
                    receiver.Steps = Math.Max(receiver.Steps, Size);
                    receiver.Rotation = BodyRotationChoice.TidalLocked;
                    break;
                case RecipeKind.Rebuild:
                    if (Theme != 0 && !plan.Source.EffectiveThemeIds.Contains(Theme)) return SkipReason.Incompatible;
                    Rebuild(plan, edit);
                    break;
                case RecipeKind.Layout:
                    Require(pattern != null, "Missing shared layout.");
                    if (pattern.Planets.Nodes.Any(n => n.ThemeId != 0 && !plan.Source.EffectiveThemeIds.Contains(n.ThemeId)) ||
                        plan.FixedMoonSize && pattern.Planets.Nodes.Any(n => n.Parent != 0 && n.Steps != 2))
                        return SkipReason.Incompatible;
                    foreach (var node in tree.Children(0)) tree.Remove(node.Key);
                    CopyBodies(pattern.Planets, tree);
                    if (pattern.Members.Length != 0)
                    {
                        edit.Resize(pattern.Members.Length);
                        for (int i = 0; i < edit.Members.Length; i++) UpgradeEditor.SetMember(edit, i, pattern.Members[i]);
                    }
                    break;
                default: throw new InvalidOperationException("Unknown template.");
            }
            return null;
        }

        private void Rebuild(MigrationPlan plan, HostEdit edit)
        {
            // Separate draws per host and option. Excluding another system
            // from a batch cannot shift the sequence of the remaining ones.
            int seed = ContractFactory.MixSeed(edit.NativeSeed, edit.HostId, 2800 + Variation);
            int Draw(int index, int stream, int min, int max) =>
                min + ContractFactory.MixSeed(seed, index, stream) % (max - min + 1);
            var tree = edit.Planets;
            // Retain the cursor. A replacement must not inherit a removed body's key.
            foreach (var n in tree.Children(0)) tree.Remove(n.Key);
            int primaries = Draw(0, 1, MinPlanets, MaxPlanets);
            int moons = Draw(0, 2, MinMoons, MaxMoons);
            if (ChangeStars)
            {
                int roll = Draw(0, 3, 0, 99);
                edit.Resize(roll < Triple ? 3 : roll < Triple + Double ? 2 : 1);
            }
            void Decorate(DesignBody n, int index)
            {
                if (n.Giant) return;
                if (Theme > 0 && Draw(index, 10, 0, 99) < ThemePercent) n.ThemeId = Theme;
                if (Draw(index, 11, 0, 99) < RotationPercent) n.Rotation = Rotation;
            }
            for (int i = 0; i < primaries; i++)
            {
                bool giant = Draw(i, 4, 0, 99) < Giants;
                var n = tree.Add(0, giant, giant ? plan.Source.Profile.GiantSizeSteps : Draw(i, 5, MinSize, MaxSize));
                Decorate(n, i);
            }
            for (int i = 0; i < moons; i++)
            {
                var parents = tree.Children(0).Where(p => UpgradeEditor.CanAddMoon(tree, p)).ToArray();
                var p = parents[Draw(i, 6, 0, parents.Length - 1)];
                int max = p.Giant ? MaxSize : Math.Min(MaxSize, p.Steps);
                var moon = tree.Add(p.Key, false, plan.FixedMoonSize ? 2 : Draw(i, 7, MinSize, max));
                Decorate(moon, primaries + i);
            }
        }
    }
}
