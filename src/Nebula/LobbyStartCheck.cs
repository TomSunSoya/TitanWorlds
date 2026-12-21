using System;
using HarmonyLib;
using NebulaAPI;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using UnityEngine.Events;
using UnityEngine.UI;

namespace TitanWorlds.Nebula
{
    /// <summary>
    /// A lobby client's Start also asks the host for its world: the imported one may predate a later preview. The
    /// request goes out right before Nebula's start request on the same connection, so the host answers it first and
    /// the client holds the host's world before it generates; Start itself stays immediate. The check sits on the
    /// start button, because Nebula's ApplySetting prefix ignores a skipped original.
    /// </summary>
    internal static class LobbyStartCheck
    {
        private static UIGalaxySelect _awaiting;
        private static UIGalaxySelect _owner;
        private static Button _button;
        private static int _index = -1;
        private static bool _warned;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(UIGalaxySelect), "_OnOpen", Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(UIGalaxySelect), "_OnOpen"),
                postfix: new HarmonyMethod(typeof(LobbyStartCheck), nameof(Open)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(UIGalaxySelect), "_OnClose", Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(UIGalaxySelect), "_OnClose"),
                postfix: new HarmonyMethod(typeof(LobbyStartCheck), nameof(Close)));
        }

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
            if (InClientLobby(owner) && HostWorldSync.Current.Kind != HostWorldSync.Kind.Contract)
            {
                _awaiting = owner;
                NebulaModAPI.MultiplayerSession.Network.SendPacket(new WorldCheckRequest());
            }
            owner.ApplySetting();
        }

        // Arrives before the host's answer to the start; an unsupported world shows its reason and the generation refuses it.
        internal static void OnReply(string ids, byte[] world)
        {
            UIGalaxySelect owner = _awaiting;
            _awaiting = null;
            if (owner == null || !ReferenceEquals(owner, _owner) || !HostWorldSync.IsClient ||
                NebulaModAPI.MultiplayerSession?.IsGameLoaded != false) return;
            if (!HostWorldSync.NeedsRefresh(HostWorldSync.Current, HostWorldSync.SplitIds(ids))) return;
            TitanWorldsPlugin.SafeLogInfo("TW_NEBULA_LOBBY_REFRESH");
            HostWorldSync.Import(world);
        }

        internal static void Reset()
        {
            _awaiting = null;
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
