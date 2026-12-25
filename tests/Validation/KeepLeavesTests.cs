using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class KeepLeavesTests
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        internal static void Register(Action<string, Action> run)
        {
            run("a nop keeps each leave HarmonyX 2.6 to 2.11 drops and a second pass adds none", Synthetic);
            run("after the nop pass HarmonyX drops no leave in any game method, and the pass adds only nops",
                P5DysonUiTests.WithReferences(EveryGameMethod));
            run("the nop pass picks the blueprint paste and preview and the power tick, not a lock that leaves to its end",
                P5DysonUiTests.WithReferences(Selection));
            run("a nop pass that cannot be removed blocks expanded worlds", () => Recovery(() => throw new InvalidOperationException(), () => false, true));
            run("a nop pass proven removed after a failed unpatch blocks nothing", () => Recovery(() => throw new InvalidOperationException(), () => true, false));
            run("an unprovable nop pass removal blocks expanded worlds", () => Recovery(() => { }, () => throw new InvalidOperationException(), true));
        }

        private static void Recovery(Action unpatch, Func<bool> removed, bool blocked)
        {
            OptionalPatchGroups.ResetForTests();
            try
            {
                KeepLeaves.Recover("owner.id", "Some.Method", new InvalidOperationException("boom"), unpatch, removed);
                Check(OptionalPatchGroups.ResidualPatchesBlockWorlds == blocked, "block state " + OptionalPatchGroups.ResidualPatchesBlockWorlds);
                Check(!blocked || OptionalPatchGroups.ResidualReason.Contains("nop pass"), OptionalPatchGroups.ResidualReason);
            }
            finally { OptionalPatchGroups.ResetForTests(); }
        }

        private static void Synthetic()
        {
            ILGenerator il = new DynamicMethod("leaves", typeof(void), Type.EmptyTypes).GetILGenerator();
            Label head = il.DefineLabel(), after = il.DefineLabel(), inner = il.DefineLabel();

            // A try in a loop whose leave jumps back to the loop's head, and a catch that leaves to the end.
            List<CodeInstruction> Loop(Label target) => new List<CodeInstruction>
            {
                At(I(OpCodes.Nop), head),
                I(OpCodes.Nop, null, ExceptionBlockType.BeginExceptionBlock),
                I(OpCodes.Leave, target),
                I(OpCodes.Pop, null, ExceptionBlockType.BeginCatchBlock),
                I(OpCodes.Leave, after, ExceptionBlockType.EndExceptionBlock),
                At(I(OpCodes.Ret), after)
            };
            List<CodeInstruction> loop = Loop(head);
            Check(KeepLeaves.Misroutes(loop), "a leave to the loop head is sent to the block's end");
            Check(!KeepLeaves.Misroutes(Loop(after)), "leaves to the block's end land where they went");
            List<CodeInstruction> kept = KeepLeaves.Transpiler(loop).ToList();
            Check(kept.Select(c => c.opcode).SequenceEqual(new[] { OpCodes.Nop, OpCodes.Nop, OpCodes.Leave, OpCodes.Nop, OpCodes.Pop,
                OpCodes.Leave, OpCodes.Nop, OpCodes.Nop, OpCodes.Ret }), "a nop after each leave, a second one after the catch's");
            Check(kept[5].blocks.Count == 0 && kept[7].blocks.Single().blockType == ExceptionBlockType.EndExceptionBlock,
                "the catch's leave hands its end marker to the second nop");
            Check(Dropped(kept) == 0 && KeepLeaves.Transpiler(kept).Count() == kept.Count, "nothing left to keep");

            // A leave right before a nested try: HarmonyX emits no leave in its place, even where it goes to the block's end.
            var nested = new List<CodeInstruction>
            {
                I(OpCodes.Nop, null, ExceptionBlockType.BeginExceptionBlock),
                I(OpCodes.Leave, after),
                I(OpCodes.Nop, null, ExceptionBlockType.BeginExceptionBlock),
                I(OpCodes.Leave, inner),
                I(OpCodes.Nop, null, ExceptionBlockType.BeginFinallyBlock),
                I(OpCodes.Endfinally, null, ExceptionBlockType.EndExceptionBlock),
                At(I(OpCodes.Leave, after), inner),
                I(OpCodes.Nop, null, ExceptionBlockType.BeginFinallyBlock),
                I(OpCodes.Endfinally, null, ExceptionBlockType.EndExceptionBlock),
                At(I(OpCodes.Ret), after)
            };
            Check(KeepLeaves.Misroutes(nested), "a leave before a nested try falls into it");
            Check(Dropped(KeepLeaves.Transpiler(nested).ToList()) == 0, "the leave before the nested try is kept");

            // A try of just a continue: its leave starts the block, and the finally's leave would replace it.
            var start = At(I(OpCodes.Leave, head, ExceptionBlockType.BeginExceptionBlock), inner);
            var only = new List<CodeInstruction>
            {
                At(I(OpCodes.Nop), head),
                start,
                I(OpCodes.Nop, null, ExceptionBlockType.BeginFinallyBlock),
                I(OpCodes.Endfinally, null, ExceptionBlockType.EndExceptionBlock),
                At(I(OpCodes.Ret), after)
            };
            Check(KeepLeaves.Misroutes(only), "a continue that starts a try is sent past the finally");
            List<CodeInstruction> moved = KeepLeaves.Transpiler(only).ToList();
            Check(Dropped(moved) == 0 && moved[1].opcode == OpCodes.Nop &&
                moved[1].blocks.Single().blockType == ExceptionBlockType.BeginExceptionBlock &&
                CompatInstructionStream.Labels(moved[1]).Contains(inner) && CompatInstructionStream.Labels(start).Count == 0,
                "the try's begin marker and labels move to a nop before the leave");
        }

        private static void EveryGameMethod()
        {
            int methods = 0, nops = 0;
            foreach (Type type in Types(typeof(GameMain).Assembly))
            {
                foreach (MethodBase method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
                {
                    MethodBody body = method.GetMethodBody();
                    if (body == null || body.ExceptionHandlingClauses.Count == 0 || method.ContainsGenericParameters) continue;
                    List<CodeInstruction> code = Read(method);
                    var markers = code.ToDictionary(c => c, c => c.blocks.Select(b => b.blockType).ToArray(), ReferenceEqualityComparer.Instance);
                    List<CodeInstruction> kept = KeepLeaves.Transpiler(code).ToList();
                    string name = method.DeclaringType + "." + method.Name;
                    Check(kept.Where(markers.ContainsKey).SequenceEqual(code, ReferenceEqualityComparer.Instance), name + ": original instructions in order");
                    for (int index = 0; index < kept.Count; index++)
                    {
                        CodeInstruction instruction = kept[index];
                        if (!markers.TryGetValue(instruction, out ExceptionBlockType[] before))
                        {
                            Check(instruction.opcode == OpCodes.Nop, name + ": only nops added");
                            nops++;
                        }
                        else if (!instruction.blocks.Select(b => b.blockType).SequenceEqual(before))
                        {
                            Check(instruction.opcode == OpCodes.Leave || instruction.opcode == OpCodes.Leave_S, name + ": only leaves lose markers");
                            var begins = before.Where(b => b != ExceptionBlockType.EndExceptionBlock).ToArray();
                            var ends = before.Where(b => b == ExceptionBlockType.EndExceptionBlock).ToArray();
                            Check(instruction.blocks.Count == 0 &&
                                (begins.Length == 0 || kept[index - 1].blocks.Select(b => b.blockType).SequenceEqual(begins)) &&
                                (ends.Length == 0 || kept[index + 2].blocks.Select(b => b.blockType).SequenceEqual(ends)),
                                name + ": a leave's begin markers move to a nop before it, its end markers to the second nop after it");
                        }
                    }
                    Check(Dropped(kept) == 0, name + ": HarmonyX drops no leave");
                    Check(KeepLeaves.Transpiler(kept).Count() == kept.Count, name + ": a second pass adds no nop");
                    methods++;
                }
            }
            Check(methods > 1000 && nops > 100, "swept " + methods + " methods, " + nops + " nops");
        }

        private static void Selection()
        {
            MethodBase paste = typeof(BuildTool_BlueprintPaste).GetMethod("DetermineReforms", All);
            MethodBase preview = typeof(BlueprintUtils).GetMethod(nameof(BlueprintUtils.RefreshBuildPreview), All);
            MethodBase tick = typeof(PowerSystem).GetMethod(nameof(PowerSystem.GameTick), All, null,
                new[] { typeof(long), typeof(bool), typeof(bool), typeof(int) }, null);
            MethodBase flatten = typeof(PlanetFactory).GetMethod(nameof(PlanetFactory.EndFlattenTerrain), All);
            foreach (MethodBase method in new[] { paste, preview, tick })
                Check(KeepLeaves.Misroutes(Read(method)), method.Name + " sends a leave elsewhere");
            List<CodeInstruction> lockEnd = Read(flatten);
            Check(Dropped(lockEnd) > 0 && !KeepLeaves.Misroutes(lockEnd), "EndFlattenTerrain's dropped leave goes to its block's end");

            // As at runtime: Titan Worlds' own transpiler first, the nop pass last.
            var patches = new (MethodBase target, Type owner, string transpiler)[]
            {
                (paste, typeof(FoundationSurfacePatches), "UseRawHeightUnits"),
                (preview, typeof(BuildSurfacePlane), "AlignPlacement")
            };
            foreach (var (target, owner, transpiler) in patches)
            {
                var code = ((IEnumerable<CodeInstruction>)owner.GetMethod(transpiler, All).Invoke(null, new object[] { Read(target), target })).ToList();
                Check(Dropped(code) > 0 && Dropped(KeepLeaves.Transpiler(code).ToList()) == 0, target.Name + " keeps its leaves after " + transpiler);
            }
        }

        // Leaves HarmonyX 2.6 to 2.11 drops: ending a handler, or before an instruction with a block marker.
        private static int Dropped(List<CodeInstruction> code) => Enumerable.Range(0, code.Count).Count(index =>
            (code[index].opcode == OpCodes.Leave || code[index].opcode == OpCodes.Leave_S) &&
            (code[index].blocks.Count > 0 || index + 1 < code.Count && code[index + 1].blocks.Count > 0));

        // The method's instructions with the exception block markers HarmonyX 2.9.0 reads: its try's start, its handler's start
        // and its handler's last instruction, per clause.
        private static List<CodeInstruction> Read(MethodBase method)
        {
            var at = new SortedDictionary<int, CodeInstruction>();
            List<CodeInstruction> code = CompatInstructionStream.Read(method, (offset, instruction) => at.Add(offset, (CodeInstruction)instruction))
                .Cast<CodeInstruction>().ToList();
            foreach (ExceptionHandlingClause clause in method.GetMethodBody().ExceptionHandlingClauses)
            {
                at[clause.TryOffset].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
                at[at.Keys.Last(offset => offset < clause.HandlerOffset + clause.HandlerLength)].blocks
                    .Add(new ExceptionBlock(ExceptionBlockType.EndExceptionBlock));
                (int offset, ExceptionBlock begin) handler = clause.Flags switch
                {
                    ExceptionHandlingClauseOptions.Clause => (clause.HandlerOffset, new ExceptionBlock(ExceptionBlockType.BeginCatchBlock, clause.CatchType)),
                    ExceptionHandlingClauseOptions.Filter => (clause.FilterOffset, new ExceptionBlock(ExceptionBlockType.BeginExceptFilterBlock)),
                    ExceptionHandlingClauseOptions.Finally => (clause.HandlerOffset, new ExceptionBlock(ExceptionBlockType.BeginFinallyBlock)),
                    _ => (clause.HandlerOffset, new ExceptionBlock(ExceptionBlockType.BeginFaultBlock))
                };
                at[handler.offset].blocks.Add(handler.begin);
            }
            return code;
        }

        private static IEnumerable<Type> Types(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(type => type != null); }
        }

        private static CodeInstruction I(OpCode opcode, object operand = null, params ExceptionBlockType[] blocks)
        {
            var instruction = new CodeInstruction(opcode, operand);
            foreach (ExceptionBlockType block in blocks) instruction.blocks.Add(new ExceptionBlock(block));
            return instruction;
        }

        private static CodeInstruction At(CodeInstruction instruction, Label label)
        {
            CompatInstructionStream.Labels(instruction).Add(label);
            return instruction;
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
