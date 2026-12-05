using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    internal static class MasterGalaxyAdapter
    {
        private const double PreviewEpochSeconds = 0;
        private const double TickSeconds = 1.0 / 60.0;
        private static readonly ConditionalWeakTable<GalaxyData, MovingGroup> Groups =
            new ConditionalWeakTable<GalaxyData, MovingGroup>();

        // StarGen derives the whole stellar record from this native generation
        // input, including spectrum, mass, radius, temperature and luminosity.
        internal static void SelectSpectrum(int id, ref EStarType needtype, ref ESpectrType needSpectr)
        {
            if (!UsesMClass(P2Runtime.LoadedContract ?? P2Runtime.BuildingContract, id)) return;
            needtype = EStarType.MainSeqStar;
            needSpectr = ESpectrType.M;
        }

        internal static bool UsesMClass(P2Contract contract, int id)
        {
            MasterDesign design = contract?.Master;
            return id >= 2 && contract?.HasMovingHierarchy == true && id <= design.Stars.Length &&
                design.Stars[id - 1].Spectrum == MasterSpectrum.M;
        }

        internal static MovingGroup CreateGroup(GalaxyData galaxy, P2Contract contract)
        {
            MasterDesign design = contract?.Master;
            bool moving = contract?.HasMovingHierarchy == true;
            if (contract?.UsesSizeMultipliers == true)
                ValidateFixedHostEnvelopes(galaxy, moving ? design.Stars.Length : 0);
            if (!moving) return null;
            int memberCount = design.Stars.Length;
            if (galaxy.starCount < memberCount)
                throw Invalid("master.stars", "The generated galaxy has too few star records for this group.");

            var extents = new double[memberCount];
            for (int i = 0; i < memberCount; i++)
            {
                StarData star = galaxy.stars[i];
                if (star == null || star.id != design.Stars[i].Id || star.index != i ||
                    !ReferenceEquals(star.galaxy, galaxy))
                    throw Invalid("master.stars", "A designed host does not match its generated star record.");
                if (design.Stars[i].Spectrum == MasterSpectrum.M &&
                    (star.type != EStarType.MainSeqStar || star.spectr != ESpectrType.M))
                    throw Invalid("master.stars", "The native generator did not produce the requested M-class star.");
                ValidateHost(galaxy, star);
                extents[i] = OccupiedRadiusAu(star);
            }

            VectorLF3 center = galaxy.stars[0].uPosition;
            double groupExtent = design.ValidateClearance(extents);
            for (int i = memberCount; i < galaxy.starCount; i++)
            {
                StarData other = galaxy.stars[i];
                double distanceAu = (other.uPosition - center).magnitude / GalaxyData.AU;
                RequireHostGap(distanceAu, groupExtent, OccupiedRadiusAu(other),
                    "the moving group barycenter and host " + other.id);
            }

            return new MovingGroup(contract, center);
        }

        internal static void Initialize(GalaxyData galaxy, MovingGroup group)
        {
            group.PublishStars(galaxy, PreviewEpochSeconds);
            galaxy.UpdatePoses(PreviewEpochSeconds);
            group.CompletePlanets(galaxy);
            UniverseGen.CreateGalaxyStarGraph(galaxy);
        }

        internal static void Attach(GalaxyData galaxy, MovingGroup group) => Groups.Add(galaxy, group);

        internal static void Detach(GalaxyData galaxy)
        {
            if (galaxy != null) Groups.Remove(galaxy);
        }

        internal static void BeforeFree(GalaxyData __instance) => Detach(__instance);

        internal static void Clear() => Groups.Clear();

        internal static bool TryGetMemberCount(GalaxyData galaxy, out int count)
        {
            count = 0;
            if (galaxy == null || !Groups.TryGetValue(galaxy, out MovingGroup group)) return false;
            count = group.MemberCount;
            return true;
        }

        internal static bool MatchesContract(GalaxyData galaxy, P2Contract contract)
        {
            if (galaxy != null && Groups.TryGetValue(galaxy, out MovingGroup group))
                return ReferenceEquals(group.Contract, contract);
            return !contract.HasMovingHierarchy;
        }

        internal static bool IsMovingHost(StarData star) => star != null &&
            TryGetMemberCount(star.galaxy, out int count) && (uint)star.index < (uint)count &&
            ReferenceEquals(star.galaxy.stars[star.index], star);

        internal static void BeforeUpdatePoses(GalaxyData __instance, double time, out MovingGroup __state)
        {
            if (Groups.TryGetValue(__instance, out __state)) __state.PublishStars(__instance, time);
        }

        internal static void AfterUpdatePoses(GalaxyData __instance, MovingGroup __state)
        {
            if (__state == null) return;
            __state.CompletePlanets(__instance);
            FollowHostTranslation(__instance, __state);
        }

        internal static void AfterPredictUPose(PlanetData __instance, double time, ref VectorLF3 uPos)
        {
            StarData host = __instance.star;
            if (host?.galaxy == null || !Groups.TryGetValue(host.galaxy, out MovingGroup group) ||
                (uint)host.index >= (uint)group.MemberCount) return;
            uPos = group.TranslatePrediction(host, time, uPos);
        }

        private static void FollowHostTranslation(GalaxyData galaxy, MovingGroup group)
        {
            GameData data = GameMain.data;
            if (data?.galaxy != galaxy) return;
            PlanetData planet = data.localPlanet;
            Player player = data.mainPlayer;
            if (planet == null || (uint)planet.star.index >= (uint)group.MemberCount ||
                player == null || player.planetId != planet.id || player.sailing || player.warping ||
                player.fastTravelling) return;

            // Preserve the native planet-frame offset before UniverseSimulator reads
            // the player's position. Stock physics handles rotation and the final
            // current-planet velocity after DetermineRelative.
            player.uPosition += group.FrameTranslation(planet.star.index);
        }

        internal sealed class MovingGroup
        {
            private readonly MasterDesign.OrbitEvaluator _orbits;
            private readonly MasterVector _center;
            private readonly MasterVector[] _current;
            private readonly MasterVector[] _next;
            private readonly VectorLF3[] _frameTranslations;

            internal MovingGroup(P2Contract contract, VectorLF3 center)
            {
                Contract = contract;
                _orbits = contract.Master.PrepareOrbits(contract.Input.Seed);
                _center = new MasterVector(center.x, center.y, center.z);
                int count = contract.Master.Stars.Length;
                _current = new MasterVector[count];
                _next = new MasterVector[count];
                _frameTranslations = new VectorLF3[count];
            }

            internal int MemberCount => _current.Length;
            internal P2Contract Contract { get; }

            internal void PublishStars(GalaxyData galaxy, double seconds)
            {
                _orbits.WritePositions(seconds, _current);
                _orbits.WritePositions(seconds + TickSeconds, _next);
                for (int i = 0; i < MemberCount; i++)
                {
                    StarData star = galaxy.stars[i];
                    VectorLF3 current = ToUniverse(_current[i]);
                    _frameTranslations[i] = current - star.uPosition;
                    star.uPosition = current;
                    star.position = current / GalaxyData.LY;
                    if (galaxy.graphNodes != null) galaxy.graphNodes[i].pos = star.position;
                    ref AstroData astro = ref galaxy.astrosData[star.astroId];
                    astro.uPos = current;
                    astro.uPosNext = ToUniverse(_next[i]);
                }
            }

            internal void CompletePlanets(GalaxyData galaxy)
            {
                for (int i = 0; i < MemberCount; i++)
                {
                    StarData star = galaxy.stars[i];
                    VectorLF3 translation = galaxy.astrosData[star.astroId].uPosNext - star.uPosition;
                    foreach (PlanetData planet in star.planets)
                    {
                        planet.uPositionNext += translation;
                        galaxy.astrosData[planet.id].uPosNext = planet.uPositionNext;
                    }
                }
            }

            internal VectorLF3 TranslatePrediction(StarData host, double seconds, VectorLF3 nativePosition)
            {
                return nativePosition + (ToUniverse(_orbits.PositionAt(host.id, seconds)) - host.uPosition);
            }

            internal VectorLF3 FrameTranslation(int starIndex) => _frameTranslations[starIndex];

            private VectorLF3 ToUniverse(MasterVector offset)
            {
                MasterVector position = offset.FromAuRelativeTo(_center);
                return new VectorLF3(position.X, position.Y, position.Z);
            }
        }

        private static double OccupiedRadiusAu(StarData star)
        {
            double extent = star.physicsRadius / GalaxyData.AU;
            foreach (PlanetData planet in star.planets)
            {
                var body = new SizeOrbitBody(planet.id, -1, planet.realRadius, planet.orbitRadius);
                extent = Math.Max(extent, SizeOrbitPlanner.OuterEdgeAu(body, planet.orbitAroundPlanet?.orbitRadius ?? 0f));
            }
            return extent;
        }

        private static void ValidateFixedHostEnvelopes(GalaxyData galaxy, int movingCount)
        {
            var extents = new double[galaxy.starCount];
            for (int i = movingCount; i < galaxy.starCount; i++) extents[i] = OccupiedRadiusAu(galaxy.stars[i]);
            for (int i = movingCount; i < galaxy.starCount; i++)
            {
                StarData first = galaxy.stars[i];
                for (int j = i + 1; j < galaxy.starCount; j++)
                {
                    StarData second = galaxy.stars[j];
                    double distanceAu = (second.uPosition - first.uPosition).magnitude / GalaxyData.AU;
                    if (distanceAu >= extents[i] + extents[j] + MasterDesign.MinimumHostClearanceAu) continue;
                    RequireHostGap(distanceAu, extents[i], extents[j], $"hosts {first.id} and {second.id}");
                }
            }
        }

        private static void RequireHostGap(double distanceAu, double firstExtent, double secondExtent, string detail)
        {
            double required = firstExtent + secondExtent + MasterDesign.MinimumHostClearanceAu;
            if (distanceAu >= required) return;
            throw Invalid("host orbit clearance", string.Format(CultureInfo.InvariantCulture,
                "The distance between {0} is {1:F3} AU, below the required {2:F3} AU. Reduce the system size or try another seed.",
                detail, distanceAu, required));
        }

        private static void ValidateHost(GalaxyData galaxy, StarData star)
        {
            AstroData[] astros = galaxy.astrosData;
            int astroId = star.astroId;
            if (astros == null || astroId >= astros.Length || astros[astroId].id != astroId ||
                astros[astroId].type != EAstroType.Star || star.planets == null ||
                star.planetCount != star.planets.Length || star.planetCount < 1)
                throw Invalid("master.stars", "A moving star has an invalid astro record or empty planet array.");
            for (int i = 0; i < star.planetCount; i++)
            {
                PlanetData planet = star.planets[i];
                int id = astroId + i + 1;
                if (planet == null || planet.id != id || planet.index != i || id >= astros.Length ||
                    astros[id].id != id || astros[id].type != EAstroType.Planet || astros[id].parentId != astroId ||
                    !ReferenceEquals(planet.star, star) ||
                    !ReferenceEquals(planet.galaxy, galaxy))
                    throw Invalid("master.host", "A planet's host does not match its galaxy record or astro ID.");
                PlanetData parent = planet.orbitAroundPlanet;
                if (parent == null ? planet.orbitAround != 0 :
                    (uint)parent.index >= (uint)i || parent.orbitAround != 0 || parent.number != planet.orbitAround ||
                    !ReferenceEquals(parent.star, star) || !ReferenceEquals(star.planets[parent.index], parent))
                    throw Invalid("master.host", "A moon must refer to an earlier primary planet of the same star.");
            }
        }

        private static TitanWorldsGenerationException Invalid(string path, string reason) =>
            new TitanWorldsGenerationException("Master design", path, reason);
    }
}
