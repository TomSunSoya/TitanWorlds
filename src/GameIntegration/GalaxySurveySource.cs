using System;
using System.Collections.Generic;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Preview;

namespace TitanWorlds.GameIntegration
{
    internal static class GalaxySurveySource
    {
        // Run only on an explicit report, never during ordinary finder searches.
        // Do not request scans, generate terrain, or initialize a factory.
        internal static GalaxySurvey Capture(GameData data, GalaxyDependencyIndex index = null, P2Contract imported = null)
        {
            var galaxy = data.galaxy;
            var world = imported ?? P2Runtime.ContractFor(galaxy);
            int level = data.history?.universeObserveLevel ?? 0;
            bool sandbox = data == GameMain.data && GameMain.sandboxToolsEnabled;
            VectorLF3? player = data.mainPlayer?.uPosition;
            VectorLF3 origin = data.localStar?.uPosition ?? player ?? VectorLF3.zero;
            var hosts = new List<GalaxySurvey.SystemInfo>(galaxy.starCount);
            long[] amounts = new long[64];
            var hashes = new HashSet<int>();
            foreach (var star in galaxy.stars)
            {
                if (star?.planets == null || VirtualAnchorRuntime.IsAnchor(star)) continue;
                int members = StarmapFinderDataSource.GetMembers(star, out _, out var central);
                double light = StarmapFinderDataSource.ReportedLuminosity(star, central);
                var view = new SystemPreview(new StarSnapshot
                {
                    Id = star.id, DisplayName = star.displayName, Luminosity = light,
                    X = star.position.x, Y = star.position.y, Z = star.position.z
                }, null, new List<OrbitPreview>(), null, 0, members);
                var host = new GalaxySurvey.SystemInfo(view, (star.uPosition - origin).magnitude / GalaxyData.LY,
                    star.dysonLumino > 0 ? star.dysonLumino : light,
                    data.history?.HasFeatureKey(3000000 + star.id) == true, index?.Get(star.id));
                int[] moons = new int[star.planets.Length];
                foreach (var p in star.planets)
                    if (p?.orbitAroundPlanet is PlanetData parent && (uint)parent.index < (uint)moons.Length)
                        moons[parent.index]++;
                foreach (var p in star.planets)
                {
                    if (p == null) continue;
                    bool factory = p.factory != null;
                    bool gas = p.type == EPlanetType.Gas;
                    double distance = player.HasValue && p.uPosition.sqrMagnitude > 0
                        ? (p.uPosition - player.Value).magnitude : double.PositiveInfinity;
                    bool observed = StarmapFinderDataSource.IsPlanetObserved(level, sandbox, p == data.localPlanet,
                        factory, star == data.localStar, distance);
                    bool scanned = p.scanned || factory;
                    long[] known = null;
                    if (!gas && observed && scanned && p.runtimeVeinGroups != null)
                    {
                        Array.Clear(amounts, 0, amounts.Length);
                        hashes.Clear();
                        if (p.SummarizeVeinAmountsByFilter(ref amounts, hashes, 0)) known = amounts;
                    }
                    host.AddBody(p.id, gas, p.orbitAround > 0, moons[p.index], factory || p.factoryIndex >= 0,
                        observed, scanned, p.realRadius, p.landPercent, known);
                }
                hosts.Add(host);
            }
            return new GalaxySurvey(hosts.ToArray(), level, sandbox, data.gameDesc?.isCombatMode == true,
                world?.ContractSha256, GameMain.gameTick);
        }
    }
}
