using System;
using System.IO;
using System.Text;
using TitanWorlds.Diagnostics;
using TitanWorlds.Persistence;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // An isolated import never executes other mods. Carry through only an
    // empty DSPModSave directory or the audited UXAssist v2 record.
    // Neither section refers to a star, planet or factory. Preserve every byte.
    internal static class UpgradeCompanion
    {
        private const string Plugin = "org.soardev.uxassist";
        internal const int EmptyLength = 3 + 4 + 5 * 8 + 4;
        private const int Header = 3 + 4 + 5 * 8 + 4 + 1 + 20 + 2 * 8;
        private const int Minimum = Header + 2 + 6 * 4 + 2 * 4;
        internal const int Maximum = Minimum + 100 * 16;
        private const string Unsupported = "Unverified mod companion. Expected an empty DSPModSave file or one UXAssist v2 record.";

        internal static string PathFor(string main) => Path.ChangeExtension(main, ".moddsv");

        internal static FileStream Open(string main)
        {
            string path = PathFor(main);
            FileStream stream;
            try { stream = File.OpenRead(path); }
            catch (FileNotFoundException) { return null; }
            try
            {
                Require(!main.EndsWith(MigrationFiles.Extension, StringComparison.OrdinalIgnoreCase) &&
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, Unsupported);
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        internal static string Hash(byte[] bytes) =>
            bytes == null ? null : SnapshotJson.ToHex(SaveFileHash.Compute(bytes));

        internal static byte[] Read(Stream stream)
        {
            if (stream == null) return null;
            Require(stream.Length == EmptyLength || stream.Length >= Minimum && stream.Length <= Maximum, Unsupported);
            stream.Position = 0;
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            var bytes = reader.ReadBytes((int)stream.Length);
            Require(bytes.Length == stream.Length, Unsupported);
            Validate(bytes);
            return bytes;
        }

        internal static void Validate(byte[] bytes)
        {
            Require(bytes != null && (bytes.Length == EmptyLength || bytes.Length >= Minimum && bytes.Length <= Maximum), Unsupported);
            using var input = new MemoryStream(bytes, false);
            using var r = new BinaryReader(input);
            Require(r.ReadByte() == 'M' && r.ReadByte() == 'O' && r.ReadByte() == 'D' && r.ReadInt32() == 1, Unsupported);
            for (int i = 0; i < 5; i++) Require(r.ReadInt64() == 0, Unsupported);
            int records = r.ReadInt32();
            if (records == 0 && input.Position == input.Length) return;
            Require(records == 1 && bytes.Length >= Minimum && r.ReadByte() == Plugin.Length &&
                Encoding.ASCII.GetString(r.ReadBytes(Plugin.Length)) == Plugin &&
                r.ReadInt64() == Header && r.ReadInt64() == bytes.Length && r.ReadUInt16() == 2, Unsupported);
            for (int i = 0; i < 6; i++) Require(r.ReadInt32() >= 0, Unsupported);
            int count = r.ReadInt32(), head = r.ReadInt32();
            Require(count >= 0 && count <= 100 && head >= 0 && head < 100 &&
                bytes.Length == Minimum + count * 16, Unsupported);
            for (int i = 0; i < count; i++)
            {
                try { DateTime.FromBinary(r.ReadInt64()); }
                catch (ArgumentException) { throw new InvalidDataException(Unsupported); }
                r.ReadInt32();
                float elapsed = r.ReadSingle();
                Require(elapsed >= 0 && !float.IsInfinity(elapsed), Unsupported);
            }
            Require(input.Position == input.Length, Unsupported);
        }
    }
}
