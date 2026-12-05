using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Keep native editor bookkeeping on an ordinary star when star zero is a virtual anchor.</summary>
    internal static class VirtualAnchorDysonUi
    {
        internal static int Install(Harmony harmony)
        {
            foreach (string name in new[]
            {
                nameof(UIDETopFunction.ResetDysonComboBox),
                nameof(UIDETopFunction.RefreshDysonComboBox),
                nameof(UIDETopFunction.UpdateViewStar)
            })
            {
                MethodInfo target = AccessTools.DeclaredMethod(typeof(UIDETopFunction), name, Type.EmptyTypes) ??
                    throw new MissingMethodException(typeof(UIDETopFunction).FullName, name);
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(VirtualAnchorDysonUi), nameof(UseOrdinaryFallback)));
            }
            MethodInfo open = typeof(UIDysonEditor).GetMethod("_OnOpen",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null) ??
                throw new MissingMethodException(typeof(UIDysonEditor).FullName, "_OnOpen");
            harmony.Patch(open, transpiler: new HarmonyMethod(typeof(VirtualAnchorDysonUi), nameof(UseOrdinaryFallback)));
            return 4;
        }

        private static IEnumerable<CodeInstruction> UseOrdinaryFallback(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            const BindingFlags instance = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            MethodInfo create = typeof(GameData).GetMethod(nameof(GameData.CreateDysonSphere), instance,
                null, new[] { typeof(int) }, null);
            FieldInfo spheres = typeof(GameData).GetField(nameof(GameData.dysonSpheres), instance);
            FieldInfo stars = typeof(GalaxyData).GetField(nameof(GalaxyData.stars), instance);
            MethodInfo preferred = typeof(VirtualAnchorDysonUi).GetMethod(nameof(PreferredStarIndex),
                BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            if (create == null || spheres == null || stars == null || preferred == null)
                throw new MissingMemberException("The verified native Dyson UI fallback members were not found.");
            int replaced = 0;
            for (int i = 1; i + 1 < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Ldc_I4_0) continue;
                bool createFallback = code[i + 1].opcode == OpCodes.Callvirt && create.Equals(code[i + 1].operand);
                bool arrayFallback = code[i + 1].opcode == OpCodes.Ldelem_Ref &&
                    code[i - 1].opcode == OpCodes.Ldfld &&
                    (spheres.Equals(code[i - 1].operand) || stars.Equals(code[i - 1].operand));
                if (!createFallback && !arrayFallback) continue;
                // The helper has the same stack effect as the integer literal.
                // Changing the instruction in place retains labels and blocks.
                code[i].opcode = OpCodes.Call;
                code[i].operand = preferred;
                replaced++;
            }
            int expected = __originalMethod.DeclaringType == typeof(UIDysonEditor) ? 1 :
                __originalMethod.Name == nameof(UIDETopFunction.UpdateViewStar) ? 2 : 3;
            if (replaced != expected)
                throw new InvalidOperationException(__originalMethod.Name + " default Dyson indices changed. Expected " +
                    expected + ", found " + replaced + ".");
            return code;
        }

        internal static int PreferredStarIndex() => PreferredStarIndex(GameMain.data);

        internal static int PreferredStarIndex(GameData data)
        {
            StarData[] stars = data?.galaxy?.stars;
            if (stars == null || stars.Length == 0 || !VirtualAnchorRuntime.IsAnchor(stars[0])) return 0;
            for (int i = 1; i < stars.Length; i++)
                if (stars[i] != null && !VirtualAnchorRuntime.IsAnchor(stars[i])) return i;
            throw new InvalidOperationException("The virtual-anchor galaxy has no ordinary star for native Dyson UI bookkeeping.");
        }
    }
}
