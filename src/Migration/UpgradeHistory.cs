using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Configuration;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    internal static partial class MigrationFiles
    {
        private const string HistorySuffix = ".twresult";

        // An informational, bounded listing. No history record participates in
        // recovery, permits a load, or points to a filesystem location.
        private static void RecordHistory(string file, Job job)
        {
            if (job.Details == null) return;
            try
            {
                string directory = Path.Combine(Path.GetDirectoryName(file), "History");
                Directory.CreateDirectory(directory);
                CheckDirectory(directory);
                string path = Path.Combine(directory, job.Name + HistorySuffix);
                if (File.Exists(path)) return;
                // Do not retain a duplicate of the private verification receipt.
                // History carries no pairing fields and cannot be used as a job.
                using var output = new MemoryStream();
                using var writer = new BinaryWriter(output);
                writer.Write(0x31524854); // THR1
                writer.Write(job.Name.Substring(CheckPrefix.Length));
                job.Details.Write(writer);
                writer.Flush();
                writer.Write(SaveFileHash.Compute(output.ToArray()));
                writer.Flush();
                byte[] bytes = output.ToArray();
                ProfileFileWrite.WithTemporary(path, bytes, temp =>
                {
                    Require(SaveMetadataStore.HashFile(temp) == SnapshotJson.ToHex(SaveFileHash.Compute(bytes)),
                        "Invalid history record.");
                    File.Move(temp, path);
                });
            }
            catch (Exception e) when (HistoryUnavailable(e))
            { TitanWorldsPlugin.SafeLogWarning("TW_UPGRADE_HISTORY_UNAVAILABLE"); }
        }

        private static bool HistoryUnavailable(Exception e) =>
            e is IOException || e is UnauthorizedAccessException || e is InvalidDataException ||
            e is ArgumentException || e is FormatException || e is OverflowException;

        private static void ReadHistory(string folder, List<Job> history)
        {
            try
            {
                string directory = Path.Combine(folder, "History");
                if (!Directory.Exists(directory)) return;
                CheckDirectory(directory);
                foreach (var f in new DirectoryInfo(directory).EnumerateFiles(CheckPrefix + "*" + HistorySuffix)
                    .OrderByDescending(item => item.LastWriteTimeUtc).Take(20))
                {
                    try
                    {
                        string name = Path.GetFileNameWithoutExtension(f.Name);
                        if (!Reserved(name) || (f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        using var stream = File.OpenRead(f.FullName);
                        if (stream.Length <= 32 || stream.Length >= 4096) continue;
                        using var raw = new BinaryReader(stream);
                        byte[] content = raw.ReadBytes((int)stream.Length - 32);
                        if (!SaveFileHash.Compute(content).SequenceEqual(raw.ReadBytes(32))) continue;
                        using var reader = new BinaryReader(new MemoryStream(content, false));
                        if (reader.ReadInt32() != 0x31524854 || ReadHex(reader, 32) != name.Substring(CheckPrefix.Length)) continue;
                        var info = UpgradeDescription.Read(reader);
                        if (reader.BaseStream.Position == content.Length)
                            history.Add(new Job { Name = name, Details = info, Tick = info.Tick });
                    }
                    catch (Exception e) when (HistoryUnavailable(e)) { }
                }
            }
            catch (Exception e) when (HistoryUnavailable(e)) { }
        }
    }
}
