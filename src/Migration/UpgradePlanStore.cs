using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TitanWorlds.Compatibility;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // A named draft is local, detached and unplayable. It contains no paths,
    // native save records, preview authorization, or migration receipt.
    internal sealed class UpgradePlanStore
    {
        private const string Version = "titanworlds-upgrade-plan-1";
        private const int MaximumBytes = 8 * 1024 * 1024;
        private const string Extension = ".twplan";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string folder, identity, saveFolder;

        internal sealed class Draft
        {
            internal string Name, Note, Id, Identity, Stamp;
            internal DateTime SavedUtc;
            internal int Host, Key;
            internal Snapshot Data;
            internal bool Automatic => Id == "auto";
        }

        internal sealed class Inventory
        {
            internal readonly List<Draft> Items = new List<Draft>();
            internal int Invalid;
        }

        internal UpgradePlanStore(string directory, SourcePair source) :
            this(directory, Path.GetDirectoryName(source.Path), source.MainHash,
                source.Vanilla == null ? source.SideHash : MethodFingerprint.Sha256("native/" + source.World.ContractSha256),
                source.CompanionHash)
        { }

        internal UpgradePlanStore(string directory, string saves, string main, string side, string companion)
        {
            folder = Path.GetFullPath(directory);
            saveFolder = Path.GetFullPath(saves);
            MigrationFiles.RequireSeparate(folder, saveFolder);
            bool Digest(string s) => s?.Length == 64 && s.All(Uri.IsHexDigit);
            Require(Digest(main) && Digest(side) && (companion == null || Digest(companion)), "Invalid source identity.");
            identity = MethodFingerprint.Sha256(Version + "/" + main + "/" + side + "/" + (companion ?? "-"));
        }

        private void CheckFolder()
        {
            MigrationFiles.RequireSeparate(folder, saveFolder);
            for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
                if (dir.Exists) Require((dir.Attributes & FileAttributes.ReparsePoint) == 0, "Linked draft directory.");
        }

        private string FileName(string id)
        {
            Require(id == "auto" || Guid.TryParseExact(id, "N", out _), "Invalid draft id.");
            return Path.Combine(folder, identity + "-" + id + Extension);
        }

        private static void ValidateLabel(string name, string note)
        {
            Require(!string.IsNullOrWhiteSpace(name) && name.Length <= 36 && note != null && note.Length <= 120 &&
                !name.Any(char.IsControl) && !note.Any(char.IsControl), "Invalid draft name or note.");
        }

        private string Encode(UpgradeEditor editor, string id, string name, string note)
        {
            ValidateLabel(name, note);
            var data = editor.Plan.Capture();
            var doc = JsonValue.Object(null).Add("version", JsonValue.String(Version))
                .Add("source", JsonValue.String(identity)).Add("id", JsonValue.String(id))
                .Add("name", JsonValue.String(name)).Add("note", JsonValue.String(note))
                .Add("host", JsonValue.Number(editor.Host)).Add("key", JsonValue.Number(editor.Key))
                .Add("protectMarks", JsonValue.Bool(data.Marks))
                .Add("locks", JsonValue.Array(data.Locked.Select(n => JsonValue.Number(n)).ToList()))
                .Add("edits", JsonValue.Array(data.Edits.Select(e => e.ToJson()).ToList()));
            string text = doc.ToJson();
            return MethodFingerprint.Sha256(text) + "\n" + text;
        }

        private Draft ReadFile(string file, string id, MigrationPlan plan)
        {
            using var stream = File.OpenRead(file);
            Require(stream.Length > 65 && stream.Length <= MaximumBytes &&
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0, "Invalid draft file.");
            using var reader = new BinaryReader(stream, Utf8, true);
            byte[] bytes = reader.ReadBytes((int)stream.Length);
            Require(bytes.Length == stream.Length && bytes[64] == 10, "Truncated draft.");
            string stamp = Utf8.GetString(bytes, 0, 64);
            string text = Utf8.GetString(bytes, 65, bytes.Length - 65);
            Require(stamp == MethodFingerprint.Sha256(text), "Draft contents changed.");
            var doc = JsonValue.Parse(text, 16);
            PlanetaryLayout.RequireFields(doc, "upgrade.plan", "version", "source", "id", "name", "note",
                "host", "key", "protectMarks", "locks", "edits");
            Require(doc.Get("version").AsString() == Version && doc.Get("source").AsString() == identity &&
                doc.Get("id").AsString() == id, "Draft belongs to another snapshot.");
            var draft = new Draft
            {
                Id = id, Identity = identity, Stamp = stamp, SavedUtc = File.GetLastWriteTimeUtc(file),
                Name = doc.Get("name").AsString(), Note = doc.Get("note").AsString(),
                Host = doc.Get("host").AsInt(), Key = doc.Get("key").AsInt()
            };
            ValidateLabel(draft.Name, draft.Note);
            int limit = plan.Source.Stars.Length;
            var locks = doc.Get("locks").AsArray();
            var rows = doc.Get("edits").AsArray();
            Require(draft.Host > 0 && draft.Host <= limit && draft.Key >= 0 &&
                locks.Count <= limit && rows.Count < limit, "Invalid draft scope.");
            var data = new Snapshot
            {
                Session = plan.Session, Marks = doc.Get("protectMarks").AsBool(),
                Locked = locks.Select(x => x.AsInt()).ToArray(),
                Edits = rows.Select(HostEdit.Read).ToArray()
            };
            int previous = 0;
            foreach (int n in data.Locked)
            {
                Require(n > previous && n <= limit, "Invalid draft lock.");
                previous = n;
            }
            previous = 1;
            foreach (var edit in data.Edits)
            {
                Require(edit.HostId > previous && edit.HostId <= limit &&
                    edit.NativeSeed == plan.Source.Stars[edit.HostId - 1].Seed && !data.Locked.Contains(edit.HostId) &&
                    edit.Planets != null, "Invalid draft target.");
                edit.Validate(limit);
                SystemUpgrades.ValidateEdit(edit, plan.Source.Master, plan.Source.Profile);
                Require(edit.Planets.Nodes.All(n => n.ThemeId == 0 || plan.Source.EffectiveThemeIds.Contains(n.ThemeId)),
                    "Unavailable draft theme.");
                previous = edit.HostId;
            }
            draft.Data = data;
            return draft;
        }

        internal Draft Save(UpgradeEditor editor, string name, string note, bool automatic = false)
        {
            string id = automatic ? "auto" : Guid.NewGuid().ToString("N");
            string path = FileName(id);
            CheckFolder();
            Directory.CreateDirectory(folder);
            CheckFolder();
            byte[] bytes = Utf8.GetBytes(Encode(editor, id, name?.Trim(), note?.Trim() ?? ""));
            Require(bytes.Length <= MaximumBytes, "Draft is too large.");
            ProfileFileWrite.WithTemporary(path, bytes, temp =>
            {
                var staged = ReadFile(temp, id, editor.Plan);
                Require(staged.Stamp == Utf8.GetString(bytes, 0, 64), "Draft staging mismatch.");
                if (automatic && File.Exists(path))
                {
                    // A corrupt or renamed file in the automatic slot is evidence,
                    // not ours to overwrite. Named snapshots remain available.
                    ReadFile(path, id, editor.Plan);
                    ProfileFileWrite.ReplaceWithBackup(temp, path);
                }
                else File.Move(temp, path);
            });
            var saved = ReadFile(path, id, editor.Plan);
            Require(saved.Stamp == Utf8.GetString(bytes, 0, 64), "Draft write failed.");
            return saved;
        }

        internal Inventory List(MigrationPlan plan)
        {
            var list = new Inventory();
            CheckFolder();
            if (!Directory.Exists(folder)) return list;
            string prefix = identity + "-";
            foreach (string file in Directory.EnumerateFiles(folder, prefix + "*" + Extension))
            {
                try
                {
                    string key = Path.GetFileNameWithoutExtension(file);
                    Require(key.StartsWith(prefix, StringComparison.Ordinal), "Invalid draft filename.");
                    string id = key.Substring(prefix.Length);
                    Require(file == FileName(id), "Invalid draft filename.");
                    list.Items.Add(ReadFile(file, id, plan));
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
                    e is FormatException || e is ArgumentException || e is OverflowException ||
                    e is Validation.TitanWorldsGenerationException)
                { list.Invalid++; }
            }
            list.Items.Sort((a, b) => a.Automatic != b.Automatic ? (a.Automatic ? -1 : 1) :
                b.SavedUtc.CompareTo(a.SavedUtc));
            return list;
        }

        internal void Restore(UpgradeEditor editor, Draft selected)
        {
            CheckFolder();
            Require(selected != null && selected.Identity == identity && selected.Data?.Session == editor.Plan.Session,
                "Draft belongs to another snapshot.");
            var fresh = ReadFile(FileName(selected.Id), selected.Id, editor.Plan);
            Require(fresh.Stamp == selected.Stamp, "Draft contents changed.");
            // The current native dependency index always has final say, even
            // when a draft was written by this exact version.
            editor.Restore(fresh.Data, fresh.Host, fresh.Key);
        }
    }
}
