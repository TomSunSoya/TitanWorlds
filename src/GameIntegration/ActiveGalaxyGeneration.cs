using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    internal static class ActiveGalaxyGeneration
    {
        internal static void Install(Harmony harmony)
        {
            Install(typeof(NewGameContextPatch), nameof(GameData.NewGame), typeof(GameDesc));
            Install(typeof(LoadContextPatch), nameof(GameData.Import), typeof(BinaryReader));

            void Install(Type patch, string name, Type argument)
            {
                var target = PatchHelpers.DeclaredMethod(typeof(GameData), name, argument);
                harmony.Patch(target, prefix: PatchHelpers.Hook(patch, "Prefix"),
                    transpiler: PatchHelpers.Hook(typeof(ActiveGalaxyGeneration), nameof(BindNativeCreation)),
                    finalizer: PatchHelpers.Hook(patch, "Finalizer"));
            }
        }

        internal static IEnumerable<CodeInstruction> BindNativeCreation(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod, ILGenerator generator)
        {
            var codes = new List<CodeInstruction>(instructions);
            var create = PatchHelpers.DeclaredMethod(typeof(UniverseGen), nameof(UniverseGen.CreateGalaxy), typeof(GameDesc));
            var galaxy = PatchHelpers.DeclaredField(typeof(GameData), nameof(GameData.galaxy));
            bool newGame = __originalMethod.Name == nameof(GameData.NewGame);
            var descriptor = PatchHelpers.DeclaredField(typeof(GameData), nameof(GameData.gameDesc));
            var wrapper = PatchHelpers.DeclaredMethod(typeof(ActiveGalaxyGeneration), newGame ? nameof(CreateNew) : nameof(CreateLoaded));
            var publish = PatchHelpers.DeclaredMethod(typeof(ActiveGalaxyGeneration), nameof(AfterAssignment));
            int candidate = -1, assignment = -1;
            for (int i = 0; i < codes.Count; i++)
            {
                if (!codes[i].Calls(create) || !LoadsNativeReceiverAndDescriptor(codes, i, newGame, descriptor)) continue;
                int store = FindReceiverStore(codes, i + 1, galaxy);
                if (store < 0) continue;
                if (candidate >= 0) throw new InvalidOperationException(__originalMethod.Name + " has ambiguous native galaxy creation calls.");
                candidate = i;
                assignment = store;
            }
            if (candidate < 0) throw new InvalidOperationException(__originalMethod.Name +
                " has no verified native galaxy creation and assignment.");

            var value = generator.DeclareLocal(typeof(GalaxyData));
            var output = new List<CodeInstruction>(codes.Count);
            for (int i = 0; i < codes.Count; i++)
            {
                var code = codes[i];
                if (i == candidate)
                    Emit(output, code, new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, wrapper));
                else if (i == assignment)
                    // Keep the real receiver across the store. A mod may assign to a scratch GameData,
                    // observe or replace the result, or throw before the native store is reached.
                    Emit(output, code, new CodeInstruction(OpCodes.Stloc, value), new CodeInstruction(OpCodes.Dup),
                        new CodeInstruction(OpCodes.Ldloc, value), new CodeInstruction(OpCodes.Stfld, galaxy),
                        new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, publish));
                else output.Add(code);
            }
            return output;
        }

        // 29151 NewGame evaluates this, _gameDesc; Import evaluates this, this.gameDesc.
        private static bool LoadsNativeReceiverAndDescriptor(List<CodeInstruction> codes, int index, bool newGame, FieldInfo descriptor)
        {
            int Previous()
            {
                do { index--; } while (index >= 0 && codes[index].opcode == OpCodes.Nop);
                return index;
            }
            if (Previous() < 0) return false;
            if (newGame)
            {
                if (!codes[index].IsLdarg(1)) return false;
            }
            else if (!codes[index].LoadsField(descriptor) || Previous() < 0 || !codes[index].IsLdarg(0)) return false;
            return Previous() >= 0 && codes[index].IsLdarg(0);
        }

        // Trace the receiver below the generated galaxy. Straight-line observers can
        // spill, duplicate or transform the result. A call that consumes this receiver
        // (for example, this.Observe(CreateGalaxy(desc))) cannot own a later field store.
        private static int FindReceiverStore(List<CodeInstruction> codes, int start, FieldInfo galaxy)
        {
            int aboveReceiver = 1;
            for (int i = start; i < codes.Count; i++)
            {
                var code = codes[i];
                if (aboveReceiver == 1 && code.StoresField(galaxy)) return i;
                int pops, pushes;
                if ((code.opcode == OpCodes.Call || code.opcode == OpCodes.Callvirt || code.opcode == OpCodes.Newobj) &&
                    code.operand is MethodBase method)
                {
                    bool constructing = code.opcode == OpCodes.Newobj;
                    pops = method.GetParameters().Length + (constructing || method.IsStatic ? 0 : 1);
                    pushes = constructing || method is MethodInfo info && info.ReturnType != typeof(void) ? 1 : 0;
                }
                else
                {
                    if (code.opcode.FlowControl != FlowControl.Next) return -1;
                    pops = StackCount(code.opcode.StackBehaviourPop);
                    pushes = StackCount(code.opcode.StackBehaviourPush);
                }
                if (pops < 0 || pushes < 0 || pops > aboveReceiver) return -1;
                aboveReceiver += pushes - pops;
            }
            return -1;
        }

        private static int StackCount(StackBehaviour behaviour) => behaviour switch
        {
            StackBehaviour.Pop0 or StackBehaviour.Push0 => 0,
            StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref or StackBehaviour.Push1 or
                StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
            StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or
                StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi or
                StackBehaviour.Push1_push1 => 2,
            StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_pop1 or StackBehaviour.Popref_popi_popi or
                StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or
                StackBehaviour.Popref_popi_popref => 3,
            _ => -1
        };

        private static void Emit(List<CodeInstruction> output, CodeInstruction original, params CodeInstruction[] replacement)
        {
            original.MoveLabelsTo(replacement[0]);
            foreach (var block in original.blocks)
            {
                var endpoint = block.blockType == ExceptionBlockType.EndExceptionBlock ? replacement[replacement.Length - 1] : replacement[0];
                endpoint.blocks.Add(block);
            }
            output.AddRange(replacement);
        }

        private static GalaxyData CreateNew(GameDesc descriptor, GameData owner) =>
            Create(descriptor, owner, GenerationContext.NewGame);

        private static GalaxyData CreateLoaded(GameDesc descriptor, GameData owner) =>
            Create(descriptor, owner, GenerationContext.Load);

        private static GalaxyData Create(GameDesc descriptor, GameData owner, string context)
        {
            // GameMain.Start assigns GameMain.data before both native entry points.
            bool active = owner != null && ReferenceEquals(owner, GameMain.data);
            int token = GenerationContext.Push(active ? context : GenerationContext.Vanilla, descriptor);
            try { return UniverseGen.CreateGalaxy(descriptor); }
            finally { GenerationContext.Pop(token); }
        }

        private static void AfterAssignment(GameData receiver, GameData owner)
        {
            if (ReferenceEquals(receiver, owner) && ReferenceEquals(owner, GameMain.data))
                P2Runtime.PublishWorld(receiver.galaxy);
        }
    }
}
