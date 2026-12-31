using System;
using System.Collections.Generic;
using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    internal sealed class StarmapFinderDataSource
    {
        private readonly List<StarData> scanCandidates = new List<StarData>();
        private readonly List<(PlanetData Planet, bool WithinSixLy)> observationRanges =
            new List<(PlanetData, bool)>();
        private readonly HashSet<int> veinHashes = new HashSet<int>();
        private long[] veinAmounts = new long[64];
        private GalaxyData capturedGalaxy;
        private PlanetData capturedLocalPlanet;
        private StarData capturedLocalStar;
        private int capturedFactoryCount;
        private VectorLF3 capturedOrigin;
        internal int ObservationLevel { get; private set; }
        internal bool Sandbox { get; private set; }

        internal static bool IsPlanetObserved(int level, bool sandbox, bool localPlanet, bool hasFactory,
            bool localStar, double planetDistanceFromPlayer) =>
            sandbox || level >= 4 || (level >= 1 && (localPlanet || hasFactory)) ||
            (level >= 2 && localStar) || (level >= 3 && planetDistanceFromPlayer < 6 * GalaxyData.LY);

        private VectorLF3? BeginCapture(GalaxyData galaxy)
        {
            scanCandidates.Clear();
            observationRanges.Clear();
            capturedGalaxy = galaxy;
            capturedLocalPlanet = GameMain.localPlanet;
            capturedLocalStar = GameMain.localStar;
            capturedFactoryCount = GameMain.data?.factoryCount ?? 0;
            ObservationLevel = GameMain.history?.universeObserveLevel ?? 0;
            Sandbox = GameMain.sandboxToolsEnabled;
            VectorLF3? playerPosition = GameMain.mainPlayer?.uPosition;
            capturedOrigin = capturedLocalStar?.uPosition ?? playerPosition ??
                (galaxy?.stars == null ? null : galaxy.StarById(galaxy.birthStarId)?.uPosition) ?? VectorLF3.zero;
            return playerPosition;
        }

        internal void TrackSurveyContext()
        {
            var galaxy = GameMain.galaxy;
            var player = BeginCapture(galaxy);
            if (Sandbox || ObservationLevel != 3 || !player.HasValue || galaxy?.stars == null) return;
            foreach (var s in galaxy.stars)
            {
                if (s?.planets == null) continue;
                foreach (var p in s.planets)
                    if (p != null) observationRanges.Add((p, (p.uPosition - player.Value).magnitude < 6 * GalaxyData.LY));
            }
        }

        internal IReadOnlyList<StarmapFinderEntry> Capture()
        {
            GalaxyData galaxy = GameMain.galaxy;
            VectorLF3? playerPosition = BeginCapture(galaxy);
            if (galaxy?.stars == null) return Array.Empty<StarmapFinderEntry>();
            var entries = new List<StarmapFinderEntry>(galaxy.starCount * 8);
            foreach (StarData star in galaxy.stars)
            {
                if (star?.planets == null) continue;
                double distanceLy = (star.uPosition - capturedOrigin).magnitude / GalaxyData.LY;
                bool anchor = VirtualAnchorRuntime.IsAnchor(star);
                string starName = anchor ? VirtualAnchorPresentation.AnchorName() : star.displayName;
                string typeName = anchor ? VirtualAnchorPresentation.AnchorType() : star.typeString;
                string spectrum = star.spectr.ToString();
                int members = GetMembers(star, out StarData[] memberStars, out CentralMultiStarSystem central);
                float luminosity = ReportedLuminosity(star, central);
                float dysonLumino = star.dysonLumino;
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
                    double planetDistance = playerPosition.HasValue
                        ? (planet.uPosition - playerPosition.Value).magnitude : double.PositiveInfinity;
                    if (ObservationLevel == 3 && !Sandbox)
                        observationRanges.Add((planet, planetDistance < 6 * GalaxyData.LY));
                    bool observed = IsPlanetObserved(ObservationLevel, Sandbox, planet == capturedLocalPlanet,
                        hasFactory, star == capturedLocalStar, planetDistance);
                    bool scanned = planet.scanned || hasFactory;
                    needsScan |= observed && !scanned;
                    bool gas = planet.type == EPlanetType.Gas;
                    entries.Add(new StarmapFinderEntry
                    {
                        StarId = star.id, StarIndex = star.index, StarName = starName, StarTypeName = typeName,
                        StarSpectrum = spectrum, StarLuminosity = luminosity, StarDysonLumino = dysonLumino,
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
            foreach (var (planet, wasWithinSixLy) in observationRanges)
                if (((planet.uPosition - playerPosition.Value).magnitude < 6 * GalaxyData.LY) != wasWithinSixLy)
                    return true;
            return false;
        }

        internal void RequestScanObserved()
        {
            // The native scan queue rejects duplicates and processes unloaded copies on its scan thread.
            foreach (StarData star in scanCandidates)
                if (star.galaxy == GameMain.galaxy) PlanetModelingManager.RequestScanStar(star);
        }

        /// <summary>The summed luminosity of a shared-sphere system; a wide host reports its own.</summary>
        internal static float ReportedLuminosity(StarData star, CentralMultiStarSystem central) =>
            central?.SharesSphere == true ? central.Contract.TotalLuminosity : star.luminosity;

        internal static int GetMembers(StarData star, out StarData[] members) => GetMembers(star, out members, out _);

        internal static int GetMembers(StarData star, out StarData[] members, out CentralMultiStarSystem central)
        {
            if (CentralMultiStarRuntime.TryGet(star, out central) && !central.TakenOver)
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
            central = null;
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
