using System.IO;
using BepInEx;
using HarmonyLib;
using NebulaAPI;
using NebulaAPI.Interfaces;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;

namespace TitanWorlds.Nebula
{
    /// <summary>
    /// Nebula's mod hook, in its own assembly: Nebula finds it through the plugin instance, and the hard
    /// dependency keeps BepInEx from loading this assembly (and so NebulaAPI) when Nebula is absent.
    /// </summary>
    [BepInPlugin(Guid, "Titan Worlds Nebula", TitanWorldsPlugin.PluginVersion)]
    [BepInDependency(TitanWorldsPlugin.Guid)]
    [BepInDependency(NebulaModAPI.API_GUID)]
    public sealed class TitanWorldsNebulaPlugin : BaseUnityPlugin, IMultiplayerModWithSettings
    {
        public const string Guid = "net.titanworlds.plugin.nebula";

        public string Version => HostWorldSync.Version;

        public bool CheckVersion(string hostVersion, string clientVersion) => hostVersion == clientVersion;

        public void Export(BinaryWriter w) => HostWorldSync.Export(w, HostLoaded);

        public void Import(BinaryReader r) => HostWorldSync.Import(r);

        /// <summary>The host's game is loaded: what it exports is the world its clients generate.</summary>
        internal static bool HostLoaded => NebulaModAPI.MultiplayerSession?.IsGameLoaded == true;

        private Harmony _harmony;

        private void Awake()
        {
            NebulaModAPI.RegisterPackets(typeof(TitanWorldsNebulaPlugin).Assembly);
            NebulaModAPI.OnMultiplayerGameEnded += HostWorldSync.Clear;
            NebulaModAPI.OnMultiplayerGameEnded += LobbyStartCheck.Reset;
            NebulaModAPI.OnMultiplayerGameEnded += RefusedJoin.Reset;
            _harmony = new Harmony(Guid);
            LobbyStartCheck.Install(_harmony);
            RefusedJoin.Install(_harmony);
        }

        private void Update() => RefusedJoin.Update();

        private void OnDestroy()
        {
            RefusedJoin.Reset();
            NebulaModAPI.OnMultiplayerGameEnded -= HostWorldSync.Clear;
            NebulaModAPI.OnMultiplayerGameEnded -= LobbyStartCheck.Reset;
            NebulaModAPI.OnMultiplayerGameEnded -= RefusedJoin.Reset;
            _harmony?.UnpatchSelf();
            LobbyStartCheck.Reset();
            HostWorldSync.Clear();
        }
    }
}
