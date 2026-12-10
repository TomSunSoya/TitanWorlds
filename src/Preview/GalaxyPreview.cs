using System;
using System.Collections.Generic;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    /// <summary>Display data from the validated generation result, independent of game objects.</summary>
    public sealed class GalaxyPreview
    {
        private GalaxyPreview() { }
        private MasterDesign _master;

        public int StarCount { get; private set; }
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
                StarCount = snapshot.StarCount, _master = snapshot.Master?.Clone(),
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
            var systems = new SystemPreview[snapshot.Stars.Length];
            for (int s = 0; s < systems.Length; s++)
            {
                StarSnapshot star = snapshot.Stars[s];
                var bodies = new OrbitPreview[star.Planets.Length];
                for (int p = 0; p < bodies.Length; p++)
                {
                    var body = new OrbitPreview(star.Planets[p], snapshot.BirthPlanetId);
                    bodies[p] = body;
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
                systems[s] = new SystemPreview(star.Id, star.SpectralType, bodies, snapshot.AstrophysicalSystems?[s]);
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
            preview.Systems = Array.AsReadOnly(systems);
            preview.Highlights = new PreviewHighlights(preview.Systems, snapshot.BirthStarId);
            return preview;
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

        internal SystemPreview(int starId, string spectrum, OrbitPreview[] bodies, StarContract astrophysical = null)
        {
            StarId = starId;
            Spectrum = spectrum;
            Bodies = Array.AsReadOnly(bodies);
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

        public int StarId { get; }
        public string Spectrum { get; }
        public IReadOnlyList<OrbitPreview> Bodies { get; }
        public int RockyPrimaries { get; }
        public int Giants { get; }
        public int Moons { get; }
        public int MoonsOf(int parentId) => _moonsByParent.TryGetValue(parentId, out int count) ? count : 0;
        internal StarContract Astrophysical { get; }
    }

    public sealed class OrbitPreview
    {
        internal OrbitPreview(PlanetSnapshot body, int birthPlanetId)
        {
            Id = body.Id;
            OrbitIndex = body.OrbitIndex;
            ParentId = body.ParentPlanetId;
            IsGas = string.Equals(body.Type, "Gas", StringComparison.Ordinal);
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

        internal static bool HasValidRadius(double radius) =>
            radius > 0 && !double.IsNaN(radius) && !double.IsInfinity(radius);
    }
}
