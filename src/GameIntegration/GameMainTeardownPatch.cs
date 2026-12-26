using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Retain native teardown when a refused load fails before the player and history are initialized.</summary>
    internal static class GameMainTeardownPatch
    {
        internal static int Install(Harmony harmony)
        {
            var teardown = typeof(GameMainTeardownPatch);
            MethodInfo gameMain = AccessTools.DeclaredMethod(typeof(GameMain), "OnDestroy", Type.EmptyTypes);
            MethodInfo gameData = AccessTools.DeclaredMethod(typeof(GameData), nameof(GameData.Destroy), Type.EmptyTypes);
            if (gameMain == null || gameData == null)
                throw new InvalidOperationException("The verified game teardown methods were not found.");

            harmony.Patch(gameMain, transpiler: new HarmonyMethod(teardown, nameof(GuardPlayerController)));
            harmony.Patch(gameData, transpiler: new HarmonyMethod(teardown, nameof(GuardHistoryUnregister)),
                postfix: new HarmonyMethod(teardown, nameof(AfterGameDataDestroy)));

            // On 29659, the menu demo can be destroyed one frame before the
            // sector renderer unsubscribes from MainCamera.onPostRenderLate.
            if (!SupportsSectorGuard(TitanWorldsPlugin.Identity)) return 2;
            var render = AccessTools.DeclaredMethod(typeof(SectorModel), "OnCameraPostRender",
                new[] { typeof(UnityEngine.Camera) });
            if (render == null || render.IsStatic || render.ReturnType != typeof(void))
                throw new InvalidOperationException("Missing verified sector post-render callback.");
            harmony.Patch(render, prefix: new HarmonyMethod(teardown, nameof(BeforeSectorPostRender))
                { priority = Priority.Last });
            return 3;
        }

        internal static bool SupportsSectorGuard(BuildIdentity identity) =>
            identity != null && identity.StaticVerified && identity.ExactAssemblyMatched && identity.AssemblyBuild == 29659;

        // Only skip the player-dependent callback in the gap between worlds.
        // Never suppress an exception from a live world's rendering path.
        internal static bool BeforeSectorPostRender() =>
            AllowSectorPostRender(TitanWorldsPlugin.ExactBuildMatched, GameMain.data);

        internal static bool AllowSectorPostRender(bool verified, GameData data) => !verified || data != null;

        internal static void AfterGameDataDestroy(GameData __instance)
        {
            if (GameMain.data == null || ReferenceEquals(__instance, GameMain.data))
                P2Runtime.PublishWorld(null);
        }

        private static IEnumerable<CodeInstruction> GuardPlayerController(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceCalls(instructions, AccessTools.PropertyGetter(typeof(Player), nameof(Player.controller)),
                OpCodes.Call, AccessTools.PropertyGetter(typeof(GameMain), nameof(GameMain.mainPlayer)),
                nameof(ControllerOrNull), 2, "GameMain.OnDestroy");
        }

        private static IEnumerable<CodeInstruction> GuardHistoryUnregister(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceCalls(instructions, AccessTools.DeclaredMethod(typeof(GameHistoryData), nameof(GameHistoryData.UnregEvents),
                Type.EmptyTypes), OpCodes.Ldfld, AccessTools.DeclaredField(typeof(GameData), nameof(GameData.history)),
                nameof(UnregisterInitializedHistory), 1, "GameData.Destroy");
        }

        private static IEnumerable<CodeInstruction> ReplaceCalls(IEnumerable<CodeInstruction> instructions,
            MethodInfo target, OpCode receiverOpcode, MemberInfo receiver, string helperName, int expectedCount, string source)
        {
            MethodInfo helper = AccessTools.DeclaredMethod(typeof(GameMainTeardownPatch), helperName);
            if (target == null || receiver == null || helper == null)
                throw new InvalidOperationException("Could not resolve the verified teardown calls for " + source + ".");

            var patched = new List<CodeInstruction>(instructions);
            int replaced = 0;
            for (int i = 1; i < patched.Count; i++)
            {
                CodeInstruction instruction = patched[i];
                if (instruction.opcode != OpCodes.Callvirt || !target.Equals(instruction.operand)) continue;
                CodeInstruction previous = patched[i - 1];
                if (previous.opcode != receiverOpcode || !receiver.Equals(previous.operand))
                    throw new InvalidOperationException(source + " teardown receiver changed.");
                // The helper consumes the receiver and returns the same type as the original call.
                // Keep the instruction's labels and exception blocks in place.
                instruction.opcode = OpCodes.Call;
                instruction.operand = helper;
                replaced++;
            }
            if (replaced != expectedCount)
                throw new InvalidOperationException(source + " teardown signature changed: expected " + expectedCount +
                    " guarded calls, found " + replaced + ".");
            return patched;
        }

        internal static PlayerController ControllerOrNull(Player player) => player?.controller;

        internal static void UnregisterInitializedHistory(GameHistoryData history)
        {
            if (history?.gameData != null) history.UnregEvents();
        }
    }
}
