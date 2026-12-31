using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        internal static int CheckUpgradeCopy(string path)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            string root = Path.GetDirectoryName(folder);
            Require(Path.GetFileName(folder) == "vault" && Path.GetFileName(root).StartsWith("tw-upgrade-", StringComparison.Ordinal) &&
                Path.GetDirectoryName(root) == Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
            string hash = SaveMetadataStore.HashFile(path);
            var loaded = MigrationFiles.LoadPair(path, hash);
            Require(loaded.Error == null && loaded.Contract.Upgrades.Hosts.ContainsKey(2));
            var payload = HostTwoPayload(new ScanSection(), loaded.Contract);
            var pair = new SourcePair(path, hash, 128, 128 + payload.Length, loaded.Contract, loaded.LegacyBuildPlane, new string('a', 64));
            string destination = Path.Combine(root, "saves");
            var reviewed = MigrationFiles.VerifiedJob(pair);
            InvalidUpgrade(() => MigrationFiles.PublishVerified(pair, destination, new string('0', 64)));
            Require(!File.Exists(Path.Combine(destination, reviewed.Output + ".dsv")));
            string final = MigrationFiles.PublishVerified(pair, destination, reviewed.ReceiptHash);
            Require(final.StartsWith(MigrationFiles.FinalPrefix, StringComparison.Ordinal));
            return 0;
        }

        private static byte[] HostTwoPayload(ScanSection scans, P2Contract target)
        {
            int[] ids = ScanSection.Ids(target).ToArray();
            foreach (int id in ids.Where(id => id / 100 == 2)) scans.Scans.Add(id, Record(5));
            return scans.Encode(ids);
        }

        private static void UpgradePair() => UpgradePair(Draft());

        private static void UpgradeExtendedPair()
        {
            UpgradePair(UpgradeDraft(GenerationMode.Simple, 4, true));
            UpgradePair(UpgradeDraft(GenerationMode.Expert, 1, false));
        }

        private static byte[] CompanionBytes(int count = 1)
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write(new byte[] { 77, 79, 68 });
            writer.Write(1);
            for (int i = 0; i < 5; i++) writer.Write(0L);
            writer.Write(1);
            writer.Write("org.soardev.uxassist");
            writer.Write(88L);
            writer.Write(122L + count * 16L);
            writer.Write((ushort)2);
            for (int i = 0; i < 6; i++) writer.Write(i + 1);
            writer.Write(count);
            writer.Write(0);
            for (int i = 0; i < count; i++)
            {
                writer.Write(DateTime.UnixEpoch.AddHours(i).ToBinary());
                writer.Write(i);
                writer.Write(1.25f);
            }
            writer.Flush();
            return data.ToArray();
        }

        private static void UpgradeCompanionBounds()
        {
            var empty = EmptyCompanion();
            UpgradeCompanion.Validate(empty);
            for (int i = 0; i < empty.Length; i++)
            {
                empty[i] ^= 1;
                InvalidUpgrade(() => UpgradeCompanion.Validate(empty));
                empty[i] ^= 1;
            }
            InvalidUpgrade(() => UpgradeCompanion.Validate(empty.Concat(new byte[] { 0 }).ToArray()));
            foreach (int count in new[] { 0, 1, 100 }) UpgradeCompanion.Validate(CompanionBytes(count));
            InvalidUpgrade(() => UpgradeCompanion.Validate(CompanionBytes(101)));
            foreach (int index in new[] { 0, 3, 7, 46, 47, 51, 52, 72, 80, 88, 93, 114, 118, 119 })
            {
                var corrupt = CompanionBytes();
                corrupt[index] ^= 255;
                InvalidUpgrade(() => UpgradeCompanion.Validate(corrupt));
            }
            var valid = CompanionBytes();
            for (int n = 0; n < valid.Length; n++)
                InvalidUpgrade(() => UpgradeCompanion.Validate(valid.Take(n).ToArray()));
            InvalidUpgrade(() => UpgradeCompanion.Validate(valid.Concat(new byte[] { 0 }).ToArray()));
            BitConverter.GetBytes(float.NaN).CopyTo(valid, valid.Length - 4);
            InvalidUpgrade(() => UpgradeCompanion.Validate(valid));
        }

        private static void UpgradeCompanionCopy() => UpgradePair(UpgradeDraft(GenerationMode.Expert, 4, true), true);

        private static byte[] EmptyCompanion()
        {
            var bytes = CompanionBytes().Take(51).ToArray();
            bytes[47] = 0;
            return bytes;
        }

        private static void UpgradePair(NewGameSettings settings, bool carry = false, string label = null, bool empty = false)
        {
            string root = Directory.CreateTempSubdirectory("tw-upgrade-").FullName;
            string dir = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
            string vault = Path.Combine(root, "vault");
            try
            {
                string path = Path.Combine(dir, "source.dsv");
                var source = Generate(settings, null);
                byte[] section = new ScanSection().Encode(ScanSection.Ids(source).ToArray());
                byte[] main = MainFile(section);
                var tx = SaveTransaction.Begin(path, true);
                File.WriteAllBytes(path, main);
                Require(tx.Commit(source, "1.1.6", out _));
                string companion = Path.ChangeExtension(path, ".moddsv");
                var companionData = empty ? EmptyCompanion() : CompanionBytes();
                if (carry) File.WriteAllBytes(companion, companionData);
                var ticket = new SourcePair(path, SaveMetadataStore.HashFile(path), 128, 128 + section.Length, source, true, new string('a', 64));
                var scans = ticket.Read();
                var plan = PlanFor(source);
                var upgraded = Changed(plan, 2);
                byte[] payload = HostTwoPayload(scans, upgraded);
                File.WriteAllBytes(companion, new byte[] { 23 });
                InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, upgraded, payload, vault));
                Require(File.ReadAllBytes(companion).Single() == 23);
                File.Delete(companion);
                if (carry)
                {
                    InvalidUpgrade(() => ticket.RequireOriginal());
                    File.WriteAllBytes(companion, CompanionBytes(2));
                    InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, upgraded, payload, vault));
                    File.WriteAllBytes(companion, companionData);
                }
                File.AppendAllText(path, "x");
                InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, upgraded, payload, vault));
                File.WriteAllBytes(path, main);
                string sidecar = SaveMetadataStore.SidecarPath(path);
                byte[] original = File.ReadAllBytes(sidecar);
                File.AppendAllText(sidecar, " ");
                InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, upgraded, payload, vault));
                File.WriteAllBytes(sidecar, original);
                var broken = MigrationPlan.Clone(upgraded);
                broken.ContractSha256 = new string('0', 64);
                InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, broken, payload, vault));
                Require(Directory.GetFiles(dir).Length == (carry ? 3 : 2));
                string name = MigrationFiles.Create(ticket, plan, upgraded, payload, vault);
                string pending = MigrationFiles.JobPath(vault, name);
                string collision = Path.Combine(dir, "collision.twstage");
                using (var raw = new MemoryStream(payload, false))
                {
                    InvalidUpgrade(() => MigrationFiles.StageExact(raw, collision, new string('9', 64)));
                    Require(!File.Exists(collision) && Directory.GetFiles(dir, "*.part").Length == 0);
                    File.WriteAllBytes(collision, new byte[] { 2, 3 });
                    InvalidUpgrade(() => MigrationFiles.StageExact(raw, collision, new string('9', 64)));
                    Require(File.ReadAllBytes(collision).SequenceEqual(new byte[] { 2, 3 }));
                    File.Delete(collision);
                }
                Require(Directory.GetFiles(dir, "*.dsv").Length == 1 && Directory.GetFiles(vault, "*.dsv").Length == 0);
                Require(!MigrationFiles.Inspect(pending).FreshProcess);
                if (carry)
                {
                    Require(MigrationFiles.Inspect(pending).CompanionHash == UpgradeCompanion.Hash(companionData));
                    Require(!File.Exists(UpgradeCompanion.PathFor(pending)));
                    string proof = pending + MigrationFiles.Receipt;
                    var intact = File.ReadAllBytes(proof);
                    File.WriteAllBytes(proof, intact.Take(intact.Length - 65).ToArray());
                    InvalidUpgrade(() => MigrationFiles.Inspect(pending));
                    var incomplete = MigrationFiles.Discover(vault, dir);
                    Require(incomplete.Jobs.Count == 0 && incomplete.Quarantined == 1 && File.Exists(pending));
                    File.WriteAllBytes(proof, intact);
                }
                InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, upgraded, payload, dir));
                InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, upgraded, payload, Path.Combine(dir, "nested")));
                InvalidUpgrade(() => MigrationFiles.JobPath(vault, "../elsewhere"));
                Require(MigrationFiles.Pending(pending) && File.ReadAllBytes(pending).SequenceEqual(MainFile(payload)));
                // Both interruption windows must preserve a recoverable pair.
                File.Move(pending, pending + ".twbuilding");
                File.Move(SaveMetadataStore.SidecarPath(pending), SaveMetadataStore.SidecarPath(pending + ".twbuilding"));
                Require(MigrationFiles.Recover(vault) == 1);
                File.Move(pending, pending + ".twbuilding");
                Require(MigrationFiles.Recover(vault) == 1 && MigrationFiles.Recover(vault) == 0);
                string bad = MigrationFiles.JobPath(vault, MigrationFiles.CheckPrefix + new string('0', 32));
                File.WriteAllBytes(bad + MigrationFiles.Receipt, new byte[] { 40, 12 });
                File.WriteAllBytes(bad + MigrationFiles.Stage, new byte[] { 2 });
                var inventory = MigrationFiles.Discover(vault, dir);
                Require(inventory.Quarantined == 1 && inventory.Jobs.Single().Name == name &&
                    inventory.Jobs[0].Tick == 51841L);
                byte[] intactMetadata = File.ReadAllBytes(SaveMetadataStore.SidecarPath(pending));
                File.AppendAllText(SaveMetadataStore.SidecarPath(pending), " ");
                InvalidUpgrade(() => MigrationFiles.Inspect(pending));
                File.WriteAllBytes(SaveMetadataStore.SidecarPath(pending), intactMetadata);
                File.Delete(pending + MigrationFiles.Receipt);
                string renamed = Path.Combine(dir, "manually-renamed.dsv");
                File.Copy(pending, renamed);
                File.Copy(SaveMetadataStore.SidecarPath(pending), SaveMetadataStore.SidecarPath(renamed));
                Require(SaveMetadataStore.Load(renamed, SaveMetadataStore.HashFile(renamed)).Error != null);
                Require(SaveMetadataStore.Load(pending, SaveMetadataStore.HashFile(pending)).Error != null);
                Require(MigrationFiles.Discover(vault, dir).Jobs.Count == 0 && MigrationFiles.Pending(pending));
                File.Delete(pending);
                File.Delete(SaveMetadataStore.SidecarPath(pending));
                name = MigrationFiles.Create(ticket, plan, upgraded, payload, vault, label);
                pending = MigrationFiles.JobPath(vault, name);
                var output = new SourcePair(pending, SaveMetadataStore.HashFile(pending), 128, 128 + payload.Length, upgraded, true, new string('a', 64));
                InvalidUpgrade(() => MigrationFiles.VerifyCold(output));
                // Simulate interruption during promotion after metadata copy.
                var job = MigrationFiles.Inspect(pending);
                string destination = Path.Combine(dir, job.Output + ".dsv");
                if (label != null)
                {
                    Require(job.Details.Original == "source" && job.Details.Label == label &&
                        job.Details.Changed.SequenceEqual(new[] { 2 }) && job.Details.Known == -1);
                    Require(label == "" ? job.Output == MigrationFiles.Destination(name) :
                        job.Output.StartsWith(MigrationFiles.FinalPrefix + label + "-", StringComparison.Ordinal));
                    byte[] proof = File.ReadAllBytes(pending + MigrationFiles.Receipt);
                    Require(proof[0] == (carry ? 4 : 3));
                    foreach (var cut in new[] { 1, 407, proof.Length - 32, proof.Length - 1 })
                    {
                        File.WriteAllBytes(pending + MigrationFiles.Receipt, proof.Take(cut).ToArray());
                        InvalidUpgrade(() => MigrationFiles.Inspect(pending));
                        Require(MigrationFiles.Discover(vault, dir).Quarantined > 0 && !File.Exists(destination));
                    }
                    byte[] altered = (byte[])proof.Clone();
                    altered[428] ^= 1;
                    File.WriteAllBytes(pending + MigrationFiles.Receipt, altered);
                    InvalidUpgrade(() => MigrationFiles.Inspect(pending));
                    File.WriteAllBytes(pending + MigrationFiles.Receipt, proof);
                    File.WriteAllBytes(destination, new byte[] { 42 });
                    Require(MigrationFiles.Discover(vault, dir).Quarantined > 0 &&
                        File.Exists(pending) && File.ReadAllBytes(destination).Single() == 42);
                    File.Delete(destination);
                }
                File.WriteAllBytes(SaveMetadataStore.SidecarPath(destination), MigrationFiles.Payload(pending));
                byte[] receipt = File.ReadAllBytes(pending + MigrationFiles.Receipt);
                string finalMod = UpgradeCompanion.PathFor(destination);
                if (carry) File.WriteAllBytes(finalMod, companionData);
                var child = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                child.ArgumentList.Add(typeof(Program).Assembly.Location);
                child.ArgumentList.Add("--verify-upgrade-fixture");
                child.ArgumentList.Add(pending);
                using var process = Process.Start(child);
                Require(process.WaitForExit(30000));
                if (process.ExitCode != 0)
                    throw new Exception(process.ExitCode + " " + process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd());
                string final = Directory.GetFiles(dir, "TW-Upgraded-*.dsv").Single();
                Require(final == destination);
                if (label != null)
                {
                    var history = MigrationFiles.Discover(vault, dir).History.Single();
                    Require(history.Output == job.Output && history.Details.Original == "source" && history.Details.Label == label);
                    string historyPath = Directory.GetFiles(Path.Combine(vault, "History"), "*.twresult").Single();
                    File.Copy(historyPath, pending + MigrationFiles.Receipt);
                    Require(MigrationFiles.Discover(vault, dir).Quarantined > 0 && File.Exists(pending + MigrationFiles.Receipt));
                    File.Delete(pending + MigrationFiles.Receipt);
                    File.AppendAllText(historyPath, ".");
                    Require(MigrationFiles.Discover(vault, dir).History.Count == 0);
                }
                Require(!File.Exists(pending) && !File.Exists(pending + MigrationFiles.Receipt));
                File.WriteAllBytes(pending + MigrationFiles.Receipt, receipt);
                if (carry)
                {
                    Require(File.ReadAllBytes(companion).SequenceEqual(companionData) &&
                        File.ReadAllBytes(finalMod).SequenceEqual(companionData));
                    File.WriteAllBytes(finalMod, CompanionBytes(2));
                    var conflict = MigrationFiles.Discover(vault, dir);
                    Require(conflict.Completed == 0 && conflict.Quarantined > 0 && File.Exists(pending + MigrationFiles.Receipt));
                    File.WriteAllBytes(finalMod, companionData);
                }
                Require(MigrationFiles.Discover(vault, dir).Completed == 1);
                File.Delete(pending + MigrationFiles.Receipt);
                Require(SaveMetadataStore.Load(final, SaveMetadataStore.HashFile(final)).Contract.ContractSha256 == upgraded.ContractSha256);
                Require(File.ReadAllBytes(path).SequenceEqual(main) && File.ReadAllBytes(sidecar).SequenceEqual(original));
            }
            finally { Directory.Delete(root, true); }
        }

        private static void UpgradeScanIsolation()
        {
            string root = Directory.CreateTempSubdirectory("tw-upgrade-scans-").FullName;
            try
            {
                string saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
                string vault = Path.Combine(root, "vault");
                string path = Path.Combine(saves, "source.dsv");
                var source = Changed(PlanFor(Generate(Draft(), null)), 2);
                var plan = PlanFor(source);
                var target = Changed(plan, 3);
                var original = new ScanSection();
                original.Scans.Add(201, Record(3)); // An earlier upgrade is outside the current selection.
                original.Scans.Add(301, Record(2));
                original.Vegetation.Add(101);
                byte[] section = original.Encode(ScanSection.Ids(source).ToArray());
                var tx = SaveTransaction.Begin(path, true);
                File.WriteAllBytes(path, MainFile(section));
                Require(tx.Commit(source, "1.3.0", out _));
                var ticket = new SourcePair(path, SaveMetadataStore.HashFile(path), 128, 128 + section.Length,
                    source, true, new string('a', 64));
                var ids = ScanSection.Ids(target).ToArray();
                var next = ticket.Read();
                foreach (int id in ids.Where(id => id / 100 == 3)) next.Scans[id] = Record(4);
                byte[] good = next.Encode(ids);
                void Reject(Action<ScanSection> change)
                {
                    var bad = ScanSection.Parse(good, ids);
                    change(bad);
                    byte[] payload = bad.Encode(ids); // Structurally valid, but inconsistent with the source or plan.
                    InvalidUpgrade(() => MigrationFiles.Create(ticket, plan, target, payload, vault));
                    Require(!Directory.Exists(vault) || !Directory.EnumerateFiles(vault).Any());
                }
                Reject(s => s.Scans[201][20] ^= 1);
                Reject(s => s.Scans.Remove(201));
                Reject(s => s.Scans.Add(401, Record(2)));
                Reject(s => s.Scans.Remove(301));
                Reject(s => s.Vegetation.Clear());
                Reject(s => s.Vegetation.Add(301));
                string name = MigrationFiles.Create(ticket, plan, target, good, vault);
                Require(File.ReadAllBytes(MigrationFiles.JobPath(vault, name)).SequenceEqual(MainFile(good)));
                ticket.RequireOriginal();
            }
            finally { Directory.Delete(root, true); }
        }

        private static void UpgradeCleanupConflicts()
        {
            string root = Directory.CreateTempSubdirectory("tw-upgrade-conflicts-").FullName;
            try
            {
                string saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
                string vault = Path.Combine(root, "vault");
                string path = Path.Combine(saves, "source.dsv");
                var source = Generate(Draft(), null);
                byte[] section = new ScanSection().Encode(ScanSection.Ids(source).ToArray());
                var tx = SaveTransaction.Begin(path, true);
                File.WriteAllBytes(path, MainFile(section));
                Require(tx.Commit(source, "1.1.6", out _));
                var ticket = new SourcePair(path, SaveMetadataStore.HashFile(path), 128, 128 + section.Length,
                    source, true, new string('a', 64));
                var plan = PlanFor(source);
                var upgraded = Changed(plan, 2);
                string name = MigrationFiles.Create(ticket, plan, upgraded, HostTwoPayload(ticket.Read(), upgraded), vault);
                string file = MigrationFiles.JobPath(vault, name);
                string side = SaveMetadataStore.SidecarPath(file);
                string stage = file + MigrationFiles.Stage;
                string receipt = file + MigrationFiles.Receipt;
                string final = Path.Combine(saves, MigrationFiles.Destination(name) + ".dsv");
                File.Copy(file, final);
                File.WriteAllBytes(SaveMetadataStore.SidecarPath(final), MigrationFiles.Payload(file));
                File.Copy(file, stage);
                File.Copy(side, SaveMetadataStore.SidecarPath(stage));
                foreach (string conflict in new[] { file, side, stage, SaveMetadataStore.SidecarPath(stage),
                    Path.ChangeExtension(final, ".moddsv"), Path.ChangeExtension(file, ".moddsv") })
                {
                    byte[] prior = File.Exists(conflict) ? File.ReadAllBytes(conflict) : null;
                    File.WriteAllText(conflict, "foreign");
                    var inventory = MigrationFiles.Discover(vault, saves);
                    Require(inventory.Quarantined == 1 && inventory.Completed == 0 && inventory.Jobs.Count == 0);
                    Require(File.ReadAllText(conflict) == "foreign" && File.Exists(receipt) && File.Exists(side) &&
                        File.Exists(file) && File.Exists(stage) && File.Exists(SaveMetadataStore.SidecarPath(stage)));
                    if (prior == null) File.Delete(conflict);
                    else File.WriteAllBytes(conflict, prior);
                }
                // A failed cleanup must leave the receipt for a later pass.
                if (OperatingSystem.IsWindows())
                {
                    using (File.OpenRead(stage)) MigrationFiles.Discover(vault, saves);
                    Require(File.Exists(stage) && File.Exists(receipt));
                }
                Require(MigrationFiles.Discover(vault, saves).Completed == 1 && !Directory.EnumerateFiles(vault).Any());
                Require(SaveMetadataStore.Load(final, SaveMetadataStore.HashFile(final)).Error == null);
                ticket.RequireOriginal();
            }
            finally { Directory.Delete(root, true); }
        }

        private static void UpgradeSyncAndCleanupRetry()
        {
            string root = Directory.CreateTempSubdirectory("tw-upgrade-cleanup-").FullName;
            string saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
            string vault = Path.Combine(root, "vault");
            try
            {
                string sourcePath = Path.Combine(saves, "source.dsv");
                var source = Generate(Draft(), null);
                byte[] section = new ScanSection().Encode(ScanSection.Ids(source).ToArray());
                var tx = SaveTransaction.Begin(sourcePath, true);
                File.WriteAllBytes(sourcePath, MainFile(section));
                Require(tx.Commit(source, "1.1.6", out _));
                var ticket = new SourcePair(sourcePath, SaveMetadataStore.HashFile(sourcePath), 128, 128 + section.Length, source, true, new string('a', 64));
                var scans = ticket.Read();
                var plan = PlanFor(source);
                var upgraded = Changed(plan, 2);

                Require(HostWorldSync.FromContract(upgraded).Kind == HostWorldSync.Kind.Unsupported);
                string wireJson = SaveMetadataStore.WorldJson(upgraded, TitanWorlds.Plugin.TitanWorldsPlugin.PluginVersion, false);
                byte[] blob;
                using (var inner = new MemoryStream())
                using (var writer = new BinaryWriter(inner, new System.Text.UTF8Encoding(false), true))
                {
                    writer.Write(HostWorldSync.FormatVersion);
                    writer.Write((byte)HostWorldSync.Kind.Contract);
                    writer.Write(true);
                    writer.Write(wireJson);
                    writer.Flush();
                    blob = inner.ToArray();
                }
                byte[] packet;
                using (var outer = new MemoryStream())
                using (var writer = new BinaryWriter(outer))
                {
                    writer.Write(blob.Length);
                    writer.Write(blob);
                    packet = outer.ToArray();
                }
                HostWorldSyncTests.Verified(() =>
                {
                    try
                    {
                        HostWorldSync.HostWorld parsed = HostWorldSync.Parse(packet);
                        Require(parsed.Kind == HostWorldSync.Kind.Contract && parsed.Contract?.Upgrades != null);
                        HostWorldSync.Import(parsed);
                        Require(HostWorldSync.Current.Kind == HostWorldSync.Kind.Unsupported &&
                            HostWorldSync.Current.Reason.Contains("single-player only"));
                    }
                    finally { HostWorldSync.Clear(); }
                });

                byte[] payload = HostTwoPayload(scans, upgraded);
                string job1 = MigrationFiles.Create(ticket, plan, upgraded, payload, vault);
                string pending1 = MigrationFiles.JobPath(vault, job1);
                string final1 = Path.Combine(saves, MigrationFiles.Destination(job1) + ".dsv");
                File.Copy(pending1, final1);
                File.WriteAllBytes(SaveMetadataStore.SidecarPath(final1), MigrationFiles.Payload(pending1));
                var cleaned = MigrationFiles.Discover(vault, saves);
                Require(cleaned.Completed == 1 && cleaned.Jobs.Count == 0 && cleaned.Quarantined == 0);
                Require(!File.Exists(pending1) && !File.Exists(SaveMetadataStore.SidecarPath(pending1)) &&
                    !File.Exists(pending1 + MigrationFiles.Receipt));

                string job2 = MigrationFiles.Create(ticket, plan, upgraded, payload, vault);
                string pending2 = MigrationFiles.JobPath(vault, job2);
                string final2 = Path.Combine(saves, MigrationFiles.Destination(job2) + ".dsv");
                byte[] foreign = { 9, 8, 7, 6 };
                File.WriteAllBytes(final2, foreign);
                var conflict = MigrationFiles.Discover(vault, saves);
                Require(conflict.Quarantined == 1 && conflict.Completed == 0 && conflict.Jobs.Count == 0);
                Require(File.ReadAllBytes(final2).SequenceEqual(foreign));
                Require(File.Exists(pending2) && File.Exists(SaveMetadataStore.SidecarPath(pending2)) &&
                    File.Exists(pending2 + MigrationFiles.Receipt));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
