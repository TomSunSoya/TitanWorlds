using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    internal static class MasterNavigation
    {
        internal static void NearestPostfix(GameData __instance, ref StarData nearestStar, ref PlanetData nearestPlanet)
        {
            GalaxyData galaxy = __instance.galaxy;
            Player player = __instance.mainPlayer;
            if (player == null || !MasterGalaxyAdapter.TryGetMemberCount(galaxy, out int memberCount) ||
                DSPGame.IsMenuDemo) return;

            StarData localStar = __instance.localStar;
            bool nativeHostInGroup = nearestStar != null && nearestStar.index >= 0 &&
                nearestStar.index < memberCount && ReferenceEquals(galaxy.stars[nearestStar.index], nearestStar);
            if (!MasterNavigationSearch.ShouldSearch(nativeHostInGroup, __instance.localPlanet != null,
                player.warping, __instance.guideRunning)) return;

            var search = new MasterNavigationSearch();
            VectorLF3 playerPosition = player.uPosition;
            for (int i = 0; i < memberCount; i++)
            {
                StarData host = galaxy.stars[i];
                search.ConsiderHost(host.id, (playerPosition - host.uPosition).magnitude);
                for (int bodyIndex = 0; bodyIndex < host.planetCount; bodyIndex++)
                {
                    PlanetData planet = host.planets[bodyIndex];
                    double surfaceGap = (playerPosition - planet.uPosition).magnitude - planet.realRadius;
                    search.ConsiderPlanet(host.id, planet.id, surfaceGap);
                }
            }

            int localStarId = localStar?.id ?? 0;
            double localStarDistance = localStar == null ? double.PositiveInfinity :
                (playerPosition - localStar.uPosition).magnitude;
            double handoffMargin = MasterDesign.MinimumHostClearanceAu * GalaxyData.AU;
            MasterNavigationChoice choice = search.Resolve(localStarId, nearestStar.id, localStarDistance, handoffMargin);
            nearestStar = galaxy.StarById(choice.StarId);
            nearestPlanet = choice.PlanetId == 0 ? null : galaxy.PlanetById(choice.PlanetId);
        }
    }

    internal readonly struct MasterNavigationChoice
    {
        internal MasterNavigationChoice(int starId, int planetId)
        {
            StarId = starId;
            PlanetId = planetId;
        }

        internal int StarId { get; }
        internal int PlanetId { get; }
    }

    /// <summary>Accumulates the nearest group host and eligible planet without per-tick allocations.</summary>
    internal struct MasterNavigationSearch
    {
        // Same entry distance as GameData.GetNearestStarPlanet with no local planet.
        private const double PlanetEntryDistance = 900;
        private int _closestHostId;
        private double _closestHostDistance;
        private int _planetHostId;
        private int _planetId;
        private double _planetGap;

        // Let vanilla finish leaving any existing planet and reset its relative
        // frame. Choosing another host under the temporary 1000-unit exit
        // threshold could otherwise lose the target in the 900-unit entry step.
        internal static bool ShouldSearch(bool nativeHostInGroup, bool hasLocalPlanet, bool warping, bool guideRunning) =>
            nativeHostInGroup && !hasLocalPlanet && !warping && !guideRunning;

        internal void ConsiderHost(int starId, double distance)
        {
            if (!IsPreferred(starId, distance, _closestHostId,
                _closestHostId == 0 ? double.PositiveInfinity : _closestHostDistance)) return;
            _closestHostId = starId;
            _closestHostDistance = distance;
        }

        internal void ConsiderPlanet(int hostId, int planetId, double surfaceGap)
        {
            if (!IsPreferred(planetId, surfaceGap, _planetId, _planetId == 0 ? PlanetEntryDistance : _planetGap)) return;
            _planetHostId = hostId;
            _planetId = planetId;
            _planetGap = surfaceGap;
        }

        internal MasterNavigationChoice Resolve(int localStarId, int nativeHostId, double localStarDistance,
            double handoffMargin)
        {
            int hostId = _planetHostId != 0 ? _planetHostId : nativeHostId;
            if (_planetHostId == 0 && nativeHostId == localStarId && _closestHostId != 0 &&
                _closestHostDistance + handoffMargin < localStarDistance)
                hostId = _closestHostId;

            // GameData.DetermineLocalPlanet tries ArrivePlanet before LeaveStar.
            // Returning a new host together with its planet could load, then
            // immediately unload it. Let the original game acquire the new host
            // and finish loading it before entering a planet on a later tick.
            return new MasterNavigationChoice(hostId, hostId == localStarId ? _planetId : 0);
        }

        private static bool IsPreferred(int id, double distance, int previousId, double previousDistance) =>
            distance < previousDistance || (distance == previousDistance && previousId != 0 && id < previousId);
    }
}
