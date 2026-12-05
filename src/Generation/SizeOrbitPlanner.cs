using System;
using System.Globalization;
using TitanWorlds.Validation;

namespace TitanWorlds.Generation
{
    internal readonly struct SizeOrbitBody
    {
        internal SizeOrbitBody(int id, int parentIndex, double surfaceRadius, float orbitRadiusAu)
        {
            Id = id;
            ParentIndex = parentIndex;
            SurfaceRadius = surfaceRadius;
            OrbitRadiusAu = orbitRadiusAu;
        }

        internal int Id { get; }
        internal int ParentIndex { get; }
        internal double SurfaceRadius { get; }
        internal float OrbitRadiusAu { get; }
    }

    internal static class SizeOrbitPlanner
    {
        // PlanetData.UpdateRuntimePose converts AU to universe units using GalaxyData.AU.
        internal const double UnitsPerAu = 40000.0;
        // Leave room for the native 400-unit planet departure and 900-unit
        // arrival distances, even at the closest points of adjacent envelopes.
        internal const double SurfaceGap = 1000.0;
        private const double LegacyRoundingTolerance = 0.01;

        internal static float[] Settle(int hostId, double starRadius, SizeOrbitBody[] bodies, bool restore,
            double outerLimit = double.PositiveInfinity)
        {
            // Ordinary hosts use StarData.physicsRadius, a native float in world units.
            // Central hosts supply the outer boundary of the stellar group in those same units.
            if (!(starRadius > 0 && starRadius <= float.MaxValue))
                throw new TitanWorldsGenerationException("Orbit clearance", $"star {hostId}",
                    "The stellar boundary must be finite, positive, and within the native radius range.");

            var orbitRadii = new float[bodies.Length];
            var outerRadii = new double[bodies.Length];
            var precedingIds = new int[bodies.Length];
            for (int i = 0; i < bodies.Length; i++)
            {
                SizeOrbitBody body = bodies[i];
                int parent = body.ParentIndex;
                if (!(body.SurfaceRadius > 0) || double.IsInfinity(body.SurfaceRadius) ||
                    !(body.OrbitRadiusAu > 0) || float.IsInfinity(body.OrbitRadiusAu) || parent < -1 ||
                    parent >= i || (parent >= 0 && bodies[parent].ParentIndex != -1))
                    throw Invalid(hostId, body.Id, "The generation input has an invalid size, orbit, or moon parent.");

                if (parent == -1)
                {
                    outerRadii[i] = body.SurfaceRadius;
                    precedingIds[i] = body.Id;
                    continue;
                }

                orbitRadii[i] = Separate(hostId, body.Id, body.SurfaceRadius, body.OrbitRadiusAu,
                    outerRadii[parent], precedingIds[parent], restore);
                outerRadii[parent] = orbitRadii[i] * UnitsPerAu + body.SurfaceRadius;
                precedingIds[parent] = body.Id;
            }

            double previousOuter = starRadius;
            int previousId = hostId * 100;
            for (int i = 0; i < bodies.Length; i++)
            {
                SizeOrbitBody body = bodies[i];
                if (body.ParentIndex >= 0) continue;
                // A primary's entire moon envelope also sweeps inward. Treat it
                // as a sphere when separating any two adjacent primary orbits.
                orbitRadii[i] = Separate(hostId, body.Id, outerRadii[i], body.OrbitRadiusAu,
                    previousOuter, previousId, restore);
                previousOuter = orbitRadii[i] * UnitsPerAu + outerRadii[i];
                previousId = body.Id;
            }
            if (previousOuter > outerLimit)
            {
                if (restore)
                    throw OutsideLimit(hostId, previousId, previousOuter, outerLimit);
                FitPrimaryEnvelope(hostId, starRadius, bodies, outerRadii, orbitRadii, previousOuter, outerLimit);
            }
            return orbitRadii;
        }

