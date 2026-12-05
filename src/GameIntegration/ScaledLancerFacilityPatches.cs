using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledLancerFacilityPatches
    {
        // A factory's native static hash has the same lifetime as its loaded entities.
        private static readonly ConditionalWeakTable<HashSystem, LancerFacilityIndex> Indexes =
            new ConditionalWeakTable<HashSystem, LancerFacilityIndex>();

        private static readonly ConditionalWeakTable<HashSystem, LancerFacilityIndex>.CreateValueCallback CreateIndex =
            _ => new LancerFacilityIndex();

        internal static int Install(Harmony harmony)
        {
            string[] methods =
            {
                nameof(EnemyUnitComponent.ApproachToTargetPoint_SLancer), nameof(EnemyUnitComponent.Attack_SLancer),
                nameof(EnemyUnitComponent.RunBehavior_OrbitTarget_SLancer)
            };
            foreach (string method in methods)
                PatchHelpers.Transpiler(harmony, typeof(EnemyUnitComponent), method,
                    typeof(ScaledLancerFacilityPatches), nameof(UseExactFacilitySearch));
            PatchHelpers.Transpiler(harmony, typeof(TurretComponent), nameof(TurretComponent.CheckEnemyIsInAttackRange),
                typeof(ScaledLancerFacilityPatches), nameof(UseFactoryRadiusForLock));
            Type patch = typeof(ScaledLancerFacilityPatches);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.AddEntityDataWithComponents),
                typeof(EntityData), typeof(int)), postfix: PatchHelpers.Hook(patch, nameof(AfterAdd)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.RemoveEntityWithComponents),
                typeof(int), typeof(bool)), postfix: PatchHelpers.Hook(patch, nameof(AfterRemove)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetTransport),
                nameof(PlanetTransport.RefreshDispenserOnStoragePrebuildBuild), typeof(int)),
                postfix: PatchHelpers.Hook(patch, nameof(AfterDispenserLift)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.Import),
                typeof(int), typeof(GameData), typeof(Stream), typeof(BinaryReader)), postfix: PatchHelpers.Hook(patch, nameof(AfterImport)));
            return methods.Length + 5;
        }

        private static IEnumerable<CodeInstruction> UseExactFacilitySearch(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            bool approach = __originalMethod.Name == nameof(EnemyUnitComponent.ApproachToTargetPoint_SLancer);
            MethodInfo nativeQuery = PatchHelpers.DeclaredMethod(typeof(HashSystem), nameof(HashSystem.GetBucketIdxesInArea),
                typeof(Vector3), typeof(float));
            MethodInfo clearBuckets = PatchHelpers.DeclaredMethod(typeof(HashSystem), nameof(HashSystem.ClearActiveBuckets));
            FieldInfo entityPool = PatchHelpers.DeclaredField(typeof(PlanetFactory), nameof(PlanetFactory.entityPool));
            FieldInfo entityId = PatchHelpers.DeclaredField(typeof(EntityData), nameof(EntityData.id));
            FieldInfo protoId = PatchHelpers.DeclaredField(typeof(EntityData), nameof(EntityData.protoId));

            int query = FindSingle(1, code.Count,
                i => code[i].Calls(nativeQuery) && PatchHelpers.IsFloat(code[i - 1], approach ? 150f : 50f),
                __originalMethod, "facility query");
            int clear = FindSingle(query + 1, code.Count, i => code[i].Calls(clearBuckets),
                __originalMethod, "bucket cleanup");
            int pool = FindSingle(1, query,
                i => code[i].LoadsField(entityPool) && PatchHelpers.LoadsLocal(code[i - 1]) &&
                    PatchHelpers.StoresLocal(code[i + 1]), __originalMethod, "factory entity pool");
            int identity = FindSingle(query + 1, clear - 3,
                i => code[i].LoadsField(entityId) && PatchHelpers.LoadsLocal(code[i - 1]) &&
                    PatchHelpers.LoadsLocal(code[i + 1]) && IsBranch(code[i + 2], OpCodes.Bne_Un, OpCodes.Bne_Un_S),
                __originalMethod, "active entity guard");
            int accept = identity + 3;
            if (!approach)
            {
                if (!PatchHelpers.LoadsLocal(code[accept], PatchHelpers.LocalIndex(code[identity - 1])) ||
                    !code[accept + 1].LoadsField(protoId) || !PatchHelpers.IsInt(code[accept + 2], 2024) ||
                    !IsBranch(code[accept + 3], OpCodes.Ble, OpCodes.Ble_S))
                    throw new InvalidOperationException(__originalMethod.Name + " did not match the native facility prototype guard.");
                accept += 4;
            }

            // The selected ID and entity reference enter the stock success block. That
            // block still sets the aim point, velocity, and skill target in native code.
            Label nativeBuckets = generator.DefineLabel();
            Label found = generator.DefineLabel();
            Label finished = generator.DefineLabel();
            // Harmony's Mono build exposes List<Label> through mscorlib. Use its
            // non-generic list interface while emitting the three branch targets.
            FieldInfo labels = PatchHelpers.DeclaredField(typeof(CodeInstruction), "labels");
            ((IList)labels.GetValue(code[query + 1])).Add(nativeBuckets);
            ((IList)labels.GetValue(code[accept])).Add(found);
            ((IList)labels.GetValue(code[clear + 1])).Add(finished);
            CodeInstruction id = code[identity + 1];
            CodeInstruction entity = code[identity - 1];
            code[query].opcode = code[pool - 1].opcode;
            code[query].operand = code[pool - 1].operand;
            var search = new[]
            {
                new CodeInstruction(OpCodes.Ldarg_2),
                new CodeInstruction(approach ? OpCodes.Ldc_I4_0 : OpCodes.Ldc_I4_1),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(ScaledLancerFacilityPatches), nameof(SelectFacility))),
                StoreLocal(id),
                CopyOp(id),
                new CodeInstruction(OpCodes.Ldc_I4_0),
                new CodeInstruction(OpCodes.Blt, nativeBuckets),
                CopyOp(id),
                new CodeInstruction(OpCodes.Brfalse, finished),
                new CodeInstruction(OpCodes.Ldloc_S, (byte)PatchHelpers.LocalIndex(code[pool + 1])),
                CopyOp(id),
                new CodeInstruction(OpCodes.Ldelema, typeof(EntityData)),
                StoreLocal(entity),
                new CodeInstruction(OpCodes.Br, found)
            };
            code.InsertRange(query + 1, search);
            return code;
        }

        private static int SelectFacility(HashSystem hash, Vector3 center, float range, PlanetFactory factory,
            EnemyDFHiveSystem hive, bool requireWeaponTarget)
        {
            PlanetData planet = factory.planet;
            if (planet == null || planet.type == EPlanetType.Gas || planet.realRadius <= 200f)
            {
                hash.GetBucketIdxesInArea(center, range);
                return -1;
            }

            return Indexes.GetValue(factory.hashSystemStatic, CreateIndex)
                .Select(factory.entityPool, factory.entityCursor, center, range, requireWeaponTarget, ref hive.rtseed);
        }

        private static void AfterAdd(PlanetFactory __instance, int __result) => RefreshEntity(__instance, __result);

        private static void AfterRemove(PlanetFactory __instance, int __0) => RefreshEntity(__instance, __0);

        private static void RefreshEntity(PlanetFactory factory, int id)
        {
            if (factory.hashSystemStatic != null && Indexes.TryGetValue(factory.hashSystemStatic, out var index))
                index.Refresh(factory.entityPool, id);
        }

        private static void AfterDispenserLift(PlanetTransport __instance, int __0)
        {
            if (__0 >= 0 || __instance.factory == null) return;
            __instance.factory.ReadObjectConn(__0, 13, out _, out int movedObjId, out _);
            if (movedObjId > 0) RefreshEntity(__instance.factory, movedObjId);
        }

        internal static void Invalidate(PlanetFactory factory)
        {
            if (factory?.hashSystemStatic != null) Indexes.Remove(factory.hashSystemStatic);
        }

        private static void AfterImport(PlanetFactory __instance) => Invalidate(__instance);

        private static IEnumerable<CodeInstruction> UseFactoryRadiusForLock(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo magnitude = PatchHelpers.DeclaredGetter(typeof(Vector3), nameof(Vector3.magnitude));
            int radius = FindSingle(1, code.Count - 1,
                i => PatchHelpers.IsFloat(code[i], 200f) && code[i - 1].Calls(magnitude) && code[i + 1].opcode == OpCodes.Sub,
                __originalMethod, "sector target altitude");
            code[radius].opcode = OpCodes.Ldarg_1;
            code[radius].operand = null;
            code.Insert(radius + 1, new CodeInstruction(OpCodes.Callvirt, PatchHelpers.DeclaredGetter(typeof(PlanetFactory), nameof(PlanetFactory.planet))));
            code.Insert(radius + 2, new CodeInstruction(OpCodes.Callvirt, PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius))));
            return code;
        }

        private static int FindSingle(int begin, int end, Func<int, bool> match,
            MethodBase native, string anchor)
        {
            int found = -1;
            for (int i = begin; i < end; i++)
            {
                if (!match(i)) continue;
                if (found >= 0)
                    throw new InvalidOperationException(native.Name + " has multiple native anchors for " + anchor + ".");
                found = i;
            }
            if (found < 0) throw new InvalidOperationException(native.Name + " did not match " + anchor + ".");
            return found;
        }

        private static bool IsBranch(CodeInstruction instruction, OpCode wide, OpCode shortForm) =>
            instruction.opcode == wide || instruction.opcode == shortForm;

        private static CodeInstruction CopyOp(CodeInstruction instruction) =>
            new CodeInstruction(instruction.opcode, instruction.operand);

        private static CodeInstruction StoreLocal(CodeInstruction load) =>
            new CodeInstruction(load.opcode == OpCodes.Ldloc_S ? OpCodes.Stloc_S : OpCodes.Stloc, load.operand);
    }
}
