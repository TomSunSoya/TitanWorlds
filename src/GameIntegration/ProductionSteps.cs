using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    internal static class ProductionSteps
    {
        private static volatile bool enabled;

        internal static int Install(Harmony harmony)
        {
            var type = typeof(ProductionSteps);
            PatchHelpers.Postfix(harmony, typeof(GameMain), nameof(GameMain.Begin), type, nameof(Begin));
            PatchHelpers.Prefix(harmony, typeof(GameMain), nameof(GameMain.End), type, nameof(End));
            PatchHelpers.Transpiler(harmony, typeof(GameLogic), "_assembler_parallel", type, nameof(Combine));
            PatchHelpers.Transpiler(harmony, typeof(FactorySystem), nameof(FactorySystem.GameTick), type, nameof(Combine));
            PatchHelpers.Transpiler(harmony, typeof(GD_ProliferatorIncEffect), "Determine", type, nameof(ReadInPlace));
            return 5;
        }

        private static void Begin()
        {
            enabled = TitanWorldsPlugin.ExactBuildMatched && !DSPGame.IsMenuDemo &&
                P2Runtime.CurrentContract != null && ReferenceEquals(P2Runtime.CurrentContract, P2Runtime.ContractFor(GameMain.galaxy)) &&
                // UXAssist can patch UpdateNeeds after the player changes a buffer setting in game.
                !Chainloader.PluginInfos.ContainsKey(UxAssistStationTips.PluginGuid) &&
                !DenseFactoryPerformance.Foreign(AccessTools.Method(typeof(AssemblerComponent), "UpdateNeeds")) &&
                !DenseFactoryPerformance.Foreign(AccessTools.Method(typeof(AssemblerComponent), "InternalUpdate"));
        }

        private static void End() => enabled = false;

        // The same two adjacent calls occur in the local and remote branches of
        // each worker. Leave the scheduler, animations and PC state writes alone.
        private static IEnumerable<CodeInstruction> Combine(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var needs = AccessTools.Method(typeof(AssemblerComponent), "UpdateNeeds");
            var update = AccessTools.Method(typeof(AssemblerComponent), "InternalUpdate");
            var sites = new List<int>();
            for (int i = 1; i + 5 < code.Count; i++)
            {
                if (!code[i].Calls(needs) || !code[i + 5].Calls(update) ||
                    !PatchHelpers.LoadsLocal(code[i - 1]) || !PatchHelpers.LoadsLocal(code[i + 1]) ||
                    PatchHelpers.LocalIndex(code[i - 1]) != PatchHelpers.LocalIndex(code[i + 1]) ||
                    !code.Skip(i + 2).Take(3).All(PatchHelpers.LoadsLocal) ||
                    code.Skip(i).Take(6).Any(c => DenseFactoryPerformance.Labels(c).Count != 0)) continue;
                sites.Add(i);
            }
            if (sites.Count != 2) return code;
            foreach (int i in sites)
            {
                for (int j = i - 1; j <= i; j++)
                {
                    code[j].opcode = OpCodes.Nop;
                    code[j].operand = null;
                }
                code[i + 5].operand = AccessTools.Method(typeof(ProductionSteps), nameof(Tick));
            }
            return code;
        }

        private static uint Tick(ref AssemblerComponent a, float power, int[] products, int[] consumed)
        {
            if (enabled && a.recipeType == ERecipeType.Smelt && a.recipeExecuteData.requires.Length == 1)
                return Smelt(ref a, power, products, consumed);
            a.UpdateNeeds();
            return a.InternalUpdate(power, products, consumed);
        }

        internal static uint Smelt(ref AssemblerComponent a, float power, int[] products, int[] consumed)
        {
            var recipe = a.recipeExecuteData;
            int duration = recipe.timeSpend;
            int threshold = a.speedOverride * 180 / duration + 1;
            int required = recipe.requireCounts[0];
            int available = a.served[0];
            var needs = a.needs;
            int next = available < required * Math.Max(2, threshold) ? recipe.requires[0] : 0;
            if (needs[0] != next) needs[0] = next;
            if ((needs[1] | needs[2] | needs[3] | needs[4] | needs[5]) != 0)
                needs[1] = needs[2] = needs[3] = needs[4] = needs[5] = 0;

            if (power < 0.1f) return 0;
            if (a.time < duration && a.extraTime < recipe.extraTimeSpend)
            {
                if (a.replicating)
                {
                    a.time += (int)(power * a.speedOverride);
                    a.extraTime += (int)(power * a.extraSpeed);
                    return 1;
                }
                if (available < required || available == 0)
                {
                    if (a.incServed[0] < 0) a.incServed[0] = 0;
                    if (a.time != 0) a.time = 0;
                    return 0;
                }
            }
            // The game still owns every consumption, completion, proliferator
            // split, output capacity check, statistic and register lock.
            return a.InternalUpdate(power, products, consumed);
        }

        // Keep the exact goal test and cadence, but avoid copying a whole
        // assembler (including five managed references) merely to read fields.
        private static IEnumerable<CodeInstruction> ReadInPlace(IEnumerable<CodeInstruction> instructions,
            ILGenerator generator)
        {
            var code = instructions.ToList();
            int i = code.FindIndex(c => c.opcode == OpCodes.Ldelem && Equals(c.operand, typeof(AssemblerComponent)));
            if (i < 0 || !PatchHelpers.StoresLocal(code[i + 1])) return code;
            int slot = PatchHelpers.LocalIndex(code[i + 1]);
            var reads = code.Where(c => PatchHelpers.LoadsLocal(c) && PatchHelpers.LocalIndex(c) == slot).ToList();
            if (reads.Count != 8 || reads.Any(c => code[code.IndexOf(c) + 1].opcode != OpCodes.Ldfld)) return code;
            var reference = generator.DeclareLocal(typeof(AssemblerComponent).MakeByRefType());
            code[i].opcode = OpCodes.Ldelema;
            code[i + 1].operand = reference;
            code[i + 1].opcode = OpCodes.Stloc;
            foreach (var read in reads)
            {
                read.opcode = OpCodes.Ldloc;
                read.operand = reference;
            }
            return code;
        }
    }
}
