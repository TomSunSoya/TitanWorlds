using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using TitanWorlds.Models;

namespace TitanWorlds.Configuration
{
    public sealed class UserProfileRevision
    {
        internal UserProfileRevision(string path, DateTime created, DateTime modified, string hash)
        {
            Path = path;
            Created = created;
            Modified = modified;
            Hash = hash;
        }

        internal string Path { get; }
        internal DateTime Created { get; }
        internal DateTime Modified { get; }
        internal string Hash { get; }

        internal bool Matches(UserProfileRevision revision)
        {
            return Path == revision.Path && Created == revision.Created &&
                Modified == revision.Modified && Hash == revision.Hash;
        }
    }

    public sealed class UserProfileChangedException : IOException
    {
        internal UserProfileChangedException()
            : base("The profile changed or was removed. Open the profile list and confirm the operation again.") { }
    }

    /// <summary>Stores new-game settings independently of the legacy selector and save contracts.</summary>
    public sealed class UserProfileStore
    {
        private const string Extension = ".json";
        private static readonly char[] InvalidNameCharacters = "<>:\"/\\|?*".ToCharArray();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly object MutationLock = new object();
        private readonly string _directory;

        public UserProfileStore(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Profile directory is required.", nameof(directory));
            _directory = Path.GetFullPath(directory);
        }

        public IReadOnlyList<string> List()
        {
            var names = new List<string>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(_directory, "*" + Extension))
                {
                    if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (IsValidName(name)) names.Add(name);
                }
            }
            catch (DirectoryNotFoundException)
            {
                // The first visit does not create any files or directories.
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        public NewGameSettings Load(string name)
        {
            string path = ProfilePath(name);
            RequireRegularFile(path);
            // A file never holds more characters than bytes, so small profiles do not pay for the ceiling bound.
            int limit = UserProfileJson.DesignLengthFor(NewGameSettings.CeilingStarCount) + 1;
            var characters = new char[(int)Math.Min(limit, new FileInfo(path).Length + 1)];
            using (var reader = new StreamReader(path, Utf8, detectEncodingFromByteOrderMarks: false))
            {
                int count = reader.ReadBlock(characters, 0, characters.Length);
                return UserProfileJson.Parse(new string(characters, 0, count));
            }
        }

        // A preview, its confirmation and the next write must refer to the same file.
        // Checking only when the overwrite prompt opens would adopt a concurrent edit.
        internal NewGameSettings LoadVersioned(string name, out UserProfileRevision revision)
        {
            revision = GetRevision(name);
            NewGameSettings settings = Load(name);
            CheckVersion(name, revision);
            return settings;
        }

        internal void CheckVersion(string name, UserProfileRevision revision)
        {
            if (revision == null) throw new UserProfileChangedException();
            RequireRevision(ProfilePath(name), revision);
        }

        internal UserProfileRevision SaveVersioned(string name, NewGameSettings settings, UserProfileRevision revision)
        {
            lock (MutationLock)
            {
                Save(name, settings, revision);
                var saved = GetRevision(name);
                using (SHA256 sha = SHA256.Create())
                    if (saved.Hash != Convert.ToBase64String(sha.ComputeHash(Utf8.GetBytes(UserProfileJson.Serialize(settings)))))
                        throw new UserProfileChangedException();
                return saved;
            }
        }

        internal UserProfileRevision RenameVersioned(string name, string newName, UserProfileRevision revision)
        {
            lock (MutationLock)
            {
                CheckVersion(name, revision);
                Rename(name, newName);
                var renamed = GetRevision(newName);
                if (renamed.Hash != revision.Hash) throw new UserProfileChangedException();
                return renamed;
            }
        }

        /// <summary>Capture the current file before asking the user to overwrite or delete it.</summary>
        public UserProfileRevision GetRevision(string name)
        {
            try { return ReadRevision(ProfilePath(name)); }
            catch (FileNotFoundException) { throw new UserProfileChangedException(); }
            catch (DirectoryNotFoundException) { throw new UserProfileChangedException(); }
        }

        public void Save(string name, NewGameSettings settings, UserProfileRevision expectedRevision = null)
        {
            string path = ProfilePath(name);
            string json = UserProfileJson.Serialize(settings);
            Directory.CreateDirectory(_directory);
            ProfileFileWrite.WithTemporary(path, Utf8.GetBytes(json), temporary =>
            {
                lock (MutationLock)
                {
                    if (expectedRevision == null)
                        File.Move(temporary, path);
                    else
                    {
                        RequireRevision(path, expectedRevision);
                        ProfileFileWrite.ReplaceWithBackup(temporary, path);
                    }
                }
            });
        }

        public void Rename(string name, string newName)
        {
            string source = ProfilePath(name);
            string destination = ProfilePath(newName);
            lock (MutationLock)
            {
                RequireRegularFile(source);
                if (source != destination) File.Move(source, destination);
            }
        }

        public void Delete(string name, UserProfileRevision expectedRevision)
        {
            if (expectedRevision == null) throw new ArgumentNullException(nameof(expectedRevision));
            string path = ProfilePath(name);
            lock (MutationLock)
            {
                RequireRevision(path, expectedRevision);
                File.Delete(path);
            }
        }

        private string ProfilePath(string name)
        {
            if (!IsValidName(name))
                throw new ArgumentException("Use 1–64 characters for the profile name. Avoid reserved names, file path characters, and leading or trailing spaces or dots.", nameof(name));
            return Path.Combine(_directory, name + Extension);
        }

        private static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64 || name != name.Trim() ||
                name[0] == '.' || name[name.Length - 1] == '.' || name.IndexOfAny(InvalidNameCharacters) >= 0)
                return false;

            foreach (char c in name)
                if (char.IsControl(c)) return false;

            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                stem == "CONIN$" || stem == "CONOUT$")
                return false;
            return stem.Length != 4 || (!stem.StartsWith("COM", StringComparison.Ordinal) &&
                !stem.StartsWith("LPT", StringComparison.Ordinal)) || "123456789¹²³".IndexOf(stem[3]) < 0;
        }

        private static void RequireRegularFile(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("The profile must be a regular file.");
        }

        private static UserProfileRevision ReadRevision(string path)
        {
            RequireRegularFile(path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
            {
                // Normal profiles are small. Bound fingerprinting even for a corrupt file.
                if (stream.Length > Utf8.GetMaxByteCount(UserProfileJson.DesignLengthFor(NewGameSettings.CeilingStarCount)))
                    throw new UserProfileFormatException(UserProfileFormatError.TooLarge,
                        "The profile file is too large. Remove it from the user-profiles folder or replace it with a valid export.");
                return new UserProfileRevision(path, File.GetCreationTimeUtc(path), File.GetLastWriteTimeUtc(path),
                    Convert.ToBase64String(sha.ComputeHash(stream)));
            }
        }

        private static void RequireRevision(string path, UserProfileRevision expectedRevision)
        {
            if (path != expectedRevision.Path) throw new UserProfileChangedException();
            try
            {
                if (!expectedRevision.Matches(ReadRevision(path))) throw new UserProfileChangedException();
            }
            catch (FileNotFoundException) { throw new UserProfileChangedException(); }
            catch (DirectoryNotFoundException) { throw new UserProfileChangedException(); }
            catch (UserProfileFormatException) { throw new UserProfileChangedException(); }
        }
    }
}
