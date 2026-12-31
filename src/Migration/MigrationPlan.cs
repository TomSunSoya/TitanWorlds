using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Models;

namespace TitanWorlds.Migration
{
    internal sealed partial class MigrationPlan
    {
        internal readonly P2Contract Source;
        internal readonly GalaxyDependencyIndex Index;
        internal readonly SortedDictionary<int, HostEdit> Changes = new SortedDictionary<int, HostEdit>();
        internal bool ProtectMarks = true;
        internal readonly bool ImportingVanilla;

        internal MigrationPlan(P2Contract source, GalaxyDependencyIndex index, bool importingVanilla = false)
        {
            Require(SystemUpgrades.Supports(source) && index.Hosts.Length == source.Stars.Length,
                "Requires a stationary expanded multiplier layout.");
            Require(!importingVanilla || source.IsVanillaOverlay && source.Upgrades.Hosts.Count == 0,
                "Only a clean native source can be converted without edits.");
            ImportingVanilla = importingVanilla;
            Source = source;
            Index = index;
            ApplyLayoutLimits(source, index);
        }

        // Layout 2 allowed moons larger than a rocky parent. The editor cannot
        // express those groups, so retain those systems in their entirety.
        internal static void ApplyLayoutLimits(P2Contract source, GalaxyDependencyIndex index)
        {
            // A native layout may have orbit gaps that cannot be represented by
            // the editor. Never convert a limited host into a full redraw.
            if (source.IsVanillaOverlay)
                foreach (var h in index.Hosts)
                    if (h.Hives > 0 || (h.Reasons & (Protection.Named | Protection.Marked)) != 0)
                        h.Reasons |= Protection.NativeProgress;
            var layout = source.Profile.PlanetaryLayout;
            if (layout == null)
            {
                foreach (var host in index.Hosts) host.Reasons |= Protection.FixedLayout;
                return;
            }
            if (!layout.RandomizeAllSizes || layout.OrderParentSizes) return;
            foreach (var star in source.Stars)
                foreach (var body in star.Bodies)
                    if (body.IsMoon && !star.Bodies[body.ParentIndex].Gas &&
                        body.ActualRadius > star.Bodies[body.ParentIndex].ActualRadius)
                        index.Get(star.Index + 1).Reasons |= Protection.LegacyMoon;
        }

        internal bool AllowStellarEdits => Source.UsesNaturalLayout && Source.HasGalacticMultiplicity;
        internal bool FixedMoonSize => Source.Profile.PlanetaryLayout?.RandomizeAllSizes == false;
        internal int NewMoonSteps(DesignBody parent) => FixedMoonSize ? SizeChoices.MinimumHalfSteps : Math.Min(4, parent.Steps);

        internal static P2Contract Clone(P2Contract world) =>
            P2ContractJson.FromJson(JsonValue.Parse(P2ContractJson.FromRoundTrip(world).ToStorageJson()));

        internal static void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidDataException(reason);
        }

        internal HostEdit Current(int id)
        {
            if (Changes.TryGetValue(id, out HostEdit change)) return change.Clone();
            return Original(id);
        }

        internal HostEdit Original(int id)
        {
            Index.Get(id);
            StarContract star = Source.Stars[id - 1];
            var edit = Source.Edits?.For(id)?.Clone() ?? new HostEdit { HostId = id, NativeSeed = star.Seed };
            // Retain Auto in the design. A frozen, resolved theme belongs to the
            // body contract, never to the player's editable intent.
            if (edit.Planets == null)
            {
                var tree = new PlanetTree();
                foreach (BodyContract body in star.Bodies)
                {
                    Require(SizeChoices.TryGetHalfSteps(body.SizeCategory, body.ActualRadius, out int steps),
                        "Cannot reproduce a saved radius.");
                    tree.Add(body.IsMoon ? tree.Nodes[body.ParentIndex].Key : 0, body.Gas, steps);
                }
                edit.Planets = tree;
            }
            return edit;
        }

        internal void Select(HostEdit edit)
        {
            CheckEdit(edit);
            Changes[edit.HostId] = edit.Clone();
            Revision++;
        }

        internal void Lock(int id, bool locked)
        {
            var host = Index.Get(id);
            if (locked)
            {
                Require(!Changes.ContainsKey(id), "Remove the changes before locking this system.");
                host.Reasons |= Protection.Locked;
            }
            else host.Reasons &= ~Protection.Locked;
            Revision++;
        }

        private static bool SameStars(HostEdit original, HostEdit edit) =>
            (original?.Members ?? Array.Empty<StarChoice>()).SequenceEqual(edit.Members) &&
            (original?.Rolls ?? Array.Empty<int>()).SequenceEqual(edit.Rolls);

