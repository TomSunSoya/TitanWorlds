using System;
using System.IO;
using System.Linq;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    // Characterization, deliberately separate from the pass/fail release suites.
    // No command-line input, no Unity startup, no game or user save directory.
    internal static class UpgradeReview
    {
        private static int Main()
        {
            try { P5DysonUiTests.WithReferences(DesignerTests.ObserveUpgrade)(); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + " " + e.Message); return 1; }
        }
    }

    internal static partial class DesignerTests
    {
        private static string Observed(Action action)
        {
            try { action(); return "accepted"; }
            catch (Exception ex) when (ex is InvalidDataException || ex is FormatException ||
                ex is EndOfStreamException || ex is Validation.TitanWorldsGenerationException)
            { return ex.GetType().Name; }
        }

        internal static void ObserveUpgrade()
        {
            var original = Generate(Draft(), null);
            string originalHash = original.ContractSha256;
            var plan = PlanFor(original);
            var candidate = Changed(plan, 2);
            var next = plan.Current(2);
            BodyRotationChoice before = candidate.Stars[1].Bodies[0].Rotation;
            next.Planets.Nodes[0].Rotation = BodyRotationChoice.ClockwiseRotate;
            plan.Select(next);
            Require(before != plan.Changes[2].Planets.Nodes[0].Rotation);
            Console.WriteLine($"C01 oldTarget={before} newDraft={next.Planets.Nodes[0].Rotation} verifyOld={Observed(() => plan.Verify(candidate))}");
            var bulk = PlanFor(original);
            int systems = bulk.ProposeMineral((int)EVeinType.Oil, false);
            int pinned = 0, giants = 0, oreEdits = 0;
            foreach (var host in bulk.Changes.Values)
            {
                var order = host.Planets.EmissionOrder(false);
                for (int i = 0; i < order.Count; i++)
                {
                    var body = original.Stars[host.HostId - 1].Bodies[i];
                    if (order[i].ExcludeVeins != 0) oreEdits++;
                    if (body.ThemeOverride != 0 || order[i].ThemeId == 0) continue;
                    pinned++;
                    if (body.Gas) giants++;
                }
            }
            Console.WriteLine($"C02 systems={systems} oilEdits={oreEdits} autoToExplicit={pinned} ofWhichGiants={giants}");
            var t = new PlanetTree();
            var first = t.Add(0, false, 4);
            var second = t.Add(0, false, 4);
            var moon = t.Add(second.Key, false, 2);
            var orderBefore = t.EmissionOrder(false);
            int row = orderBefore.FindIndex(b => b.Key == second.Key);
            t.Move(second.Key, -1);
            var orderAfter = t.EmissionOrder(false);
            Console.WriteLine($"C03 index={row} beforeKey={orderBefore[row].Key} sameIndexAfterKey={orderAfter[row].Key} newIndexOfOriginal={orderAfter.FindIndex(n => n.Key == second.Key)}");
            Require(first.Key != second.Key && moon.Key != second.Key);
            var index = new GalaxyDependencyIndex(new[] { 3, 3, 2 });
            index.Hive(2, 1000009, 0, 0);
            index.Tinder(2, 1000009, 1000017);
            index.VerifyArrivals();
            Console.WriteLine($"C04 origin={index.Get(2).Classify()} missingTarget={index.Get(3).Classify()}");
            Require(index.Get(2).Classify() == Eligibility.Unsupported && index.Get(3).Classify() == Eligibility.Unsupported);
            Require(P2ContractJson.ComputeContractSha256(original) == originalHash);
            ObserveFileStates(original);
            ObserveIdentity(original);
        }

        private static void ObserveIdentity(P2Contract baseline)
        {
            // Equal radii and roles are not a statement about node identity.
            var s = Draft();
            var tree = new PlanetTree();
            tree.Add(0, false, 2).IncludeVeins = 1u << (int)EVeinType.Titanium;
            tree.Add(0, false, 2).ExcludeVeins = 1u << (int)EVeinType.Titanium;
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            s.Edits.Hosts.Add(2, new HostEdit { HostId = 2, NativeSeed = baseline.Stars[1].Seed, Planets = tree });
            var original = Generate(s, null, true);
            var plan = PlanFor(original);
            plan.Index.Hive(2, 1000009, 0, 0);
            var swapped = plan.Current(2);
            swapped.Planets.Move(2, -1);
            string decision = Observed(() => plan.Select(swapped));
            Console.WriteLine($"C11 limitedSwap firstKey={swapped.Planets.EmissionOrder(false)[0].Key} select={decision}");
            var scan = new ScanSection();
            scan.Scans.Add(101, Record(2));
            var raw = scan.Encode(new[] { 101, 201 });
            var parsed = ScanSection.Parse(raw, new[] { 101, 201 });
            parsed.RemoveChanged(new System.Collections.Generic.HashSet<int> { 2 });
            Console.WriteLine($"C12 unselectedScanIdentical={scan.Scans[101].SequenceEqual(parsed.Scans[101])}");
        }

        private static void ObserveFileStates(P2Contract original)
        {
            string root = Directory.CreateTempSubdirectory("tw-130-review-").FullName;
            string dir = Directory.CreateDirectory(Path.Combine(root, "vault")).FullName;
            string saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
            try
            {
                string source = Path.Combine(saves, "fixture.dsv");
                byte[] section = new ScanSection().Encode(ScanSection.Ids(original).ToArray());
                var tx = SaveTransaction.Begin(source, true);
                File.WriteAllBytes(source, MainFile(section));
                Require(tx.Commit(original, "1.1.6", out _));
                string main = SaveMetadataStore.HashFile(source), meta = SaveMetadataStore.HashFile(SaveMetadataStore.SidecarPath(source));
                var ticket = new SourcePair(source, main, 128, 128 + section.Length, original, true, new string('c', 64));
                var plan = PlanFor(original);
                var candidate = Changed(plan, 2);
                var scans = ticket.Read();
                foreach (var body in candidate.Stars[1].Bodies) scans.Scans.Add(201 + body.Index, Record(2));
                byte[] payload = scans.Encode(ScanSection.Ids(candidate).ToArray());
                string pending = MigrationFiles.JobPath(dir, MigrationFiles.Create(ticket, plan, candidate, payload, dir));
                var result = new SourcePair(pending, SaveMetadataStore.HashFile(pending), 128, 128 + payload.Length, candidate, true, new string('c', 64));
                bool paired(string f) => SaveMetadataStore.Load(f, SaveMetadataStore.HashFile(f)).Contract?.Upgrades != null;
                Console.WriteLine($"C05 complete pending={MigrationFiles.Pending(pending)} pairValid={paired(pending)} sameProcess={Observed(() => MigrationFiles.VerifyCold(result))}");
                Require(MigrationFiles.Pending(pending) && !paired(pending) && MigrationFiles.Inspect(pending).Main == result.MainHash);
                string receipt = pending + MigrationFiles.Receipt;
                byte[] valid = File.ReadAllBytes(receipt);
                File.Delete(receipt);
                Console.WriteLine($"C06 lostReceipt pending={MigrationFiles.Pending(pending)} pairValid={paired(pending)}");
                File.WriteAllBytes(receipt, new byte[] { 48, 49 });
                File.Move(pending, pending + ".twbuilding");
                string onError = Observed(() => MigrationFiles.Recover(dir));
                Console.WriteLine($"C07 truncatedReceipt recover={onError} stageHidden={!File.Exists(pending)}");
                File.WriteAllBytes(receipt, valid);
                Console.WriteLine($"C08 intactReceipt recovered={MigrationFiles.Recover(dir)} repeated={MigrationFiles.Recover(dir)}");
                Require(File.Exists(pending) && !paired(pending) && MigrationFiles.Inspect(pending).Main == result.MainHash);
                // Isolate ordering by measuring the directory's own enumeration.
                string other = MigrationFiles.JobPath(dir, MigrationFiles.Create(ticket, plan, candidate, payload, dir));
                foreach (string path in new[] { pending, other }) File.Move(path, path + ".twbuilding");
                var stages = Directory.EnumerateFiles(dir, "TW-Check-*.twcopy.twbuilding").OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
                Require(stages.Length == 2);
                string stem = stages[0].Substring(0, stages[0].Length - ".twbuilding".Length);
                File.WriteAllBytes(stem + MigrationFiles.Receipt, new byte[] { 48, 49 });
                Require(File.Exists(stages[0]));
                string recovered = Observed(() => MigrationFiles.Recover(dir));
                Console.WriteLine($"C09 badFirst recover={recovered} secondStillHidden={File.Exists(stages[1])}");
                bool same = main == SaveMetadataStore.HashFile(source) && meta == SaveMetadataStore.HashFile(SaveMetadataStore.SidecarPath(source));
                Console.WriteLine($"C10 originalHashesUnchanged={same}");
                Require(same);
            }
            finally { Directory.Delete(root, recursive: true); }
        }
    }
}
