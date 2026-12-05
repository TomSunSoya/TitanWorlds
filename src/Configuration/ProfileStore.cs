using System;
using System.IO;
using System.Text;
using BepInEx;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;

namespace TitanWorlds.Configuration
{
    /// <summary>
    /// Explicit profile selection for the pre-GUI P2 milestone. A new world only uses
    /// an expanded profile when the user explicitly selects one through the documented
    /// command-line switch or the selected-profile file. With no selection the plugin
    /// keeps the vanilla-equivalent P1 behaviour. Existing worlds are never changed by
    /// this store: they carry their own frozen contract in the save metadata.
    ///
    /// Layering: this is an internal/development configuration surface, not the P3 GUI.
    /// </summary>
    public static class ProfileStore
    {
        public const string CommandLinePrefix = "--tw-profile=";
        public const string SelectedFileName = "selected-profile.txt";
        public const string ProfileExtension = ".json";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly object WriteLock = new object();

        public static string ConfigDirectory
        {
            get { return Path.Combine(Paths.ConfigPath, "TitanWorlds"); }
        }

        public static string ProfilesDirectory
        {
            get { return Path.Combine(ConfigDirectory, "profiles"); }
        }

        public static string SelectedFile
        {
            get { return Path.Combine(ConfigDirectory, SelectedFileName); }
        }

        /// <summary>
        /// Returns false with no error when no profile was selected. Returns false with
        /// an error when a selection exists but cannot be resolved; the caller must
        /// refuse the new game instead of silently generating a vanilla world.
        /// </summary>
        public static bool TryGetSelected(out P2Profile profile, out string error)
        {
            return TryGetSelected(ConfigDirectory, Environment.GetCommandLineArgs(), out profile, out error);
        }

        internal static bool TryGetSelected(string configDirectory, string[] arguments,
            out P2Profile profile, out string error)
        {
            profile = null;
            error = null;
            string name = SelectedName(Path.Combine(configDirectory, SelectedFileName), arguments, out error);
            if (error != null) return false;
            if (string.IsNullOrEmpty(name)) return false;
            string path = Path.Combine(configDirectory, "profiles", name + ProfileExtension);
            if (!File.Exists(path))
            {
                error = "the selected Titan Worlds profile '" + name + "' is missing (" + path + ").";
                return false;
            }
            try
            {
                JsonValue doc = JsonValue.Parse(File.ReadAllText(path, Encoding.UTF8));
                profile = P2Profile.FromJson(doc);
                if (profile.Name != name)
                {
                    error = "profile file '" + name + "' declares a different name '" + profile.Name + "'.";
                    profile = null;
                    return false;
                }
                return true;
            }
            catch (Exception e)
            {
                error = "the selected Titan Worlds profile '" + name + "' is invalid: " + e.Message;
                profile = null;
                return false;
            }
        }

        private static string SelectedName(string selectedFile, string[] arguments, out string error)
        {
            error = null;
            string fromCommandLine = null;
            foreach (string arg in arguments)
            {
                if (arg == null || !arg.StartsWith(CommandLinePrefix, StringComparison.Ordinal)) continue;
                if (fromCommandLine != null)
                {
                    error = "the Titan Worlds profile switch was passed more than once.";
                    return null;
                }
                fromCommandLine = arg.Substring(CommandLinePrefix.Length).Trim();
            }
            if (fromCommandLine != null)
            {
                if (fromCommandLine.Length == 0 || fromCommandLine == "none") return null;
                return fromCommandLine;
            }
            if (!File.Exists(selectedFile)) return null;
            try
            {
                string text = File.ReadAllText(selectedFile, Encoding.UTF8).Trim();
                if (text.Length == 0 || text == "none") return null;
                return text;
            }
            catch (Exception e)
            {
                error = "the selected-profile file could not be read: " + e.Message;
                return null;
            }
        }

        public static void WriteProfileFile(P2Profile profile)
        {
            P2Profile.Validate(profile);
            Directory.CreateDirectory(ProfilesDirectory);
            string path = Path.Combine(ProfilesDirectory, profile.Name + ProfileExtension);
            WriteAtomic(path, profile.ToJson().ToJson(true));
        }

        public static void SelectProfile(string name)
        {
            Directory.CreateDirectory(ConfigDirectory);
            WriteAtomic(SelectedFile, name == null ? "" : name);
        }

        public static void WriteAtomic(string path, string content)
        {
            path = Path.GetFullPath(path);
            ProfileFileWrite.WithTemporary(path, Utf8.GetBytes(content ?? ""), temporary =>
            {
                lock (WriteLock)
                {
                    if (File.Exists(path)) ProfileFileWrite.ReplaceWithBackup(temporary, path);
                    else File.Move(temporary, path);
                }
            });
        }
    }
}
