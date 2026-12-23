using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using TitanWorlds.Compatibility;

namespace TitanWorlds.GameIntegration
{
    internal static class ProductionSteps
    {
        // The parent group verifies InternalUpdate and the assembler layout.
        // The one-item completion additionally relies on the exact zero-inc
        // split and on the two live level-zero tables. Mismatch only disables
        // this branch. No reflection or registration lookup in a device tick.
        internal static volatile bool PlainCompletionEnabled;

        internal static void RefreshCompletion()
        {
            PlainCompletionEnabled = false;
            if (!OptionalPatchGroups.IsAvailable(FeatureId.SingleInputSmelt)) return;
            try
            {
                Type count = typeof(int).MakeByRefType();
                var split = PatchHelpers.DeclaredMethod(typeof(AssemblerComponent), "split_inc_level",
                    new[] { count, count, typeof(int) });
                var method = MethodFingerprint.Compute(split);
                var cargo = MethodFingerprint.ComputeFieldShape(typeof(Cargo), new[] { "incTableMilli", "powerTable" });
                PlainCompletionEnabled = method.Valid && cargo.Valid && !OptionalPatchGroups.Foreign(split) &&
                    method.Digest == "53aab507db07560dd5ffb4689e9bb442d49cbb857063ead6ec0180f184ee7d3a" &&
                    cargo.Digest == "c82b041d28105c669799e7a5cdbb2e614581f4ede53524c53518a865a62b6554";
            }
            catch (Exception)
            {
                // Missing or unreadable optional dependency: native settlement.
                PlainCompletionEnabled = false;
            }
        }

        internal static void InstallSmelt(Harmony harmony, RewriteAudit audit)
        {
            var type = typeof(ProductionSteps);
            PatchHelpers.Transpiler(harmony, typeof(GameLogic), "_assembler_parallel", type, nameof(Combine));
            PatchHelpers.Transpiler(harmony, typeof(FactorySystem), nameof(FactorySystem.GameTick), type, nameof(Combine));
        }

        internal static void InstallGoalRead(Harmony harmony, RewriteAudit audit)
        {
            PatchHelpers.Transpiler(harmony, typeof(GD_ProliferatorIncEffect), "Determine", typeof(ProductionSteps), nameof(ReadInPlace));
        }

