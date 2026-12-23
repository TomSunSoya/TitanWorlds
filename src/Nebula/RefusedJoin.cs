using System;
using System.Reflection;
using HarmonyLib;
using NebulaAPI;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.Nebula
{
    /// <summary>
    /// A client that Titan Worlds refuses while it loads the host's game leaves the session: Nebula paused the host
    /// for this join and resumes it only once the client synced or left.
    /// </summary>
    internal static class RefusedJoin
    {
        private static readonly PendingLeave Pending = new PendingLeave();

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(GameData), nameof(GameData.NewGame))
                ?? throw new MissingMethodException(nameof(GameData), nameof(GameData.NewGame)),
                finalizer: new HarmonyMethod(typeof(RefusedJoin), nameof(Finalizer)));
        }

        // A failed new game, not a thrown one: the game's own load failure takes it back to the menu.
        private static Exception Finalizer(Exception __exception, ref bool __result)
        {
            if (!(__exception is TitanWorldsGenerationException) || !LoadingAsClient) return __exception;
            __result = false;
            Pending.Note(NebulaModAPI.MultiplayerSession);
            return null;
        }

        private static bool LoadingAsClient =>
            NebulaModAPI.IsMultiplayerActive && NebulaModAPI.MultiplayerSession is { IsClient: true, IsGameLoaded: false };

        // A frame later, outside the game's start.
        internal static void Update()
        {
            if (!Pending.Take(NebulaModAPI.MultiplayerSession)) return;
            try
            {
                MethodInfo leave = Leave();
                if (leave != null) leave.Invoke(null, null);
                else NebulaModAPI.MultiplayerSession?.Network?.Dispose();
                TitanWorldsPlugin.SafeLogInfo("TW_NEBULA_REFUSED_LEFT");
            }
            catch (Exception e)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_NEBULA_LEAVE_FAILED " + (e.InnerException ?? e));
            }
        }

        // Nebula's own leave, which also ends its session state; NebulaAPI has none, drop this once it has one. Looked up
        // here, as Nebula's assemblies may load after this plugin. Without it the client only closes its connection.
        private static MethodInfo Leave()
        {
            MethodInfo leave = AccessTools.Method("NebulaWorld.Multiplayer:LeaveGame", Type.EmptyTypes);
            if (leave != null && leave.IsStatic) return leave;
            TitanWorldsPlugin.SafeLogWarning("TW_NEBULA_LEAVE_MISSING the refused client only closes its connection");
            return null;
        }

        internal static void Reset() => Pending.Clear();
    }
}
