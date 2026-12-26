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
            var scans = new ScanSection();
            scans.Scans.Add(201, Record(5));
            var payload = scans.Encode(ScanSection.Ids(loaded.Contract).ToArray());
            var pair = new SourcePair(path, hash, 128, 128 + payload.Length, loaded.Contract, loaded.LegacyBuildPlane, new string('a', 64));
            string destination = Path.Combine(root, "saves");
            string final = MigrationFiles.PublishVerified(pair, destination);
            Require(final.StartsWith(MigrationFiles.FinalPrefix, StringComparison.Ordinal));
            return 0;
        }

        private static void UpgradePair()
        {
            string root = Directory.CreateTempSubdirectory("tw-upgrade-").FullName;
            string dir = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
            string vault = Path.Combine(root, "vault");
            try
            {
                string path = Path.Combine(dir, "source.dsv");
                var source = Generate(Draft(), null);
                byte[] section = new ScanSection().Encode(ScanSection.Ids(source).ToArray());
                byte[] main = MainFile(section);
                var tx = SaveTransaction.Begin(path, true);
                File.WriteAllBytes(path, main);
                Require(tx.Commit(source, "1.1.6", out _));
                var ticket = new SourcePair(path, SaveMetadataStore.HashFile(path), 128, 128 + section.Length, source, true, new string('a', 64));
                var scans = ticket.Read();
                var upgraded = Changed(PlanFor(source), 2);
                scans.Scans.Add(201, Record(5));
                byte[] payload = scans.Encode(ScanSection.Ids(upgraded).ToArray());
                string companion = Path.ChangeExtension(path, ".moddsv");
                File.WriteAllBytes(companion, new byte[] { 23 });
                InvalidUpgrade(() => MigrationFiles.Create(ticket, upgraded, payload, vault));
                Require(File.ReadAllBytes(companion).Single() == 23);
                File.Delete(companion);
                File.AppendAllText(path, "x");
                InvalidUpgrade(() => MigrationFiles.Create(ticket, upgraded, payload, vault));
                File.WriteAllBytes(path, main);
                string sidecar = SaveMetadataStore.SidecarPath(path);
                byte[] original = File.ReadAllBytes(sidecar);
                File.AppendAllText(sidecar, " ");
                InvalidUpgrade(() => MigrationFiles.Create(ticket, upgraded, payload, vault));
                File.WriteAllBytes(sidecar, original);
                var broken = MigrationPlan.Clone(upgraded);
                broken.ContractSha256 = new string('0', 64);
                InvalidUpgrade(() => MigrationFiles.Create(ticket, broken, payload, vault));
                Require(Directory.GetFiles(dir).Length == 2);
                string name = MigrationFiles.Create(ticket, upgraded, payload, vault);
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
                InvalidUpgrade(() => MigrationFiles.Create(ticket, upgraded, payload, dir));
                InvalidUpgrade(() => MigrationFiles.Create(ticket, upgraded, payload, Path.Combine(dir, "nested")));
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
                name = MigrationFiles.Create(ticket, upgraded, payload, vault);
                pending = MigrationFiles.JobPath(vault, name);
                var output = new SourcePair(pending, SaveMetadataStore.HashFile(pending), 128, 128 + payload.Length, upgraded, true, new string('a', 64));
                InvalidUpgrade(() => MigrationFiles.VerifyCold(output));
                // Simulate interruption during promotion after metadata copy.
                File.WriteAllBytes(SaveMetadataStore.SidecarPath(Path.Combine(dir, MigrationFiles.Destination(name) + ".dsv")),
                    MigrationFiles.Payload(pending));
                byte[] receipt = File.ReadAllBytes(pending + MigrationFiles.Receipt);
                var child = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                child.ArgumentList.Add(typeof(Program).Assembly.Location);
                child.ArgumentList.Add("--verify-upgrade-fixture");
                child.ArgumentList.Add(pending);
                using var process = Process.Start(child);
                Require(process.WaitForExit(30000));
                if (process.ExitCode != 0)
                    throw new Exception(process.ExitCode + " " + process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd());
                string final = Directory.GetFiles(dir, "TW-Upgraded-*.dsv").Single();
                Require(!File.Exists(pending) && !File.Exists(pending + MigrationFiles.Receipt));
                File.WriteAllBytes(pending + MigrationFiles.Receipt, receipt);
                Require(MigrationFiles.Discover(vault, dir).Completed == 1);
                File.Delete(pending + MigrationFiles.Receipt);
                Require(SaveMetadataStore.Load(final, SaveMetadataStore.HashFile(final)).Contract.ContractSha256 == upgraded.ContractSha256);
                Require(File.ReadAllBytes(path).SequenceEqual(main) && File.ReadAllBytes(sidecar).SequenceEqual(original));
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
                var upgraded = Changed(PlanFor(source), 2);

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

                scans.Scans.Add(201, Record(5));
                byte[] payload = scans.Encode(ScanSection.Ids(upgraded).ToArray());
                string job1 = MigrationFiles.Create(ticket, upgraded, payload, vault);
                string pending1 = MigrationFiles.JobPath(vault, job1);
                string final1 = Path.Combine(saves, MigrationFiles.Destination(job1) + ".dsv");
                File.Copy(pending1, final1);
                File.WriteAllBytes(SaveMetadataStore.SidecarPath(final1), MigrationFiles.Payload(pending1));
                var cleaned = MigrationFiles.Discover(vault, saves);
                Require(cleaned.Completed == 1 && cleaned.Jobs.Count == 0 && cleaned.Quarantined == 0);
                Require(!File.Exists(pending1) && !File.Exists(SaveMetadataStore.SidecarPath(pending1)) &&
                    !File.Exists(pending1 + MigrationFiles.Receipt));

                string job2 = MigrationFiles.Create(ticket, upgraded, payload, vault);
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