        private static void FitPrimaryEnvelope(int hostId, double starRadius, SizeOrbitBody[] bodies,
            double[] radii, float[] orbits, double originalEdge, double limit)
        {
            var compact = new float[bodies.Length];
            double edge = starRadius;
            int previous = hostId * 100;
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i].ParentIndex >= 0) continue;
                compact[i] = Separate(hostId, bodies[i].Id, radii[i], float.Epsilon, edge, previous, false);
                edge = compact[i] * UnitsPerAu + radii[i];
                previous = bodies[i].Id;
            }
            if (edge > limit) throw OutsideLimit(hostId, previous, edge, limit);

            // Scale excess spacing toward the compact solution. Keep several
            // world units available for the final outward float rounding.
            double fraction = Math.Max(0, (limit - edge - 4) / (originalEdge - edge));
            edge = starRadius;
            previous = hostId * 100;
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i].ParentIndex >= 0) continue;
                float desired = (float)(compact[i] + (orbits[i] - (double)compact[i]) * fraction);
                orbits[i] = Separate(hostId, bodies[i].Id, radii[i], desired, edge, previous, false);
                edge = orbits[i] * UnitsPerAu + radii[i];
                previous = bodies[i].Id;
            }
            if (edge > limit) throw OutsideLimit(hostId, previous, edge, limit);
        }

        private static TitanWorldsGenerationException OutsideLimit(int hostId, int bodyId, double required, double limit) =>
            Invalid(hostId, bodyId, FormattableString.Invariant(
                $"The outer orbit including its moons needs {required / UnitsPerAu:F3} AU, with {limit / UnitsPerAu:F3} AU available after navigation and hive clearance. Reduce the occupied layout or change the seed."));

        internal static double OuterEdgeAu(SizeOrbitBody body, float parentOrbitRadiusAu) =>
            (double)parentOrbitRadiusAu + body.OrbitRadiusAu + body.SurfaceRadius / UnitsPerAu;

        private static float Separate(int hostId, int bodyId, double surfaceRadius, float orbitRadiusAu,
            double innerOuterEdge, int innerId, bool restore)
        {
            double gap = Clearance(orbitRadiusAu, surfaceRadius, innerOuterEdge);
            if (gap >= SurfaceGap) return orbitRadiusAu;

            double requiredDistance = innerOuterEdge + surfaceRadius + SurfaceGap;
            if (restore)
            {
                // Preserve the original tolerance and recognize the one float the
                // old outward move could actually have written for this inner edge.
                // Round-to-nearest could consume more than its 0.01-unit cushion.
                float legacyRadiusAu = (float)((requiredDistance + LegacyRoundingTolerance) / UnitsPerAu);
                if (gap >= SurfaceGap - LegacyRoundingTolerance || (gap > 0 && orbitRadiusAu == legacyRadiusAu))
                    return orbitRadiusAu;
                throw Invalid(hostId, bodyId, $"The frozen orbit leaves {gap.ToString("F2", CultureInfo.InvariantCulture)} " +
                    $"units to astro {innerId}. This orbit requires {SurfaceGap} units of radial surface clearance.");
            }

            float candidate = (float)(requiredDistance / UnitsPerAu);
            if (Clearance(candidate, surfaceRadius, innerOuterEdge) < SurfaceGap)
            {
                // The candidate is positive. Its next bit pattern is the next float outward.
                candidate = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(candidate) + 1);
            }
            if (!(float.IsFinite(candidate) && Clearance(candidate, surfaceRadius, innerOuterEdge) >= SurfaceGap))
                throw Invalid(hostId, bodyId, $"No native orbit radius clears astro {innerId} by {SurfaceGap} units.");
            return candidate;
        }

        private static double Clearance(float orbitRadiusAu, double surfaceRadius, double innerOuterEdge) =>
            orbitRadiusAu * UnitsPerAu - surfaceRadius - innerOuterEdge;

        private static TitanWorldsGenerationException Invalid(int hostId, int bodyId, string reason) =>
            new TitanWorldsGenerationException("Orbit clearance", $"star {hostId}, planet {bodyId}", reason);
    }
}