        // Validate the two update/store paths and the exact number of power calls
        // before changing any instructions in this method.
        private static IEnumerable<CodeInstruction> Combine(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = instructions.ToList();
            var needs = AccessTools.Method(typeof(AssemblerComponent), "UpdateNeeds");
            var update = AccessTools.Method(typeof(AssemblerComponent), "InternalUpdate");
            var needsField = AccessTools.Field(typeof(AssemblerComponent), nameof(AssemblerComponent.needs));
            var storeNeeds = AccessTools.Method(typeof(ProductionSteps), nameof(StoreNeeds));
            var nativePcState = AccessTools.Method(typeof(AssemblerComponent), "SetPCState",
                new[] { typeof(PowerConsumerComponent[]) });
            var fastPcState = AccessTools.Method(typeof(ProductionSteps), nameof(SetPCState));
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
            if (sites.Count != 2)
                throw new InvalidOperationException("Unexpected assembler worker shape: expected 2 UpdateNeeds/InternalUpdate sites, found " + sites.Count + ".");
            var storeSites = new List<int>();
            for (int i = 4; i < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Stelem_Ref ||
                    !(code[i - 1].opcode == OpCodes.Ldfld && Equals(code[i - 1].operand, needsField)) ||
                    !PatchHelpers.LoadsLocal(code[i - 2]) || !PatchHelpers.LoadsLocal(code[i - 3]) ||
                    !PatchHelpers.LoadsLocal(code[i - 4]) ||
                    DenseFactoryPerformance.Labels(code[i - 1]).Count != 0 ||
                    DenseFactoryPerformance.Labels(code[i]).Count != 0) continue;
                storeSites.Add(i);
            }
            if (storeSites.Count != 2)
                throw new InvalidOperationException("Unexpected assembler worker shape: expected 2 entityNeeds store sites, found " + storeSites.Count + ".");
            var pcSites = new List<int>();
            for (int i = 0; i < code.Count; i++)
                if (code[i].Calls(nativePcState)) pcSites.Add(i);
            int expectedPower = __originalMethod?.DeclaringType == typeof(GameLogic) ? 1 :
                __originalMethod?.DeclaringType == typeof(FactorySystem) ? 2 : -1;
            if (pcSites.Count != expectedPower)
                throw new InvalidOperationException("Unexpected assembler power calls: " + pcSites.Count);
            for (int index = 0; index < sites.Count; index++)
            {
                int updateSite = sites[index];
                int store = storeSites[index];
                int assembler = PatchHelpers.LocalIndex(code[updateSite - 1]);
                if (store <= updateSite + 5 || (index == 0 && store >= sites[1]) ||
                    PatchHelpers.LocalIndex(code[store - 2]) != assembler)
                    throw new InvalidOperationException("Mismatched assembler update and needs store.");
            }
            foreach (int pc in pcSites)
                if (pc < 2 || code[pc].opcode != OpCodes.Call || !PatchHelpers.LoadsLocal(code[pc - 2]) ||
                    !sites.Any(site => PatchHelpers.LocalIndex(code[site - 1]) == PatchHelpers.LocalIndex(code[pc - 2])))
                    throw new InvalidOperationException("Unexpected power-state receiver.");
            foreach (int i in sites)
            {
                for (int j = i - 1; j <= i; j++)
                {
                    code[j].opcode = OpCodes.Nop;
                    code[j].operand = null;
                }
                code[i + 5].operand = AccessTools.Method(typeof(ProductionSteps), nameof(Tick));
            }
            foreach (int i in storeSites)
            {
                // Keep the original by-ref assembler on the stack for the eligibility check.
                code[i - 1].opcode = OpCodes.Nop;
                code[i - 1].operand = null;
                code[i].opcode = OpCodes.Call;
                code[i].operand = storeNeeds;
            }
            foreach (int i in pcSites)
            {
                code[i].operand = fastPcState;
            }
            RewriteAudit.Match(sites.Count + storeSites.Count + pcSites.Count);
            RewriteAudit.Rewrite(sites.Count + storeSites.Count + pcSites.Count);
            return code;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool Eligible(WorldFeatureState.Snapshot world, ref AssemblerComponent a)
        {
            return world != null && world.Active(FeatureId.SingleInputSmelt) &&
                a.recipeType == ERecipeType.Smelt && a.recipeExecuteData?.requires?.Length == 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void StoreNeeds(int[][] entityNeeds, int entityId, ref AssemblerComponent a)
        {
            int[] needs = a.needs;
            if (!Eligible(WorldFeatureState.Published, ref a) || entityNeeds[entityId] != needs)
                entityNeeds[entityId] = needs;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void SetPCState(ref AssemblerComponent a, PowerConsumerComponent[] pcPool)
        {
            if (!Eligible(WorldFeatureState.Published, ref a))
            {
                a.SetPCState(pcPool);
                return;
            }
            ref PowerConsumerComponent pc = ref pcPool[a.pcId];
            if (a.replicating)
            {
                int permillage = 1000 + a.extraPowerRatio;
                long work = pc.workEnergyPerTick;
                long required = permillage == 1000 && work >= long.MinValue / 1000 && work <= long.MaxValue / 1000
                    ? work
                    : work * permillage / 1000;
                if (pc.requiredEnergy != required) pc.requiredEnergy = required;
            }
            else if (pc.requiredEnergy != pc.idleEnergyPerTick)
            {
                pc.requiredEnergy = pc.idleEnergyPerTick;
            }
        }

        [ThreadStatic] private static int _cachedDuration;
        [ThreadStatic] private static int _cachedSpeed;
        [ThreadStatic] private static int _cachedRequired;
        [ThreadStatic] private static int _cachedLimitProduct;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int UpdateCachedLimit(int speed, int duration, int required)
        {
            int threshold = speed * 180 / duration + 1;
            if (threshold < 2) threshold = 2;
            int limitProduct = required * threshold;
            _cachedDuration = duration;
            _cachedSpeed = speed;
            _cachedRequired = required;
            _cachedLimitProduct = limitProduct;
            return limitProduct;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MarkStarved(ref AssemblerComponent a, int time)
        {
            if (a.incServed[0] < 0) a.incServed[0] = 0;
            if (time != 0) a.time = 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MarkSmeltTriggered(WorldFeatureState.Snapshot world)
        {
            WorldFeatureState.MarkTriggered(world, FeatureId.SingleInputSmelt, "single-input smelting took the native-equivalent fast path");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static uint NativeTick(ref AssemblerComponent a, float power, int[] products, int[] consumed)
        {
            a.UpdateNeeds();
            return a.InternalUpdate(power, products, consumed);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint Tick(ref AssemblerComponent a, float power, int[] products, int[] consumed)
        {
            var world = WorldFeatureState.Published;
            if (!Eligible(world, ref a)) return NativeTick(ref a, power, products, consumed);
            if (Volatile.Read(ref world.Triggers.Detail[(int)FeatureId.SingleInputSmelt]) == null)
                MarkSmeltTriggered(world);
            return Smelt(ref a, power, products, consumed);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint Smelt(ref AssemblerComponent a, float power, int[] products, int[] consumed)
        {
            var recipe = a.recipeExecuteData;
            int duration = recipe.timeSpend;
            int speed = a.speedOverride;
            int required = recipe.requireCounts[0];
            int limitProduct = duration == _cachedDuration && speed == _cachedSpeed && required == _cachedRequired
                ? _cachedLimitProduct
                : UpdateCachedLimit(speed, duration, required);
            int available = a.served[0];
            var needs = a.needs;
            int next = available < limitProduct ? recipe.requires[0] : 0;
            if (needs[0] != next) needs[0] = next;
            if ((needs[1] | needs[2] | needs[3] | needs[4] | needs[5]) != 0)
                needs[1] = needs[2] = needs[3] = needs[4] = needs[5] = 0;

            if (power < 0.1f) return 0;
            int time = a.time;
            if (time < duration && a.extraTime < recipe.extraTimeSpend)
            {
                if (a.replicating)
                {
                    a.time = time + (int)(power * speed);
                    a.extraTime += (int)(power * a.extraSpeed);
                    return 1;
                }
                if (available < required || available == 0)
                {
                    MarkStarved(ref a, time);
                    return 0;
                }
            }
            if (time == duration && PlainCompletionEnabled && duration > 0 && power <= 1f &&
                a.replicating && a.extraTime < recipe.extraTimeSpend && required == 1 &&
                available > 0 && a.incServed != null && a.incServed.Length > 0 && a.incServed[0] == 0 && recipe.products?.Length == 1 &&
                recipe.productCounts?.Length == 1 && recipe.productCounts[0] == 1 && recipe.productive && !a.forceAccMode &&
                a.recipeType == ERecipeType.Smelt && recipe.requireCounts.Length == 1 &&
                a.produced[0] < 100 && Cargo.incTableMilli[0] == 0 && Cargo.powerTable[0] == 0)
                return FinishUnsprayed(ref a, power, products, consumed);
            return a.InternalUpdate(power, products, consumed);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static uint FinishUnsprayed(ref AssemblerComponent a, float power, int[] products, int[] consumed)
        {
            a.replicating = false;
            // Non-full single output. Preserve the two separate register locks,
            // their order and the intermediate state visible at each boundary.
            a.produced[0]++;
            var recipe = a.recipeExecuteData;
            lock (products) products[recipe.products[0]]++;
            a.extraSpeed = 0;
            a.speedOverride = a.speed;
            a.extraPowerRatio = 0;
            a.cycleCount++;
            a.time = 0;
            a.served[0]--;
            lock (consumed) consumed[recipe.requires[0]]++;
            a.replicating = true;
            a.time = (int)(power * a.speedOverride);
            return 1;
        }

        // Keep the exact goal test and cadence without copying the whole assembler.
        private static IEnumerable<CodeInstruction> ReadInPlace(IEnumerable<CodeInstruction> instructions,
            ILGenerator generator)
        {
            var code = instructions.ToList();
            int i = code.FindIndex(c => c.opcode == OpCodes.Ldelem && Equals(c.operand, typeof(AssemblerComponent)));
            if (i < 0 || i + 1 >= code.Count || !PatchHelpers.StoresLocal(code[i + 1]))
                throw new InvalidOperationException("Unexpected proliferator goal shape: assembler element store not found.");
            int slot = PatchHelpers.LocalIndex(code[i + 1]);
            var reads = code.Where(c => PatchHelpers.LoadsLocal(c) && PatchHelpers.LocalIndex(c) == slot).ToList();
            if (reads.Count != 8 || reads.Any(c => code.IndexOf(c) + 1 >= code.Count || code[code.IndexOf(c) + 1].opcode != OpCodes.Ldfld))
                throw new InvalidOperationException("Unexpected proliferator goal shape: expected 8 local field reads, found " + reads.Count + ".");
            var reference = generator.DeclareLocal(typeof(AssemblerComponent).MakeByRefType());
            code[i].opcode = OpCodes.Ldelema;
            code[i + 1].operand = reference;
            code[i + 1].opcode = OpCodes.Stloc;
            foreach (var read in reads)
            {
                read.opcode = OpCodes.Ldloc;
                read.operand = reference;
            }
            RewriteAudit.Match(1);
            RewriteAudit.Rewrite(1);
            return code;
        }
    }
}
