using System;
using System.Collections.Generic;
using TitanWorlds.Models;

namespace TitanWorlds.Generation
{
    internal static class NaturalLayoutPlanner
    {
        private const int CountStream = 1;
        private const int GiantOrbitStream = 2;
        private const int RadiusStream = 3;
        private const int MoonParentStream = 4;
        private const int MoonRadiusStream = 5;
        private const ulong LayoutSalt = 0x54574E41544C4159UL;

        internal static BodySpec[] PlanStar(int galaxySeed, int starIndex, int starSeed, PlanetaryLayout layout)
        {
            bool birth = starIndex == LayoutPlanner.BirthStarIndex;
            layout.Validate(birth);
            var random = new LayoutDraw(galaxySeed, starIndex, starSeed);
            (int primaries, int giants, int moons) = PickCounts(layout, birth, random);
            bool[] isGiant = PickGiantOrbits(primaries, giants, birth, random);
            var sizes = new int[primaries + 1];
            var radii = new int[sizes.Length];
            for (int orbit = 1; orbit <= primaries; orbit++)
            {
                sizes[orbit] = PickSize(isGiant[orbit] ? layout.GiantSizes : layout.RockySizes, random, orbit);
                radii[orbit] = (int)SizeChoices.EffectiveRadius(isGiant[orbit]
                    ? PlanetSizeCategory.GasGiant : PlanetSizeCategory.Rocky, sizes[orbit]);
            }
            if (birth && layout.UsesBirthSize) ApplyBirthGiantFloor(layout, sizes, radii);
            int[] satellites = PickMoonParents(layout, isGiant, radii, moons, birth, random);
            return EmitBodies(isGiant, sizes, radii, satellites, primaries + moons, birth, layout, random);
        }

        private static void ApplyBirthGiantFloor(PlanetaryLayout layout, int[] sizes, int[] radii)
        {
            const int giant = LayoutPlanner.BirthGiantOrdinal;
            int birthRadius = (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, layout.BirthSizeSteps);
            if (radii[giant] >= birthRadius) return;
            for (int step = layout.GiantSizes.Minimum; step <= layout.GiantSizes.Maximum; step++)
            {
                if (!layout.GiantSizes.Allows(step)) continue;
                int giantRadius = (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.GasGiant, step);
                if (giantRadius < birthRadius) continue;
                sizes[giant] = step;
                radii[giant] = giantRadius;
                return;
            }
        }

        private static (int Primaries, int Giants, int Moons) PickCounts(PlanetaryLayout layout, bool birth, LayoutDraw random)
        {
            var feasible = new List<(int Primaries, int Giants, int Moons, long Weight)>(layout.FeasibleChoices(birth));
            long total = 0;
            foreach (var combination in feasible) total += combination.Weight;
            long pick = random.Below(total, CountStream);
            foreach (var combination in feasible)
            {
                pick -= combination.Weight;
                if (pick < 0) return (combination.Primaries, combination.Giants, combination.Moons);
            }
            throw new InvalidOperationException("The weighted planetary count draw has no feasible combination.");
        }

        private static bool[] PickGiantOrbits(int primaries, int giants, bool birth, LayoutDraw random)
        {
            var result = new bool[primaries + 1];
            int remaining = giants;
            if (birth)
            {
                result[LayoutPlanner.BirthGiantOrdinal] = true;
                remaining--;
            }
            int firstOrbit = birth ? LayoutPlanner.BirthGiantOrdinal + 1 : 1;
            for (int draw = 0; draw < remaining; draw++)
            {
                int total = 0;
                for (int orbit = firstOrbit; orbit <= primaries; orbit++)
                    if (!result[orbit]) total += orbit;
                long pick = random.Below(total, GiantOrbitStream, draw);
                for (int orbit = firstOrbit; orbit <= primaries; orbit++)
                {
                    if (result[orbit]) continue;
                    pick -= orbit;
                    if (pick >= 0) continue;
                    result[orbit] = true;
                    break;
                }
            }
            return result;
        }

        private static int PickSize(WeightedCount sizes, LayoutDraw random, int ordinal, int stream = RadiusStream)
        {
            int total = 0;
            for (int step = sizes.Minimum; step <= sizes.Maximum; step++) total += sizes.Weight(step);
            long pick = random.Below(total, stream, ordinal);
            for (int step = sizes.Minimum; step <= sizes.Maximum; step++)
            {
                pick -= sizes.Weight(step);
                if (pick < 0) return step;
            }
            throw new InvalidOperationException("The weighted radius draw has no allowed half step.");
        }

        private static int[] PickMoonParents(PlanetaryLayout layout, bool[] isGiant, int[] radii,
            int moons, bool birth, LayoutDraw random)
        {
            var result = new int[isGiant.Length];
            int reserved = birth ? 1 : 0;
            if (birth) result[LayoutPlanner.BirthGiantOrdinal] = reserved;
            var weights = new int[isGiant.Length];
            int firstOrbit = birth && isGiant.Length == 3 ? 2 : 1;
            for (int draw = reserved; draw < moons; draw++)
            {
                int total = 0;
                for (int orbit = firstOrbit; orbit < isGiant.Length; orbit++)
                {
                    MoonPreference preference = isGiant[orbit] ? layout.GiantMoons : layout.RockyMoons;
                    int weight = result[orbit] >= preference.Capacity ? 0 :
                        preference.Affinity * radii[orbit] * (isGiant[orbit] && result[orbit] > 0 ? 2 : 1);
                    weights[orbit] = weight;
                    total += weight;
                }
                long pick = random.Below(total, MoonParentStream, draw);
                for (int orbit = firstOrbit; orbit < weights.Length; orbit++)
                {
                    pick -= weights[orbit];
                    if (pick >= 0) continue;
                    result[orbit]++;
                    break;
                }
            }
            return result;
        }

