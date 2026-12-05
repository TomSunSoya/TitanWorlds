using System;
using System.Collections.Generic;
using TitanWorlds.Validation;

namespace TitanWorlds.Generation
{
    internal readonly struct CombatHiveOrbit
    {
        internal CombatHiveOrbit(float radiusAu, float inclinationDegrees, float longitudeDegrees, float phaseDegrees,
            double periodSeconds)
        {
            RadiusAu = radiusAu;
            InclinationDegrees = inclinationDegrees;
            LongitudeDegrees = longitudeDegrees;
            PhaseDegrees = phaseDegrees;
            PeriodSeconds = periodSeconds;
        }

        internal float RadiusAu { get; }
        internal float InclinationDegrees { get; }
        internal float LongitudeDegrees { get; }
        internal float PhaseDegrees { get; }
        internal double PeriodSeconds { get; }

        internal bool Matches(CombatHiveOrbit other) => RadiusAu == other.RadiusAu &&
            InclinationDegrees == other.InclinationDegrees && LongitudeDegrees == other.LongitudeDegrees &&
            PhaseDegrees == other.PhaseDegrees && PeriodSeconds == other.PeriodSeconds;
    }

    /// <summary>Conservative occupied interval of distances from the native host centre.</summary>
    internal readonly struct CombatRadialBand
    {
        internal CombatRadialBand(int astroId, double innerAu, double outerAu)
        {
            AstroId = astroId;
            InnerAu = innerAu;
            OuterAu = outerAu;
        }

        internal int AstroId { get; }
        internal double InnerAu { get; }
        internal double OuterAu { get; }

        internal double AvailableAt(double radiusAu) => Math.Max(InnerAu - radiusAu, radiusAu - OuterAu);
    }

    /// <summary>
    /// Reserves eight fixed-radius orbits for one native host, including empty slots.
    /// The reverse triangle inequality turns radial separation into a lower bound
    /// for spatial separation at every phase and inclination.
    /// </summary>
    internal static class CombatHiveOrbitPlanner
    {
        internal const string Version = "titanworlds-combat-hives-1";
        internal const int SlotCount = 8;
        internal const double NativeLocalReachAu = 45;
        internal const double HiveReserveAu = 10000 / SizeOrbitPlanner.UnitsPerAu;
        internal const double TransitGapAu = SizeOrbitPlanner.SurfaceGap / SizeOrbitPlanner.UnitsPerAu;
        // Leave four world units for float radii and native quaternion/prediction rounding.
        internal const double RoundingAu = 4 / SizeOrbitPlanner.UnitsPerAu;
        internal const double BodyClearanceAu = HiveReserveAu + TransitGapAu + RoundingAu;
        internal const double RingSpacingAu = 2 * HiveReserveAu + TransitGapAu + RoundingAu;
        internal const double BoundaryReserveAu = HiveReserveAu + TransitGapAu * 0.5 + RoundingAu;
        internal const double OuterPlanetReserveAu = BoundaryReserveAu + BodyClearanceAu +
            (SlotCount - 1) * RingSpacingAu + RoundingAu;
        private const double NativeHiveGravity = 5.415420796208153e-06;
        private const int PhaseStream = unchecked((int)0x7B487E57);

        internal static CombatHiveOrbit[] Plan(int hostId, int galaxySeed, int hostSeed, double mass,
            float orbitScale, double systemBoundaryAu, IReadOnlyList<CombatRadialBand> occupied,
            ReadOnlySpan<float> stockRadii)
        {
            if (!double.IsFinite(mass) || mass <= 0 || !float.IsFinite(orbitScale) || orbitScale <= 0 ||
                !double.IsFinite(systemBoundaryAu) || systemBoundaryAu <= 0)
                throw Invalid(hostId, 0, "The settled host has invalid mass, scale or system boundary.");
            foreach (CombatRadialBand band in occupied)
                if (!double.IsFinite(band.InnerAu) || !double.IsFinite(band.OuterAu) ||
                    band.InnerAu < 0 || band.OuterAu < band.InnerAu)
                    throw Invalid(hostId, 0, $"Astro {band.AstroId} has an invalid settled envelope.");

            double maxRadius = Math.Min(systemBoundaryAu, NativeLocalReachAu) - BoundaryReserveAu;
            var radii = new List<float>(SlotCount);
            // Prefer compact stock radii when compatible with the new all-phase protection.
            foreach (float radius in stockRadii)
            {
                float candidate = radius * orbitScale;
                if (candidate > 0 && candidate <= maxRadius && Clears(candidate, occupied, radii))
                    radii.Add(candidate);
                if (radii.Count == SlotCount) break;
            }

            if (!FillEarliest(radii, occupied, maxRadius, out float required, out string obstacle))
            {
                // Earliest-first maximizes the count of equally spaced radii in a fixed
                // set of legal intervals. Retry without stock preferences before rejecting.
                radii.Clear();
                if (!FillEarliest(radii, occupied, maxRadius, out required, out obstacle))
                    throw Invalid(hostId, radii.Count, FormattableString.Invariant(
                        $"After {obstacle} the next orbit needs {required:F4} AU. Available {maxRadius:F4} AU with a {TransitGapAu:F4} AU surface gap. Change the layout or seed."));
            }

            radii.Sort(); // Native activates slots from index zero; closest slots mature first.
            int seed = ContractFactory.MixSeed(galaxySeed, hostId, PhaseStream ^ hostSeed);
            var orbits = new CombatHiveOrbit[SlotCount];
            for (int slot = 0; slot < SlotCount; slot++)
            {
                double tilt = Unit(seed, slot, 0) * 2 - 1;
                double radius = radii[slot];
                // Current DSP CreateStarPlanets uses this post-build-20700 formula.
                double period = Math.Sqrt(39.47841760435743 * radius * radius * radius / (NativeHiveGravity * mass));
                orbits[slot] = new CombatHiveOrbit(radii[slot],
                    (float)(Math.Sign(tilt) * Math.Pow(Math.Abs(tilt), 0.7) * 90),
                    (float)(Unit(seed, slot, 1) * 360), (float)(Unit(seed, slot, 2) * 360), period);
            }
            ValidateFrozen(hostId, orbits);
            return orbits;
        }

