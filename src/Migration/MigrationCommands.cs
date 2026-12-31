using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Compatibility;
using TitanWorlds.Models;

namespace TitanWorlds.Migration
{
    internal sealed partial class MigrationPlan
    {
        internal long Revision { get; private set; }
        internal readonly Guid Session = Guid.NewGuid();

        internal void Remove(int id)
        {
            if (Changes.Remove(id)) Revision++;
        }

        internal void Clear()
        {
            if (Changes.Count == 0) return;
            Changes.Clear();
            Revision++;
        }

        internal string Intent()
        {
            var text = new System.Text.StringBuilder();
            text.Append(Session.ToString("N")).Append('/').Append(Revision).Append('/').Append(ProtectMarks)
                .Append('/').Append(Source.InputFingerprint).Append('/').Append(Source.ContractSha256);
            foreach (var host in Index.Hosts)
                text.Append('|').Append(host.Id).Append(',').Append((int)host.Reasons)
                    .Append(',').Append(host.Hives).Append(',').Append(host.Scanned);
            foreach (var item in Changes)
                text.Append('|').Append(item.Key).Append('=').Append(item.Value.ToJson().ToJson());
            return MethodFingerprint.Sha256(text.ToString());
        }

        // Compare the actual submitted intent, not just a non-empty result.
        // No digest, mutable rule or side effect can widen the approved scope.
        private void VerifyIntent(P2Contract target)
        {
            Require((ImportingVanilla || Changes.Count > 0) && target?.Edits != null && target.Upgrades != null,
                "The upgrade has no approved edits.");
            var expected = Source.Edits?.Clone() ?? new GalaxyEdits(Source.Input.Seed, Source.Input.RequestedStarCount);
            var rules = SystemUpgrades.ForSource(Source);
            foreach (var p in Changes)
            {
                Require(p.Value.HostId == p.Key, "Mismatched target.");
                CheckEdit(p.Value);
                expected.Hosts[p.Key] = p.Value;
                rules.Hosts[p.Key] = new SystemUpgrades.Rule(!SameStructure(p.Value) ||
                    Source.UsesDesignerDysonLimitsFor(p.Key), Index.Get(p.Key).Hives > 0);
            }
            Require(expected.ToJson().ToJson() == target.Edits.ToJson().ToJson() &&
                rules.ToJson().ToJson() == target.Upgrades.ToJson().ToJson(), "Design differs from the current plan.");
            Require(Source.UsesDesignerDysonLimits == target.UsesDesignerDysonLimits &&
                Source.UsesUndampedVeinScreening == target.UsesUndampedVeinScreening &&
                Source.UsesCombatLayout == target.UsesCombatLayout && target.Suns == null &&
                (Source.AssemblySha256 ?? "") == (target.AssemblySha256 ?? "") &&
                (Source.GameVersion ?? "") == (target.GameVersion ?? "") &&
                Source.EffectiveThemeIds.SequenceEqual(target.EffectiveThemeIds) &&
                Source.Profile.ToJson().ToStorageJson() == target.Profile.ToJson().ToStorageJson() &&
                Source.Central?.ToJson().ToStorageJson() == target.Central?.ToJson().ToStorageJson() &&
                (Source.Master == null ? target.Master == null && target.Galactic == null && target.Central == null &&
                    Source.NaturalBirthProfile?.ToJson().ToStorageJson() == target.NaturalBirthProfile?.ToJson().ToStorageJson() :
                    target.Master != null && target.NaturalBirthProfile == null &&
                    MasterDesignJson.ToJson(Source.Master).ToStorageJson() == MasterDesignJson.ToJson(target.Master).ToStorageJson()) &&
                P2ContractJson.InputJson(Source.Input).ToStorageJson() == P2ContractJson.InputJson(target.Input).ToStorageJson(),
                "The upgrade changed a global setting.");
        }

