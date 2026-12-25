using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// HarmonyX 2.6 to 2.11 (BepInEx 5.4.20 to 5.4.23) drops a leave next to an exception block marker when it rebuilds a
    /// transpiled method (BepInEx/HarmonyX#96, fixed in 2.12). In its place the block's own leave jumps to the block's end, or,
    /// before a try that starts right after it, nothing does, so the method runs code the leave skipped, e.g. an else branch.
    /// Nops beside such a leave keep it. Remove this once the supported BepInEx ships HarmonyX 2.12.
    /// </summary>
    internal static class KeepLeaves
    {
        private static readonly ExceptionBlockType[] HandlerStarts =
        {
            ExceptionBlockType.BeginCatchBlock, ExceptionBlockType.BeginExceptFilterBlock,
            ExceptionBlockType.BeginFinallyBlock, ExceptionBlockType.BeginFaultBlock
        };

        /// <summary>
        /// Adds <see cref="Transpiler"/> last to each method this instance transpiles where HarmonyX would misroute a leave.
        /// Call it once the instance has patched; it removes only what it added on a failure and does nothing on other HarmonyX versions.
        /// </summary>
        internal static void Apply(Harmony harmony)
        {
            System.Version version = typeof(Harmony).Assembly.GetName().Version;
            if (version >= new System.Version(2, 6) && version < new System.Version(2, 12)) KeepAll(harmony);
        }

        // Apart from Apply, so other HarmonyX versions never compile it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void KeepAll(Harmony harmony)
        {
            try
            {
                var keep = new HarmonyMethod(Reflected.Transpiler) { priority = Priority.Last };
                var kept = new List<string>();
                foreach (MethodBase method in harmony.GetPatchedMethods().ToList())
                    if (Keep(harmony, method, keep)) kept.Add(MethodFingerprint.MethodKey(method));
                if (kept.Count > 0)
                    TitanWorldsPlugin.SafeLogInfo("TW_KEEP_LEAVES owner=" + harmony.Id + " methods=" + string.Join(",", kept));
            }
            catch (Exception e)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_KEEP_LEAVES_FAILED owner=" + harmony.Id + " " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static bool Keep(Harmony harmony, MethodBase method, HarmonyMethod keep)
        {
            try
            {
                MethodBody body = method.GetMethodBody();
                Patches info = Harmony.GetPatchInfo(method);
                if (body == null || body.ExceptionHandlingClauses.Count == 0 || info == null ||
                    !info.Transpilers.Any(patch => patch.owner == harmony.Id) ||
                    HasTranspiler(method, keep.method) ||
                    !Misroutes(OriginalInstructions(method))) return false;
                harmony.Patch(method, transpiler: keep);
                return true;
            }
            catch (Exception e)
            {
                // Back to the method as this instance's own patches left it.
                Recover(harmony.Id, MethodFingerprint.MethodKey(method), e,
                    () => harmony.Unpatch(method, keep.method), () => !HasTranspiler(method, keep.method));
                return false;
            }
        }

        /// <summary>Undoes a failed nop pass; blocks expanded worlds unless <paramref name="removed"/> proves it gone.</summary>
        internal static void Recover(string owner, string methodKey, Exception error, Action unpatch, Func<bool> removed)
        {
            try { unpatch(); }
            catch { /* the metadata check below decides */ }
            bool proven;
            try { proven = removed(); }
            catch { proven = false; }
            if (!proven) OptionalPatchGroups.BlockResidue(owner, methodKey);
            TitanWorldsPlugin.SafeLogWarning("TW_KEEP_LEAVES_FAILED method=" + methodKey + " " + error.GetType().Name + ": " +
                error.Message + (proven ? "" : "; could not remove the nop pass"));
        }

        private static bool HasTranspiler(MethodBase method, MethodBase transpiler) =>
            Harmony.GetPatchInfo(method)?.Transpilers.Any(patch => patch.PatchMethod == transpiler) == true;

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> code = instructions.ToList();
            for (int index = code.Count - 1; index >= 0; index--)
            {
                if (!Dropped(code, index)) continue;
                CodeInstruction leave = code[index];
                var after = new List<CodeInstruction> { new CodeInstruction(OpCodes.Nop) };
                // A leave that ends a handler hands its end markers to a second nop, so the first one keeps them off its neighbour.
                List<ExceptionBlock> ends = leave.blocks.Where(Ends).ToList();
                if (ends.Count > 0) after.Add(new CodeInstruction(OpCodes.Nop) { blocks = ends });
                code.InsertRange(index + 1, after);
                // One that starts a block, e.g. a try of just a leave, hands its begin markers and labels to a nop before it.
                List<ExceptionBlock> begins = leave.blocks.Where(block => !Ends(block)).ToList();
                if (begins.Count > 0)
                {
                    var start = new CodeInstruction(OpCodes.Nop) { blocks = begins };
                    leave.MoveLabelsTo(start);
                    code.Insert(index, start);
                }
                leave.blocks = new List<ExceptionBlock>();
            }
            return code;
        }

        private static List<CodeInstruction> OriginalInstructions(MethodBase method) =>
            (List<CodeInstruction>)Reflected.GetOriginalInstructions.Invoke(null, new object[] { method, null });

        /// <summary>Whether HarmonyX would send a leave it drops anywhere but where the leave jumps.</summary>
        internal static bool Misroutes(List<CodeInstruction> code)
        {
            for (int index = 0; index < code.Count; index++)
            {
                if (!Dropped(code, index)) continue;
                CodeInstruction leave = code[index];
                bool replaced = leave.blocks.Any(Ends) ||
                    index + 1 < code.Count && code[index + 1].blocks.Any(block => HandlerStarts.Contains(block.blockType));
                int end = replaced ? EndOfBlock(code, index) : -1;
                if (end < 0 || end + 1 >= code.Count || !((IList)Reflected.Labels.GetValue(code[end + 1])).Contains(leave.operand)) return true;
            }
            return false;
        }

        // The instruction that carries the end marker of the block a leave leaves.
        private static int EndOfBlock(List<CodeInstruction> code, int leave)
        {
            if (code[leave].blocks.Any(Ends)) return leave;
            for (int at = leave + 1, depth = 0; at < code.Count; at++)
            {
                foreach (ExceptionBlock block in code[at].blocks)
                {
                    if (block.blockType == ExceptionBlockType.BeginExceptionBlock) depth++;
                    else if (Ends(block) && depth-- == 0) return at;
                }
            }
            return -1;
        }

        // A leave HarmonyX drops: it carries a block marker, or the next instruction does.
        private static bool Dropped(List<CodeInstruction> code, int index)
        {
            CodeInstruction leave = code[index];
            return (leave.opcode == OpCodes.Leave || leave.opcode == OpCodes.Leave_S) &&
                (leave.blocks.Count > 0 || index + 1 < code.Count && code[index + 1].blocks.Count > 0);
        }

        // Resolved on first use, so other HarmonyX versions never run it. Reflection because Harmony's Mono build takes
        // an mscorlib ILGenerator and exposes List<Label> through mscorlib (CS7069), as in ScaledLancerFacilityPatches.
        private static class Reflected
        {
            internal static readonly MethodInfo Transpiler =
                typeof(KeepLeaves).GetMethod(nameof(KeepLeaves.Transpiler), BindingFlags.NonPublic | BindingFlags.Static);

            internal static readonly MethodInfo GetOriginalInstructions =
                typeof(PatchProcessor).GetMethods(BindingFlags.Public | BindingFlags.Static).Single(candidate =>
                    candidate.Name == nameof(PatchProcessor.GetOriginalInstructions) && candidate.GetParameters().Length == 2 &&
                    candidate.GetParameters()[1].ParameterType.Name == "ILGenerator");

            internal static readonly FieldInfo Labels = PatchHelpers.DeclaredField(typeof(CodeInstruction), "labels");
        }

        private static bool Ends(ExceptionBlock block) => block.blockType == ExceptionBlockType.EndExceptionBlock;
    }
}
