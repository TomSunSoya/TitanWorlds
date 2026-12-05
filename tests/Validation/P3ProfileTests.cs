using System;
using System.IO;
using System.Linq;
using System.Text;
using TitanWorlds.Configuration;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class P3ProfileTests
    {
        public static void Register(Action<string, Action> run)
        {
            run("P3 profile exports and imports exact editable settings", JsonRoundTrip);
            run("P3 profile rejects unsupported schema, mode, and generator versions", InvalidVersionRejected);
            run("P3 profile rejects invalid generation parameters", InvalidSettingsRejected);
            run("P3 profile rejects invalid, oversized, or deeply nested JSON", InvalidJsonRejected);
            run("P3 profile rejected imports preserve draft and saved bytes", InvalidImportsPreserveProfile);
            run("P3 profile saves, replaces, renames, and deletes a Unicode name", StoreLifecycle);
            run("P3 profile rejects unsafe names and preserves existing destination files", NamesAndCollisions);
            run("P3 profile overwrite failure preserves the existing file and permits retry", FailedOverwritePreservesOriginal);
            run("P3 profile confirmations refuse edited, replaced, and missing files", StaleConfirmationRefuses);
            run("P3 profile cancellation is read-only and rename preserves requested case", ConfirmationReadAndRename);
        }

        private static NewGameSettings Sample()
        {
            return new NewGameSettings
            {
                Mode = GenerationMode.Expert,
                Expanded = true,
                Seed = 87654321,
                StarCount = 32,
                Layout = new P2Profile
                {
                    BodiesPerSystem = 16,
                    MoonsPerSystem = 7,
                    MaxMoonsPerParent = 2,
                    GasGiantsPerSystem = 2,
                    GasGiantScale = 11,
                    TerrestrialRadius = 320
                }
            };
        }

        private static void JsonRoundTrip()
        {
            NewGameSettings source = Sample();
            string json = UserProfileJson.Serialize(source);
            NewGameSettings imported = UserProfileJson.Parse("\uFEFF" + json);
            Assert(UserProfileJson.Serialize(imported) == json, "lossless profile round trip");
            Assert(imported.Mode == GenerationMode.Expert && imported.Expanded, "mode and topology");
            Assert(imported.Seed == 87654321 && imported.StarCount == 32, "seed and star count");
            Assert(imported.Layout.MoonsPerSystem == 7 && imported.Layout.GasGiantScale == 11, "layout values");
            imported.Layout.MoonsPerSystem = 6;
            Assert(source.Layout.MoonsPerSystem == 7, "independent layout");

            NewGameSettings vanilla = UserProfileJson.Parse(UserProfileJson.Serialize(new NewGameSettings()));
            Assert(vanilla.Mode == GenerationMode.Simple && !vanilla.Expanded, "vanilla default round trip");
        }

        private static void InvalidVersionRejected()
        {
            string json = UserProfileJson.Serialize(Sample());
            InvalidFormat(json.Replace(UserProfileJson.Schema, "different-schema"), UserProfileFormatError.WrongSchema);
            InvalidFormat(json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99"),
                UserProfileFormatError.UnsupportedVersion, "schemaVersion");
            InvalidFormat(json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2"),
                UserProfileFormatError.UnsupportedVersion, "schemaVersion");
            InvalidFormat(json.Replace("\"expert\"", "\"master\""),
                UserProfileFormatError.UnsupportedVersion, "schemaVersion");
            InvalidFormat(json.Replace("\"expert\"", "\"rogue\""), UserProfileFormatError.InvalidField, "mode");
            InvalidFormat(json.Replace("\"layoutVersion\": 1", "\"layoutVersion\": 2"),
                UserProfileFormatError.UnsupportedVersion, "layout.layoutVersion");
            InvalidFormat(json.Replace(P2Profile.ScaledGeneratorVersion, P2Profile.LegacyGeneratorVersion),
                UserProfileFormatError.UnsupportedVersion, "layout.generatorVersion");
        }

        private static void InvalidSettingsRejected()
        {
            string json = UserProfileJson.Serialize(Sample());
            Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(json.Replace("87654321", "100000000")));
            Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(json.Replace("\"starCount\": 32", "\"starCount\": 81")));
            Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(json.Replace("\"terrestrialRadius\": 320", "\"terrestrialRadius\": 510")));
            Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(json.Replace("\"moonsPerSystem\": 7", "\"moonsPerSystem\": 1")));
            InvalidFormat(json.Replace("87654321", "87654321.5"), UserProfileFormatError.InvalidField, "seed");
            InvalidFormat(json.Replace("87654321", "\"87654321\""), UserProfileFormatError.InvalidField, "seed");
            InvalidFormat(json.Replace("\"seed\": 87654321,", ""), UserProfileFormatError.InvalidField, "seed");
            InvalidFormat(json.Replace("\"gasGiantScale\": 11", "\"gasGiantScale\": null"),
                UserProfileFormatError.InvalidField, "layout");
        }

        private static void InvalidJsonRejected()
        {
            string json = UserProfileJson.Serialize(Sample());
            InvalidFormat(json + "{}", UserProfileFormatError.MalformedJson);
            Throws<FormatException>(() => UserProfileJson.Parse(json.Insert(1, "\"seed\": 0,")));
            InvalidFormat(json.Insert(1, "\"defaultSave\": \"custom.dsv\", "), UserProfileFormatError.UnknownField);
            Throws<FormatException>(() => UserProfileJson.Parse(json.Replace("\"gasGiantScale\": 11", "\"gasGiantScale\": 011")));
            Throws<FormatException>(() => UserProfileJson.Parse(json.Replace("\"expert\"", "\"expert\n\"")));
            Throws<FormatException>(() => UserProfileJson.Parse(new string('[', 2048) + new string(']', 2048)));
            InvalidFormat(new string(' ', UserProfileJson.MaximumLength + 1), UserProfileFormatError.TooLarge);
            InvalidFormat("\uFEFF \n", UserProfileFormatError.Empty);
        }

        private static void StoreLifecycle()
        {
            WithStore((store, path) =>
            {
                Assert(store.List().Count == 0 && !Directory.Exists(path), "listing does not create a directory");
                store.Save("大型世界", Sample());
                Assert(store.List().SequenceEqual(new[] { "大型世界" }), "Unicode profile is listed");
                Assert(store.Load("大型世界").Seed == 87654321, "saved seed is loaded");
                NewGameSettings replacement = Sample();
                replacement.Seed = 1208;
                store.Save("大型世界", replacement, store.GetRevision("大型世界"));
                Assert(store.Load("大型世界").Seed == 1208, "explicit replacement is loaded");
                store.Rename("大型世界", "远星");
                Assert(store.List().SequenceEqual(new[] { "远星" }), "renamed profile is listed");
                Assert(store.Load("远星").Seed == 1208, "rename preserves the document");
                store.Delete("远星", store.GetRevision("远星"));
                Assert(!Directory.EnumerateFileSystemEntries(path).Any(), "no profile or scratch files remain");
            });
        }

        private static void InvalidImportsPreserveProfile()
        {
            WithStore((store, directory) =>
            {
                var draft = Sample();
                string expected = UserProfileJson.Serialize(draft);
                store.Save("current", draft);
                string path = Path.Combine(directory, "current.json");
                byte[] original = File.ReadAllBytes(path);
                foreach (string input in new[]
                {
                    "", "{", expected.Insert(1, "\"seed\": 1,"),
                    expected.Insert(1, "\"unknown\": 1,"),
                    expected.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99"),
                    new string(' ', UserProfileJson.MaximumLength + 1)
                })
                {
                    Throws<UserProfileFormatException>(() => draft = UserProfileJson.Parse(input));
                    Assert(UserProfileJson.Serialize(draft) == expected, "parse failure leaves the caller's draft intact");
                    Assert(File.ReadAllBytes(path).SequenceEqual(original), "parse failure leaves saved bytes intact");
                }
            });
        }

        private static void NamesAndCollisions()
        {
            WithStore((store, path) =>
            {
                foreach (string name in new[] { "..", "../outside", "A/B", "a\\b", "C:ads", ".hidden", " NUL", "NUL", "con.notes", "LPT²", "name.", "name " })
                    Throws<ArgumentException>(() => store.Save(name, Sample()));
                Assert(!Directory.Exists(path), "invalid names did not create a store");

                store.Save("source", Sample());
                NewGameSettings destination = Sample();
                destination.Seed = 2026;
                store.Save("destination", destination);
                Throws<IOException>(() => store.Save("destination", Sample()));
                Throws<IOException>(() => store.Rename("source", "destination"));
                Throws<UserProfileChangedException>(() => store.Save("missing", Sample(), store.GetRevision("source")));
                Assert(store.List().SequenceEqual(new[] { "destination", "source" }), "collision preserves both profiles");
                Assert(store.Load("destination").Seed == 2026, "destination contents intact");
                Assert(store.Load("source").Seed == 87654321, "source contents intact");
            });
        }

        private static void FailedOverwritePreservesOriginal()
        {
            WithStore((store, path) =>
            {
                store.Save("original", Sample());
                string profilePath = Path.Combine(path, "original.json");
                byte[] original = File.ReadAllBytes(profilePath);
                UserProfileRevision revision = store.GetRevision("original");
                NewGameSettings replacement = Sample();
                replacement.Seed = -1;
                Throws<TitanWorldsGenerationException>(() => store.Save("original", replacement, revision));
                Assert(File.ReadAllBytes(profilePath).SequenceEqual(original), "invalid replacement preserves bytes");

                replacement.Seed = 123;
                if (OperatingSystem.IsWindows())
                {
                    using (var locked = new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        Throws<IOException>(() => store.Save("original", replacement, revision));
                    Assert(File.ReadAllBytes(profilePath).SequenceEqual(original), "failed filesystem replacement preserves bytes");
                }

                store.Save("original", replacement, revision);
                Assert(store.Load("original").Seed == 123, "retry succeeds");
                Assert(Directory.EnumerateFileSystemEntries(path).Count() == 1, "retry left no scratch files");

                File.WriteAllBytes(profilePath, new byte[] { 0xff, 0x00 });
                Throws<DecoderFallbackException>(() => store.Load("original"));
                Assert(File.ReadAllBytes(profilePath).SequenceEqual(new byte[] { 0xff, 0x00 }), "read failure preserves bytes");
            });
        }

        private static void StaleConfirmationRefuses()
        {
            WithStore((store, directory) =>
            {
                const string name = "existing";
                string file = Path.Combine(directory, name + ".json");
                store.Save(name, Sample());
                UserProfileRevision revision = store.GetRevision(name);
                DateTime originalWriteTime = File.GetLastWriteTimeUtc(file);

                // Simulate an external edit even if it preserved the original timestamp and size.
                string original = File.ReadAllText(file);
                string edited = original.Replace("87654321", "12345678");
                File.WriteAllText(file, edited);
                File.SetLastWriteTimeUtc(file, originalWriteTime);
                Throws<UserProfileChangedException>(() => store.Save(name, Sample(), revision));
                Throws<UserProfileChangedException>(() => store.Delete(name, revision));
                Assert(File.ReadAllText(file) == edited, "stale overwrite and delete preserved edited contents");

                revision = store.GetRevision(name);
                File.Delete(file);
                Throws<UserProfileChangedException>(() => store.Save(name, Sample(), revision));
                Throws<UserProfileChangedException>(() => store.Delete(name, revision));
                Assert(!File.Exists(file), "stale overwrite did not recreate a missing file");

                File.WriteAllText(file, original);
                Throws<UserProfileChangedException>(() => store.Save(name, Sample(), revision));
                Throws<UserProfileChangedException>(() => store.Delete(name, revision));
                Assert(File.ReadAllText(file) == original, "replacement file remained intact");
                Assert(Directory.EnumerateFileSystemEntries(directory).Count() == 1, "stale operations left no scratch files");
            });
        }

        private static void ConfirmationReadAndRename()
        {
            WithStore((store, directory) =>
            {
                const string name = "world";
                string file = Path.Combine(directory, name + ".json");
                store.Save(name, Sample());
                byte[] original = File.ReadAllBytes(file);
                DateTime originalWriteTime = File.GetLastWriteTimeUtc(file);
                UserProfileRevision revision = store.GetRevision(name);
                Assert(File.ReadAllBytes(file).SequenceEqual(original) && File.GetLastWriteTimeUtc(file) == originalWriteTime,
                    "capturing a confirmation does not write the file");
                store.Rename(name, name);
                Assert(store.List().SequenceEqual(new[] { name }), "same-name rename is a no-op");
                store.Rename(name, "WORLD");
                Assert(store.List().SequenceEqual(new[] { "WORLD" }), "case-only rename preserves requested case");
                Assert(File.ReadAllBytes(Path.Combine(directory, "WORLD.json")).SequenceEqual(original), "rename preserved bytes");
                Throws<UserProfileChangedException>(() => store.Delete("WORLD", revision));
            });
        }

        private static void InvalidFormat(string json, UserProfileFormatError code, string field = null)
        {
            try { UserProfileJson.Parse(json); }
            catch (UserProfileFormatException error)
            {
                Assert(error.Error == code && error.Field == field, "typed profile import failure");
                return;
            }
            throw new Exception("expected profile import failure");
        }

        private static void WithStore(Action<UserProfileStore, string> action)
        {
            string path = Path.Combine(Path.GetTempPath(), "tw-user-profiles-" + Guid.NewGuid().ToString("N"));
            try { action(new UserProfileStore(path), path); }
            finally
            {
                if (Directory.Exists(path))
                {
                    foreach (string file in Directory.EnumerateFiles(path)) File.Delete(file);
                    Directory.Delete(path);
                }
            }
        }

        private static void Assert(bool condition, string what)
        {
            if (!condition) throw new Exception("assertion failed: " + what);
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("expected " + typeof(T).Name);
        }
    }
}
