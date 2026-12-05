using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    internal static class NewGameDescriptor
    {
        internal static bool SameCombatSetup(GameDesc frozen, GameDesc current) =>
            frozen.isCombatMode == current.isCombatMode &&
            (!current.isCombatMode || frozen.combatSettings == current.combatSettings);

        internal static GameDesc Freeze(GameDesc original, FrozenNewGameSettings settings, int algorithm)
        {
            var frozen = new GameDesc();
            original.CopyTo(frozen);
            // CopyTo omits both seed and goal level. The goal picker sets the latter.
            frozen.galaxyAlgo = settings.VirtualAnchor ? VirtualAnchorContract.CustomGalaxyAlgorithm : algorithm;
            frozen.galaxySeed = settings.Seed;
            frozen.starCount = settings.StarCount;
            if (!frozen.isCombatMode) frozen.combatSettings.SetDefault();
            return frozen;
        }
    }
}
