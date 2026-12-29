using System;
using HarmonyLib;
using NebulaAPI;
using TitanWorlds.GameIntegration;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace TitanWorlds.Nebula
{
    /// <summary>
    /// A lobby client's Start asks the host for its world first and starts only from the answer (see LobbyStart).
    /// The check sits on the start button, because Nebula's ApplySetting prefix ignores a skipped original.
    /// </summary>
    internal static class LobbyStartCheck
    {
        private static readonly LobbyStart State = new LobbyStart();
        private static UIGalaxySelect _owner;
        private static Button _button;
        private static int _index = -1;
        private static bool _warned;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(UIGalaxySelect), "OnStarCountSliderValueChange", new[] { typeof(float) })
                ?? throw new MissingMethodException(nameof(UIGalaxySelect), "OnStarCountSliderValueChange"),
                prefix: new HarmonyMethod(typeof(LobbyStartCheck), nameof(AllowStarCountChange)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(UIGalaxySelect), "_OnOpen", Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(UIGalaxySelect), "_OnOpen"),
                postfix: new HarmonyMethod(typeof(LobbyStartCheck), nameof(Open)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(UIGalaxySelect), "_OnClose", Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(UIGalaxySelect), "_OnClose"),
                postfix: new HarmonyMethod(typeof(LobbyStartCheck), nameof(Close)));
        }

        private static bool AllowStarCountChange(UIGalaxySelect __instance) =>
            LobbyStarCount.AllowChange(InClientLobby(__instance), HostWorldSync.Current?.Kind);

        // The game wires the start button to ApplySetting as a persistent listener: swap it for ours.
        private static void Open(UIGalaxySelect __instance)
        {
            Reset();
            if (!NebulaModAPI.IsMultiplayerActive) return;
            Button button = __instance.startButtonRect.GetComponent<Button>();
            UnityEvent click = button?.onClick;
            for (int i = 0; click != null && i < click.GetPersistentEventCount(); i++)
            {
                if (!ReferenceEquals(click.GetPersistentTarget(i), __instance) || click.GetPersistentMethodName(i) != "ApplySetting")
                    continue;
                click.SetPersistentListenerState(i, UnityEventCallState.Off);
                click.AddListener(Press);
                _owner = __instance;
                _button = button;
                _index = i;
                return;
            }
            if (_warned) return;
            _warned = true;
            TitanWorldsPlugin.SafeLogWarning("TW_NEBULA_LOBBY_CHECK_UNAVAILABLE the start button has no ApplySetting listener");
        }

        private static void Close() => Reset();

        private static void Press()
        {
            UIGalaxySelect owner = _owner;
            if (owner == null) return;
            if (!InClientLobby(owner))
            {
                owner.ApplySetting();
                return;
            }
            if (State.Press(Time.realtimeSinceStartup))
                NebulaModAPI.MultiplayerSession.Network.SendPacket(new WorldCheckRequest { Id = State.PendingId });
        }

        // The start waits for this answer; the host's reason or a redraw reaches the player through the message queue.
        internal static void OnReply(int id, string ids, byte[] world)
        {
            UIGalaxySelect owner = _owner;
            if (owner == null || !InClientLobby(owner)) return;
            LobbyStart.Outcome outcome = State.Reply(id, ids, world, Time.realtimeSinceStartup);
            if (LobbyStart.Message(outcome) is string message) TitanWorldsRuntime.Enqueue(message);
            TitanWorldsPlugin.SafeLogInfo("TW_NEBULA_LOBBY_" + outcome.ToString().ToUpperInvariant());
            if (outcome == LobbyStart.Outcome.Changed)
            {
                // Redrawing also resets Nebula's birth pick, which belongs to the old galaxy.
                HostWorldSync.TrackLobby(GalaxySetupHooks.ReadDescriptor(owner));
                owner.SetStarmapGalaxy();
            }
            else if (outcome == LobbyStart.Outcome.Start)
            {
                owner.ApplySetting();
            }
        }

        internal static void Reset()
        {
            State.Reset();
            if (_button != null && _index >= 0)
            {
                _button.onClick.RemoveListener(Press);
                if (_index < _button.onClick.GetPersistentEventCount())
                    _button.onClick.SetPersistentListenerState(_index, UnityEventCallState.RuntimeOnly);
            }
            _owner = null;
            _button = null;
            _index = -1;
        }

        private static bool InClientLobby(UIGalaxySelect owner) =>
            owner != null && owner.active && HostWorldSync.IsClient && NebulaModAPI.IsMultiplayerActive &&
            NebulaModAPI.MultiplayerSession.IsClient && !NebulaModAPI.MultiplayerSession.IsGameLoaded;
    }
}
