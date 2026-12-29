using TitanWorlds.GameIntegration;
using TitanWorlds.Persistence;

namespace TitanWorlds.Nebula
{
    internal static class LobbyStarCount
    {
        // During SetStarmapGalaxy, UpdateUIDisplay writes the host count to a slider with
        // narrower bounds. Writing the clamped value back would rebuild the starmap
        // recursively and free the galaxy still in use by the outer UpdateUIDisplay.
        internal static bool AllowChange(bool clientLobby, HostWorldSync.Kind? kind) =>
            !clientLobby || GenerationContext.Current != GenerationContext.Preview ||
            !(kind is HostWorldSync.Kind.Settings or HostWorldSync.Kind.Contract);
    }
}
