using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    internal static class AutoSaveSidecarPatch
    {
        internal sealed class Rotation
        {
            internal readonly Rotation Previous;
            internal readonly bool RequiresMetadata;
            // Native locals 0..4 hold tmp, slot 0, slot 1, slot 2 and slot 3, in that order.
            internal readonly bool[] Completed = new bool[5];
            internal string Folder;

            internal Rotation(Rotation previous)
            {
                Previous = previous;
                RequiresMetadata = SaveMetadataStore.RequiresMetadata(GameMain.data?.gameDesc);
            }
        }

        [ThreadStatic] private static Rotation _current;

        internal static bool Prefix(out Rotation __state)
        {
            __state = null;
            if (Migration.MigrationSession.Reading) return false;
            __state = _current = new Rotation(_current);
            return true;
        }

        internal static IEnumerable<CodeInstruction> ObserveRotation(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var output = new List<CodeInstruction>(code.Count + 15);
            var move = PatchHelpers.DeclaredMethod(typeof(File), nameof(File.Move), typeof(string), typeof(string));
            var delete = PatchHelpers.DeclaredMethod(typeof(File), nameof(File.Delete), typeof(string));
            var record = PatchHelpers.DeclaredMethod(typeof(AutoSaveSidecarPatch), nameof(RecordChange));
            var seen = new bool[5];
            for (int i = 0; i < code.Count; i++)
            {
                output.Add(code[i]);
                int slot;
                if (i >= 2 && code[i].Calls(move) && PatchHelpers.LoadsLocal(code[i - 2]))
                {
                    slot = PatchHelpers.LocalIndex(code[i - 2]);
                    if (slot < 0 || slot > 3 || !PatchHelpers.LoadsLocal(code[i - 1], slot + 1)) continue;
                }
                else if (i >= 1 && code[i].Calls(delete) && PatchHelpers.LoadsLocal(code[i - 1], 4))
                    slot = 4;
                else continue;
                if (seen[slot]) throw new InvalidOperationException("Duplicate native autosave slot operation: " + slot);
                seen[slot] = true;
                // Record only on fallthrough after successful IO. A branch to the next native
                // instruction (a missing slot) keeps its original label and skips the record.
                output.Add(new CodeInstruction(code[i - 1].opcode, code[i - 1].operand));
                output.Add(new CodeInstruction(OpCodes.Ldc_I4, slot));
                output.Add(new CodeInstruction(OpCodes.Call, record));
            }
            if (Array.IndexOf(seen, false) >= 0) throw new InvalidOperationException("Missing native autosave slot operation.");
            return output;
        }

        internal static void RecordChange(string mainPath, int slot)
        {
            if (_current == null) return;
            _current.Folder = Path.GetDirectoryName(mainPath);
            _current.Completed[slot] = true;
        }

        internal static void Finalizer(ref bool __result, Rotation __state, Exception __exception)
        {
            if (__state == null || !ReferenceEquals(_current, __state)) return;
            _current = __state.Previous;
            if (__state.Folder == null && !__result) return;
            bool latestReady = false;
            var errors = new List<string>();
            try
            {
                if (__state.Folder != null)
                    errors = SaveMetadataStore.RotateAutosaves(__state.Folder, __state.RequiresMetadata, out latestReady,
                        GameSave.LoadGameDesc, __state.Completed);
                if (!__state.Completed[0]) errors.Add("native autosave did not move its temporary main file into slot zero.");
                if (__exception != null) errors.Add("autosave failed: " + __exception.Message);
            }
            catch (Exception e)
            {
                latestReady = false;
                errors.Add(e.GetType().Name + ": " + e.Message);
            }
            // Other postfixes have already observed the native result and may have reported a failure of their own.
            __result = __result && latestReady && __exception == null;
            foreach (string error in errors) TitanWorldsPlugin.SafeLogError("TW_AUTOSAVE_METADATA_WARNING " + error);
            if (!latestReady)
                TitanWorldsRuntime.Enqueue("The latest autosave could not be verified. Save manually to a new slot " +
                    "and check the BepInEx log for the affected files.");
            else if (__result && errors.Count != 0)
                TitanWorldsRuntime.Enqueue("The latest autosave succeeded. Earlier autosave metadata needed recovery. " +
                    "Check the BepInEx log for the affected files.");
        }
    }
}
