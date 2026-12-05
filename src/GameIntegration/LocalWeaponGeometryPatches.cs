using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class LocalWeaponGeometryPatches
    {
        internal static int Install(Harmony harmony)
        {
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(LocalLaserContinuous), nameof(LocalLaserContinuous.TickSkillLogic),
                typeof(SkillSystem), typeof(PlanetFactory[])), transpiler: PatchHelpers.Hook(typeof(LocalWeaponGeometryPatches), nameof(ContinuousLaser)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(LocalGeneralProjectile), nameof(LocalGeneralProjectile.TickSkillLogic),
                typeof(SkillSystem)), transpiler: PatchHelpers.Hook(typeof(LocalWeaponGeometryPatches), nameof(Projectile)));
            return 2;
        }

        private static IEnumerable<CodeInstruction> ContinuousLaser(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            Type vector = typeof(Vector3).MakeByRefType();
            MethodInfo sphere = PatchHelpers.DeclaredMethod(typeof(Phys), nameof(Phys.RayCastSphere), vector, vector,
                typeof(float), vector, typeof(float), typeof(RCHCPU).MakeByRefType());
            int radius = Unique(code, __originalMethod, i => PatchHelpers.IsFloat(code[i], 198.5f) &&
                code[i - 1].opcode == OpCodes.Ldloca_S && code[i + 1].opcode == OpCodes.Ldloca_S && code[i + 2].Calls(sphere));
            code.InsertRange(radius + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(LocalLaserContinuous), nameof(LocalLaserContinuous.astroId))),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(LocalWeaponGeometryPatches), nameof(LaserRadius)))
            });
            return code;
        }

        private static IEnumerable<CodeInstruction> Projectile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            int threshold = Unique(code, __originalMethod, i => PatchHelpers.IsFloat(code[i], 39006.25f) &&
                code[i - 1].opcode == OpCodes.Add && (code[i + 1].opcode == OpCodes.Bge_Un || code[i + 1].opcode == OpCodes.Bge_Un_S));
            FieldInfo factories = PatchHelpers.DeclaredField(typeof(SkillSystem), nameof(SkillSystem.astroFactories));
            FieldInfo astro = PatchHelpers.DeclaredField(typeof(LocalGeneralProjectile), nameof(LocalGeneralProjectile.astroId));
            int factory = Unique(code, __originalMethod, i => code[i - 1].LoadsField(astro) &&
                code[i].opcode == OpCodes.Ldelem_Ref && PatchHelpers.StoresLocal(code[i + 1]));
            if (factory < 3 || !code[factory - 3].LoadsField(factories) || factory >= threshold)
                throw new InvalidOperationException("Unexpected projectile factory acquisition in " + __originalMethod);
            code.InsertRange(threshold + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldloc_S, (byte)PatchHelpers.LocalIndex(code[factory + 1])),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(LocalWeaponGeometryPatches), nameof(ProjectileThreshold)))
            });
            return code;
        }

        internal static float LaserRadius(float stockRadius, SkillSystem skillSystem, int astroId)
        {
            PlanetFactory[] factories = skillSystem.astroFactories;
            PlanetFactory factory = factories != null && (uint)astroId < (uint)factories.Length ? factories[astroId] : null;
            return ScaledGroundCombatPatches.RadiusOnFactory(stockRadius, factory);
        }

        internal static float ProjectileThreshold(float stockThreshold, PlanetFactory factory)
        {
            float radius = ScaledGroundCombatPatches.RadiusOnFactory(197.5f, factory);
            return radius == 197.5f ? stockThreshold : radius * radius;
        }

        private static int Unique(List<CodeInstruction> code, MethodBase target, Func<int, bool> matches)
        {
            int result = -1;
            for (int i = 1; i < code.Count - 2; i++)
            {
                if (!matches(i)) continue;
                if (result >= 0) throw new InvalidOperationException("Ambiguous local weapon geometry in " + target);
                result = i;
            }
            if (result < 0) throw new InvalidOperationException("Missing local weapon geometry in " + target);
            return result;
        }
    }
}
