using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledGroundCombatPatches
    {
        internal static int Install(Harmony harmony)
        {
            Type[] playerArgs =
            {
                typeof(PlanetFactory), typeof(Mecha), typeof(PrefabDesc), typeof(CraftData).MakeByRefType(),
                typeof(CombatSettings).MakeByRefType(), typeof(CombatUpgradeData).MakeByRefType()
            };
            foreach (string name in new[]
            {
                nameof(UnitComponent.RunBehavior_Engage_AttackLaser_Ground),
                nameof(UnitComponent.RunBehavior_Engage_AttackPlasma_Ground),
                nameof(UnitComponent.RunBehavior_Engage_DefenseShield_Ground)
            })
                Patch(typeof(UnitComponent), name, nameof(AdaptStoredEngagementBand), playerArgs);

            Type[] enemyArgs = { typeof(PlanetFactory), typeof(EnemyData).MakeByRefType() };
            Patch(typeof(EnemyUnitComponent), nameof(EnemyUnitComponent.RunBehavior_Engage_GRanger),
                nameof(AdaptStoredEngagementBand), enemyArgs);
            Patch(typeof(EnemyUnitComponent), nameof(EnemyUnitComponent.RunBehavior_Engage_GRaider),
                nameof(AdaptInlineEngagementBand), enemyArgs);
            Patch(typeof(EnemyUnitComponent), nameof(EnemyUnitComponent.RunBehavior_Engage_GGuardian),
                nameof(AdaptInlineEngagementBand), enemyArgs);
            Patch(typeof(DFGTurretComponent), nameof(DFGTurretComponent.Aim), nameof(AdaptBaseTurretHorizon),
                typeof(PlanetFactory), typeof(DFGBaseComponent), typeof(EnemyBuilderComponent[]), typeof(EAggressiveLevel), typeof(int));
            Patch(typeof(LocalLaserOneShot), nameof(LocalLaserOneShot.TickSkillLogic), nameof(AdaptLocalLaserHorizon),
                typeof(SkillSystem), typeof(PlanetFactory[]));
            return 8;

            void Patch(Type type, string name, string transform, params Type[] args) =>
                harmony.Patch(PatchHelpers.DeclaredMethod(type, name, args),
                    transpiler: PatchHelpers.Hook(typeof(ScaledGroundCombatPatches), transform));
        }

        internal static float RadiusOnFactory(float nativeRadius, PlanetFactory factory)
        {
            const float vanillaRadius = 200f;
            PlanetData planet = factory?.planet;
            float radius = planet?.realRadius ?? vanillaRadius;
            return planet?.type != EPlanetType.Gas && radius > 0f && !float.IsInfinity(radius)
                ? radius + (nativeRadius - vanillaRadius)
                : nativeRadius;
        }

        private static IEnumerable<CodeInstruction> AdaptStoredEngagementBand(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            int upper = FindUnique(code, __originalMethod, "stored engagement band", 0, 3, i =>
                PatchHelpers.IsFloat(code[i], 225f) && PatchHelpers.StoresLocal(code[i + 1]) &&
                PatchHelpers.IsFloat(code[i + 2], 212f) && PatchHelpers.StoresLocal(code[i + 3]));
            BindRadius(code, upper + 2, new CodeInstruction(OpCodes.Ldarg_1));
            BindRadius(code, upper, new CodeInstruction(OpCodes.Ldarg_1));
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptInlineEngagementBand(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            bool guardian = __originalMethod.Name == nameof(EnemyUnitComponent.RunBehavior_Engage_GGuardian);
            int upper = FindBound(guardian ? 255f : 206f, OpCodes.Ble_Un, OpCodes.Ble_Un_S);
            int lower = FindBound(guardian ? 228f : 202f, OpCodes.Bge_Un, OpCodes.Bge_Un_S);
            foreach (int index in new[] { lower + 2, lower, upper + 2, upper })
                BindRadius(code, index, new CodeInstruction(OpCodes.Ldarg_1));
            return code;

            // Each bound is used in both the radial comparison and its correction.
            int FindBound(float radius, OpCode branch, OpCode shortBranch) =>
                FindUnique(code, __originalMethod, "inline engagement bound " + radius, 3, 5, i =>
                    PatchHelpers.LoadsLocal(code[i - 3]) && PatchHelpers.LoadsLocal(code[i - 2]) &&
                    code[i - 1].opcode == OpCodes.Add && PatchHelpers.IsFloat(code[i], radius) &&
                    (code[i + 1].opcode == branch || code[i + 1].opcode == shortBranch) &&
                    PatchHelpers.IsFloat(code[i + 2], radius) &&
                    PatchHelpers.LoadsLocal(code[i + 3], PatchHelpers.LocalIndex(code[i - 3])) &&
                    code[i + 4].opcode == OpCodes.Sub &&
                    PatchHelpers.StoresLocal(code[i + 5], PatchHelpers.LocalIndex(code[i - 2])));
        }

        private static IEnumerable<CodeInstruction> AdaptBaseTurretHorizon(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo ray = PatchHelpers.DeclaredMethod(typeof(Phys), nameof(Phys.RayCastSphere),
                typeof(Vector3), typeof(Vector3), typeof(float), typeof(Vector3), typeof(float));
            MethodInfo zero = PatchHelpers.DeclaredGetter(typeof(Vector3), nameof(Vector3.zero));
            int sphere = FindUnique(code, __originalMethod, "base turret horizon sphere", 2, 1, i =>
                PatchHelpers.IsFloat(code[i - 2], 200f) && code[i - 1].Calls(zero) &&
                PatchHelpers.IsFloat(code[i], 197.6f) && code[i + 1].Calls(ray));
            BindRadius(code, sphere, new CodeInstruction(OpCodes.Ldarg_1));
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptLocalLaserHorizon(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo factories = PatchHelpers.DeclaredField(typeof(SkillSystem), nameof(SkillSystem.astroFactories));
            FieldInfo astroId = PatchHelpers.DeclaredField(typeof(LocalLaserOneShot), nameof(LocalLaserOneShot.astroId));
            int factoryStore = FindUnique(code, __originalMethod, "skill's astro factory local", 5, 0, i =>
                code[i - 5].opcode == OpCodes.Ldarg_1 && code[i - 4].LoadsField(factories) &&
                code[i - 3].opcode == OpCodes.Ldarg_0 && code[i - 2].LoadsField(astroId) &&
                code[i - 1].opcode == OpCodes.Ldelem_Ref && code[i].opcode == OpCodes.Stloc_S);
            Type vectorRef = typeof(Vector3).MakeByRefType();
            MethodInfo ray = PatchHelpers.DeclaredMethod(typeof(Phys), nameof(Phys.RayCastSphere),
                vectorRef, vectorRef, typeof(float), vectorRef, typeof(float), typeof(RCHCPU).MakeByRefType());
            int sphere = FindUnique(code, __originalMethod, "local laser horizon sphere", 1, 2, i =>
                code[i - 1].opcode == OpCodes.Ldloca_S && PatchHelpers.IsFloat(code[i], 197.5f) &&
                code[i + 1].opcode == OpCodes.Ldloca_S && code[i + 2].Calls(ray));
            BindRadius(code, sphere, new CodeInstruction(OpCodes.Ldloc_S, code[factoryStore].operand));
            return code;
        }

        private static int FindUnique(List<CodeInstruction> code, MethodBase method, string site,
            int before, int after, Func<int, bool> matches)
        {
            int index = -1;
            for (int i = before; i < code.Count - after; i++)
            {
                if (!matches(i)) continue;
                if (index != -1)
                    throw new InvalidOperationException(method.DeclaringType.Name + "." + method.Name + ": ambiguous " + site);
                index = i;
            }
            if (index == -1)
                throw new InvalidOperationException(method.DeclaringType.Name + "." + method.Name + ": missing " + site);
            return index;
        }

        private static void BindRadius(List<CodeInstruction> code, int index, CodeInstruction factoryLoad)
        {
            code.Insert(index + 1, factoryLoad);
            code.Insert(index + 2, new CodeInstruction(OpCodes.Call,
                PatchHelpers.DeclaredMethod(typeof(ScaledGroundCombatPatches), nameof(RadiusOnFactory))));
        }
    }
}
