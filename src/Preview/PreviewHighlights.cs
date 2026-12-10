using System;
using System.Collections.Generic;
using System.Globalization;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    /// <summary>Immutable highlights calculated once for the systems in a preview.</summary>
    public sealed class PreviewHighlights
    {
        internal PreviewHighlights(IReadOnlyList<SystemPreview> systems, int snapshotBirthStarId)
        {
            SystemPreview birth = FindBirthSystem(systems, snapshotBirthStarId);
            int? birthStarId = birth?.StarId;
            HasBirthSystem = birth != null;
            BirthStarId = birthStarId.GetValueOrDefault();

            var galaxyRocky = new RockySelection();
            var birthRocky = new RockySelection();
            int minPrimaries = 0, maxPrimaries = 0, maxPrimariesStarId = 0;
            bool hasPeripheral = false;
            MoonParentHighlight mostMoons = null;

            foreach (SystemPreview system in systems)
            {
                int starId = system.StarId;
                bool isBirth = starId == birthStarId;
                if (!isBirth)
                {
                    int primaries = system.RockyPrimaries + system.Giants;
                    if (!hasPeripheral || primaries < minPrimaries) minPrimaries = primaries;
                    if (!hasPeripheral || primaries > maxPrimaries ||
                        (primaries == maxPrimaries && starId < maxPrimariesStarId))
                    {
                        maxPrimaries = primaries;
                        maxPrimariesStarId = starId;
                    }
                    hasPeripheral = true;
                }

                foreach (OrbitPreview body in system.Bodies)
                {
                    if (body.SizeCategory == PlanetSizeCategory.Rocky)
                    {
                        galaxyRocky.Consider(starId, body, birthStarId);
                        if (isBirth) birthRocky.Consider(starId, body, birthStarId);
                    }

                    int moons = system.MoonsOf(body.Id);
                    if (moons > 0 && (mostMoons == null || moons > mostMoons.MoonCount ||
                        (moons == mostMoons.MoonCount && ComesFirst(birthStarId, starId, body.Id,
                            mostMoons.StarId, mostMoons.BodyId))))
                        mostMoons = new MoonParentHighlight(starId, body, moons);
                }
            }

            GalaxyLargestRocky = galaxyRocky.Largest;
            BirthLargestRocky = birthRocky.Largest;
            BirthAndGalaxyLargestSame = BirthLargestRocky != null && GalaxyLargestRocky != null &&
                BirthLargestRocky.StarId == GalaxyLargestRocky.StarId &&
                BirthLargestRocky.BodyId == GalaxyLargestRocky.BodyId;
            HasUnknownRockySize = galaxyRocky.HasUnknownSize;
            BirthHasUnknownRockySize = birthRocky.HasUnknownSize;
            GalaxyRockyCount = galaxyRocky.Count;
            BirthRockyCount = birthRocky.Count;
            GalaxyOneXRockyCount = galaxyRocky.OneXCount;
            BirthOneXRockyCount = birthRocky.OneXCount;
            GalaxyLargestRockyTieCount = galaxyRocky.LargestTieCount;
            BirthLargestRockyTieCount = birthRocky.LargestTieCount;
            MostMoonsParent = mostMoons;
            PeripheralPrimaryRange = new PrimaryRangeHighlight(hasPeripheral, minPrimaries, maxPrimaries, maxPrimariesStarId);
            if (birth != null) BirthSummary = new SystemBirthSummary(birth, BirthRockyCount, BirthLargestRocky);
        }

        public bool HasBirthSystem { get; }
        public int BirthStarId { get; }
        public RockyHighlight BirthLargestRocky { get; }
        public RockyHighlight GalaxyLargestRocky { get; }
        public bool BirthAndGalaxyLargestSame { get; }
        public bool HasUnknownRockySize { get; }
        public bool BirthHasUnknownRockySize { get; }
        public int BirthRockyCount { get; }
        public int GalaxyRockyCount { get; }
        public int BirthOneXRockyCount { get; }
        public int GalaxyOneXRockyCount { get; }
        // Counts include the selected body, or are zero when there is no measured maximum.
        public int BirthLargestRockyTieCount { get; }
        public int GalaxyLargestRockyTieCount { get; }
        public MoonParentHighlight MostMoonsParent { get; }
        public PrimaryRangeHighlight PeripheralPrimaryRange { get; }
        public SystemBirthSummary BirthSummary { get; }

        /// <summary>Format standard or legacy multipliers without insignificant zeroes.</summary>
        public static string FormatMultiplier(double? multiplier, double radius)
        {
            if (!OrbitPreview.HasValidRadius(radius) || !multiplier.HasValue ||
                !OrbitPreview.HasValidRadius(multiplier.Value)) return "—";
            return multiplier.Value.ToString("0.###", CultureInfo.InvariantCulture) + "×";
        }

        private static SystemPreview FindBirthSystem(IReadOnlyList<SystemPreview> systems, int snapshotBirthStarId)
        {
            SystemPreview fallback = null;
            foreach (SystemPreview system in systems)
            {
                foreach (OrbitPreview body in system.Bodies)
                    if (body.IsBirth) return system;
                if (snapshotBirthStarId > 0 && system.StarId == snapshotBirthStarId) fallback = system;
            }
            return fallback;
        }

        private static bool ComesFirst(int? birthStarId, int starId, int bodyId, int otherStarId, int otherBodyId)
        {
            bool isBirth = starId == birthStarId, otherIsBirth = otherStarId == birthStarId;
            if (isBirth != otherIsBirth) return isBirth;
            return starId != otherStarId ? starId < otherStarId : bodyId < otherBodyId;
        }

        private sealed class RockySelection
        {
            private double _largestRoundedRadius;

            public RockyHighlight Largest { get; private set; }
            public bool HasUnknownSize { get; private set; }
            public int Count { get; private set; }
            public int OneXCount { get; private set; }
            public int LargestTieCount { get; private set; }

            public void Consider(int starId, OrbitPreview body, int? birthStarId)
            {
                Count++;
                bool known = body.SizeMultiplier.HasValue && OrbitPreview.HasValidRadius(body.Radius);
                if (!known)
                {
                    HasUnknownSize = true;
                    if (Largest == null || (!Largest.SizeKnown &&
                        ComesFirst(birthStarId, starId, body.Id, Largest.StarId, Largest.BodyId)))
                        Largest = new RockyHighlight(starId, body, false);
                    return;
                }

                if (body.SizeMultiplier == 1) OneXCount++;
                double radius = Math.Round(body.Radius, 3);
                if (Largest == null || !Largest.SizeKnown || radius > _largestRoundedRadius)
                {
                    _largestRoundedRadius = radius;
                    LargestTieCount = 1;
                    Largest = new RockyHighlight(starId, body, true);
                }
                else if (radius == _largestRoundedRadius)
                {
                    LargestTieCount++;
                    if (ComesFirst(birthStarId, starId, body.Id, Largest.StarId, Largest.BodyId))
                        Largest = new RockyHighlight(starId, body, true);
                }
            }
        }
    }

    public sealed class RockyHighlight
    {
        internal RockyHighlight(int starId, OrbitPreview body, bool sizeKnown)
        {
            StarId = starId;
            BodyId = body.Id;
            IsMoon = body.IsMoon;
            SizeCategory = body.SizeCategory;
            SizeKnown = sizeKnown;
            Radius = body.Radius;
            SizeMultiplier = body.SizeMultiplier;
        }

        public int StarId { get; }
        public int BodyId { get; }
        public bool IsMoon { get; }
        public PlanetSizeCategory SizeCategory { get; }
        public bool SizeKnown { get; }
        public double Radius { get; }
        public double? SizeMultiplier { get; }
    }

    public sealed class MoonParentHighlight
    {
        internal MoonParentHighlight(int starId, OrbitPreview body, int moonCount)
        {
            StarId = starId;
            BodyId = body.Id;
            MoonCount = moonCount;
            SizeCategory = body.SizeCategory;
            IsMoon = body.IsMoon;
            Radius = body.Radius;
            SizeMultiplier = body.SizeMultiplier;
            SizeKnown = SizeMultiplier.HasValue && OrbitPreview.HasValidRadius(Radius);
        }

        public int StarId { get; }
        public int BodyId { get; }
        public int MoonCount { get; }
        public PlanetSizeCategory SizeCategory { get; }
        public bool IsMoon { get; }
        public bool SizeKnown { get; }
        public double Radius { get; }
        public double? SizeMultiplier { get; }
    }

    public sealed class PrimaryRangeHighlight
    {
        internal PrimaryRangeHighlight(bool hasPeripheralSystems, int minPrimaries, int maxPrimaries, int maxPrimariesStarId)
        {
            HasPeripheralSystems = hasPeripheralSystems;
            MinPrimaries = minPrimaries;
            MaxPrimaries = maxPrimaries;
            MaxPrimariesStarId = maxPrimariesStarId;
        }

        public bool HasPeripheralSystems { get; }
        public int MinPrimaries { get; }
        public int MaxPrimaries { get; }
        public int MaxPrimariesStarId { get; }
    }

    public sealed class SystemBirthSummary
    {
        internal SystemBirthSummary(SystemPreview system, int rockyCount, RockyHighlight largestRocky)
        {
            StarId = system.StarId;
            PrimaryCount = system.RockyPrimaries + system.Giants;
            MoonCount = system.Moons;
            RockyCount = rockyCount;
            LargestRocky = largestRocky;
        }

        public int StarId { get; }
        public int PrimaryCount { get; }
        public int MoonCount { get; }
        public int RockyCount { get; }
        public RockyHighlight LargestRocky { get; }
    }
}
