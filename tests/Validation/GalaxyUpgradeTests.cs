using System;
using System.IO;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        internal static void RegisterUpgrade(Action<string, Action> run)
        {
            run("vanilla import: exact descriptor and byte-preserving splice", P5DysonUiTests.WithReferences(VanillaSplice));
            run("vanilla import: as-is round trip, native identities, hive slots and receipt", P5DysonUiTests.WithReferences(VanillaReplay));
            run("vanilla import: detect replaced input, added companions and omitted scans", P5DysonUiTests.WithReferences(VanillaSourceSafety));
            run("vanilla import: protected progress and custom layouts", P5DysonUiTests.WithReferences(VanillaProtected));
            run("upgrade: private imports veto play on success, error and repeated reads", UpgradeIsolation);
            run("upgrade: save and begin remain blocked through menu handoff", P5DysonUiTests.WithReferences(UpgradeReadGuards));
            run("upgrade: orbit projection and evidence links use stable IDs", P5DysonUiTests.WithReferences(UpgradeProjection));
            run("upgrade: stable selection, thirty-step history and atomic batch", P5DysonUiTests.WithReferences(UpgradeHistory));
            run("upgrade: redo follows the edited moon after browsing other hosts", P5DysonUiTests.WithReferences(UpgradeNavigationHistory));
            run("upgrade: stale intents and collateral changes are rejected", P5DysonUiTests.WithReferences(UpgradeIntent));
            run("upgrade: batch edit preserves automatic themes and unrelated rules", P5DysonUiTests.WithReferences(UpgradeThemeIntent));
            run("upgrade: limited hosts reject same-size replacement and reordering", P5DysonUiTests.WithReferences(UpgradeProtectedKeys));
            run("upgrade: a missing receipt never grants normal load", UpgradeLegacyQuarantine);
            run("upgrade: private reader requires a single native file path and aborts before scanning",
                P5DysonUiTests.WithReferences(UpgradeReaderRoute));
            run("upgrade: 29659 native dependency profile", P5DysonUiTests.WithReferences(() =>
            {
                string actual = MigrationCompatibility.Fingerprint();
                if (actual != MigrationCompatibility.Baseline29659) throw new Exception("Migration digest " + actual);
            }));
            run("upgrade: native scan v0 and oil group round trip", P5DysonUiTests.WithReferences(UpgradeNativeScan));
            run("upgrade: native relay, tinder and assault pool links", P5DysonUiTests.WithReferences(UpgradeNativeFog));
            run("upgrade: combat pools reject incomplete live ranges before marking hosts", P5DysonUiTests.WithReferences(UpgradeCombatBounds));
            run("upgrade: hive pools must cover every relay, tinder and unit", P5DysonUiTests.WithReferences(UpgradeHiveBounds));
            run("upgrade: missing stars and planets reject the complete snapshot", P5DysonUiTests.WithReferences(UpgradeGalaxyBounds));
            run("upgrade: progress digest checks the full vein range", P5DysonUiTests.WithReferences(UpgradeVeinBounds));
            run("upgrade: traffic and progress both reject incomplete ship arrays", P5DysonUiTests.WithReferences(UpgradeShipBounds));
            run("upgrade: mixed native star draws and preserved orbital fixtures", P5DysonUiTests.WithReferences(UpgradeNativeMixed));
            run("upgrade: auto-scan is independent of visit, mark and activity", UpgradePolicy);
            run("upgrade: relay search, marker, transit and cross-host tinder", UpgradeFog);
            run("upgrade: inconsistent seed arrivals isolate only the affected endpoints", UpgradeSeedEndpoints);
            run("upgrade: ordered native scan records and removal of replaced planets", UpgradeScans);
            run("upgrade: native galaxy-wide vegetation activation preserves terrain protection", P5DysonUiTests.WithReferences(UpgradeVegetationDefault));
            run("upgrade: all five native vein generators bind four saved settings reads", P5DysonUiTests.WithReferences(UpgradeVeinRoutes));
            run("upgrade: second upgrade preserves every unselected scan and vegetation flag", P5DysonUiTests.WithReferences(UpgradeScanIsolation));
            run("upgrade: file splice retains all non-scan bytes", UpgradeSplice);
            run("upgrade: v9 to v11 preserves historical hosts and both digests", P5DysonUiTests.WithReferences(UpgradeWorld));
            run("upgrade: Simple and Expert natural worlds retain their birth profile and native stars", P5DysonUiTests.WithReferences(UpgradeSingleStars));
            run("upgrade: earlier natural layouts retain generation, screening and combat rules", P5DysonUiTests.WithReferences(UpgradeOlderLayouts));
            run("upgrade: native single-star planet changes honor Dyson limits and frozen hives", P5DysonUiTests.WithReferences(UpgradeNativeSingle));
            run("upgrade: v12 Simple and Expert save pairs reopen in another process", P5DysonUiTests.WithReferences(UpgradeExtendedPair));
            run("upgrade: a verified UXAssist record survives a cold copy and conflicting slots", P5DysonUiTests.WithReferences(UpgradeCompanionCopy));
            run("upgrade: unknown, mixed or truncated mod records are rejected", UpgradeCompanionBounds);
            run("upgrade: historical moon sizes and screening stay local to the original layout", P5DysonUiTests.WithReferences(UpgradeHistoricalRules));
            run("upgrade: multiplier worlds accept only frozen-layout mineral and rotation edits", P5DysonUiTests.WithReferences(UpgradeFixedLayouts));
            run("upgrade: historical central, varied and gen-4 layouts keep their native identities", P5DysonUiTests.WithReferences(UpgradeFixedIdentities));
            run("upgrade: v12 refuses mixed schemas, unlisted edits and missing birth layouts", P5DysonUiTests.WithReferences(UpgradeSchemaIsolation));
            run("upgrade: bulk rules skip protected and selected systems", P5DysonUiTests.WithReferences(UpgradeBulk));
            run("upgrade: occupied orbits, second migration and unchanged v10", P5DysonUiTests.WithReferences(UpgradeHives));
            run("upgrade: source hashes, rollback, pending and independent read-back", P5DysonUiTests.WithReferences(UpgradePair));
            run("upgrade: design constraints guard star choices, rolls, moon sizes, caps and fixed bodies", UpgradeDesignConstraints);
            run("upgrade: Nebula v5 rejects v11 worlds and completed vault cleanup retries safely", P5DysonUiTests.WithReferences(UpgradeSyncAndCleanupRetry));
            run("upgrade: completed jobs preserve replaced files and conflicting companions", P5DysonUiTests.WithReferences(UpgradeCleanupConflicts));
        }

        private static void InvalidUpgrade(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            catch (EndOfStreamException) { return; }
            catch (TitanWorldsGenerationException) { return; }
            catch (FormatException) { return; }
            throw new Exception("Unsafe upgrade accepted.");
        }

        private static void UpgradePolicy()
        {
            var index = new GalaxyDependencyIndex(new[] { 4, 3, 6 });
            Require(index.Get(1).Classify(false) == Eligibility.Protected);
            var host = index.Get(2);
            for (int i = 0; i <= host.Bodies; i++)
            {
                host.Scanned = i;
                Require(host.Classify() == Eligibility.Full);
            }
            host.Reasons = Protection.Marked | Protection.Named;
            Require(host.Classify() == Eligibility.Protected && host.Classify(false) == Eligibility.Limited);
            foreach (var reason in new[] { Protection.Factory, Protection.Surface, Protection.Visited,
                Protection.Local, Protection.Logistics, Protection.GroundBase, Protection.Dyson, Protection.Locked })
            {
                host.Reasons = reason | Protection.Hive;
                Require(host.Classify(false) == Eligibility.Protected);
            }
            foreach (var reason in new[] { Protection.Navigation, Protection.Warning, Protection.Transit,
                Protection.Combat, Protection.Relay, Protection.Tinder })
            {
                host.Reasons = reason | Protection.Hive;
                Require(host.Classify(false) == Eligibility.Busy);
            }
            InvalidUpgrade(() => index.Mark(204, Protection.Transit));
            InvalidUpgrade(() => index.Get(0));
        }

        private static void UpgradeFog()
        {
            var index = new GalaxyDependencyIndex(new[] { 4, 3, 6, 1, 2, 5 });
            index.Hive(2, 1000009, 0, 0);
            index.Hive(2, 1000016, 7, 0);
            Require(index.Get(2).Classify() == Eligibility.Limited && index.Get(2).Hives == 2);
            InvalidUpgrade(() => index.Hive(2, 1000016, 7, 0));
            InvalidUpgrade(() => index.Hive(2, 1000017, 0, 0));
            index.Tinder(2, 1000009, 1000017);
            index.Hive(3, 1000017, 0, 1);
            index.VerifyArrivals();
            Require(index.Get(2).Classify() == Eligibility.Busy && index.Get(3).Classify() == Eligibility.Busy);
            index.Relay(2, 401, 501, 604, false);
            Require(index.Hosts.Skip(3).All(x => x.Classify() == Eligibility.Busy));
            var empty = new GalaxyDependencyIndex(new[] { 2, 1, 3 });
            empty.Hive(1, 1000001, 0, 0);
            empty.Tinder(1, 1000001, 1000009);
            empty.Hive(3, 1000017, 0, 2);
            empty.VerifyArrivals();
            Require(empty.Get(2).Classify() == Eligibility.Unsupported && empty.Get(3).Classify() == Eligibility.Unsupported);
        }

        private static void UpgradeSeedEndpoints()
        {
            var index = new GalaxyDependencyIndex(new[] { 2, 2, 2, 2, 2, 2, 2 });
            index.Hive(2, 1000009, 0, 0);
            index.Hive(3, 1000017, 0, 0);
            index.Hive(4, 1000025, 0, 0);
            index.Hive(5, 1000033, 0, 0);
            index.Tinder(2, 1000009, 1000041);
            index.Tinder(3, 1000017, 1000041);
            index.Tinder(4, 1000025, 1000042);
            index.Tinder(5, 1000033, 1000043);
            index.Hive(6, 1000041, 0, 1); // two senders, one recorded arrival
            index.Hive(6, 1000042, 1, 1); // consistent sibling on the same host
            index.VerifyArrivals();
            foreach (int id in new[] { 2, 3, 5, 6 })
                Require(index.Get(id).Classify(false) == Eligibility.Unsupported);
            Require(index.Get(4).Classify() == Eligibility.Busy && index.Get(7).Classify() == Eligibility.Full);
            Require(index.Get(6).Links.Count == 4 && index.Get(6).Tinders == 4);
        }

        private static byte[] Record(int count)
        {
            var record = new byte[60 + (count - 1) * 32];
            BitConverter.GetBytes(1f).CopyTo(record, 20);
            BitConverter.GetBytes(count).CopyTo(record, 56);
            return record;
        }

        private static void UpgradeScans()
        {
            var old = new ScanSection();
            old.Scans.Add(101, Record(3));
            old.Scans.Add(202, Record(2));
            old.Vegetation.Add(101);
            int[] ids = { 101, 201, 202 };
            var bytes = old.Encode(ids);
            var copy = ScanSection.Parse(bytes, ids);
            Require(bytes.SequenceEqual(copy.Encode(ids)));
            using (var stream = new MemoryStream(MainFile(bytes)))
            {
                long end = 128 + bytes.Length;
                stream.Position = 128;
                Require(ScanSection.Parse(stream, end, ids).Encode(ids).SequenceEqual(bytes) && stream.Position == end);
                stream.Position = 128 + 64;
                stream.Write(BitConverter.GetBytes(1000)); // Fits in the file, not in the observed interval.
                stream.Position = 128;
                InvalidUpgrade(() => ScanSection.Parse(stream, end, ids));
                Require(stream.Position <= end);
            }
            InvalidUpgrade(() => copy.RemoveChanged(new System.Collections.Generic.HashSet<int> { 1 }));
            copy.RemoveChanged(new System.Collections.Generic.HashSet<int> { 2 });
            copy.Scans.Add(201, Record(5));
            var target = new[] { 101, 201 };
            var after = ScanSection.Parse(copy.Encode(target), target);
            Require(after.Scans[101].SequenceEqual(old.Scans[101]) && !after.Scans.ContainsKey(202));
            Require(after.Vegetation.SetEquals(new[] { 101 }));
            InvalidUpgrade(() => ScanSection.Parse(bytes, target));
            InvalidUpgrade(() => ScanSection.Parse(bytes.Take(bytes.Length - 1).ToArray(), ids));
            InvalidUpgrade(() => ScanSection.Parse(bytes.Concat(new byte[1]).ToArray(), ids));
            foreach (int offset in new[] { 0, 4, 8, 64, 68, bytes.Length - 8 })
            {
                var bad = (byte[])bytes.Clone();
                BitConverter.GetBytes(int.MaxValue).CopyTo(bad, offset);
                InvalidUpgrade(() => ScanSection.Parse(bad, ids));
            }
        }

        private static byte[] MainFile(byte[] section)
        {
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("VFSAVE"));
            writer.Write(0L);
            writer.Write(8);
            writer.Write(false); writer.Write(true); writer.Write(false);
            writer.Write(0); writer.Write(10); writer.Write(35); writer.Write(29659);
            writer.Write(51841L);
            writer.Write(new byte[128 - output.Position]);
            writer.Write(section);
            writer.Write(Enumerable.Range(0, 163850).Select(i => (byte)i).ToArray());
            output.Position = 6;
            writer.Write(output.Length);
            return output.ToArray();
        }

        private static void UpgradeSplice()
        {
            byte[] original = MainFile(new byte[17]);
            using var input = new MemoryStream(original, false);
            Require(SourcePair.CheckHeader(input, true) == 51841L);
            InvalidUpgrade(() => SourcePair.CheckHeader(input, false));
            foreach (int length in new[] { 4, 17, 300 })
            {
                using var result = new MemoryStream();
                byte[] replacement = Enumerable.Repeat((byte)23, length).ToArray();
                MigrationFiles.Splice(input, result, 128, 145, replacement, false);
                MigrationFiles.Splice(input, result, 128, 145, replacement, true);
                Require(result.ToArray().SequenceEqual(MainFile(replacement)));
                result.Position = result.Length - 1;
                result.WriteByte(255);
                InvalidUpgrade(() => MigrationFiles.Splice(input, result, 128, 145, replacement, true));
            }
        }

        private static MigrationPlan PlanFor(P2Contract source) => new MigrationPlan(source,
            new GalaxyDependencyIndex(source.Stars.Select(s => s.Bodies.Length).ToArray()));

        private static void Stamp(P2Contract world)
        {
            world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
            world.ContractSha256 = P2ContractJson.ComputeNewWorldHash(world);
        }

        // Controlled orbital fixture. Real scan generation, AI ticks and cold Player
        // loads need the game and are not implied by these checks.
        private static P2Contract Changed(MigrationPlan plan, int hostId)
        {
            var edit = plan.Current(hostId);
            var node = edit.Planets.Nodes[0];
            node.Rotation = node.Rotation == BodyRotationChoice.LaySide ? BodyRotationChoice.Normal : BodyRotationChoice.LaySide;
            plan.Select(edit);
            var prepared = plan.Prepare();
            var candidate = MigrationPlan.Clone(plan.Source);
            candidate.Edits = prepared.Edits;
            candidate.Upgrades = prepared.Upgrades;
            candidate.ValidateStructure();
            Stamp(candidate);
            plan.Verify(candidate);
            return candidate;
        }

        private static void UpgradeWorld()
        {
            var original = Generate(Draft(), null);
            string before = P2ContractJson.ToCanonicalJson(original);
            var plan = PlanFor(original);
            var candidate = Changed(plan, 2);
            Require(candidate.InputFingerprint != original.InputFingerprint && candidate.ContractSha256 != original.ContractSha256);
            var copy = MigrationPlan.Clone(candidate);
            P2ContractJson.ComputeStoredDigests(copy, out string input, out string hash);
            Require(input == candidate.InputFingerprint && hash == candidate.ContractSha256);
            plan.Verify(copy);
            Require(P2ContractJson.ToCanonicalJson(original) == before);
            Require(P2ContractJson.FromRoundTrip(original).Get("schemaVersion").AsInt() == 9);
            var doc = P2ContractJson.FromRoundTrip(candidate);
            Require(doc.Get("schemaVersion").AsInt() == 11);
            InvalidUpgrade(() => P2ContractJson.FromJson(doc.Add("upgrades", doc.Get("upgrades"))));
            var rows = candidate.Upgrades.ToJson();
            rows.Get("hosts").Items.Add(rows.Get("hosts").Items[0]);
            InvalidUpgrade(() => SystemUpgrades.Read(rows));
            var tampered = MigrationPlan.Clone(candidate);
            var last = tampered.Stars.Last().Bodies.Last();
            long period = BitConverter.DoubleToInt64Bits(last.OrbitalPeriodSeconds);
            last.OrbitalPeriodSeconds = BitConverter.Int64BitsToDouble(period + 1);
            InvalidUpgrade(() => plan.Verify(tampered));
            last.OrbitalPeriodSeconds = BitConverter.Int64BitsToDouble(period);
            plan.Verify(tampered);
            tampered.Stars[3].Bodies[0].OrbitalPeriodSeconds += 1;
            InvalidUpgrade(() => plan.Verify(tampered));
            InvalidUpgrade(() => plan.Lock(2, true));
            plan.Remove(2);
            plan.Lock(2, true);
            InvalidUpgrade(() => plan.Prepare());
            InvalidUpgrade(() => plan.Select(plan.Current(2)));
        }

        private static void UpgradeBulk()
        {
            var plan = PlanFor(Generate(Draft(), null));
            plan.Lock(2, true);
            plan.Index.Get(3).Reasons |= Protection.Visited;
            plan.Index.Get(4).Reasons |= Protection.Tinder;
            plan.Index.Get(5).Reasons |= Protection.Marked;
            plan.Select(plan.Current(6));
            int changed = plan.ProposeMineral((int)EVeinType.Oil, false);
            Require(changed > 0 && plan.Changes.Count == changed + 1 && plan.Changes.Keys.First() == 6);
            Require(plan.Changes[6].Planets.Nodes.All(n => n.ExcludeVeins == 0));
            Require(plan.ProposeMineral((int)EVeinType.Oil, true) == 0);
            Require(plan.Changes.Values.All(e => e.Planets.Nodes.Where(n => n.Giant).All(n => n.ExcludeVeins == 0)));
            InvalidUpgrade(() => plan.ProposeMineral(15, false));
        }

        private static void UpgradeHives()
        {
            var settings = DysonDraft(true);
            var old = Generate(settings, null, true, legacyDyson: true);
            var plan = PlanFor(old);
            plan.Index.Hive(2, 1000009, 0, 0);
            var first = Changed(plan, 2);
            Require(!first.UsesDesignerDysonLimits && first.Upgrades.Hosts[2].PreserveHives);
            var edit = plan.Current(2);
            edit.Planets.Add(0, false, 2);
            InvalidUpgrade(() => plan.Select(edit));
            var second = Changed(PlanFor(first), 3);
            Require(second.Upgrades.Hosts.Count == 2 && !second.UsesDesignerDysonLimitsFor(1));
            var final = MigrationPlan.Clone(second);
            Generate(settings, final, true);
            var orbit = final.Stars[1].HiveOrbits[0];
            final.Stars[1].HiveOrbits[0] = new CombatHiveOrbit(orbit.RadiusAu, orbit.InclinationDegrees,
                orbit.LongitudeDegrees, orbit.PhaseDegrees + 0.5f, orbit.PeriodSeconds);
            InvalidUpgrade(() => MigrationPlan.CheckOrbits(old.Stars[1], final.Stars[1]));
        }
    }
}
