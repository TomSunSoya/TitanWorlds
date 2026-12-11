using System;
using System.Collections.Generic;
using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    internal sealed class StarmapFinderDataSource
    {
        private readonly List<StarData> scanCandidates = new List<StarData>();
        private readonly HashSet<int> veinHashes = new HashSet<int>();
        private long[] veinAmounts = new long[64];
        private bool[] withinSixLy = Array.Empty<bool>();
        private GalaxyData capturedGalaxy;
        private PlanetData capturedLocalPlanet;
        private StarData capturedLocalStar;
        private int capturedFactoryCount;
        private VectorLF3 capturedOrigin;
        internal int ObservationLevel { get; private set; }
        internal bool Sandbox { get; private set; }

        internal static bool IsPlanetObserved(int level, bool sandbox, bool localPlanet, bool hasFactory,
            bool localStar, double starDistanceFromPlayer) =>
            sandbox || level >= 4 || (level >= 1 && (localPlanet || hasFactory)) ||
            (level >= 2 && localStar) || (level >= 3 && starDistanceFromPlayer < 6 * GalaxyData.LY);

        internal IReadOnlyList<StarmapFinderEntry> Capture()
        {
            scanCandidates.Clear();
            GalaxyData galaxy = GameMain.galaxy;
            capturedGalaxy = galaxy;
            capturedLocalPlanet = GameMain.localPlanet;
            capturedLocalStar = GameMain.localStar;
            capturedFactoryCount = GameMain.data?.factoryCount ?? 0;
            ObservationLevel = GameMain.history?.universeObserveLevel ?? 0;
            Sandbox = GameMain.sandboxToolsEnabled;
            if (galaxy?.stars == null) return Array.Empty<StarmapFinderEntry>();

            VectorLF3? playerPosition = GameMain.mainPlayer?.uPosition;
            capturedOrigin = capturedLocalStar?.uPosition ?? playerPosition ??
                galaxy.StarById(galaxy.birthStarId)?.uPosition ?? VectorLF3.zero;
            if (withinSixLy.Length != galaxy.stars.Length) withinSixLy = new bool[galaxy.stars.Length];
            var entries = new List<StarmapFinderEntry>(galaxy.starCount * 8);
            foreach (StarData star in galaxy.stars)
            {
                if (star?.planets == null) continue;
                double playerDistance = playerPosition.HasValue
                    ? (star.uPosition - playerPosition.Value).magnitude : double.PositiveInfinity;
                withinSixLy[star.index] = playerDistance < 6 * GalaxyData.LY;
                double distanceLy = (star.uPosition - capturedOrigin).magnitude / GalaxyData.LY;
                bool anchor = VirtualAnchorRuntime.IsAnchor(star);
                string starName = anchor ? VirtualAnchorPresentation.AnchorName() : star.displayName;
                string typeName = anchor ? VirtualAnchorPresentation.AnchorType() : star.typeString;
                string spectrum = star.spectr.ToString();
                int members = GetMembers(star, out StarData[] memberStars);
                var features = anchor ? StarmapStarFeatureFlags.None : Classify(star);
                for (int i = 0; i < members && memberStars != null; i++)
                    features |= Classify(memberStars[i]);

                var moons = new int[star.planets.Length];
                foreach (PlanetData body in star.planets)
                    if (body?.orbitAroundPlanet is PlanetData parent && (uint)parent.index < (uint)moons.Length)
                        moons[parent.index]++;

                bool needsScan = false;
                foreach (PlanetData planet in star.planets)
                {
                    if (planet == null) continue;
                    bool hasFactory = planet.factory != null;
                    bool observed = IsPlanetObserved(ObservationLevel, Sandbox, planet == capturedLocalPlanet,
                        hasFactory, star == capturedLocalStar, playerDistance);
                    bool scanned = planet.scanned || hasFactory;
                    needsScan |= observed && !scanned;
                    bool gas = planet.type == EPlanetType.Gas;
                    entries.Add(new StarmapFinderEntry
                    {
                        StarId = star.id, StarIndex = star.index, StarName = starName, StarTypeName = typeName,
                        StarSpectrum = spectrum, StarLuminosity = star.luminosity, StarDysonLumino = star.dysonLumino,
                        StarDistanceLy = distanceLy, StarMemberCount = members, StarFeatures = features,
                        IsVirtualAnchor = anchor, PlanetId = planet.id, PlanetName = planet.displayName,
                        IsGas = gas, IsIceGiant = gas && IsIceGiant(planet.gasItems),
                        IsMoon = planet.orbitAround > 0, IsBirth = planet.id == galaxy.birthPlanetId,
                        ParentPlanetId = planet.orbitAroundPlanet?.id ?? 0,
                        ParentPlanetName = planet.orbitAroundPlanet?.displayName, OrbitIndex = planet.orbitIndex,
                        DirectMoonCount = moons[planet.index], RealRadius = planet.realRadius,
                        ThemeId = planet.theme, ThemeName = planet.typeString, WaterItemId = planet.waterItemId,
                        Singularities = (StarmapSingularityFlags)planet.singularity,
                        WindStrength = planet.windStrength, SolarLuminosity = planet.luminosity,
                        Observed = observed, Scanned = scanned,
                        VeinTypeMask = observed && scanned && !gas ? VeinMask(planet) : 0,
                        GasItemMask = observed && gas ? GasMask(planet.gasItems) : 0
                    });
                }
                if (needsScan) scanCandidates.Add(star);
            }
            return entries;
        }

        internal bool ContextChanged()
        {
            if (GameMain.galaxy != capturedGalaxy || GameMain.localPlanet != capturedLocalPlanet ||
                GameMain.localStar != capturedLocalStar || GameMain.sandboxToolsEnabled != Sandbox ||
                (GameMain.history?.universeObserveLevel ?? 0) != ObservationLevel ||
                (GameMain.data?.factoryCount ?? 0) != capturedFactoryCount) return true;
            VectorLF3? playerPosition = GameMain.mainPlayer?.uPosition;
            if (!playerPosition.HasValue || capturedGalaxy?.stars == null) return false;
            // Between stars the distance column uses the player's position, displayed to one decimal LY.
            if (capturedLocalStar == null && (playerPosition.Value - capturedOrigin).magnitude >= 0.05 * GalaxyData.LY)
                return true;
            if (Sandbox || ObservationLevel != 3) return false;
            foreach (StarData star in capturedGalaxy.stars)
                if (star?.planets != null && ((star.uPosition - playerPosition.Value).magnitude < 6 * GalaxyData.LY)
                    != withinSixLy[star.index]) return true;
            return false;
        }

        internal void RequestScanObserved()
        {
            // The native scan queue rejects duplicates and processes unloaded copies on its scan thread.
            foreach (StarData star in scanCandidates)
                if (star.galaxy == GameMain.galaxy) PlanetModelingManager.RequestScanStar(star);
        }

        internal static int GetMembers(StarData star, out StarData[] members)
        {
            if (CentralMultiStarRuntime.TryGet(star, out CentralMultiStarSystem central))
            {
                members = central.VisualMembers;
                return members.Length;
            }
            if (MasterGalaxyAdapter.IsMovingHost(star) && MasterGalaxyAdapter.TryGetMemberCount(star.galaxy, out int count))
            {
                // Legacy physical hosts occupy the first count records of the native galaxy.
                members = star.galaxy.stars;
                return count;
            }
            members = null;
            return 1;
        }

        private static StarmapStarFeatureFlags Classify(StarData star) =>
            StarmapFinderEngine.ClassifyStar(star.type.ToString(), star.spectr.ToString());

        private static bool IsIceGiant(int[] items) => items?.Length == 2 &&
            ((items[0] == 1011 && items[1] == 1120) || (items[0] == 1120 && items[1] == 1011));

        private static uint GasMask(int[] items)
        {
            uint mask = 0;
            if (items != null)
                foreach (int item in items) mask |= StarmapFinderEngine.GasItemBit(item);
            return mask;
        }

        private uint VeinMask(PlanetData planet)
        {
            planet.SummarizeVeinAmountsByFilter(ref veinAmounts, veinHashes, 0);
            uint mask = 0;
            for (int type = 1; type <= 14; type++)
                if (veinAmounts[type] > 0) mask |= 1u << type;
            return mask;
        }
    }
}
