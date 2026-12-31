using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TitanWorlds.Models;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // DSP 29659 / GalaxyData.ExportRuntimeData revision 1. The range comes
    // exclusively from observing native ImportRuntimeData on this exact file.
    // Never search for a byte signature or infer offsets from another slot.
    internal sealed class ScanSection
    {
        internal readonly Dictionary<int, byte[]> Scans = new Dictionary<int, byte[]>();
        internal readonly HashSet<int> Vegetation = new HashSet<int>();
        internal const int MaximumBytes = 256 * 1024 * 1024;
        private const int ScanHeader = 60; // revision, 13 floats, group count
        private const int GroupBytes = 32; // VeinGroup.Export v0, excluding sentinel index 0

        internal static IEnumerable<int> Ids(P2Contract contract) =>
            contract.Stars.SelectMany(star => star.Bodies.Select(b => (star.Index + 1) * 100 + b.Index + 1));

        internal static ScanSection Parse(byte[] raw, IEnumerable<int> expectedIds)
        {
            using var input = new MemoryStream(raw, false);
            return Parse(input, input.Length, expectedIds);
        }

        internal static ScanSection Parse(Stream input, long end, IEnumerable<int> expectedIds)
        {
            var result = new ScanSection();
            ReadSection(input, end, expectedIds, result.Scans.Add, result.Vegetation.Add);
            return result;
        }

        private static void ReadSection(Stream input, long end, IEnumerable<int> expectedIds,
            Action<int, byte[]> scan, Func<int, bool> vegetation)
        {
            Require(end > input.Position && end <= input.Length && end - input.Position <= MaximumBytes,
                "Invalid galaxy scan section length.");
            int[] ids = expectedIds.ToArray();
            var known = new HashSet<int>(ids);
            Require(ids.Length == known.Count && ids.Length > 0, "Invalid source galaxy IDs.");
            // Reserve both sentinels and the fixed vegetation table. A corrupt
            // record must never consume bytes from the next native section.
            long scanEnd = end - 8L * ids.Length - 8;
            Require(input.Position + 4 <= scanEnd, "Incomplete scan section.");
            using var reader = new BinaryReader(input, Encoding.UTF8, true);
            Require(reader.ReadInt32() == 1, "Unknown galaxy scan revision.");
            int last = 0;
            while (input.Position < scanEnd)
            {
                Require(scanEnd - input.Position >= 4 + ScanHeader, "Incomplete scan record.");
                int id = reader.ReadInt32();
                Require(known.Contains(id) && id > last, "Unknown or duplicate scan ID.");
                last = id;
                long start = input.Position;
                Require(reader.ReadInt32() == 0, "Unknown scan record revision.");
                for (int i = 0; i < 13; i++) Finite(reader.ReadSingle());
                int count = reader.ReadInt32();
                Require(count >= 1 && count <= 65536 && (long)(count - 1) * GroupBytes <= scanEnd - input.Position,
                    "Invalid vein group count.");
                input.Position = start;
                int size = ScanHeader + (count - 1) * GroupBytes;
                byte[] bytes = reader.ReadBytes(size);
                Require(bytes.Length == size, "Incomplete scan record.");
                for (int i = 1; i < count; i++)
                    Require(BitConverter.ToInt32(bytes, ScanHeader + (i - 1) * GroupBytes) == 0, "Unknown vein record revision.");
                scan(id, bytes);
            }
            Require(reader.ReadInt32() == -1, "Missing scan terminator.");
            foreach (int id in ids)
            {
                Require(reader.ReadInt32() == id, "Incomplete or mismatched vegetation table.");
                int active = reader.ReadInt32();
                Require(active == 0 || active == 1, "Unknown vegetation state.");
                if (active != 0) Require(vegetation(id), "Vegetation progress changed.");
            }
            Require(reader.ReadInt32() == -1 && input.Position == end, "Unexpected scan section boundary.");
        }

        // Re-read the locked original one record at a time. A v11 source may have
        // earlier upgrades, so only the current plan can authorize replacement.
        internal void VerifyReplacement(Stream input, SourcePair source, MigrationPlan plan, P2Contract target)
        {
            var changed = new HashSet<int>(plan.Changes.Keys);
            var remaining = new HashSet<int>(Scans.Keys);
            foreach (int id in Ids(target))
                if (changed.Contains(id / 100)) Require(remaining.Remove(id), "A rebuilt planet is missing its scan.");
            var active = new HashSet<int>();
            input.Position = source.Start;
            ReadSection(input, source.End, Ids(source.World), (id, bytes) =>
            {
                if (!changed.Contains(id / 100))
                    Require(remaining.Remove(id) && bytes.AsSpan().SequenceEqual(Scans[id]),
                        "An unselected scan changed.");
            }, active.Add);
            Require(remaining.Count == 0, "Unexpected scan or vegetation progress.");
            if (active.Count == source.World.TotalBodies)
                Require(Vegetation.SetEquals(Ids(target)), "Vegetation progress changed.");
            else
                Require(!active.Any(id => changed.Contains(id / 100)) && active.SetEquals(Vegetation),
                    "Vegetation progress changed.");
        }

        internal static void Finite(float number) =>
            Require(!float.IsNaN(number) && !float.IsInfinity(number), "Invalid scan value.");

        internal byte[] Encode(int[] ids)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
            writer.Write(1);
            int count = 0;
            foreach (int id in ids)
            {
                if (!Scans.TryGetValue(id, out var bytes)) continue;
                Require(stream.Position + bytes.Length + 4 + 8L * ids.Length + 8 <= MaximumBytes, "Target scan budget exceeded.");
                writer.Write(id);
                writer.Write(bytes);
                count++;
            }
            Require(count == Scans.Count && !Vegetation.Except(ids).Any(), "Orphaned planet data.");
            writer.Write(-1);
            foreach (int id in ids)
            {
                writer.Write(id);
                writer.Write(Vegetation.Contains(id) ? 1 : 0);
            }
            writer.Write(-1);
            writer.Flush();
            byte[] payload = stream.ToArray();
            Parse(payload, ids);
            return payload;
        }

        internal void RemoveChanged(ISet<int> hosts)
        {
            Require(!Vegetation.Any(id => hosts.Contains(id / 100)), "A selected host has vegetation progress.");
            foreach (int key in Scans.Keys.Where(id => hosts.Contains(id / 100)).ToArray()) Scans.Remove(key);
        }

        internal void BeginRebuild(P2Contract source, P2Contract target, ISet<int> hosts)
        {
            // The all-active flag is a galaxy-wide default in 29659. Rebuild
            // its table over the target IDs, including added and removed moons.
            bool all = Vegetation.Count == source.TotalBodies && Vegetation.SetEquals(Ids(source));
            if (all) Vegetation.Clear();
            RemoveChanged(hosts);
            if (all) Vegetation.UnionWith(Ids(target));
        }
    }
}
