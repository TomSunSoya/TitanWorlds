using System;
using System.IO;
using System.Text;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    internal sealed class SourcePair
    {
        internal readonly string Path, MainHash, SideHash, ProgressHash, CompanionHash;
        internal readonly long Start, End;
        internal readonly bool Scaled;
        internal readonly VanillaHeader Vanilla;
        internal readonly P2Contract World;

        internal SourcePair(string path, string mainHash, long start, long end, P2Contract loaded, bool legacy, string progressHash, VanillaHeader vanilla = null)
        {
            Path = path;
            MainHash = mainHash;
            ProgressHash = progressHash;
            Require(progressHash?.Length == 64, "Missing loaded progress digest.");
            Start = start;
            End = end;
            Scaled = !legacy;
            World = Clone(loaded);
            Require(start > 53 && end > start && end - start <= ScanSection.MaximumBytes, "Invalid scanner boundary.");
            Vanilla = vanilla;
            if (vanilla != null)
            {
                VanillaHeader.RequireClean(path);
                Require(World.IsVanillaOverlay && World.Upgrades.Hosts.Count == 0 && legacy &&
                    World.Input.Seed == vanilla.Seed && World.Stars.Length == vanilla.Count &&
                    World.Input.IsPeaceMode == vanilla.Peace && vanilla.AlgorithmOffset + 4 < start,
                    "Invalid native source.");
                return;
            }
            using var metadata = File.OpenRead(SaveMetadataStore.SidecarPath(path));
            SideHash = Digest(metadata);
            var pair = MigrationFiles.LoadPair(path, mainHash);
            Require(pair.Error == null && pair.Contract != null && pair.LegacyBuildPlane == legacy &&
                pair.Contract.ContractSha256 == World.ContractSha256 && pair.Contract.InputFingerprint == World.InputFingerprint &&
                P2ContractJson.FromRoundTrip(pair.Contract).ToStorageJson() == P2ContractJson.FromRoundTrip(World).ToStorageJson(),
                "The running world differs from the saved contract.");
            using var companion = UpgradeCompanion.Open(path);
            CompanionHash = UpgradeCompanion.Hash(UpgradeCompanion.Read(companion));
        }

        internal FileStream OpenMetadata()
        {
            if (Vanilla == null) return File.OpenRead(SaveMetadataStore.SidecarPath(Path));
            VanillaHeader.RequireClean(Path);
            return null;
        }

        internal void CheckCompanion()
        {
            if (Vanilla != null) VanillaHeader.RequireClean(Path);
            using var companion = UpgradeCompanion.Open(Path);
            Require(UpgradeCompanion.Hash(UpgradeCompanion.Read(companion)) == CompanionHash,
                "The mod companion changed. Analyze the original again.");
        }

        internal static string Digest(Stream stream)
        {
            stream.Position = 0;
            return SnapshotJson.ToHex(SaveFileHash.Compute(stream));
        }

        internal static long CheckHeader(Stream stream, bool peace)
        {
            stream.Position = 0;
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            Require(Encoding.ASCII.GetString(reader.ReadBytes(6)) == "VFSAVE" && reader.ReadInt64() == stream.Length &&
                reader.ReadInt32() == 8 && reader.ReadByte() <= 1 && reader.ReadByte() == (peace ? 1 : 0) &&
                reader.ReadByte() <= 1 && reader.ReadInt32() == 0 && reader.ReadInt32() == 10 &&
                reader.ReadInt32() == 35 && reader.ReadInt32() == 29659,
                "Save a new manual copy with the supported DSP build before upgrading.");
            return reader.ReadInt64();
        }

        internal void RequireOriginal()
        {
            CheckCompanion();
            Require(SaveMetadataStore.HashFile(Path) == MainHash &&
                (Vanilla != null || SaveMetadataStore.HashFile(SaveMetadataStore.SidecarPath(Path)) == SideHash),
                "Source changed after analysis. Load the original again.");
        }

        internal ScanSection Read()
        {
            CheckCompanion();
            using var input = File.OpenRead(Path);
            using var meta = OpenMetadata();
            Require(meta == null || Digest(meta) == SideHash, "Source sidecar changed. Analyze again.");
            CheckHeader(input, World.Input.IsPeaceMode);
            Require(End < input.Length && Digest(input) == MainHash, "Source slot changed. Analyze again.");
            input.Position = Start;
            return ScanSection.Parse(input, End, ScanSection.Ids(World));
        }
    }

    internal static partial class MigrationFiles
    {
        internal const string CheckPrefix = "TW-Check-";
        internal const string FinalPrefix = "TW-Upgraded-";
        internal const string Receipt = ".twcheck";
        // A domain reload must not be mistaken for an independent process.
        private static readonly string SessionId = ProcessStamp();

        private static string ProcessStamp()
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            string identity = process.Id + "/" + process.StartTime.ToUniversalTime().Ticks;
            return SnapshotJson.ToHex(SaveFileHash.Compute(Encoding.UTF8.GetBytes(identity))).Substring(0, 32);
        }

        private static void Transfer(Stream source, Stream destination, long length, bool verify)
        {
            var a = new byte[81920];
            var b = verify ? new byte[a.Length] : null;
            while (length > 0)
            {
                int size = (int)Math.Min(length, a.Length);
                Read(source, a, size);
                if (verify)
                {
                    Read(destination, b, size);
                    Require(a.AsSpan(0, size).SequenceEqual(b.AsSpan(0, size)), "Protected save bytes changed.");
                }
                else destination.Write(a, 0, size);
                length -= size;
            }
        }

        private static void Read(Stream input, byte[] bytes, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = input.Read(bytes, offset, count - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
        }

        // The only extra write for a vanilla import is its verified GameDesc marker.
        // Do not reserialize combat, production, accounts or factory records.
        internal static void Splice(Stream source, Stream output, long start, long end, byte[] scan, bool verify, VanillaHeader vanilla = null)
        {
            Require(start > 53 && end > start && end < source.Length, "Unusable runtime interval.");
            long total = checked(source.Length - (end - start) + scan.Length);
            source.Position = output.Position = 0;
            Transfer(source, output, 6, verify);
            using (var size = new MemoryStream(BitConverter.GetBytes(total)))
                Transfer(size, output, 8, verify);
            source.Position = 14;
            if (vanilla != null)
            {
                long offset = vanilla.AlgorithmOffset;
                Require(offset > 53 && offset + 4 < start, "Invalid native descriptor offset.");
                Transfer(source, output, offset - 14, verify);
                using var reader = new BinaryReader(source, Encoding.UTF8, true);
                Require(reader.ReadInt32() == UniverseGen.algoVersion, "Vanilla marker changed.");
                using var marker = new MemoryStream(BitConverter.GetBytes(P2Contract.CustomGalaxyAlgorithm));
                Transfer(marker, output, 4, verify);
            }
            Transfer(source, output, start - source.Position, verify);
            using (var replacement = new MemoryStream(scan, false))
                Transfer(replacement, output, scan.Length, verify);
            source.Position = end;
            Transfer(source, output, source.Length - end, verify);
            Require(output.Position == total && output.Length == total, "Unexpected result size.");
        }

        internal static string Create(SourcePair source, MigrationPlan plan, P2Contract target, byte[] scans, string folder,
            string label = null, GalaxySurvey survey = null)
        {
            RequireSeparate(folder, Path.GetDirectoryName(source.Path));
            Directory.CreateDirectory(folder);
            CheckDirectory(folder);
            Require(plan.Source.ContractSha256 == source.World.ContractSha256 &&
                plan.Source.InputFingerprint == source.World.InputFingerprint, "Plan belongs to another source.");
            Require(plan.ImportingVanilla == (source.Vanilla != null), "Source type mismatch.");
            plan.Verify(target);
            string name = CheckPrefix + Guid.NewGuid().ToString("N");
            string candidate = Path.Combine(folder, name + Extension);
            string stage = candidate + Stage;
            string meta = SaveMetadataStore.SidecarPath(stage);
            using var input = File.OpenRead(source.Path);
            using var side = source.OpenMetadata();
            using var heldCompanion = UpgradeCompanion.Open(source.Path);
            byte[] companion = UpgradeCompanion.Read(heldCompanion);
            Require(UpgradeCompanion.Hash(companion) == source.CompanionHash, "The mod companion changed.");
            Require(SourcePair.Digest(input) == source.MainHash && (side == null || SourcePair.Digest(side) == source.SideHash),
                "Source changed after analysis. Load the original again.");
            long tick = SourcePair.CheckHeader(input, source.World.Input.IsPeaceMode);
            var description = label == null ? null : UpgradeDescription.Create(source, plan, target, tick, label, survey);
            ScanSection.Parse(scans, ScanSection.Ids(target)).VerifyReplacement(input, source, plan, target);
            Require(!File.Exists(stage) && !File.Exists(meta) && !File.Exists(candidate) &&
                !File.Exists(SaveMetadataStore.SidecarPath(candidate)) && !File.Exists(candidate + Receipt) &&
                !File.Exists(Path.ChangeExtension(candidate, ".moddsv")), "Destination exists.");
            var tx = SaveTransaction.Begin(stage, true);
            Require(tx.Prepared && !tx.HadMain && !tx.HadSidecar, "Cannot prepare a new slot.");
            tx.HasScaledFactory = source.Scaled;
            bool created = false, receipt = false, moved = false, published = false;
            try
            {
                using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    created = true;
                    Splice(input, output, source.Start, source.End, scans, false, source.Vanilla);
                    output.Flush(true);
                }
                using (var check = File.OpenRead(stage))
                {
                    Require(SourcePair.CheckHeader(check, target.Input.IsPeaceMode) == tick, "Saved tick changed.");
                    Splice(input, check, source.Start, source.End, scans, true, source.Vanilla);
                }
                if (source.Vanilla != null) VanillaHeader.RequireClean(source.Path);
                Require(tx.Commit(target, TitanWorldsPlugin.PluginVersion, out _), "Sidecar transaction failed.");
                string digest = SaveMetadataStore.HashFile(stage);
                var loaded = SaveMetadataStore.Load(stage, digest);
                Require(loaded.Error == null && loaded.Contract?.ContractSha256 == target.ContractSha256 &&
                    loaded.LegacyBuildPlane != source.Scaled, "Cannot reopen the new pair.");
                string publicHash = SaveMetadataStore.HashFile(meta);
                SealMetadata(meta, companion);
                source.CheckCompanion();
                using (var marker = new FileStream(candidate + Receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    receipt = true;
                    using var buffer = new MemoryStream();
                    using var writer = new BinaryWriter(buffer);
                    if (description != null) writer.Write(source.CompanionHash == null ? NamedReceipt : NamedCompanionReceipt);
                    else if (source.CompanionHash != null) writer.Write(CompanionReceipt);
                    writer.Write(name.Substring(CheckPrefix.Length));
                    writer.Write(SessionId);
                    writer.Write(digest);
                    writer.Write(SaveMetadataStore.HashFile(meta));
                    writer.Write(target.ContractSha256);
                    writer.Write(source.ProgressHash);
                    writer.Write(publicHash);
                    writer.Write(source.Start);
                    writer.Write(source.Start + scans.Length);
                    if (source.CompanionHash != null) writer.Write(source.CompanionHash);
                    description?.Write(writer);
                    writer.Flush();
                    byte[] record = buffer.ToArray();
                    marker.Write(record, 0, record.Length);
                    if (description != null)
                    {
                        byte[] checksum = SaveFileHash.Compute(record);
                        marker.Write(checksum, 0, checksum.Length);
                    }
                    marker.Flush(true);
                }
                var verified = ReadJob(candidate);
                Require(verified.Main == digest && verified.PublicSide == publicHash && verified.Contract == target.ContractSha256 &&
                    verified.CompanionHash == source.CompanionHash && verified.Details?.Label == description?.Label &&
                    verified.Side == SaveMetadataStore.HashFile(meta), "Verification record mismatch.");
                verified.Details?.Verify(target, tick);
                // Both files remain outside the game save tree until an independent
                // import and a separate player confirmation.
                if (source.Vanilla != null) VanillaHeader.RequireClean(source.Path);
                File.Move(meta, SaveMetadataStore.SidecarPath(candidate));
                moved = true;
                File.Move(stage, candidate);
                published = true;
                return name;
            }
            finally
            {
                if (!published && created)
                {
                    if (receipt) File.Delete(candidate + Receipt);
                    File.Delete(moved ? SaveMetadataStore.SidecarPath(candidate) : meta);
                    File.Delete(stage);
                }
            }
        }

    }
}
