using System;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    internal static class PatchHelpers
    {
        internal const BindingFlags DeclaredFlags = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        internal static MethodInfo DeclaredMethod(Type type, string name, params Type[] parameterTypes) =>
            type.GetMethod(name, DeclaredFlags, null, parameterTypes, null)
                ?? throw new MissingMethodException(type.FullName, name);

        internal static MethodInfo DeclaredMethod(Type type, string name) =>
            type.GetMethod(name, DeclaredFlags)
                ?? throw new MissingMethodException(type.FullName, name);

        internal static MethodInfo DeclaredGetter(Type type, string propertyName) =>
            type.GetProperty(propertyName, DeclaredFlags)?.GetGetMethod(true)
                ?? throw new MissingMethodException(type.FullName, "get_" + propertyName);

        internal static FieldInfo DeclaredField(Type type, string fieldName) =>
            type.GetField(fieldName, DeclaredFlags)
                ?? throw new MissingFieldException(type.FullName, fieldName);

        internal static HarmonyMethod Hook(Type patchType, string methodName) =>
            new HarmonyMethod(DeclaredMethod(patchType, methodName));

        internal static void Prefix(Harmony harmony, Type targetType, string targetMethod, Type patchType, string patchMethod) =>
            harmony.Patch(DeclaredMethod(targetType, targetMethod), prefix: Hook(patchType, patchMethod));

        internal static void Postfix(Harmony harmony, Type targetType, string targetMethod, Type patchType, string patchMethod) =>
            harmony.Patch(DeclaredMethod(targetType, targetMethod), postfix: Hook(patchType, patchMethod));

        internal static void Transpiler(Harmony harmony, Type targetType, string targetMethod, Type patchType, string patchMethod) =>
            harmony.Patch(DeclaredMethod(targetType, targetMethod), transpiler: Hook(patchType, patchMethod));

        internal static bool IsFloat(CodeInstruction instruction, float value) =>
            instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float number && number == value;

        internal static bool IsDouble(CodeInstruction instruction, double value) =>
            instruction.opcode == OpCodes.Ldc_R8 && instruction.operand is double number && number == value;

        internal static bool IsInt(CodeInstruction instruction, int value) =>
            (instruction.opcode == OpCodes.Ldc_I4 && instruction.operand is int i && i == value) ||
            (instruction.opcode == OpCodes.Ldc_I4_S && instruction.operand is sbyte s && s == value);

        internal static bool LoadsLocal(CodeInstruction code) =>
            code.opcode == OpCodes.Ldloc_0 || code.opcode == OpCodes.Ldloc_1 || code.opcode == OpCodes.Ldloc_2 ||
            code.opcode == OpCodes.Ldloc_3 || code.opcode == OpCodes.Ldloc_S || code.opcode == OpCodes.Ldloc;

        internal static bool StoresLocal(CodeInstruction code) =>
            code.opcode == OpCodes.Stloc_0 || code.opcode == OpCodes.Stloc_1 || code.opcode == OpCodes.Stloc_2 ||
            code.opcode == OpCodes.Stloc_3 || code.opcode == OpCodes.Stloc_S || code.opcode == OpCodes.Stloc;

        internal static int LocalIndex(CodeInstruction code)
        {
            if (code.opcode == OpCodes.Ldloc_0 || code.opcode == OpCodes.Stloc_0) return 0;
            if (code.opcode == OpCodes.Ldloc_1 || code.opcode == OpCodes.Stloc_1) return 1;
            if (code.opcode == OpCodes.Ldloc_2 || code.opcode == OpCodes.Stloc_2) return 2;
            if (code.opcode == OpCodes.Ldloc_3 || code.opcode == OpCodes.Stloc_3) return 3;
            switch (code.operand)
            {
                case LocalBuilder local: return local.LocalIndex;
                case LocalVariableInfo variable: return variable.LocalIndex;
                case byte value: return value;
                case sbyte value: return value;
                case short value: return value;
                case ushort value: return value;
                case int value: return value;
                default: return -1;
            }
        }

        internal static bool LoadsLocal(CodeInstruction instruction, int slot) =>
            LoadsLocal(instruction) && LocalIndex(instruction) == slot;

        internal static bool StoresLocal(CodeInstruction instruction, int slot) =>
            StoresLocal(instruction) && LocalIndex(instruction) == slot;

        internal static bool IsBranch(CodeInstruction code, bool whenTrue) => whenTrue
            ? code.opcode == OpCodes.Brtrue || code.opcode == OpCodes.Brtrue_S
            : code.opcode == OpCodes.Brfalse || code.opcode == OpCodes.Brfalse_S;

        internal static bool RequiresDysonFacility(BuildPreview preview) => preview?.desc != null &&
            (preview.desc.isEjector || preview.desc.isSilo || preview.desc.gammaRayReceiver);

        internal static bool IsSandboxSailThrow(PlayerMove_Sail sail) =>
            GameMain.sandboxToolsEnabled && GameMain.localPlanet == null &&
            sail.player?.inhandItemId == 1501 && sail.player.inhandItemCount > 0 && VFInput.rtsConfirm.onDown;

        internal static void ShowGameTip(string english, string chinese)
        {
            if (UIRoot.instance?.uiGame?.active == true)
                UIRealtimeTip.Popup(Localization.CurrentLanguageLCID == 2052 ? chinese : english, sound: false);
        }
    }
}
