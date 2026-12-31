using System;
using System.IO;
using System.Linq;
using System.Text;
using TitanWorlds.Models;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // Display metadata for a private job. The original slot is never used as
    // an input path. The optional label only appears inside a generated name.
    internal sealed class UpgradeDescription
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal const int LabelLength = 16;
        internal string Original, Label;
        internal long Tick;
        internal int[] Changed;
        internal int BodiesBefore, BodiesAfter, MoonsBefore, MoonsAfter;
        internal int Known = -1;
        internal readonly int[] MineralBodies = new int[15];

        internal static string CheckLabel(string value)
        {
            string label = (value ?? "").Trim();
            Require(label.Length <= LabelLength && label.All(c => char.IsLetterOrDigit(c) ||
                c == '-' || c == '_' || c == ' '), "Invalid copy label.");
            return label;
        }

        internal string Output(string jobName)
        {
            string normal = MigrationFiles.Destination(jobName);
            return string.IsNullOrEmpty(Label) ? normal :
                MigrationFiles.FinalPrefix + CheckLabel(Label) + "-" + normal.Substring(normal.Length - 15);
        }

        internal static UpgradeDescription Create(SourcePair source, MigrationPlan plan, P2Contract target, long tick,
            string label, GalaxySurvey survey)
        {
            var d = new UpgradeDescription
            {
                Original = Path.GetFileNameWithoutExtension(source.Path), Label = CheckLabel(label),
                Changed = plan.Changes.Keys.ToArray(), Tick = tick
            };
            foreach (int id in d.Changed)
            {
                var old = source.World.Stars[id - 1].Bodies;
                var next = target.Stars[id - 1].Bodies;
                d.BodiesBefore += old.Length;
                d.BodiesAfter += next.Length;
                d.MoonsBefore += old.Count(b => b.IsMoon);
                d.MoonsAfter += next.Count(b => b.IsMoon);
            }
            if (survey != null && survey.Layout == source.World.ContractSha256 && survey.Tick == tick)
            {
                d.Known = 0;
                foreach (int id in d.Changed)
                {
                    if (!survey.ById.TryGetValue(id, out var host)) { d.Known = -1; Array.Clear(d.MineralBodies, 0, 15); break; }
                    d.Known += host.Known;
                    for (int type = 1; type <= 14; type++) d.MineralBodies[type] += host.Occurrences[type];
                }
            }
            d.Validate();
            return d;
        }

        private void Validate()
        {
            Require(!string.IsNullOrEmpty(Original) && Original.Length <= 255 && !Original.Any(char.IsControl) &&
                Original.IndexOfAny(new[] { '/', '\\' }) < 0 && Label == CheckLabel(Label) && Tick >= 0, "Invalid copy description.");
            Require(Changed.Length < NewGameSettings.CeilingStarCount, "Invalid result count.");
            int previous = 1;
            foreach (int id in Changed)
            {
                Require(id > previous && id <= NewGameSettings.CeilingStarCount, "Invalid result system.");
                previous = id;
            }
            bool Counts(int bodies, int moons) => bodies >= Changed.Length && bodies <= Changed.Length * 32 &&
                moons >= 0 && moons <= bodies - Changed.Length;
            Require(Counts(BodiesBefore, MoonsBefore) && Counts(BodiesAfter, MoonsAfter) &&
                Known >= -1 && Known <= BodiesBefore && MineralBodies.All(n => n >= 0 && n <= Math.Max(Known, 0)),
                "Invalid result totals.");
        }

        internal void Verify(P2Contract world, long tick)
        {
            Validate();
            Require(Tick == tick && world.Upgrades != null &&
                (Changed.Length > 0 || world.IsVanillaOverlay && world.Upgrades.Hosts.Count == 0) &&
                Changed.All(id => id <= world.Stars.Length && world.Upgrades.Hosts.ContainsKey(id)) &&
                Changed.Sum(id => world.Stars[id - 1].Bodies.Length) == BodiesAfter &&
                Changed.Sum(id => world.Stars[id - 1].Bodies.Count(b => b.IsMoon)) == MoonsAfter,
                "Verification result does not match this job.");
        }

        internal void Write(BinaryWriter writer)
        {
            Validate();
            void Text(string text)
            {
                byte[] bytes = Utf8.GetBytes(text);
                writer.Write((ushort)bytes.Length);
                writer.Write(bytes);
            }
            Text(Original);
            Text(Label);
            writer.Write(Tick);
            // Zero was invalid in the original receipt. Preserve that rejection.
            writer.Write(Changed.Length == 0 ? ushort.MaxValue : (ushort)Changed.Length);
            foreach (var id in Changed) writer.Write((ushort)id);
            writer.Write(BodiesBefore);
            writer.Write(BodiesAfter);
            writer.Write(MoonsBefore);
            writer.Write(MoonsAfter);
            writer.Write(Known);
            for (int i = 1; i <= 14; i++) writer.Write(MineralBodies[i]);
        }

        internal static UpgradeDescription Read(BinaryReader reader)
        {
            string Text(int maximum)
            {
                int length = reader.ReadUInt16();
                Require(length <= maximum, "Invalid job text length.");
                var bytes = reader.ReadBytes(length);
                Require(bytes.Length == length, "Incomplete copy description.");
                return Utf8.GetString(bytes);
            }
            var d = new UpgradeDescription { Original = Text(1020), Label = Text(LabelLength * 4), Tick = reader.ReadInt64() };
            int count = reader.ReadUInt16();
            if (count == ushort.MaxValue) count = 0;
            else Require(count > 0 && count < NewGameSettings.CeilingStarCount, "Invalid result count.");
            d.Changed = new int[count];
            for (int i = 0; i < count; i++) d.Changed[i] = reader.ReadUInt16();
            d.BodiesBefore = reader.ReadInt32();
            d.BodiesAfter = reader.ReadInt32();
            d.MoonsBefore = reader.ReadInt32();
            d.MoonsAfter = reader.ReadInt32();
            d.Known = reader.ReadInt32();
            for (int i = 1; i <= 14; i++) d.MineralBodies[i] = reader.ReadInt32();
            d.Validate();
            return d;
        }
    }
}