        internal sealed class Batch
        {
            internal string Ticket;
            internal int[] Scope;
            internal bool Include;
            internal int Type;
            internal int Protected, Planned, Giants, Locked, Explicit;
            internal readonly List<HostEdit> Edits = new List<HostEdit>();
            internal readonly List<(int Host, int Key)> Hits = new List<(int, int)>();
        }

        internal Batch PreviewMineral(IEnumerable<int> scope, int type, bool include)
        {
            Require(type >= 1 && type <= 14, "Unknown mineral.");
            uint bit = 1u << type;
            var batch = new Batch
            {
                Ticket = Intent(), Scope = scope.Distinct().OrderBy(id => id).ToArray(), Type = type, Include = include
            };
            foreach (int id in batch.Scope)
            {
                HostDependencies host = Index.Get(id);
                if (host.Classify(ProtectMarks) is not (Eligibility.Full or Eligibility.Limited))
                { batch.Protected++; continue; }
                if (Changes.ContainsKey(id)) { batch.Planned++; continue; }
                var edit = Current(id);
                int before = batch.Hits.Count;
                foreach (var node in edit.Planets.Nodes)
                {
                    if (node.Giant) { batch.Giants++; continue; }
                    if (node.Fixed || edit.Planets.Protected(node)) { batch.Locked++; continue; }
                    if (((node.IncludeVeins | node.ExcludeVeins) & bit) != 0) { batch.Explicit++; continue; }
                    if (include) node.IncludeVeins |= bit;
                    else node.ExcludeVeins |= bit;
                    batch.Hits.Add((id, node.Key));
                }
                if (batch.Hits.Count == before) continue;
                CheckEdit(edit);
                batch.Edits.Add(edit);
            }
            return batch;
        }

        internal int ApplyBatch(Batch proposal)
        {
            Require(proposal != null && proposal.Ticket == Intent(), "Batch expired. Review the selected systems again.");
            Batch checkedBatch = PreviewMineral(proposal.Scope, proposal.Type, proposal.Include);
            Require(proposal.Hits.SequenceEqual(checkedBatch.Hits) &&
                proposal.Edits.Select(e => e.ToJson().ToJson()).SequenceEqual(checkedBatch.Edits.Select(e => e.ToJson().ToJson())),
                "The batch targets changed.");
            foreach (var edit in checkedBatch.Edits) Changes.Add(edit.HostId, edit);
            if (checkedBatch.Edits.Count > 0) Revision++;
            return checkedBatch.Edits.Count;
        }

        internal int ProposeMineral(int type, bool include) =>
            ApplyBatch(PreviewMineral(Index.Hosts.Select(h => h.Id), type, include));

        internal sealed class Snapshot
        {
            internal Guid Session;
            internal HostEdit[] Edits;
            internal int[] Locked;
            internal bool Marks;
        }

        internal Snapshot Capture() => new Snapshot
        {
            Session = Session, Edits = Changes.Values.Select(e => e.Clone()).ToArray(),
            Locked = Index.Hosts.Where(h => (h.Reasons & Protection.Locked) != 0).Select(h => h.Id).ToArray(),
            Marks = ProtectMarks
        };

        internal void Restore(Snapshot snapshot)
        {
            Require(snapshot.Session == Session, "History belongs to another source.");
            var old = Capture();
            try
            {
                Apply(snapshot);
                foreach (var edit in Changes.Values) CheckEdit(edit);
                Revision++;
            }
            catch { Apply(old); throw; }
        }

        private void Apply(Snapshot snapshot)
        {
            ProtectMarks = snapshot.Marks;
            foreach (var host in Index.Hosts)
            {
                host.Reasons &= ~Protection.Locked;
                if (snapshot.Locked.Contains(host.Id)) host.Reasons |= Protection.Locked;
            }
            Changes.Clear();
            foreach (var edit in snapshot.Edits) Changes.Add(edit.HostId, edit.Clone());
        }
    }
}