        private bool SameStructure(HostEdit edit)
        {
            int id = edit.HostId;
            if (Source.RetainsNativeHost(id)) return false;
            if (!SameStars(Source.Edits?.For(id), edit)) return false;
            if (edit.Planets == null) return false;
            var oldNodes = Original(id).Planets.EmissionOrder(false);
            var next = edit.Planets.EmissionOrder(false);
            if (oldNodes.Count != next.Count) return false;
            for (int i = 0; i < oldNodes.Count; i++)
            {
                DesignBody x = oldNodes[i], y = next[i];
                if (x.Key != y.Key || x.Parent != y.Parent || x.Fixed != y.Fixed || x.GroupLocked != y.GroupLocked ||
                    x.Roll != y.Roll) return false;
            }
            BodySpec[] plan = edit.Planets.Compile(false);
            BodyContract[] old = Source.Stars[id - 1].Bodies;
            if (plan.Length != old.Length) return false;
            for (int i = 0; i < plan.Length; i++)
            {
                BodySpec a = plan[i];
                BodyContract b = old[i];
                if (a.IsMoon != b.IsMoon || a.Gas != b.Gas || a.ParentIndex != b.ParentIndex ||
                    a.OrbitIndex != b.OrbitIndex || a.PrimaryOrdinal != b.PrimaryOrdinal ||
                    SizeChoices.EffectiveRadius(b.SizeCategory, a.SizeSteps) != b.ActualRadius) return false;
            }
            return true;
        }

        private void CheckEdit(HostEdit edit)
        {
            int id = edit.HostId;
            var state = Index.Get(id).Classify(ProtectMarks);
            Require(id > 1 && (state == Eligibility.Full || state == Eligibility.Limited),
                "This system is protected or has active dependencies.");
            edit.Validate(Source.Stars.Length);
            Require(edit.NativeSeed == Source.Stars[id - 1].Seed, "The design belongs to a different system.");
            Require(edit.Planets != null, "A frozen planetary layout is required.");
            SystemUpgrades.ValidateEdit(edit, Source.Master, Source.Profile);
            Require(Source.Upgrades?.Extended != false || !Source.UsesAstrophysicalRules || Source.ScreenVeinsFor(id),
                "This source uses legacy mineral screening. A local edit cannot change that rule.");
            var before = Original(id).Planets;
            foreach (var old in before.Nodes)
            {
                var node = edit.Planets.Find(old.Key);
                if (before.Protected(old))
                    Require(node != null && node.Parent == old.Parent && node.Giant == old.Giant &&
                        node.Steps == old.Steps && node.ThemeId == old.ThemeId && node.Rotation == old.Rotation &&
                        node.IncludeVeins == old.IncludeVeins && node.ExcludeVeins == old.ExcludeVeins &&
                        node.GroupLocked == old.GroupLocked && node.Fixed == old.Fixed &&
                        before.Children(old.Parent).IndexOf(old) == edit.Planets.Children(node.Parent).IndexOf(node) &&
                        before.Children(old.Key).Select(n => n.Key).SequenceEqual(edit.Planets.Children(old.Key).Select(n => n.Key)),
                        "A locked group would change.");
                if (old.Fixed) Require(node != null && node.Fixed && node.Steps == old.Steps, "A locked size would change.");
            }
            Require((state != Eligibility.Limited && Source.UsesNaturalLayout) || SameStructure(edit),
                "This system requires unchanged stars, planets, radii and orbits.");
        }

        internal P2Contract Prepare()
        {
            Require(ImportingVanilla || Changes.Count > 0, "Select a system and change at least one rule.");
            var target = Clone(Source);
            target.Upgrades ??= SystemUpgrades.ForSource(Source);
            target.Edits ??= new GalaxyEdits(Source.Input.Seed, Source.Input.RequestedStarCount);
            foreach (var pair in Changes)
            {
                int id = pair.Key;
                Require(pair.Value.HostId == id, "Wrong system ID.");
                CheckEdit(pair.Value);
                bool local = SameStructure(pair.Value);
                target.Edits.Hosts[id] = pair.Value.Clone();
                target.Upgrades.Hosts[id] = new SystemUpgrades.Rule(!local || Source.UsesDesignerDysonLimitsFor(id),
                    Index.Get(id).Hives > 0);
                if (!Source.UsesNaturalLayout)
                {
                    ContractFactory.HydrateDesignOverrides(target, target.Stars[id - 1]);
                    continue;
                }
                target.Stars[id - 1] = ContractFactory.CreateForWorld(target, id - 1, Source.Stars[id - 1].Seed);
                if (local)
                {
                    var original = Source.Stars[id - 1].Bodies;
                    foreach (var body in target.Stars[id - 1].Bodies)
                    {
                        BodyContract prior = original[body.Index];
                        if (prior.ThemeOverride == body.ThemeOverride) body.ThemeId = prior.ThemeId;
                    }
                }
                if (target.HasGalacticMultiplicity) target.Galactic.Systems[id - 1] = null; // Filled by the native draw.
            }
            target.Edits.Validate(target.Input.Seed, target.Input.RequestedStarCount, target.Master, target.Profile, target.Upgrades);
            return target;
        }