        private static BodySpec[] EmitBodies(bool[] isGiant, int[] sizes, int[] radii, int[] satellites,
            int bodies, bool birth, PlanetaryLayout layout, LayoutDraw random)
        {
            var result = new BodySpec[bodies];
            int index = 0;
            for (int orbit = 1; orbit < sizes.Length; orbit++)
            {
                int parent = index++;
                result[parent] = new BodySpec
                {
                    Index = parent,
                    Gas = isGiant[orbit],
                    PrimaryOrdinal = orbit,
                    OrbitIndex = orbit,
                    SizeSteps = sizes[orbit],
                    TerrestrialRadius = isGiant[orbit] ? SizeChoices.RockyBaselineRadius : radii[orbit],
                    GasScale = isGiant[orbit] ? radii[orbit] / 80 : 0
                };
                if (!birth || orbit != 1) AddMoons(orbit, parent);
                if (birth && orbit == LayoutPlanner.BirthGiantOrdinal) AddMoons(1, 0);
            }
            if (layout.OrderParentSizes) OrderParentAndMoonSizes(result);
            return result;

            void AddMoons(int parentOrbit, int parent)
            {
                for (int slot = 1; slot <= satellites[parentOrbit]; slot++)
                {
                    bool isBirth = birth && parentOrbit == LayoutPlanner.BirthGiantOrdinal && slot == 1;
                    int steps = isBirth ? layout.BirthSizeSteps : layout.RandomizeAllSizes
                        ? PickSize(layout.RockySizes, random, (parentOrbit << 8) | slot, MoonRadiusStream)
                        : SizeChoices.MinimumHalfSteps;
                    var moon = new BodySpec
                    {
                        Index = index,
                        IsMoon = true,
                        Birth = isBirth,
                        PrimaryOrdinal = parentOrbit,
                        OrbitIndex = slot,
                        MoonSlot = slot,
                        ParentOrdinal = parentOrbit,
                        ParentIndex = parent,
                        SizeSteps = steps,
                        TerrestrialRadius = (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, steps)
                    };
                    result[index++] = moon;
                }
            }
        }

        internal static void OrderParentAndMoonSizes(BodySpec[] bodies)
        {
            for (int i = 0; i < bodies.Length; i++)
            {
                BodySpec parent = bodies[i];
                if (parent.IsMoon || parent.Gas || parent.Birth) continue;
                BodySpec largest = parent;
                foreach (BodySpec moon in bodies)
                    if (moon.IsMoon && !moon.Birth && moon.ParentIndex == i && moon.SizeSteps > largest.SizeSteps)
                        largest = moon;
                if (!ReferenceEquals(largest, parent)) SwapRocky(parent, largest);
            }

            foreach (BodySpec moon in bodies)
            {
                if (!moon.IsMoon || moon.Birth) continue;
                BodySpec parent = bodies[moon.ParentIndex];
                int giantRadius = parent.GasScale * 80;
                if (!parent.Gas || moon.TerrestrialRadius <= giantRadius) continue;

                BodySpec target = null;
                foreach (BodySpec other in bodies)
                {
                    if (!other.IsMoon || other.Birth || other.TerrestrialRadius > giantRadius) continue;
                    BodySpec otherParent = bodies[other.ParentIndex];
                    if (otherParent.Gas && otherParent.GasScale * 80 >= moon.TerrestrialRadius &&
                        (target == null || other.SizeSteps > target.SizeSteps))
                        target = other;
                }
                if (target == null)
                {
                    // Growing this primary preserves its size ordering with all of its own moons.
                    foreach (BodySpec primary in bodies)
                        if (!primary.IsMoon && !primary.Gas && !primary.Birth && primary.TerrestrialRadius <= giantRadius &&
                            (target == null || primary.SizeSteps > target.SizeSteps))
                            target = primary;
                }
                if (target != null) SwapRocky(moon, target);
            }
        }

        private static void SwapRocky(BodySpec a, BodySpec b)
        {
            (a.SizeSteps, b.SizeSteps) = (b.SizeSteps, a.SizeSteps);
            (a.TerrestrialRadius, b.TerrestrialRadius) = (b.TerrestrialRadius, a.TerrestrialRadius);
        }

        private readonly struct LayoutDraw
        {
            private readonly ulong _seed;

            internal LayoutDraw(int galaxySeed, int starIndex, int starSeed)
            {
                ulong galaxyAndStarSeed = ((ulong)unchecked((uint)galaxySeed) << 32) | unchecked((uint)starSeed);
                _seed = Mix(galaxyAndStarSeed ^ LayoutSalt) ^ Mix(unchecked((uint)starIndex) + LayoutSalt);
            }

            internal long Below(long total, int stream, int ordinal = 0)
            {
                if (total <= 0) throw new InvalidOperationException("The layout draw has no eligible positive weights.");
                ulong address = ((ulong)(uint)stream << 32) | (uint)ordinal;
                double quantile = (Mix(_seed ^ address) >> 11) * (1.0 / (1UL << 53));
                return Math.Min(total - 1, (long)(quantile * total));
            }

            private static ulong Mix(ulong word)
            {
                word = unchecked((word ^ (word >> 30)) * 0xbf58476d1ce4e5b9UL);
                word = unchecked((word ^ (word >> 27)) * 0x94d049bb133111ebUL);
                return word ^ (word >> 31);
            }
        }
    }
}
