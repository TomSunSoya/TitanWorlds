using System;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    internal enum CopyBlock { None, Unavailable, Birth, SameHost, Wide, Occupied }

    internal static class DesignerCopy
    {
        internal static CopyBlock SourceBlock(NewGameSettings draft, GalaxyPreview galaxy, int source)
        {
            if (draft?.Mode != GenerationMode.Master || draft.VirtualAnchor ||
                draft.Master?.UsesGalaxyMultiplicity != true || draft.Layout?.PlanetaryLayout?.UsesBirthSize != true ||
                galaxy == null || galaxy.MasterStartBlockReason != null || source < 1 || source > draft.StarCount ||
                galaxy.Seed != draft.Seed || galaxy.StarCount != draft.StarCount || galaxy.Systems.Count != draft.StarCount)
                return CopyBlock.Unavailable;
            if (source == 1) return CopyBlock.Birth;
            if (draft.Master.UsesWideSystems || galaxy.Galactic?.ForHost(source)?.Central?.IsWide == true)
                return CopyBlock.Wide;
            var actual = galaxy.Systems[source - 1];
            if (actual.StarId != source || actual.MemberCount < 1 || actual.MemberCount > MasterDesign.MaxStars ||
                draft.Edits != null && (draft.Edits.Seed != draft.Seed || draft.Edits.StarCount != draft.StarCount))
                return CopyBlock.Unavailable;
            var origin = draft.Edits?.For(source);
            if (origin != null) return origin.NativeSeed == actual.NativeSeed ? CopyBlock.None : CopyBlock.Unavailable;
            return actual.Bodies.Count > 0 ? CopyBlock.None : CopyBlock.Unavailable;
        }

        internal static CopyBlock TargetBlock(NewGameSettings draft, GalaxyPreview galaxy, int source, int target)
        {
            var reason = SourceBlock(draft, galaxy, source);
            if (reason != CopyBlock.None) return reason;
            if (target < 1 || target > draft.StarCount || galaxy.Systems[target - 1].StarId != target)
                return CopyBlock.Unavailable;
            if (target == 1) return CopyBlock.Birth;
            if (target == source) return CopyBlock.SameHost;
            if (galaxy.Galactic?.ForHost(target)?.Central?.IsWide == true) return CopyBlock.Wide;
            if (draft.Edits?.For(target) != null) return CopyBlock.Occupied;
            return CopyBlock.None;
        }

        internal static NewGameSettings Prepare(NewGameSettings draft, GalaxyPreview galaxy, int source, int target)
        {
            if (TargetBlock(draft, galaxy, source, target) != CopyBlock.None ||
                !DesignerSystem.MatchesGalaxy(draft, galaxy))
                throw new InvalidOperationException("The selected systems cannot be copied.");
            draft.Validate();
            var from = draft.Edits?.For(source);
            var inherited = galaxy.Systems[source - 1];
            // An entirely inherited source has no overrides to clone. Capture
            // only its topology and sizes, keeping all star choices automatic.
            var members = from == null ? new StarChoice[inherited.MemberCount] : (StarChoice[])from.Members.Clone();
            var to = new HostEdit
            {
                HostId = target,
                NativeSeed = galaxy.Systems[target - 1].NativeSeed,
                Members = members,
                Rolls = new int[members.Length],
                Planets = from == null ? PlanetTree.Capture(inherited) : CopyTree(from.Planets)
            };
            var trial = draft.Clone();
            trial.Edits ??= new GalaxyEdits(trial.Seed, trial.StarCount);
            trial.Edits.Hosts.Add(target, to);
            trial.Validate();
            return trial;
        }

        // Generate fresh local keys in family order. Neither DSP slots nor prior
        // rerolls, fitted orbits, sampled themes or terrain belong to the transfer.
        private static PlanetTree CopyTree(PlanetTree tree)
        {
            if (tree == null) return null;
            var result = new PlanetTree();
            foreach (var primary in tree.Children(0))
            {
                var parent = Add(primary, 0);
                foreach (var moon in tree.Children(primary.Key)) Add(moon, parent.Key);
                parent.GroupLocked = primary.GroupLocked;
            }
            return result;

            DesignBody Add(DesignBody original, int parent)
            {
                var node = result.Add(parent, original.Giant, original.Steps);
                node.Fixed = original.Fixed;
                node.ThemeId = original.ThemeId;
                node.Rotation = original.Rotation;
                node.IncludeVeins = original.IncludeVeins;
                node.ExcludeVeins = original.ExcludeVeins;
                return node;
            }
        }
    }
}