        internal static void CheckOrbits(StarContract source, StarContract target)
        {
            Require(source.Bodies.Length == target.Bodies.Length, "Body count changed.");
            for (int j = 0; j < target.Bodies.Length; j++)
            {
                BodyContract a = source.Bodies[j], b = target.Bodies[j];
                Require(a.Index == b.Index && a.Gas == b.Gas && a.ParentIndex == b.ParentIndex &&
                    a.IsMoon == b.IsMoon && a.GenSeed == b.GenSeed && a.InfoSeed == b.InfoSeed &&
                    a.ActualRadius == b.ActualRadius && a.OrbitRadiusAu == b.OrbitRadiusAu &&
                    a.OrbitalPeriodSeconds == b.OrbitalPeriodSeconds, "A protected body or orbit changed.");
            }
            if (source.HiveOrbits == null && target.HiveOrbits == null) return;
            CombatHiveOrbitPlanner.ValidateFrozen(source.Index + 1, source.HiveOrbits);
            CombatHiveOrbitPlanner.ValidateFrozen(target.Index + 1, target.HiveOrbits);
            for (int i = 0; i < CombatHiveOrbitPlanner.SlotCount; i++)
                Require(source.HiveOrbits[i].Matches(target.HiveOrbits[i]), "A protected hive orbit changed.");
        }

        internal void Verify(P2Contract target)
        {
            VerifyIntent(target);
            target.ValidateStructure();
            Require(Source.Stars.Length == target.Stars.Length && Source.BirthPlanetId == target.BirthPlanetId &&
                Source.BirthStarId == target.BirthStarId && Source.GeneratorVersion == target.GeneratorVersion,
                "Galaxy identity changed.");
            for (int i = 0; i < Source.Stars.Length; i++)
            {
                int id = i + 1;
                StarContract a = Source.Stars[i], b = target.Stars[i];
                bool changed = Changes.TryGetValue(id, out var edit);
                bool local = changed && SameStructure(edit);
                // Compare the complete ordered trees, including the exact numeric
                // bits. Storage representability and both digests are still checked
                // separately when sealing and replaying the candidate.
                bool sameHost = !Source.HasGalacticMultiplicity ||
                    Source.Galactic.ForHost(id).ToJson().SameValue(target.Galactic.ForHost(id).ToJson());
                Require(a.Seed == b.Seed && (sameHost || changed && !local), "A protected stellar system changed.");
                if (local)
                {
                    CheckOrbits(a, b);
                    for (int j = 0; j < b.Bodies.Length; j++)
                    {
                        BodyContract prev = a.Bodies[j], next = b.Bodies[j];
                        if (prev.ThemeOverride == next.ThemeOverride)
                            Require(prev.ThemeId == next.ThemeId && prev.SizeCategory == next.SizeCategory,
                                "An unchanged theme or planet type drifted in system " + id + ".");
                    }
                }
                bool equal = sameHost && P2ContractJson.StarJson(a, Source).SameValue(P2ContractJson.StarJson(b, target)) &&
                    Source.ScreenVeinsFor(id) == target.ScreenVeinsFor(id) &&
                    Source.UsesDesignerDysonLimitsFor(id) == target.UsesDesignerDysonLimitsFor(id);
                if (equal)
                    for (int j = 0; j < a.Bodies.Length; j++)
                    {
                        var x = a.Bodies[j]; var y = b.Bodies[j];
                        if (x.ThemeOverride != y.ThemeOverride || x.Rotation != y.Rotation || x.IncludeVeins != y.IncludeVeins || x.ExcludeVeins != y.ExcludeVeins)
                            equal = false;
                    }
                if (!changed) Require(equal, "An unselected system changed.");
                else
                {
                    CheckEdit(edit);
                    Require(!equal, "No effective changes in system " + id + ".");
                }
            }
        }
    }
}
