using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class CompanionRareVeinEnricher
    {
        private const int AssignmentStream = 0x52564e31;
        private const int PlacementStream = 0x52564e32;
        private const int CandidateStream = 0x52564e33;
        private const int PlacementAttempts = 96;
        private const float NativeNodeSpacing = 2.1f;
        private const float NativeCenterSpacing = NativeNodeSpacing * 14f;
        private static readonly EVeinType[] DwarfOres = { EVeinType.Diamond, EVeinType.Fractal, EVeinType.Grat };
        private static readonly ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, RegisteredPlan>> Plans =
            new ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, RegisteredPlan>>();

        private readonly struct RegisteredPlan
        {
            internal readonly float Radius;
            internal readonly int Seed;
            internal readonly float ResourceMultiplier;
            internal readonly EvolutionVeinGoal[] Goals;

            internal RegisteredPlan(PlanetData planet, P2Contract world, EvolutionVeinGoal[] goals)
            {
                Radius = planet.realRadius;
                Seed = ContractFactory.MixSeed(world.Input.Seed, planet.id,
                    ContractFactory.MixSeed(planet.seed, planet.star.seed, PlacementStream));
                ResourceMultiplier = (float)world.Input.ResourceMultiplier;
                Goals = goals;
            }
        }

        internal static void PrepareHost(StarData star, StarContract host, P2Contract world, StellarEvolution flags,
            bool restoring)
        {
            string path = "stars[" + star.index + "].evolution";
            if (restoring)
            {
                P2Contract.Require(flags == host.Evolution, path, "The reconstructed stellar members differ from the frozen evolution.");
            }
            else
            {
                host.Evolution = flags;
                FreezeGoals(star, host, world.Input.Seed);
            }
            foreach (BodyContract body in host.Bodies)
            {
                if (body.EvolutionVeins == null || body.EvolutionVeins.Length == 0) continue;
                PlanetData planet = star.planets[body.Index];
                Plans.GetValue(planet.galaxy, _ => new ConcurrentDictionary<int, RegisteredPlan>())
                    .TryAdd(planet.id, new RegisteredPlan(planet, world, body.EvolutionVeins));
            }
        }

        private static void FreezeGoals(StarData star, StarContract host, int galaxySeed)
        {
            bool remnant = (host.Evolution & StellarEvolution.Remnant) != 0;
            bool dwarf = (host.Evolution & StellarEvolution.WhiteDwarfCompanion) != 0;
            bool giant = (host.Evolution & StellarEvolution.GiantCompanion) != 0;
            if (!remnant && !dwarf && !giant) return;

            int hostSeed = ContractFactory.MixSeed(galaxySeed, star.id, star.seed);
            int reserve = remnant || dwarf ? SelectReserve(star, host.Bodies, hostSeed, host.Evolution) : -1;
            if (reserve < 0)
                host.UnavailableReserves = host.Evolution & (StellarEvolution.Remnant | StellarEvolution.WhiteDwarfCompanion);

            foreach (BodyContract body in host.Bodies)
            {
                if (body.Gas || body.Birth) continue;
                PlanetData planet = star.planets[body.Index];
                var random = new DotNet35Random(ContractFactory.MixSeed(hostSeed, planet.id, AssignmentStream));
                var goals = new SortedDictionary<EVeinType, EvolutionVeinGoal>();
                bool guaranteed = body.Index == reserve;
                if (remnant)
                {
                    if (guaranteed || random.NextDouble() < 0.35)
                        AddGoal(EVeinType.Mag, random.Next(2, 6), guaranteed);
                    if (!guaranteed && random.NextDouble() < 0.40)
                        AddGoal(EVeinType.Grat, random.Next(2, 4));
                }
                if (dwarf && (guaranteed || random.NextDouble() < 0.35))
                {
                    if (body.ExcludeVeins == 0)
                    {
                        int first = random.Next(DwarfOres.Length);
                        AddGoal(DwarfOres[first], random.Next(2, 4), guaranteed);
                        if (random.NextDouble() < 0.40)
                            AddGoal(DwarfOres[(first + random.Next(1, DwarfOres.Length)) % DwarfOres.Length],
                                random.Next(2, 4), guaranteed);
                    }
                    else
                    {
                        var allowedDwarf = new List<EVeinType>(DwarfOres.Length);
                        foreach (EVeinType ore in DwarfOres)
                            if ((body.ExcludeVeins & (1u << (int)ore)) == 0) allowedDwarf.Add(ore);
                        if (allowedDwarf.Count > 0)
                        {
                            int first = random.Next(allowedDwarf.Count);
                            AddGoal(allowedDwarf[first], random.Next(2, 4), guaranteed);
                            if (allowedDwarf.Count > 1 && random.NextDouble() < 0.40)
                                AddGoal(allowedDwarf[(first + random.Next(1, allowedDwarf.Count)) % allowedDwarf.Count],
                                    random.Next(2, 4), guaranteed);
                        }
                    }
                }
                if (giant && random.NextDouble() < 0.35)
                {
                    EVeinType type = (random.Next(3), planet.algoId) switch
                    {
                        (0, not 7) => EVeinType.Bamboo,
                        (1, _) => EVeinType.Silicium,
                        _ => EVeinType.Titanium
                    };
                    AddGoal(type, random.Next(2, 5));
                }
                if (goals.Count == 0) continue;
                body.EvolutionVeins = new EvolutionVeinGoal[goals.Count];
                goals.Values.CopyTo(body.EvolutionVeins, 0);

                void AddGoal(EVeinType type, int count, bool required = false)
                {
                    if ((body.ExcludeVeins & (1u << (int)type)) != 0) return;
                    if (goals.TryGetValue(type, out EvolutionVeinGoal existing))
                    {
                        count = Math.Max(count, existing.Clusters);
                        required |= existing.Guaranteed;
                    }
                    goals[type] = new EvolutionVeinGoal(type, count, required);
                }
            }
        }

        private const uint MagMask = 1u << (int)EVeinType.Mag;
        private const uint DwarfMask = (1u << (int)EVeinType.Diamond) | (1u << (int)EVeinType.Fractal) | (1u << (int)EVeinType.Grat);

        private static int SelectReserve(StarData star, BodyContract[] bodies, int hostSeed, StellarEvolution evolution)
        {
            bool needsMag = (evolution & StellarEvolution.Remnant) != 0;
            bool needsDwarf = (evolution & StellarEvolution.WhiteDwarfCompanion) != 0;
            var candidates = new List<(int Index, int Priority, int Rank)>();
            foreach (BodyContract body in bodies)
            {
                if (body.Gas || body.Birth) continue;
                if (needsMag && (body.ExcludeVeins & MagMask) != 0) continue;
                if (needsDwarf && (body.ExcludeVeins & DwarfMask) == DwarfMask) continue;
                PlanetData planet = star.planets[body.Index];
                int priority = (body.IsMoon ? 2 : 0) + (HasLiquid(planet) ? 1 : 0);
                candidates.Add((body.Index, priority, ContractFactory.MixSeed(hostSeed, planet.id, CandidateStream)));
            }
            candidates.Sort((first, second) =>
            {
                int compare = first.Priority.CompareTo(second.Priority);
                if (compare != 0) return compare;
                compare = first.Rank.CompareTo(second.Rank);
                return compare != 0 ? compare : first.Index.CompareTo(second.Index);
            });
            foreach (var candidate in candidates)
            {
                PlanetData planet = star.planets[candidate.Index];
                if (!HasLiquid(planet) || HasDryGround(planet)) return candidate.Index;
                TitanWorldsPlugin.SafeLogInfo($"TW_EVOLUTION_RESERVE_SKIP host={star.id} planet={planet.id} reason=no-dry-ground");
            }
            TitanWorldsPlugin.SafeLogWarning($"TW_EVOLUTION_RESERVE_MISSING host={star.id} reason=no-eligible-dry-body");
            return -1;
        }

        private static bool HasDryGround(PlanetData planet)
        {
            PlanetData copy = PlanetData.GetUnloadedCopy(planet);
            try
            {
                copy.RegenerateRawDataTerrainOnlyImmediately();
                PlanetRawData data = copy.data;
                float scale = copy.scale;
                for (int i = 0; i < data.heightData.Length; i++)
                {
                    if (IsDryHeight(copy, data.heightData[i] * 0.01f * scale) &&
                        IsDryHeight(copy, ReadWorldHeight(copy, data.vertices[i]))) return true;
                }
                return false;
            }
            finally { PlanetData.ReleaseCopy(copy); }
        }

        internal static int Append(PlanetData planet, Vector3[] centers, int nativeCenters)
        {
            if (planet?.galaxy == null || planet.factory != null ||
                !Plans.TryGetValue(planet.galaxy, out var entries) || !entries.TryGetValue(planet.id, out RegisteredPlan plan) ||
                planet.realRadius != plan.Radius || SavedFactoryAlreadyOwnsVeins(planet))
                return nativeCenters;

            PlanetRawData data = planet.data;
            if (data?.veinPool == null) return nativeCenters;
            int nativeCursor = data.veinCursor;
            var occupiedNodes = new List<Vector3>(nativeCursor);
            for (int i = 1; i < nativeCursor; i++)
                if (data.veinPool[i].id == i) occupiedNodes.Add(data.veinPool[i].pos.normalized);
            var sites = new Vector3[7];
            int count = nativeCenters;
            // Both guarantees have first claim on the same center budget. The
            // caller snapshots native templates before this method appends.
            uint excluded = DesignedVeinRules.ExcludeMask(planet);
            foreach (bool guaranteed in new[] { true, false })
            foreach (EvolutionVeinGoal goal in plan.Goals)
            {
                if (goal.Guaranteed != guaranteed || (excluded & (1u << (int)goal.Type)) != 0) continue;
                int existing = CountNativeGroups(data.veinPool, nativeCursor, goal.Type);
                int remaining = goal.Clusters - existing;
                var random = new DotNet35Random(ContractFactory.MixSeed(plan.Seed, (int)goal.Type, PlacementStream));
                while (remaining > 0 && count < AreaVeinClusters.CenterCapacity &&
                    TryPlace(planet, goal, centers, count, occupiedNodes, sites, random, out Vector3 center, out int nodes))
                {
                    centers[count++] = center;
                    for (int i = 0; i < nodes; i++)
                    {
                        data.AddVeinData(CreateNode(planet, goal.Type, (short)count, sites[i], plan.ResourceMultiplier, random));
                        data.EraseVegetableAtPoint(sites[i]);
                        occupiedNodes.Add(sites[i].normalized);
                    }
                    remaining--;
                }
                if (guaranteed && remaining > 0)
                    TitanWorldsPlugin.SafeLogWarning($"TW_EVOLUTION_RESERVE_LIMIT host={planet.star.id} planet={planet.id} " +
                        $"type={goal.Type} placed={goal.Clusters - remaining} wanted={goal.Clusters} centers={count}");
            }
            return count;
        }

        private static bool SavedFactoryAlreadyOwnsVeins(PlanetData planet)
        {
            PlanetData[] bodies = planet.star?.planets;
            // PlanetFactory.Init sets the live factory pointer before making a
            // first-generation copy, but allocates its vein pool afterwards.
            return bodies != null && (uint)planet.index < bodies.Length && bodies[planet.index]?.factory?.veinPool != null;
        }

        private static int CountNativeGroups(VeinData[] native, int cursor, EVeinType type)
        {
            Span<bool> found = stackalloc bool[AreaVeinClusters.CenterCapacity + 1];
            found.Clear();
            int count = 0;
            for (int i = 1; i < cursor; i++)
            {
                VeinData node = native[i];
                if (node.id != i || node.type != type || node.groupIndex <= 0 ||
                    node.groupIndex >= found.Length || found[node.groupIndex]) continue;
                found[node.groupIndex] = true;
                count++;
            }
            return count;
        }

        private static bool TryPlace(PlanetData planet, EvolutionVeinGoal goal, Vector3[] centers, int count,
            List<Vector3> occupiedNodes, Vector3[] sites, DotNet35Random random, out Vector3 center, out int nodes)
        {
            float radius = planet.realRadius;
            float spacing = NativeCenterSpacing / radius;
            float clearance = NativeNodeSpacing * 2f / radius;
            for (int attempt = 0; attempt < PlacementAttempts; attempt++)
            {
                double y = random.NextDouble() * 2d - 1d;
                double angle = random.NextDouble() * 2d * Math.PI;
                double ring = Math.Sqrt(1d - y * y);
                center = new Vector3((float)(ring * Math.Cos(angle)), (float)y, (float)(ring * Math.Sin(angle)));
                if (Clear(center, centers, count, spacing) &&
                    TryCluster(planet, goal.Type, center, clearance, occupiedNodes, sites, out nodes) && nodes >= 4)
                    return true;
            }

            if (goal.Guaranteed)
            {
                // A sparse coast can be missed by the seeded large-cluster draw.
                // Exhaust the actual mesh at normal node clearance as a rescue.
                PlanetRawData data = planet.data;
                int start = random.Next(data.vertices.Length);
                for (int n = 0; n < data.vertices.Length; n++)
                {
                    int i = (start + n) % data.vertices.Length;
                    if (!IsDryHeight(planet, data.heightData[i] * 0.01f * planet.scale)) continue;
                    center = data.vertices[i];
                    if (Clear(center, centers, count, clearance) &&
                        TryCluster(planet, goal.Type, center, clearance, occupiedNodes, sites, out nodes))
                        return true;
                }
            }

            center = Vector3.zero;
            nodes = 0;
            return false;
        }

        private static bool Clear(Vector3 candidate, Vector3[] centers, int count, float separation)
        {
            float minimum = separation * separation;
            for (int i = 0; i < count; i++)
                if ((candidate - centers[i]).sqrMagnitude < minimum) return false;
            return true;
        }

        private static bool TryCluster(PlanetData planet, EVeinType type, Vector3 center, float clearance,
            List<Vector3> occupied, Vector3[] sites, out int nodes)
        {
            nodes = 0;
            if (!TrySurface(planet, type, center, clearance, occupied, out sites[0])) return false;
            nodes = 1;
            Vector3 axis = Math.Abs(center.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 u = Vector3.Cross(axis, center).normalized * (NativeNodeSpacing * 1.12f / planet.realRadius);
            Vector3 v = Vector3.Cross(center, u);
            for (int i = 0; i < 6; i++)
            {
                double angle = i * (Math.PI / 3.0);
                Vector3 direction = (center + u * (float)Math.Cos(angle) + v * (float)Math.Sin(angle)).normalized;
                if (TrySurface(planet, type, direction, clearance, occupied, out sites[nodes])) nodes++;
            }
            return true;
        }

        private static bool TrySurface(PlanetData planet, EVeinType type, Vector3 direction, float clearance,
            List<Vector3> occupied, out Vector3 position)
        {
            position = Vector3.zero;
            float height = ReadWorldHeight(planet, direction);
            if (!IsDryHeight(planet, height)) return false;
            if ((type == EVeinType.Silicium || type == EVeinType.Titanium) &&
                !AreaVeinClusters.LegalCenter(planet.algoId, type, planet.algoId == 7 ? height :
                    GeometryCompatibilityPatches.ScreeningVeinHeight(height / planet.scale, planet),
                    planet.radius, planet.scale)) return false;
            float minimum = clearance * clearance;
            foreach (Vector3 node in occupied)
                if ((direction - node).sqrMagnitude < minimum) return false;
            position = direction * height;
            return true;
        }

        private static bool HasLiquid(PlanetData planet) => planet.waterItemId != 0 && planet.waterItemId != -2;
        internal static bool IsDryHeight(PlanetData planet, float height) =>
            height > 0f && !float.IsInfinity(height) && (!HasLiquid(planet) || height >= DryHeight(planet));
        private static float DryHeight(PlanetData planet) =>
            HasLiquid(planet) ? Math.Max(planet.realRadius, planet.realRadius + planet.waterHeight) : 0f;
        private static float ReadWorldHeight(PlanetData planet, Vector3 direction) =>
            GeometryCompatibilityPatches.QueryBaseVeinHeight(planet.data, direction) * planet.scale;

        private static VeinData CreateNode(PlanetData planet, EVeinType type, short group, Vector3 position,
            float resourceMultiplier, DotNet35Random random)
        {
            int id = (int)type;
            float coefficient = planet.star.resourceCoef;
            if (resourceMultiplier <= 0.1001f)
            {
                if (coefficient > 1f) coefficient = Mathf.Pow(coefficient, 0.8f);
                coefficient *= 0.7f;
            }
            int baseAmount = type is EVeinType.Silicium or EVeinType.Titanium ? 125000 :
                type == EVeinType.Mag ? 45000 : 60000;
            double scaled = random.Next(baseAmount * 85 / 100, baseAmount * 115 / 100 + 1) *
                (double)coefficient * resourceMultiplier;
            return new VeinData
            {
                type = type,
                groupIndex = group,
                pos = position,
                amount = resourceMultiplier >= 99.5f ? 1000000000 : (int)Math.Clamp(Math.Round(scaled), 1d, int.MaxValue),
                modelIndex = (short)random.Next(PlanetModelingManager.veinModelIndexs[id],
                    PlanetModelingManager.veinModelIndexs[id] + PlanetModelingManager.veinModelCounts[id]),
                productId = PlanetModelingManager.veinProducts[id]
            };
        }
    }
}
