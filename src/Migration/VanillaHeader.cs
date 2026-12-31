using System;
using System.IO;
using System.Text;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // DSP 29659, VFSAVE 8. Walk the native records to the one GameDesc field
    // we may replace. Never search for a number that might also occur in a name,
    // screenshot, seed or account record.
    internal sealed class VanillaHeader
    {
        internal readonly long AlgorithmOffset, Tick;
        internal readonly int Seed, Count;
        internal readonly bool Peace;

        internal VanillaHeader(Stream stream)
        {
            stream.Position = 19;
            int mode = stream.ReadByte();
            Require(mode == 0 || mode == 1, "Invalid vanilla mode.");
            Peace = mode == 1;
            Tick = SourcePair.CheckHeader(stream, Peace);
            using var r = new BinaryReader(stream, Encoding.UTF8, true);
            r.ReadInt64(); // save time
            int image = r.ReadInt32();
            Require(image >= 0 && image <= stream.Length - stream.Position, "Invalid save preview.");
            stream.Position += image;
            SkipAccount(r);
            r.ReadUInt64();
            Require(r.ReadInt32() == 13 && r.ReadInt32() == 23, "Unsupported GameData version.");
            SkipAccount(r);
            SkipText(r); // game name
            Require(r.ReadInt32() == 11, "Unsupported GameDesc version.");
            r.ReadInt64();
            for (int i = 0; i < 4; i++) r.ReadInt32();
            AlgorithmOffset = stream.Position;
            Require(r.ReadInt32() == UniverseGen.algoVersion,
                "Not a vanilla save. Restore the matching .twmeta for an expanded save.");
            Seed = r.ReadInt32();
            Count = r.ReadInt32();
            Require(Count >= NewGameSettings.MinStarCount && Count <= 80, "Unsupported vanilla star count.");
            r.ReadInt32(); r.ReadInt32(); r.ReadSingle();
            int themes = r.ReadInt32();
            Require(themes > 0 && themes <= 4096, "Invalid vanilla theme count.");
            stream.Position += themes * 4;
            Require(r.ReadByte() <= 1 && r.ReadByte() == mode && r.ReadByte() <= 1,
                "Inconsistent vanilla descriptor flags.");
        }

        private static void SkipAccount(BinaryReader r)
        {
            Require(r.ReadInt32() == 0, "Unsupported account record.");
            r.ReadInt32(); r.ReadUInt64();
            SkipText(r);
        }

        private static void SkipText(BinaryReader r)
        {
            int length = 0;
            for (int shift = 0; shift <= 14; shift += 7)
            {
                int octet = r.ReadByte();
                length |= (octet & 127) << shift;
                if ((octet & 128) != 0) continue;
                Require(length <= 65536 && length <= r.BaseStream.Length - r.BaseStream.Position, "Invalid save text.");
                r.BaseStream.Position += length;
                return;
            }
            throw new InvalidDataException("Invalid save text length.");
        }

        internal void Verify(GameDesc descriptor, Stream input)
        {
            Require(descriptor.galaxyAlgo == UniverseGen.algoVersion && descriptor.galaxySeed == Seed &&
                descriptor.starCount == Count && descriptor.isPeaceMode == Peace, "Vanilla descriptor mismatch.");
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            descriptor.Export(writer);
            writer.Flush();
            input.Position = AlgorithmOffset - 28;
            using var r = new BinaryReader(input, Encoding.UTF8, true);
            Require(r.ReadBytes((int)bytes.Length).AsSpan().SequenceEqual(bytes.ToArray()) && r.ReadInt64() == Tick,
                "The imported vanilla descriptor differs from the save.");
        }

        internal static void RequireClean(string file)
        {
            // Absence is explicit: access errors must not be interpreted as missing metadata.
            foreach (string path in new[] { SaveMetadataStore.SidecarPath(file), UpgradeCompanion.PathFor(file) })
            {
                try { File.GetAttributes(path); }
                catch (FileNotFoundException) { continue; }
                throw new InvalidDataException("Vanilla import requires a clean manual save without mod files.");
            }
        }
    }
}
