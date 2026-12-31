using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class DesignedVeinRules
    {
        private const int SpotStream = 0x44565231;
        private const int RescueStream = 0x44565232;
        private const int PlacementAttempts = 96;
        private const float NativeNodeSpacing = 2.1f;
        private const float NativeCenterSpacing = NativeNodeSpacing * 14f;

        private static readonly ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, DesignedVeinPlan>> Plans =
            new ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, DesignedVeinPlan>>();

        internal readonly struct DesignedVeinPlan
        {
            internal readonly int ParentOrdinal;
            internal readonly int Seed;
            internal readonly float ResourceMultiplier;
            internal readonly uint IncludeMask;
            internal readonly uint ExcludeMask;

            internal DesignedVeinPlan(PlanetData planet, P2Contract world, BodyContract body)
            {
                ParentOrdinal = planet.orbitAround;
                Seed = ContractFactory.MixSeed(world.Input.Seed, planet.id,
                    ContractFactory.MixSeed(planet.seed, planet.star.seed, SpotStream));
                ResourceMultiplier = (float)world.Input.ResourceMultiplier;
                IncludeMask = body.IncludeVeins & PlanetTree.ValidVeinMask;
                ExcludeMask = body.ExcludeVeins & PlanetTree.ValidVeinMask;
            }
        }

        internal static void Register(PlanetData planet, BodyContract body, P2Contract world)
        {
            if (planet?.galaxy == null || body == null || body.Gas || world?.Input == null) return;
            if (body.IncludeVeins == 0 && body.ExcludeVeins == 0) return;
            Plans.GetValue(planet.galaxy, _ => new ConcurrentDictionary<int, DesignedVeinPlan>())
                [planet.id] = new DesignedVeinPlan(planet, world, body);
        }

        internal static bool TryGetPlan(PlanetData planet, out DesignedVeinPlan plan)
        {
            plan = default;
            if (planet?.galaxy == null || planet.type == EPlanetType.Gas) return false;
            return Plans.TryGetValue(planet.galaxy, out var map) &&
                   map.TryGetValue(planet.id, out plan) &&
                   plan.ParentOrdinal == planet.orbitAround;
        }

        internal static uint ExcludeMask(PlanetData planet) =>
            TryGetPlan(planet, out DesignedVeinPlan plan) ? plan.ExcludeMask : 0u;

        internal static uint IncludeMask(PlanetData planet) =>
            TryGetPlan(planet, out DesignedVeinPlan plan) ? plan.IncludeMask : 0u;

        internal static int Install(Harmony harmony)
        {
            HarmonyMethod hook = PatchHelpers.Hook(typeof(DesignedVeinRules), nameof(InjectSpotOverrides));
            Type[] types =
            {
                typeof(PlanetAlgorithm),
                typeof(PlanetAlgorithm7),
                typeof(PlanetAlgorithm11),
                typeof(PlanetAlgorithm12),
                typeof(PlanetAlgorithm13)
            };
            foreach (Type type in types)
            {
                MethodInfo generate = PatchHelpers.DeclaredMethod(type, nameof(PlanetAlgorithm.GenerateVeins), Type.EmptyTypes);
                harmony.Patch(generate, transpiler: hook);
            }
            return types.Length;
        }

        private static IEnumerable<CodeInstruction> InjectSpotOverrides(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            IList<LocalVariableInfo> locals = __originalMethod.GetMethodBody()?.LocalVariables
                ?? throw new InvalidOperationException("Missing local variables in " + __originalMethod.DeclaringType?.Name + ".GenerateVeins.");
            FieldInfo rareVeinsField = PatchHelpers.DeclaredField(typeof(ThemeProto), nameof(ThemeProto.RareVeins));
            FieldInfo planetField = PatchHelpers.DeclaredField(typeof(PlanetAlgorithm), "planet");
            FieldInfo galaxyField = PatchHelpers.DeclaredField(typeof(PlanetData), nameof(PlanetData.galaxy));
            FieldInfo birthPlanetIdField = PatchHelpers.DeclaredField(typeof(GalaxyData), nameof(GalaxyData.birthPlanetId));
            MethodInfo applyMethod = PatchHelpers.DeclaredMethod(typeof(DesignedVeinRules), nameof(ApplySpotOverrides));

            int rareIdx = -1;
            for (int i = 0; i < code.Count; i++)
                if (code[i].LoadsField(rareVeinsField)) rareIdx = i;
            if (rareIdx < 0)
                throw new InvalidOperationException("Missing ThemeProto.RareVeins in " + __originalMethod.DeclaringType?.Name + ".GenerateVeins.");

            int start = Math.Max(0, rareIdx - 50);
            int veinSpotSlot = -1;
            int veinCountSlot = -1;
            int veinOpacitySlot = -1;
            for (int i = start; i < rareIdx; i++)
            {
                if (veinSpotSlot < 0 && code[i].opcode == OpCodes.Ldelema && Equals(code[i].operand, typeof(int)))
                {
                    for (int j = i - 1; j >= Math.Max(start, i - 3); j--)
                    {
                        if (!PatchHelpers.LoadsLocal(code[j])) continue;
                        int slot = PatchHelpers.LocalIndex(code[j]);
                        if (slot >= 0 && slot < locals.Count && locals[slot].LocalType == typeof(int[]))
                        {
                            veinSpotSlot = slot;
                            break;
                        }
                    }
                }
                if (code[i].opcode == OpCodes.Stelem_R4)
                {
                    for (int j = i - 1; j >= Math.Max(start, i - 4); j--)
                    {
                        if (!PatchHelpers.LoadsLocal(code[j])) continue;
                        int slot = PatchHelpers.LocalIndex(code[j]);
                        if (slot >= 0 && slot < locals.Count && locals[slot].LocalType == typeof(float[]))
                        {
                            if (veinCountSlot < 0) veinCountSlot = slot;
                            else if (veinOpacitySlot < 0 && slot != veinCountSlot) veinOpacitySlot = slot;
                            break;
                        }
                    }
                }
            }
            if (veinSpotSlot < 0 || veinCountSlot < 0 || veinOpacitySlot < 0)
                throw new InvalidOperationException("Could not resolve vein arrays in " + __originalMethod.DeclaringType?.Name + ".GenerateVeins.");

            int branchIdx = -1;
            for (int i = rareIdx + 1; i <= Math.Min(code.Count - 1, rareIdx + 6); i++)
            {
                if (code[i].opcode == OpCodes.Blt || code[i].opcode == OpCodes.Blt_S)
                {
                    branchIdx = i;
                    break;
                }
            }
            if (branchIdx < 0)
                throw new InvalidOperationException("Missing RareVeins loop branch in " + __originalMethod.DeclaringType?.Name + ".GenerateVeins.");

            int insertAt = branchIdx + 1;
            if (insertAt + 3 >= code.Count ||
                code[insertAt].opcode != OpCodes.Ldarg_0 ||
                !code[insertAt + 1].LoadsField(planetField) ||
                !code[insertAt + 2].LoadsField(galaxyField) ||
                !code[insertAt + 3].LoadsField(birthPlanetIdField))
                throw new InvalidOperationException("Unexpected birthPlanetId anchor after RareVeins in " + __originalMethod.DeclaringType?.Name + ".GenerateVeins.");

            CodeInstruction anchor = code[insertAt];
            var copiedAnchor = new CodeInstruction(anchor.opcode, anchor.operand);
            anchor.opcode = OpCodes.Ldarg_0;
            anchor.operand = null;
            code.InsertRange(insertAt + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldfld, planetField),
                LoadLocal(veinSpotSlot),
                LoadLocal(veinCountSlot),
                LoadLocal(veinOpacitySlot),
                new CodeInstruction(OpCodes.Call, applyMethod),
                copiedAnchor
            });
            return code;
        }

        private static CodeInstruction LoadLocal(int slot) => slot switch
        {
            0 => new CodeInstruction(OpCodes.Ldloc_0),
            1 => new CodeInstruction(OpCodes.Ldloc_1),
            2 => new CodeInstruction(OpCodes.Ldloc_2),
            3 => new CodeInstruction(OpCodes.Ldloc_3),
            <= byte.MaxValue => new CodeInstruction(OpCodes.Ldloc_S, (byte)slot),
            _ => new CodeInstruction(OpCodes.Ldloc, (short)slot)
        };

        internal static void ApplySpotOverrides(PlanetData planet, int[] veinSpot, float[] veinCount, float[] veinOpacity)
        {
            if (planet?.galaxy == null || planet.factory != null || SavedFactoryAlreadyOwnsVeins(planet) ||
                !TryGetPlan(planet, out DesignedVeinPlan plan))
                return;
            if (veinSpot == null || veinCount == null || veinOpacity == null) return;
            int limit = Math.Min((int)EVeinType.Max, Math.Min(veinSpot.Length, Math.Min(veinCount.Length, veinOpacity.Length)));
            for (int t = 1; t < limit; t++)
            {
                uint bit = 1u << t;
                if ((plan.ExcludeMask & bit) != 0)
                {
                    veinSpot[t] = 0;
                    veinCount[t] = 0f;
                    veinOpacity[t] = 0f;
                }
                else if ((plan.IncludeMask & bit) != 0)
                {
                    if (veinSpot[t] <= 0)
                    {
                        var rng = new DotNet35Random(ContractFactory.MixSeed(plan.Seed, t, SpotStream));
                        veinSpot[t] = t == (int)EVeinType.Oil ? rng.Next(3, 6)
                            : t <= 6 ? rng.Next(4, 8)
                            : t == (int)EVeinType.Mag ? rng.Next(2, 4)
                            : rng.Next(2, 5);
                    }
                    if (veinCount[t] <= 0.01f)
                        veinCount[t] = t == (int)EVeinType.Oil ? 1f : (t <= 6 ? 0.7f : 0.6f);
                    if (veinOpacity[t] <= 0.01f)
                        veinOpacity[t] = t == (int)EVeinType.Oil ? 0.7f : (t <= 6 ? 0.7f : 0.65f);
                }
            }
        }

        internal static int EnsureIncluded(PlanetData planet, Vector3[] centers, int reservedCenters)
        {
            if (planet?.galaxy == null || planet.data?.veinPool == null || planet.factory != null ||
                SavedFactoryAlreadyOwnsVeins(planet) || !TryGetPlan(planet, out DesignedVeinPlan plan) ||
                plan.IncludeMask == 0)
                return reservedCenters;

            PlanetRawData data = planet.data;
            int cursor = data.veinCursor;
            uint present = 0u;
            var occupiedNodes = new List<Vector3>(Math.Max(0, cursor));
            for (int i = 1; i < cursor; i++)
            {
                VeinData node = data.veinPool[i];
                if (node.id != i) continue;
                int t = (int)node.type;
                if (t > 0 && t < (int)EVeinType.Max) present |= 1u << t;
                occupiedNodes.Add(node.pos.normalized);
            }

            uint missing = plan.IncludeMask & ~present;
            if (missing == 0) return reservedCenters;

            var sites = new Vector3[7];
            int count = reservedCenters;
            for (int t = 1; t < (int)EVeinType.Max && count < AreaVeinClusters.CenterCapacity; t++)
            {
                if ((missing & (1u << t)) == 0) continue;
                var type = (EVeinType)t;
                var random = new DotNet35Random(ContractFactory.MixSeed(plan.Seed, t, RescueStream));
                if (type == EVeinType.Oil)
                {
                    if (TryPlaceOil(planet, centers, count, occupiedNodes, random, out Vector3 position))
                    {
                        centers[count++] = position.normalized;
                        data.AddVeinData(CreateOilNode(planet, (short)count, position, plan.ResourceMultiplier, random));
                        data.EraseVegetableAtPoint(position);
                        occupiedNodes.Add(position.normalized);
                    }
                    else
                    {
                        TitanWorldsPlugin.SafeLogWarning($"TW_DESIGN_VEIN_LIMIT host={planet.star?.id} planet={planet.id} type=Oil centers={count}");
                    }
                    continue;
                }

                if (TryPlaceSolid(planet, centers, count, occupiedNodes, sites, random, out Vector3 center, out int nodes))
                {
                    centers[count++] = center;
                    for (int i = 0; i < nodes; i++)
                    {
                        data.AddVeinData(CreateSolidNode(planet, type, (short)count, sites[i], plan.ResourceMultiplier, random));
                        data.EraseVegetableAtPoint(sites[i]);
                        occupiedNodes.Add(sites[i].normalized);
                    }
                }
                else
                {
                    TitanWorldsPlugin.SafeLogWarning($"TW_DESIGN_VEIN_LIMIT host={planet.star?.id} planet={planet.id} type={type} centers={count}");
                }
            }
            return count;
        }

        private static bool SavedFactoryAlreadyOwnsVeins(PlanetData planet)
        {
            PlanetData[] bodies = planet.star?.planets;
            return bodies != null && (uint)planet.index < bodies.Length && bodies[planet.index]?.factory?.veinPool != null;
        }

        private static bool TryPlaceOil(PlanetData planet, Vector3[] centers, int count,
            List<Vector3> occupiedNodes, DotNet35Random random, out Vector3 position)
        {
            PlanetRawData data = planet.data;
            float radius = planet.realRadius;
            float clearance = NativeNodeSpacing * 2f / radius;
            float bestHeight = -1f;
            Vector3 fallbackPos = Vector3.zero;
            bool hasFallback = false;
            int start = data.vertices != null && data.vertices.Length > 0 ? random.Next(data.vertices.Length) : 0;
            int len = data.vertices?.Length ?? 0;

            for (int n = 0; n < len; n++)
            {
                int i = (start + n) % len;
                Vector3 dir = data.vertices[i].normalized;
                Vector3 snapped = planet.aux != null ? planet.aux.RawSnap(dir).normalized : dir;
                float height = ReadWorldHeight(planet, snapped);
                if (!(height > 0f) || float.IsInfinity(height)) continue;
                if (IsDryHeight(planet, height) && Clear(snapped, occupiedNodes, clearance) && ClearCenters(snapped, centers, count, clearance))
                {
                    position = snapped * height;
                    return true;
                }
                if (height > bestHeight)
                {
                    bestHeight = height;
                    fallbackPos = snapped * height;
                    hasFallback = true;
                }
            }
            position = fallbackPos;
            return hasFallback;
        }

        private static bool TryPlaceSolid(PlanetData planet, Vector3[] centers, int count,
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
                if (ClearCenters(center, centers, count, spacing) &&
                    TryCluster(planet, center, clearance, occupiedNodes, sites, out nodes) && nodes >= 4)
                    return true;
            }

            PlanetRawData data = planet.data;
            if (data.vertices != null && data.vertices.Length > 0)
            {
                int start = random.Next(data.vertices.Length);
                for (int n = 0; n < data.vertices.Length; n++)
                {
                    int i = (start + n) % data.vertices.Length;
                    if (!IsDryHeight(planet, data.heightData[i] * 0.01f * planet.scale)) continue;
                    center = data.vertices[i].normalized;
                    if (ClearCenters(center, centers, count, clearance) &&
                        TryCluster(planet, center, clearance, occupiedNodes, sites, out nodes))
                        return true;
                }
            }

            center = Vector3.zero;
            nodes = 0;
            return false;
        }

        private static bool ClearCenters(Vector3 candidate, Vector3[] centers, int count, float separation)
        {
            if (centers == null) return true;
            float minimum = separation * separation;
            for (int i = 0; i < count; i++)
                if ((candidate - centers[i]).sqrMagnitude < minimum) return false;
            return true;
        }

        private static bool Clear(Vector3 candidate, List<Vector3> occupied, float separation)
        {
            float minimum = separation * separation;
            foreach (Vector3 node in occupied)
                if ((candidate - node).sqrMagnitude < minimum) return false;
            return true;
        }

        private static bool TryCluster(PlanetData planet, Vector3 center, float clearance,
            List<Vector3> occupied, Vector3[] sites, out int nodes)
        {
            nodes = 0;
            if (!TrySurface(planet, center, clearance, occupied, out sites[0])) return false;
            nodes = 1;
            Vector3 axis = Math.Abs(center.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 u = Vector3.Cross(axis, center).normalized * (NativeNodeSpacing * 1.12f / planet.realRadius);
            Vector3 v = Vector3.Cross(center, u);
            for (int i = 0; i < 6; i++)
            {
                double angle = i * (Math.PI / 3.0);
                Vector3 direction = (center + u * (float)Math.Cos(angle) + v * (float)Math.Sin(angle)).normalized;
                if (TrySurface(planet, direction, clearance, occupied, out sites[nodes])) nodes++;
            }
            return true;
        }

        private static bool TrySurface(PlanetData planet, Vector3 direction, float clearance,
            List<Vector3> occupied, out Vector3 position)
        {
            position = Vector3.zero;
            float height = ReadWorldHeight(planet, direction);
            if (!IsDryHeight(planet, height)) return false;
            if (!Clear(direction, occupied, clearance)) return false;
            position = direction * height;
            return true;
        }

        private static bool HasLiquid(PlanetData planet) => planet.waterItemId != 0 && planet.waterItemId != -2;

        private static bool IsDryHeight(PlanetData planet, float height) =>
            height > 0f && !float.IsInfinity(height) && (!HasLiquid(planet) || height >= DryHeight(planet));

        private static float DryHeight(PlanetData planet) =>
            HasLiquid(planet) ? Math.Max(planet.realRadius, planet.realRadius + planet.waterHeight) : 0f;

        private static float ReadWorldHeight(PlanetData planet, Vector3 direction) =>
            GeometryCompatibilityPatches.QueryBaseVeinHeight(planet.data, direction) * planet.scale;

        private static float EffectiveResourceCoef(PlanetData planet, float resourceMultiplier)
        {
            float coef = planet.star != null ? planet.star.resourceCoef : 1f;
            if (planet.galaxy != null && planet.id == planet.galaxy.birthPlanetId)
                coef *= 0.6666667f;
            else if (resourceMultiplier <= 0.1001f)
            {
                if (coef > 1f) coef = Mathf.Pow(coef, 0.8f);
                coef *= 0.7f;
            }
            return coef;
        }

        private static VeinData CreateOilNode(PlanetData planet, short group, Vector3 position,
            float resourceMultiplier, DotNet35Random random)
        {
            int id = (int)EVeinType.Oil;
            float coef = EffectiveResourceCoef(planet, resourceMultiplier);
            var settings = Migration.UpgradeScanPatches.For(planet) ?? GameMain.data?.gameDesc;
            float oilMul = settings != null ? settings.oilAmountMultiplier : resourceMultiplier;
            int baseAmount = Mathf.RoundToInt(0.7f * 100000f * Mathf.Pow(coef, 0.5f));
            if (baseAmount < 20) baseAmount = 20;
            int amount = Math.Max(1, Mathf.RoundToInt(baseAmount * 1.1f * oilMul));
            short modelIndex = 0;
            int productId = 1007;
            if (PlanetModelingManager.veinModelIndexs != null && id < PlanetModelingManager.veinModelIndexs.Length)
                modelIndex = (short)random.Next(PlanetModelingManager.veinModelIndexs[id],
                    PlanetModelingManager.veinModelIndexs[id] + PlanetModelingManager.veinModelCounts[id]);
            if (PlanetModelingManager.veinProducts != null && id < PlanetModelingManager.veinProducts.Length)
                productId = PlanetModelingManager.veinProducts[id];
            return new VeinData
            {
                type = EVeinType.Oil,
                groupIndex = group,
                pos = position,
                amount = amount,
                modelIndex = modelIndex,
                productId = productId
            };
        }

        private static VeinData CreateSolidNode(PlanetData planet, EVeinType type, short group, Vector3 position,
            float resourceMultiplier, DotNet35Random random)
        {
            int id = (int)type;
            float coef = EffectiveResourceCoef(planet, resourceMultiplier);
            int baseAmount = type is EVeinType.Silicium or EVeinType.Titanium ? 125000 :
                type == EVeinType.Mag ? 45000 : 60000;
            double scaled = random.Next(baseAmount * 85 / 100, baseAmount * 115 / 100 + 1) *
                (double)coef * resourceMultiplier;
            short modelIndex = 0;
            int productId = 0;
            if (PlanetModelingManager.veinModelIndexs != null && id < PlanetModelingManager.veinModelIndexs.Length)
                modelIndex = (short)random.Next(PlanetModelingManager.veinModelIndexs[id],
                    PlanetModelingManager.veinModelIndexs[id] + PlanetModelingManager.veinModelCounts[id]);
            if (PlanetModelingManager.veinProducts != null && id < PlanetModelingManager.veinProducts.Length)
                productId = PlanetModelingManager.veinProducts[id];
            return new VeinData
            {
                type = type,
                groupIndex = group,
                pos = position,
                amount = resourceMultiplier >= 99.5f ? 1000000000 : (int)Math.Clamp(Math.Round(scaled), 1d, int.MaxValue),
                modelIndex = modelIndex,
                productId = productId
            };
        }
    }
}
