using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    /// <summary>Display data from the validated generation result, independent of game objects.</summary>
    public sealed class GalaxyPreview
    {
        private GalaxyPreview() { }
        private MasterDesign _master;

        public int StarCount { get; private set; }
        internal int? Seed { get; private set; }
        public bool VirtualAnchor { get; private set; }
        public bool Expanded { get; private set; }
        public bool UsesAstrophysicalRules { get; private set; }
        public bool UsesNaturalLayout { get; private set; }
        public int TotalBodies => TerrestrialPrimaries + GasGiants + Moons;
        public int TerrestrialPrimaries { get; private set; }
        public int GasGiants { get; private set; }
        public int GasGiantBodies { get; private set; }
        public int IceGiantBodies { get; private set; }
        public int Moons { get; private set; }
        public IReadOnlyList<RadiusCount> Sizes { get; private set; }
        public IReadOnlyList<CategoryRadiusCount> CategorySizes { get; private set; }
        public IReadOnlyList<SystemPreview> Systems { get; private set; }
        public PreviewHighlights Highlights { get; private set; }
        public MasterDesign CopyMaster() => _master?.Clone();
        internal string MasterStartBlockReason { get; private set; }
        internal CentralMultiStarContract Central { get; private set; }
        internal GalacticCentralContract Galactic { get; private set; }
        internal int[] MultiplicityCounts { get; private set; }
        internal int PhysicalStars { get; private set; }

        public static GalaxyPreview FromSnapshot(GalaxySnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var preview = new GalaxyPreview
            {
                StarCount = snapshot.StarCount, Seed = snapshot.Input?.Seed, _master = snapshot.Master?.Clone(),
                MasterStartBlockReason = snapshot.MasterStartBlockReason,
                Central = snapshot.Central,
                Galactic = snapshot.Galactic,
                VirtualAnchor = snapshot.VirtualAnchor,
                Expanded = snapshot.Expanded,
                UsesAstrophysicalRules = snapshot.AstrophysicalSystems != null,
                UsesNaturalLayout = snapshot.UsesNaturalLayout
            };
            if (snapshot.Galactic != null)
                (preview.MultiplicityCounts, preview.PhysicalStars) = snapshot.Galactic.CountMembers();
            var sizes = new SortedDictionary<double, int>();
            var categorySizes = new SortedDictionary<(PlanetSizeCategory Category, bool IsMoon, double Radius), int>();
            StarSnapshot[] stars = snapshot.Stars ?? Array.Empty<StarSnapshot>();
            StarSnapshot origin = stars.Length > 0 ? stars[0] : null;
            var systems = new List<SystemPreview>(stars.Length);
            for (int s = 0; s < stars.Length; s++)
            {
                StarSnapshot star = stars[s];
                if (star == null) continue;
                StarContract astro = snapshot.AstrophysicalSystems != null && s < snapshot.AstrophysicalSystems.Length
                    ? snapshot.AstrophysicalSystems[s] : null;
                PlanetSnapshot[] planets = star.Planets ?? Array.Empty<PlanetSnapshot>();
                var bodies = new List<OrbitPreview>(planets.Length);
                for (int p = 0; p < planets.Length; p++)
                {
                    PlanetSnapshot planet = planets[p];
                    if (planet == null) continue;
                    BodyContract frozen = astro?.Bodies != null && p < astro.Bodies.Length ? astro.Bodies[p] : null;
                    var body = new OrbitPreview(planet, snapshot.BirthPlanetId, frozen);
                    bodies.Add(body);
                    if (body.IsMoon) preview.Moons++;
                    else if (body.IsGas)
                    {
                        preview.GasGiants++;
                        if (body.SizeCategory == PlanetSizeCategory.GasGiant) preview.GasGiantBodies++;
                        else if (body.SizeCategory == PlanetSizeCategory.IceGiant) preview.IceGiantBodies++;
                    }
                    else preview.TerrestrialPrimaries++;
                    // Effective radii computed with float scale can differ from their nominal value.
                    double displayRadius = Math.Round(body.Radius, 3);
                    sizes.TryGetValue(displayRadius, out int count);
                    sizes[displayRadius] = count + 1;
                    var category = (body.SizeCategory, body.IsMoon, displayRadius);
                    categorySizes.TryGetValue(category, out int categoryCount);
                    categorySizes[category] = categoryCount + 1;
                }
                int members = 1;
                var features = StarmapFinderEngine.ClassifyStar(star.Type, star.SpectralType);
                if (snapshot.Galactic != null || (star.Id == 1 && snapshot.Central != null))
                    features |= MemberFeatures(snapshot, star.Id, out members);
                systems.Add(new SystemPreview(star, origin, bodies, astro, features, members));
            }

            var counts = new List<RadiusCount>(sizes.Count);
            foreach (KeyValuePair<double, int> item in sizes)
                counts.Add(new RadiusCount(item.Key, item.Value));
            preview.Sizes = counts.AsReadOnly();
            var classified = new List<CategoryRadiusCount>(categorySizes.Count);
            foreach (var category in categorySizes)
                classified.Add(new CategoryRadiusCount(category.Key.Category, category.Key.IsMoon,
                    category.Key.Radius, category.Value));
            preview.CategorySizes = classified.AsReadOnly();
            preview.Systems = systems.AsReadOnly();
            preview.Highlights = new PreviewHighlights(preview.Systems, snapshot.BirthStarId);
            return preview;
        }

        // Keep native-typed central records outside the JIT path for a plain snapshot.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static StarmapStarFeatureFlags MemberFeatures(GalaxySnapshot snapshot, int starId, out int members)
        {
            GalacticSystemContract row = snapshot.Galactic != null && starId > 0 && starId <= snapshot.Galactic.Systems.Length
                ? snapshot.Galactic.ForHost(starId) : null;
            CentralStarMember[] group = (row?.Central ?? (starId == 1 ? snapshot.Central : null))?.Members;
            members = row?.Count ?? group?.Length ?? 1;
            var features = StarmapStarFeatureFlags.None;
            if (group != null)
                foreach (CentralStarMember member in group)
                    features |= StarmapFinderEngine.ClassifyStar(member.Type.ToString(), member.Spectr.ToString());
            return features;
        }
    }

    public sealed class RadiusCount
    {
        internal RadiusCount(double radius, int count)
        {
            Radius = radius;
            Count = count;
        }

        public double Radius { get; }
        public int Count { get; }
    }

    public sealed class CategoryRadiusCount
    {
        internal CategoryRadiusCount(PlanetSizeCategory category, bool isMoon, double radius, int count)
        { Category = category; IsMoon = isMoon; Radius = radius; Count = count; }

        public PlanetSizeCategory Category { get; }
        public bool IsMoon { get; }
        public double Radius { get; }
        public int Count { get; }
    }

    public sealed class SystemPreview
    {
        private readonly Dictionary<int, int> _moonsByParent = new Dictionary<int, int>();

        internal SystemPreview(StarSnapshot star, StarSnapshot origin, List<OrbitPreview> bodies,
            StarContract astrophysical, StarmapStarFeatureFlags features, int memberCount)
        {
            StarId = star.Id;
            NativeSeed = star.Seed;
            Mass = star.Mass;
            Temperature = star.Temperature;
            StellarRadius = star.Radius;
            Name = star.DisplayName ?? "";
            X = star.X; Y = star.Y; Z = star.Z;
            StarType = star.Type ?? string.Empty;
            Spectrum = star.SpectralType ?? string.Empty;
            Luminosity = star.Luminosity;
            if (origin != null)
            {
                double dx = star.X - origin.X, dy = star.Y - origin.Y, dz = star.Z - origin.Z;
                DistanceLy = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            MemberCount = memberCount;
            StarFeatures = features;
            Bodies = bodies.AsReadOnly();
            Astrophysical = astrophysical;
            foreach (OrbitPreview body in bodies)
            {
                if (body.IsMoon)
                {
                    Moons++;
                    _moonsByParent.TryGetValue(body.ParentId, out int count);
                    _moonsByParent[body.ParentId] = count + 1;
                }
                else if (body.IsGas) Giants++;
                else RockyPrimaries++;
            }
        }

        internal int NativeSeed { get; }
        internal double Mass { get; }
        internal double Temperature { get; }
        internal double StellarRadius { get; }
        internal string Name { get; }
        internal double X { get; }
        internal double Y { get; }
        internal double Z { get; }
        public int StarId { get; }
        public string StarType { get; }
        public string Spectrum { get; }
        public double Luminosity { get; }
        public double DistanceLy { get; }
        public int MemberCount { get; }
        public StarmapStarFeatureFlags StarFeatures { get; }
        public IReadOnlyList<OrbitPreview> Bodies { get; }
        public int RockyPrimaries { get; }
        public int Giants { get; }
        public int Moons { get; }
        public int MoonsOf(int parentId) => _moonsByParent.TryGetValue(parentId, out int count) ? count : 0;
        internal StarContract Astrophysical { get; }
    }

    public sealed class OrbitPreview
    {
        internal OrbitPreview(PlanetSnapshot body, int birthPlanetId, BodyContract frozen)
        {
            Id = body.Id;
            Seed = body.Seed;
            InfoSeed = body.InfoSeed;
            Period = body.OrbitalPeriod;
            OrbitIndex = body.OrbitIndex;
            ParentId = body.ParentPlanetId;
            PlanetType = body.Type ?? string.Empty;
            ThemeId = body.Theme;
            Singularity = body.Singularity ?? string.Empty;
            SingularityFlags = StarmapFinderEngine.TryParseSingularityFlags(Singularity);
            SolarLuminosity = body.Luminosity;
            WaterItemId = body.WaterItemId;
            HasRareReserve = frozen != null && HasGuaranteedReserve(frozen);
            IsGas = string.Equals(PlanetType, "Gas", StringComparison.Ordinal);
            IsMoon = body.OrbitAround > 0;
            IsBirth = birthPlanetId > 0 && body.Id == birthPlanetId;
            Radius = body.RealRadius;
            // A preview without native gas resources cannot distinguish gas from ice giants.
            SizeCategory = IsGas && (body.GasItems == null || body.GasItems.Length == 0)
                ? PlanetSizeCategory.Unknown : SizeChoices.Classify(body.Type, body.GasItems);
            if (HasValidRadius(Radius) && SizeCategory != PlanetSizeCategory.Unknown)
                SizeMultiplier = Math.Round(Radius / SizeChoices.EffectiveRadius(SizeCategory, 2), 3);
            OrbitRadius = body.OrbitRadius;
            Inclination = body.OrbitInclination;
            WindStrength = body.WindStrength;
        }

        public int Id { get; }
        public int OrbitIndex { get; }
        internal int Seed { get; }
        internal int InfoSeed { get; }
        internal double Period { get; }
        public int ParentId { get; }
        public bool IsGas { get; }
        public bool IsMoon { get; }
        public bool IsBirth { get; }
        public double Radius { get; }
        public PlanetSizeCategory SizeCategory { get; }
        public double? SizeMultiplier { get; }
        public double OrbitRadius { get; }
        public double Inclination { get; }
        public double WindStrength { get; }
        public string PlanetType { get; }
        public int ThemeId { get; }
        public string Singularity { get; }
        public StarmapSingularityFlags SingularityFlags { get; }
        public double SolarLuminosity { get; }
        public int WaterItemId { get; }
        public bool HasRareReserve { get; }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool HasGuaranteedReserve(BodyContract body)
        {
            if (body.EvolutionVeins != null)
                foreach (EvolutionVeinGoal goal in body.EvolutionVeins)
                    if (goal.Guaranteed) return true;
            return false;
        }

        internal static bool HasValidRadius(double radius) =>
            radius > 0 && !double.IsNaN(radius) && !double.IsInfinity(radius);
    }
}
