using System;
using System.IO;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class LegacyGlobalProfileSelectionTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("legacy file choice opens an unmarked preview and blocks unattended start", FileSelection);
            run("legacy command-line choice wins over the file and stays scoped to the selector", CommandLineSelection);
            run("legacy choice only allows a new confirmed panel design or explicit skip", PanelChoice);
            run("legacy profile first write and overwrite publish complete UTF-8 files", AtomicProfileWrite);
            run("legacy profile replacement failure preserves the original bytes and allows retry", AtomicProfileRetry);
        }

        private static void FileSelection()
        {
            WithConfig((directory, selectedFile, fileProfile, cliProfile) =>
            {
                byte[] selectedBytes = File.ReadAllBytes(selectedFile);
                byte[] profileBytes = File.ReadAllBytes(fileProfile);
                Assert(ProfileStore.TryGetSelected(directory, Array.Empty<string>(), out P2Profile profile,
                    out string error) && error == null && profile.Name == "legacy-file" && profile.TerrestrialRadius == 320 &&
                    profile.GasGiantScale == 9, "read the original gen-3 settings");

                object descriptor = new object();
                Assert(LegacyGlobalProfileSelection.SuspendGlobalSelection(descriptor, profile, GenerationContext.Preview,
                    false, out LegacyGlobalProfileSelection pending) && pending.NeedsChoice && !pending.AllowsNativeStart,
                    "route only the initial unmarked preview to vanilla");
                Assert(LegacyGlobalProfileSelection.SuspendGlobalSelection(descriptor, profile, GenerationContext.Preview,
                    false, out LegacyGlobalProfileSelection duplicate) && duplicate == null,
                    "a repeated preview does not create another decision");
                Assert(!LegacyGlobalProfileSelection.SuspendGlobalSelection(descriptor, profile, GenerationContext.NewGame,
                    false, out _), "an unattended start must still reject the gen-3 profile");
                Assert(!LegacyGlobalProfileSelection.SuspendGlobalSelection(descriptor, profile, GenerationContext.Preview,
                    true, out _), "a custom descriptor cannot fall back to vanilla");

                pending.Ignore();
                Assert(LegacyGlobalProfileSelection.SuspendGlobalSelection(descriptor, profile, GenerationContext.NewGame,
                    false, out _) && pending.AllowsNativeStart, "explicit ignore enables vanilla on the same descriptor");
                Assert(File.ReadAllBytes(selectedFile).SequenceEqual(selectedBytes) &&
                    File.ReadAllBytes(fileProfile).SequenceEqual(profileBytes), "the selection and old profile bytes do not change");
            });
        }

        private static void CommandLineSelection()
        {
            WithConfig((directory, selectedFile, fileProfile, cliProfile) =>
            {
                byte[] selectedBytes = File.ReadAllBytes(selectedFile);
                byte[] profileBytes = File.ReadAllBytes(cliProfile);
                string[] command = { "DSPGAME.exe", ProfileStore.CommandLinePrefix + "legacy-cli" };
                Assert(ProfileStore.TryGetSelected(directory, command, out P2Profile profile, out string error) &&
                    error == null && profile.Name == "legacy-cli" && profile.TerrestrialRadius == 260,
                    "the command-line name supersedes the selected-profile file");

                object selector = new object();
                Assert(LegacyGlobalProfileSelection.SuspendGlobalSelection(selector, profile, GenerationContext.Preview,
                    false, out LegacyGlobalProfileSelection pending) && pending.NeedsChoice, "command-line choice is suspended too");
                pending.Ignore();
                Assert(!LegacyGlobalProfileSelection.SuspendGlobalSelection(new object(), profile, GenerationContext.NewGame,
                    false, out _), "a decision on one selector cannot leak to another new game");
                Assert(!LegacyGlobalProfileSelection.SuspendGlobalSelection(selector, profile, GenerationContext.Load,
                    true, out _), "the marked old save's contract remains authoritative");
                Assert(!ProfileStore.TryGetSelected(directory, new[] { ProfileStore.CommandLinePrefix + "none" }, out _,
                    out error) && error == null, "explicit CLI none masks the file");
                Assert(!ProfileStore.TryGetSelected(directory, command.Concat(command).ToArray(), out _, out error) &&
                    error != null, "ambiguous command lines still produce a real error");
                Assert(File.ReadAllBytes(selectedFile).SequenceEqual(selectedBytes) && File.ReadAllBytes(cliProfile).SequenceEqual(profileBytes),
                    "reading and ignoring the command-line choice preserves both files");
            });
        }

        private static void PanelChoice()
        {
            var descriptor = new object();
            LegacyGlobalProfileSelection.SuspendGlobalSelection(descriptor, P2Profile.CreateDefault(), GenerationContext.Preview,
                false, out LegacyGlobalProfileSelection pending);
            NewGameSettings design = NewGameSettings.CreateNewGeneration();
            Assert(!pending.AllowsPanelStart(design.Freeze()), "opening the panel alone is not a choice");
            design.Expanded = true;
            design.Layout.TerrestrialSizeSteps = 10;
            design.Layout.GiantSizeSteps = 10;
            FrozenNewGameSettings frozen = design.Freeze();
            Assert(pending.AllowsPanelStart(frozen) && frozen.CopyLayout().TerrestrialSizeSteps == 10 &&
                frozen.CopyLayout().GiantSizeSteps == 10, "the fresh frozen design retains both 5× settings");
            pending.BeginPanelStart();
            Assert(pending.AllowsNativeStart, "the confirmed panel design can enter the native goal picker");
            pending.EndPanelStart();
            Assert(!pending.AllowsNativeStart, "after a cancelled goal picker the old native selection still needs a choice");
            Assert(!LegacyGlobalProfileSelection.SuspendGlobalSelection(descriptor, design.Layout, GenerationContext.Preview,
                false, out _) && LegacyGlobalProfileSelection.ForDescriptor(descriptor) == null,
                "an explicitly updated global selection uses normal multiplier generation");
        }

        private static void AtomicProfileWrite()
        {
            WithConfig((directory, selectedFile, fileProfile, cliProfile) =>
            {
                File.Delete(selectedFile);
                ProfileStore.WriteAtomic(selectedFile, "first");
                Assert(File.ReadAllText(selectedFile) == "first", "first write publishes the selection");
                const string replacement = "profile-\u661f";
                ProfileStore.WriteAtomic(selectedFile, replacement);
                Assert(File.ReadAllBytes(selectedFile).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(replacement)),
                    "overwrite publishes all replacement bytes without a BOM");
                Assert(Directory.EnumerateFiles(directory).Count() == 1, "successful writes leave no temporary files");
            });
        }

        private static void AtomicProfileRetry()
        {
            WithConfig((directory, selectedFile, fileProfile, cliProfile) =>
            {
                byte[] original = File.ReadAllBytes(selectedFile);
                if (OperatingSystem.IsWindows())
                {
                    bool refused = false;
                    using (new FileStream(selectedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        try { ProfileStore.WriteAtomic(selectedFile, "retry"); }
                        catch (IOException) { refused = true; }
                    }
                    Assert(refused, "a Windows sharing lock prevents the filesystem replacement");
                    Assert(File.ReadAllBytes(selectedFile).SequenceEqual(original), "failed replacement preserves the original");
                    Assert(Directory.EnumerateFiles(directory).Count() == 1, "failed replacement cleans up its scratch file");
                }
                ProfileStore.WriteAtomic(selectedFile, "retry");
                Assert(File.ReadAllText(selectedFile) == "retry" && Directory.EnumerateFiles(directory).Count() == 1,
                    "retry writes the new selection and leaves no scratch files");
            });
        }

        private static void WithConfig(Action<string, string, string, string> test)
        {
            string directory = Path.Combine(Path.GetTempPath(), "tw-legacy-profile-" + Guid.NewGuid().ToString("N"));
            string profiles = Path.Combine(directory, "profiles");
            Directory.CreateDirectory(profiles);
            string selectedFile = Path.Combine(directory, ProfileStore.SelectedFileName);
            string fileProfile = Path.Combine(profiles, "legacy-file.json");
            string cliProfile = Path.Combine(profiles, "legacy-cli.json");
            try
            {
                File.WriteAllText(selectedFile, "legacy-file\r\n");
                File.WriteAllText(fileProfile, new P2Profile { Name = "legacy-file", TerrestrialRadius = 320,
                    GasGiantScale = 9 }.ToJson().ToJson(true));
                File.WriteAllText(cliProfile, new P2Profile { Name = "legacy-cli", TerrestrialRadius = 260 }.ToJson().ToJson(true));
                test(directory, selectedFile, fileProfile, cliProfile);
            }
            finally
            {
                File.Delete(selectedFile);
                File.Delete(fileProfile);
                File.Delete(cliProfile);
                Directory.Delete(profiles);
                Directory.Delete(directory);
            }
        }

        private static void Assert(bool condition, string detail)
        {
            if (!condition) throw new Exception(detail);
        }
    }
}