        private static double Unit(int seed, int slot, int channel) =>
            (ContractFactory.MixSeed(seed, slot, channel) - 1.0) / int.MaxValue;

        private static bool Clears(float radius, IReadOnlyList<CombatRadialBand> occupied, List<float> radii)
        {
            foreach (CombatRadialBand band in occupied)
                if (band.AvailableAt(radius) < BodyClearanceAu) return false;
            foreach (float previous in radii)
                if (Math.Abs((double)radius - previous) < RingSpacingAu) return false;
            return true;
        }

        private static bool FillEarliest(List<float> radii, IReadOnlyList<CombatRadialBand> occupied,
            double maxRadius, out float required, out string obstacle)
        {
            required = RoundOutward(1 / SizeOrbitPlanner.UnitsPerAu);
            int obstacleAstroId = 0;
            float obstacleRingAu = -1f;
            while (radii.Count < SlotCount)
            {
                if (required > maxRadius)
                {
                    obstacle = obstacleRingAu >= 0f
                        ? FormattableString.Invariant($"the reserved hive ring at {obstacleRingAu:F4} AU")
                        : obstacleAstroId != 0
                            ? "astro " + obstacleAstroId
                            : "the host centre";
                    return false;
                }
                double next = required;
                foreach (CombatRadialBand band in occupied)
                    if (band.AvailableAt(required) < BodyClearanceAu && band.OuterAu + BodyClearanceAu > next)
                    {
                        next = band.OuterAu + BodyClearanceAu;
                        obstacleAstroId = band.AstroId;
                        obstacleRingAu = -1f;
                    }
                for (int i = 0; i < radii.Count; i++)
                    if (Math.Abs((double)required - radii[i]) < RingSpacingAu && radii[i] + RingSpacingAu > next)
                    {
                        next = radii[i] + RingSpacingAu;
                        obstacleRingAu = radii[i];
                    }
                if (next > required)
                {
                    required = RoundOutward(next);
                    continue;
                }
                radii.Add(required);
                obstacleRingAu = required;
                required = RoundOutward(required + RingSpacingAu);
            }
            obstacle = null;
            return true;
        }

        // Choose the next native radius on a one-world-unit grid. Each loop
        // crosses an obstacle's far edge or reserves one of the eight slots.
        private static float RoundOutward(double value)
        {
            double units = Math.Ceiling(value * SizeOrbitPlanner.UnitsPerAu);
            float candidate = (float)(units / SizeOrbitPlanner.UnitsPerAu);
            return candidate >= value ? candidate : (float)((units + 1) / SizeOrbitPlanner.UnitsPerAu);
        }

        internal static void ValidateFrozen(int hostId, CombatHiveOrbit[] orbits)
        {
            if (orbits == null || orbits.Length != SlotCount)
                throw Invalid(hostId, 0, "A combat contract needs exactly eight native slots.");
            for (int slot = 0; slot < SlotCount; slot++)
            {
                CombatHiveOrbit orbit = orbits[slot];
                if (!(orbit.RadiusAu > 0 && orbit.RadiusAu <= NativeLocalReachAu - BoundaryReserveAu) ||
                    (slot > 0 && (double)orbit.RadiusAu - orbits[slot - 1].RadiusAu < RingSpacingAu) ||
                    !(orbit.InclinationDegrees >= -90 && orbit.InclinationDegrees <= 90) ||
                    !(orbit.LongitudeDegrees >= 0 && orbit.LongitudeDegrees <= 360) ||
                    !(orbit.PhaseDegrees >= 0 && orbit.PhaseDegrees <= 360) ||
                    !double.IsFinite(orbit.PeriodSeconds) || orbit.PeriodSeconds <= 0)
                    throw Invalid(hostId, slot, "The frozen orbit, phase or spacing is invalid.");
            }
        }

        internal static TitanWorldsGenerationException Invalid(int hostId, int slot, string reason) =>
            new TitanWorldsGenerationException("Dark Fog layout", $"host {hostId}, hive slot {slot + 1}", reason);
    }
}
