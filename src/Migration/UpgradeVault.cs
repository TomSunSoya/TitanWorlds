using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TitanWorlds.Diagnostics;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    internal static partial class MigrationFiles
    {
        internal const string Extension = ".twcopy";
        internal const string Stage = ".twbuilding";

        // A private record is not an ordinary .twmeta. Losing a job record or
        // renaming both files cannot make the normal loader accept a candidate.
        private const string Envelope = "TW-CHECK-1\n";

        internal static void SealMetadata(string path)
        {
            byte[] verified = File.ReadAllBytes(path);
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            byte[] header = Encoding.ASCII.GetBytes(Envelope);
            file.Write(header, 0, header.Length);
            file.Write(verified, 0, verified.Length);
            file.Flush(true);
        }

        internal static byte[] Payload(string path)
        {
            byte[] sealedBytes = File.ReadAllBytes(SaveMetadataStore.SidecarPath(path));
            Require(sealedBytes.Length > Envelope.Length &&
                Encoding.ASCII.GetString(sealedBytes, 0, Envelope.Length) == Envelope, "Invalid private metadata.");
            var raw = new byte[sealedBytes.Length - Envelope.Length];
            Buffer.BlockCopy(sealedBytes, Envelope.Length, raw, 0, raw.Length);
            return raw;
        }

        internal static SidecarLoadResult LoadPair(string path, string mainHash)
        {
            if (!path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return SaveMetadataStore.Load(path, mainHash);
            var job = ReadJob(path);
            using var hold = File.OpenRead(SaveMetadataStore.SidecarPath(path));
            Require(job.Main == mainHash && SourcePair.Digest(hold) == job.Side, "Verification record mismatch.");
            var loaded = SaveMetadataStore.Parse(new UTF8Encoding(false, true).GetString(Payload(path)), mainHash, new FileInfo(path).Length);
            Require(loaded.Error == null && loaded.Contract?.Upgrades != null &&
                loaded.Contract.ContractSha256 == job.Contract, "Invalid private save pair.");
            return loaded;
        }

        internal static bool Reserved(string name) =>
            name != null && name.StartsWith(CheckPrefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name.Substring(CheckPrefix.Length), "N", out _);

        // Old development copies must remain blocked even if their receipt
        // vanished or a differently cased path was selected in Windows.
        internal static bool Pending(string path) => !string.IsNullOrEmpty(path) &&
            (Reserved(Path.GetFileNameWithoutExtension(path)) ||
             path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ||
             File.Exists(path + Receipt));

        internal static string JobPath(string folder, string name)
        {
            Require(Reserved(name), "Invalid upgrade job.");
            return Path.Combine(folder, name + Extension);
        }

        internal static string Destination(string name)
        {
            Require(Reserved(name), "Invalid upgrade job.");
            return FinalPrefix + name.Substring(CheckPrefix.Length);
        }

        internal static void RequireSeparate(string vault, string saves)
        {
            string Canonical(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string directory = Canonical(vault), normal = Canonical(saves);
            Require(!directory.StartsWith(normal, StringComparison.OrdinalIgnoreCase) &&
                !normal.StartsWith(directory, StringComparison.OrdinalIgnoreCase), "Upgrade storage must be outside the save folder.");
        }

        private static void CheckDirectory(string folder)
        {
            Require((File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0,
                "Upgrade storage cannot be a directory link.");
        }

        internal sealed class Job
        {
            internal string Name, Process, Main, Side, Contract, Progress, PublicSide;
            internal long Tick;
            internal long Start, End;
            internal bool FreshProcess => Process != SessionId;
        }

        internal sealed class Inventory
        {
            internal readonly List<Job> Jobs = new List<Job>();
            internal int Recovered, Quarantined, Completed;
        }

        private static string ReadHex(BinaryReader reader, int length)
        {
            // Receipts contain only fixed-length ASCII hex fields. Bound lengths
            // before decoding, including when a write stopped halfway.
            Require(reader.ReadByte() == length, "Invalid verification field.");
            byte[] bytes = reader.ReadBytes(length);
            Require(bytes.Length == length && bytes.All(b => Uri.IsHexDigit((char)b)), "Invalid verification field.");
            return Encoding.ASCII.GetString(bytes);
        }

        private static Job ReadJob(string file)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            Require(file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) && Reserved(name), "Not a private candidate.");
            using var input = File.OpenRead(file + Receipt);
            using var reader = new BinaryReader(input);
            Require(input.Length < 512 && ReadHex(reader, 32) == name.Substring(CheckPrefix.Length), "Mismatched job ID.");
            var job = new Job
            {
                Name = name, Process = ReadHex(reader, 32), Main = ReadHex(reader, 64), Side = ReadHex(reader, 64),
                Contract = ReadHex(reader, 64), Progress = ReadHex(reader, 64), PublicSide = ReadHex(reader, 64),
                Start = reader.ReadInt64(), End = reader.ReadInt64()
            };
            Require(input.Position == input.Length && job.Start > 53 && job.End > job.Start &&
                job.End - job.Start <= ScanSection.MaximumBytes, "Invalid verification record.");
            return job;
        }

        internal static Job Inspect(string file)
        {
            var job = ReadJob(file);
            using var main = File.OpenRead(file);
            using var meta = File.OpenRead(SaveMetadataStore.SidecarPath(file));
            Require(job.End < main.Length && SourcePair.Digest(main) == job.Main && SourcePair.Digest(meta) == job.Side,
                "The verification copy changed.");
            var result = LoadPair(file, job.Main);
            Require(result.Error == null && result.Contract?.Upgrades != null &&
                result.Contract.ContractSha256 == job.Contract, "Invalid verification contract.");
            job.Tick = SourcePair.CheckHeader(main, result.Contract.Input.IsPeaceMode);
            return job;
        }

        private static void CheckCompanions(string file, string final)
        {
            Require(!File.Exists(Path.ChangeExtension(file, ".moddsv")) &&
                !File.Exists(Path.ChangeExtension(final, ".moddsv")), "Unverified mod companion.");
        }

        // A matching public pair does not establish ownership of files left in
        // the vault. Validate every remaining file before deleting any of them.
        private static void RetryCleanup(string file, string final)
        {
            using var main = File.OpenRead(final);
            using var metadata = File.OpenRead(SaveMetadataStore.SidecarPath(final));
            var leftovers = new List<FileStream>();
            void Hold(string path, string hash)
            {
                FileStream stream;
                try { stream = File.OpenRead(path); }
                catch (FileNotFoundException) { return; } // Already removed on a previous pass.
                leftovers.Add(stream);
                Require(SourcePair.Digest(stream) == hash, "A private upgrade file was replaced.");
            }
            try
            {
                using (var receipt = File.OpenRead(file + Receipt))
                {
                    var job = ReadJob(file);
                    CheckCompanions(file, final);
                    Require(SourcePair.Digest(main) == job.Main && SourcePair.Digest(metadata) == job.PublicSide,
                        "Destination belongs to another save.");
                    Hold(file + Stage, job.Main);
                    Hold(SaveMetadataStore.SidecarPath(file + Stage), job.Side);
                    Hold(SaveMetadataStore.SidecarPath(file), job.Side);
                    Hold(file, job.Main);
                    CheckCompanions(file, final);
                    foreach (var stream in leftovers)
                    {
                        string path = stream.Name;
                        stream.Dispose();
                        File.Delete(path);
                    }
                }
                File.Delete(file + Receipt);
            }
            finally { foreach (var stream in leftovers) stream.Dispose(); }
        }

        // Inventory is per job. No untrusted path is ever read from a receipt.
        internal static Inventory Discover(string folder, string saves = null)
        {
            var result = new Inventory();
            if (!Directory.Exists(folder)) return result;
            if (saves != null) RequireSeparate(folder, saves);
            CheckDirectory(folder);
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in Directory.EnumerateFiles(folder, CheckPrefix + "*"))
            {
                string name = Path.GetFileName(entry);
                int marker = name.IndexOf(Extension, StringComparison.OrdinalIgnoreCase);
                if (marker > 0 && Reserved(name.Substring(0, marker))) names.Add(name.Substring(0, marker));
            }
            foreach (string name in names)
            {
                try
                {
                    string file = JobPath(folder, name);
                    if (saves != null)
                    {
                        string final = Path.Combine(saves, Destination(name) + ".dsv");
                        if (File.Exists(final))
                        {
                            RetryCleanup(file, final);
                            result.Completed++;
                            continue;
                        }
                    }
                    var job = ReadJob(file);
                    if (!File.Exists(file))
                    {
                        string stage = file + Stage;
                        string a = SaveMetadataStore.SidecarPath(stage), b = SaveMetadataStore.SidecarPath(file);
                        Require(File.Exists(a) != File.Exists(b), "Ambiguous staging metadata.");
                        string meta = File.Exists(a) ? a : b;
                        Require(SaveMetadataStore.HashFile(stage) == job.Main && SaveMetadataStore.HashFile(meta) == job.Side,
                            "Interrupted copy is incomplete.");
                        if (meta == a) File.Move(a, b);
                        File.Move(stage, file);
                        result.Recovered++;
                    }
                    // A menu listing reads only the bounded header. Inspect and
                    // StartReader verify the exact pair again before any import.
                    using (var stream = File.OpenRead(file))
                    {
                        Require(File.Exists(SaveMetadataStore.SidecarPath(file)) && job.End < stream.Length,
                            "Incomplete job.");
                        stream.Position = 19;
                        int peace = stream.ReadByte();
                        Require(peace == 0 || peace == 1, "Invalid save header.");
                        job.Tick = SourcePair.CheckHeader(stream, peace == 1);
                    }
                    result.Jobs.Add(job);
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
                    e is FormatException || e is ArgumentException || e is InvalidOperationException ||
                    e is Validation.TitanWorldsGenerationException || e is OverflowException)
                {
                    result.Quarantined++;
                }
            }
            return result;
        }

        internal static int Recover(string folder) => Discover(folder).Recovered;

        internal static string VerifyCold(SourcePair pair)
        {
            Job job = ReadJob(pair.Path);
            Require(job.FreshProcess, "Restart DSP to verify the new slot.");
            Require(pair.World.Upgrades != null && job.Main == pair.MainHash && job.Side == pair.SideHash &&
                job.Contract == pair.World.ContractSha256 && job.Progress == pair.ProgressHash &&
                job.Start == pair.Start && job.End == pair.End, "Verification did not reproduce saved progress.");
            pair.CheckCompanion();
            pair.Read();
            Require(SaveMetadataStore.HashFile(SaveMetadataStore.SidecarPath(pair.Path)) == job.Side, "Metadata changed.");
            return Destination(job.Name);
        }

        // Unique temporary files prevent a partial copy from poisoning the
        // deterministic retry path. Never overwrite a file we don't own.
        internal static void StageExact(Stream input, string path, string expected)
        {
            if (!File.Exists(path))
            {
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
                bool created = false;
                try
                {
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created = true;
                        input.Position = 0;
                        input.CopyTo(output);
                        output.Flush(true);
                    }
                    Require(SaveMetadataStore.HashFile(temp) == expected, "Staged bytes changed.");
                    File.Move(temp, path);
                    created = false;
                }
                finally { if (created) File.Delete(temp); }
            }
            else Require(SaveMetadataStore.HashFile(path) == expected, "The destination contains different data.");
        }

        internal static string PublishVerified(SourcePair pair, string folder)
        {
            RequireSeparate(Path.GetDirectoryName(pair.Path), folder);
            string side = SaveMetadataStore.SidecarPath(pair.Path);
            string name;
            // Hold the source handles from the final check through publication.
            // Copy into a same-volume hidden stage; moving across volumes is never required.
            using (var main = File.OpenRead(pair.Path))
            using (var metadata = File.OpenRead(side))
            using (var record = File.OpenRead(pair.Path + Receipt))
            {
                name = VerifyCold(pair);
                string destination = Path.Combine(folder, name + ".dsv");
                string finalMeta = SaveMetadataStore.SidecarPath(destination);
                string stage = destination + Stage;
                Require(!File.Exists(destination), "A save already occupies this slot.");
                CheckCompanions(pair.Path, destination);
                byte[] ready = Payload(pair.Path);
                string readyHash = SnapshotJson.ToHex(SaveFileHash.Compute(ready));
                Require(readyHash == ReadJob(pair.Path).PublicSide, "Invalid verified metadata.");
                StageExact(main, stage, pair.MainHash);
                using (var raw = new MemoryStream(ready, false)) StageExact(raw, finalMeta, readyHash);
                using var held = File.OpenRead(finalMeta);
                Require(SourcePair.Digest(held) == readyHash, "Staged sidecar changed.");
                using var sealedMain = new FileStream(stage, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                Require(SourcePair.Digest(sealedMain) == pair.MainHash, "Staged main file changed.");
                CheckCompanions(pair.Path, destination);
                File.Move(stage, destination);
                Require(SaveMetadataStore.HashFile(destination) == pair.MainHash, "Published main file changed.");
                // Keep the verified handles until each deletion. If an unexpected
                // stage exists, leave the complete set for inventory to inspect.
                try
                {
                    if (File.Exists(pair.Path + Stage) || File.Exists(SaveMetadataStore.SidecarPath(pair.Path + Stage)))
                        throw new IOException("Unexpected private stage.");
                    metadata.Dispose();
                    File.Delete(side);
                    main.Dispose();
                    File.Delete(pair.Path);
                    record.Dispose();
                    File.Delete(pair.Path + Receipt);
                }
                catch (IOException) { TitanWorldsPlugin.SafeLogWarning("TW_UPGRADE_CLEANUP_PENDING"); }
                catch (UnauthorizedAccessException) { TitanWorldsPlugin.SafeLogWarning("TW_UPGRADE_CLEANUP_PENDING"); }
            }
            return name;
        }
    }
}
