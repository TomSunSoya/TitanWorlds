using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class EnemyPitAnchorPatch
    {
        internal static int Install(Harmony harmony)
        {
            PatchHelpers.Transpiler(harmony, typeof(UIEnemyBriefInfo), "_OnUpdate", typeof(EnemyPitAnchorPatch), nameof(Rewrite));
            return 1;
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo normal = PatchHelpers.DeclaredGetter(typeof(Vector3), nameof(Vector3.normalized));
            MethodInfo multiply = PatchHelpers.DeclaredMethod(typeof(Vector3), "op_Multiply", typeof(Vector3), typeof(float));
            int anchor = code.FindIndex(i => PatchHelpers.IsFloat(i, 201f));
            if (anchor < 1 || anchor >= code.Count - 1 || anchor != code.FindLastIndex(i => PatchHelpers.IsFloat(i, 201f)) ||
                !code[anchor - 1].Calls(normal) || !code[anchor + 1].Calls(multiply))
                throw new InvalidOperationException("Unexpected drilling pit anchor in " + __originalMethod);
            code.InsertRange(anchor + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(EnemyPitAnchorPatch), nameof(AnchorRadius)))
            });
            return code;
        }

        private static float AnchorRadius(float stockRadius, UIEnemyBriefInfo window)
        {
            PlanetFactory[] factories = window.sector?.skillSystem?.astroFactories;
            int astroId = window.enemyInfo.astroId;
            PlanetFactory factory = factories != null && (uint)astroId < (uint)factories.Length ? factories[astroId] : null;
            return ResolveRadius(stockRadius, factory);
        }

        internal static float ResolveRadius(float stockRadius, PlanetFactory factory) =>
            ScaledGroundCombatPatches.RadiusOnFactory(stockRadius, factory);
    }
}
