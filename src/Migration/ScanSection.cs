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
            Require(raw.Length <= MaximumBytes, "Galaxy scan section exceeds its budget.");
            int[] ids = expectedIds.ToArray();
            var known = new HashSet<int>(ids);
            Require(ids.Length == known.Count && ids.Length > 0, "Invalid source galaxy IDs.");
            using var input = new MemoryStream(raw, false);
            using var reader = new BinaryReader(input);
            Require(reader.ReadInt32() == 1, "Unknown galaxy scan revision.");
            var result = new ScanSection();
            int last = 0;
            while (true)
            {
                int id = reader.ReadInt32();
                if (id == -1) break;
                Require(known.Contains(id) && id > last, "Unknown or duplicate scan ID.");
                last = id;
                long start = input.Position;
                Require(reader.ReadInt32() == 0, "Unknown scan record revision.");
                for (int i = 0; i < 13; i++) Finite(reader.ReadSingle());
                int count = reader.ReadInt32();
                Require(count >= 1 && count <= 65536 && (long)(count - 1) * GroupBytes <= input.Length - input.Position,
                    "Invalid vein group count.");
                for (int i = 1; i < count; i++)
                {
                    Require(reader.ReadInt32() == 0, "Unknown vein record revision.");
                    input.Position += GroupBytes - 4;
                }
                input.Position = start;
                result.Scans.Add(id, reader.ReadBytes(ScanHeader + (count - 1) * GroupBytes));
            }
            foreach (int id in ids)
            {
                Require(reader.ReadInt32() == id, "Incomplete or mismatched vegetation table.");
                int active = reader.ReadInt32();
                Require(active == 0 || active == 1, "Unknown vegetation state.");
                if (active != 0) result.Vegetation.Add(id);
            }
            Require(reader.ReadInt32() == -1 && input.Position == input.Length, "Unexpected scan section boundary.");
            return result;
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
                Require(stream.Position + bytes.Length + 4 <= MaximumBytes, "Target scan budget exceeded.");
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
    }
}
