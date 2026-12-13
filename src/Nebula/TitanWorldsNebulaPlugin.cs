using System;
using System.IO;
using BepInEx;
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

        public void Export(BinaryWriter w) => HostWorldSync.Export(w);

        public void Import(BinaryReader r) => HostWorldSync.Import(r);

        private void Awake()
        {
            NebulaModAPI.OnMultiplayerGameStarted += HostWorldSync.Clear;
            NebulaModAPI.OnMultiplayerGameEnded += HostWorldSync.Clear;
        }

        private void OnDestroy()
        {
            NebulaModAPI.OnMultiplayerGameStarted -= HostWorldSync.Clear;
            NebulaModAPI.OnMultiplayerGameEnded -= HostWorldSync.Clear;
            HostWorldSync.Clear();
        }
    }
}
