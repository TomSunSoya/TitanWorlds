using System;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Vanilla allocates PlanetFactory[starCount * 6] in both GameData.NewGame and
    /// GameData.Import. Expanded systems can visit more than six bodies per star, so the
    /// array is grown to the galaxy's real body total before ProductionStatistics, kill
    /// statistics, traffic statistics, the warning system and the thread context derive
    /// their own arrays from factories.Length. The capacity is not a promise that every
    /// factory stays loaded; vanilla lazy loading is preserved.
    /// </summary>
    internal static class FactoryCapacityPatch
    {
        internal static void EnsureCapacity(GameData gameData)
        {
            if (gameData == null || gameData.galaxy == null) return;
            int required = 0;
            if (gameData.galaxy.stars != null)
            {
                foreach (StarData star in gameData.galaxy.stars)
                {
                    if (star != null) required += star.planetCount;
                }
            }
            int current = gameData.factories == null ? 0 : gameData.factories.Length;
            int legacy = CentralMultiStarRuntime.GeneratedStarCount(gameData.galaxy) * 6;
            if (legacy > required) required = legacy;
            if (required <= current) return;
            var resized = new PlanetFactory[required];
            if (gameData.factories != null) Array.Copy(gameData.factories, resized, current);
            gameData.factories = resized;
        }

        internal static void GuardFactoryIndex(GameData gameData, PlanetData planet)
        {
            if (gameData == null || gameData.factories == null) return;
            // GetOrCreateFactory returns an existing factory before it needs a new slot.
            // Only a planet without a factory will consume capacity.
            if (planet != null && planet.factory != null) return;
            if (gameData.factoryCount >= gameData.factories.Length)
            {
                throw new TitanWorldsGenerationException("Capacity", "factories[" + gameData.factoryCount + "]",
                    "the factory array is full; the world contains more bodies than the capacity accounting allowed.");
            }
        }
    }

    internal static class FactoryCapacityInitPatch
    {
        public static void Prefix(GameData _gameData) => FactoryCapacityPatch.EnsureCapacity(_gameData);
    }

    internal static class FactoryIndexGuardPatch
    {
        public static void Prefix(GameData __instance, PlanetData planet) =>
            FactoryCapacityPatch.GuardFactoryIndex(__instance, planet);
    }
}
