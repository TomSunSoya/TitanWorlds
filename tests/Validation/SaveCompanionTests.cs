using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TitanWorlds.GameIntegration;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    internal static class SaveCompanionTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("DSPModSave companion rolls back with flat and recursive expanded slots",
                P5DysonUiTests.WithReferences(() => { Rollback(true, true, false); Rollback(true, true, true); }));
            run("failed new expanded save removes its new DSPModSave companion",
                P5DysonUiTests.WithReferences(() => Rollback(false, true, true)));
            run("rollback leaves unrelated companion files alone without DSPModSave",
                P5DysonUiTests.WithReferences(() => Rollback(true, false, true)));
            run("actual manual and autosave bindings publish failure after all companion postfixes",
                P5DysonUiTests.WithReferences(VerifyHookPhases));
            run("autosave observes exactly the native delete and four successful main moves",
                P5DysonUiTests.WithReferences(VerifyNativeRotation));
            run("a failing postfix preserves rotated main/sidecar pairs and its own failure",
                P5DysonUiTests.WithReferences(() => AutosaveOutcome(complete: true)));
            run("interrupted autosave moves only the metadata whose main already moved",
                P5DysonUiTests.WithReferences(() => AutosaveOutcome(complete: false)));
        }

        private static void VerifyHookPhases()
        {
            var installer = typeof(GenerationHooks).GetMethod("InstallSaveWriteHooks", BindingFlags.NonPublic | BindingFlags.Static);
            var code = P5DysonUiTests.OriginalInstructions(installer).Cast<object>().ToArray();
            var opcode = code[0].GetType().GetField("opcode");
            var operand = code[0].GetType().GetField("operand");
            int start = Array.FindIndex(code, c => Equals(operand.GetValue(c), nameof(GameSave.SaveCurrentGame)));
            int call = Array.FindIndex(code, start + 1, c => operand.GetValue(c) is MethodInfo method &&
                method.DeclaringType == typeof(GenerationHooks) && method.Name == "Patch");
            if (start < 0 || call < start + 3 || !Equals(operand.GetValue(code[call - 3]), "Prefix") ||
                !Equals(opcode.GetValue(code[call - 2]), OpCodes.Ldnull) ||
                !Equals(operand.GetValue(code[call - 1]), "Finalizer"))
                throw new Exception("SaveCurrentGame must complete its transaction in a finalizer.");
            var autosave = code.Skip(call + 1).Select(c => operand.GetValue(c)).OfType<string>().ToArray();
            if (!autosave.SequenceEqual(new[] { nameof(GameSave.AutoSave), "Prefix", "ObserveRotation", "Finalizer" }))
                throw new Exception("AutoSave must track the native moves and publish the final result after postfixes.");
        }

        private static void VerifyNativeRotation()
        {
            var original = P5DysonUiTests.OriginalInstructions(typeof(GameSave).GetMethod(nameof(GameSave.AutoSave)));
            var transform = typeof(AutoSaveSidecarPatch).GetMethod("ObserveRotation", BindingFlags.Static | BindingFlags.NonPublic);
            var code = ((System.Collections.IEnumerable)transform.Invoke(null, new object[] { original })).Cast<object>().ToArray();
            var operand = code[0].GetType().GetField("operand");
            int expected = 4;
            for (int i = 0; i < code.Length; i++)
            {
                if (!(operand.GetValue(code[i]) is MethodInfo marker) || marker.DeclaringType != typeof(AutoSaveSidecarPatch) ||
                    marker.Name != nameof(AutoSaveSidecarPatch.RecordChange)) continue;
                var native = (MethodInfo)operand.GetValue(code[i - 3]);
                if (native.DeclaringType != typeof(File) || native.Name != (expected == 4 ? "Delete" : "Move") ||
                    !Equals(operand.GetValue(code[i - 1]), expected--))
                    throw new Exception("Autosave marker is detached from its native operation.");
            }
            if (expected != -1) throw new Exception("Incomplete native autosave coverage.");
        }

        private static void Rollback(bool existing, bool participating, bool recursive)
        {
            string folder = Path.Combine(Path.GetTempPath(), "tw-companion-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string slot = recursive ? "group/slot.with.dots" : "slot.with.dots";
                string main = Path.Combine(folder, slot + ".dsv");
                Directory.CreateDirectory(Path.GetDirectoryName(main));
                string metadata = SaveMetadataStore.SidecarPath(main);
                string companion = Path.Combine(folder, (recursive ? "group slot.with.dots" : slot) + ".moddsv");
                string unrelated = Path.ChangeExtension(main, ".moddsv");
                if (recursive) File.WriteAllText(unrelated, "unrelated");
                if (existing)
                    foreach (string path in new[] { main, metadata, companion }) File.WriteAllText(path, "previous");
                SaveTransaction transaction = SaveTransaction.Begin(main, true,
                    participating ? SaveMetadataPatch.ModSavePath(folder, slot) : null);
                if (!transaction.Prepared) throw new Exception(transaction.PrepareError);

                File.WriteAllText(main, "new-main");
                File.WriteAllText(companion, "new-companion");
                Directory.CreateDirectory(metadata + ".tmp");
                if (transaction.CommitMetadata((hash, size) => "new-metadata", out _) || !transaction.LastRollbackSucceeded)
                    throw new Exception("metadata write failure must restore the participating files.");

                string previous = existing ? "previous" : null;
                foreach (string path in new[] { main, metadata })
                    if (ReadIfPresent(path) != previous)
                        throw new Exception("main or metadata rollback failed: " + path);
                string expectedCompanion = participating ? previous : "new-companion";
                if (ReadIfPresent(companion) != expectedCompanion)
                    throw new Exception("wrong companion state after metadata failure.");
                if (recursive && ReadIfPresent(unrelated) != "unrelated")
                    throw new Exception("nested unrelated companion was modified.");
                if (Directory.GetFiles(folder, "*.twsavebak.*", SearchOption.AllDirectories).Length != 0)
                    throw new Exception("successful rollback left transaction backups.");
            }
            finally { Directory.Delete(folder, true); }
        }

        private static void AutosaveOutcome(bool complete)
        {
            string folder = Path.Combine(Path.GetTempPath(), "tw-postfix-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string[] mains = new[] { "_autosave_tmp", "_autosave_0", "_autosave_1" }
                .Select(name => Path.Combine(folder, name + ".dsv")).ToArray();
            var previous = GameMain.data;
            try
            {
                GameMain.data = new GameData { gameDesc = new GameDesc { galaxyAlgo = TitanWorlds.Models.P2Contract.CustomGalaxyAlgorithm } };
                File.WriteAllText(mains[0], "new");
                File.WriteAllText(mains[1], "old");
                string Metadata(string main) => "{\"mainSaveSha256\":\"" + SaveMetadataStore.HashFile(main) +
                    "\",\"mainSaveBytes\":" + new FileInfo(main).Length + "}";
                string newMeta = Metadata(mains[0]);
                string oldMeta = Metadata(mains[1]);
                File.WriteAllText(mains[0] + ".twmeta", newMeta);
                File.WriteAllText(mains[1] + ".twmeta", oldMeta);
                AutoSaveSidecarPatch.Prefix(out var scope);
                bool reported = false;
                try
                {
                    File.Move(mains[1], mains[2]);
                    AutoSaveSidecarPatch.RecordChange(mains[2], 1);
                    // A nested failed attempt must never consume the outer rotation.
                    AutoSaveSidecarPatch.Prefix(out var inner);
                    AutoSaveSidecarPatch.Finalizer(ref reported, inner, null);
                    if (complete)
                    {
                        File.Move(mains[0], mains[1]);
                        AutoSaveSidecarPatch.RecordChange(mains[1], 0);
                    }
                }
                finally { AutoSaveSidecarPatch.Finalizer(ref reported, scope, complete ? null : new IOException("slot zero")); }
                AutoSaveSidecarPatch.Finalizer(ref reported, scope, null);
                if (reported || ReadIfPresent(mains[2] + ".twmeta") != oldMeta ||
                    ReadIfPresent(mains[1] + ".twmeta") != (complete ? newMeta : null) ||
                    ReadIfPresent(mains[0] + ".twmeta") != (complete ? null : newMeta))
                    throw new Exception("Native main moves, metadata and final result diverged.");
            }
            finally { GameMain.data = previous; Directory.Delete(folder, true); }
        }

        private static string ReadIfPresent(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
    }
}
