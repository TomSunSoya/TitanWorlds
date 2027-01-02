using System;
using System.Collections.Generic;
using System.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Native;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class AreaVeinClusters
    {
        internal const int CenterCapacity = 512;
        private const float NativeSolidCenterSpacing = 2.1f * 14f;
        private const float BirthClearanceMeters = 24f;
        private const int PlacementAttempts = 96;
        private const int CandidateChoices = 6;

        internal sealed class Plan
        {
            internal readonly int NativeSolid;
            internal readonly int ReferenceSolid;
            internal readonly int TargetSolid;
            internal string Limit;
            internal readonly List<VeinData> Deposits = new List<VeinData>();
            internal int AddedClusters;

            internal Plan(int nativeSolid, int referenceSolid, int targetSolid, string limit)
            {
                NativeSolid = nativeSolid;
                ReferenceSolid = referenceSolid;
                TargetSolid = targetSolid;
                Limit = limit;
            }
        }

        internal readonly struct ReferenceCounts
        {
            internal readonly int Solid;
            internal readonly int Types;

            internal ReferenceCounts(int solid, int types)
            {
                Solid = solid;
                Types = types;
            }
        }

        private sealed class ClusterTemplate
        {
            internal readonly List<int> Slots;
            internal readonly EVeinType Type;
            internal readonly Vector2[] Offsets;
            internal readonly float Extent;

            internal ClusterTemplate(List<int> slots, VeinData[] native, Vector3 center, float scale, float radius)
            {
                Slots = slots;
                Type = native[slots[0]].type;
                Offsets = new Vector2[slots.Count];
                Tangents(center, out Vector3 tangent, out Vector3 bitangent);
                for (int i = 0; i < slots.Count; i++)
                {
                    Vector3 direction = native[slots[i]].pos.normalized;
                    float projection = Vector3.Dot(direction, center);
                    Offsets[i] = new Vector2(Vector3.Dot(direction, tangent), Vector3.Dot(direction, bitangent)) /
                        (scale * projection);
                    Extent = Math.Max(Extent, Offsets[i].magnitude * radius);
                }
            }
        }

        internal static void AfterNative(PlanetData planet, Vector3[] centers, EVeinType[] types, int count)
        {
            uint excluded = DesignedVeinRules.ExcludeMask(planet);
            if (!ScaledVeinClusters.UsesAreaVeins(planet))
            {
                int combined = CompanionRareVeinEnricher.Append(planet, centers, count);
                DesignedVeinRules.EnsureIncluded(planet, centers, combined);
                return;
            }
            PlanetRawData data = planet.data;
            if (data?.veinPool == null) return;
            var timer = Stopwatch.StartNew();
            int nativeCursor = data.veinCursor;
            var native = new VeinData[nativeCursor];
            Array.Copy(data.veinPool, native, nativeCursor);
            bool expandMag = !ScaledTerrainReliefPatches.TryGet(planet, out _);

            // The other implementations query base heights for their original
            // solid placement. Algorithm 7 tests Bamboo against world units and
            // can admit different centers at scale, even on the same raw terrain.
            ReferenceCounts? reference = planet.algoId == 7 && Array.IndexOf(types, EVeinType.Bamboo, 0, count) >= 0
                ? ReplaySolidReference(planet, expandMag, excluded) : null;

            ScaledVeinClusters.CompactNativePool(planet);
            int combinedCenters = CompanionRareVeinEnricher.Append(planet, centers, count);
            combinedCenters = DesignedVeinRules.EnsureIncluded(planet, centers, combinedCenters);
            bool pureQueryHeight = IsPureNativeQueryHeight(data);
            bool allowEarlySpacing = pureQueryHeight && NativeAccel.EarlySpacingEnabled;
            bool useNativeHeight = pureQueryHeight && NativeAccel.HeightEnabled;
            float nativeQueryScale = planet.algoId == 7 ? GeometryCompatibilityPatches.ActiveRawQueryScale(data) : 1f;
            Plan plan;
            if (planet.algoId == 7)
            {
                plan = BuildCore(planet, native, data.veinPool, centers, combinedCenters, data.QueryHeight, reference, expandMag, excluded,
                    allowEarlySpacing, useNativeHeight ? data : null, nativeQueryScale);
            }
            else
            {
                PlanetRawData previous = GeometryCompatibilityPatches.EnterBaseVeinHeightScope(data);
                try
                {
                    plan = BuildCore(planet, native, data.veinPool, centers, combinedCenters, data.QueryHeight, reference, expandMag, excluded,
                        allowEarlySpacing, useNativeHeight ? data : null, 1f);
                }
                finally { GeometryCompatibilityPatches.ExitBaseVeinHeightScope(previous); }
            }
            foreach (VeinData vein in plan.Deposits)
            {
                data.AddVeinData(vein);
                data.EraseVegetableAtPoint(vein.pos);
            }
            TitanWorldsPlugin.SafeLogInfo(FormattableString.Invariant(
                $"TW_AREA_VEINS planet={planet.id} seed={planet.seed} theme={planet.theme} scale={planet.scale} nativeSolid={plan.NativeSolid} referenceSolid={plan.ReferenceSolid} targetSolid={plan.TargetSolid} actualSolid={plan.NativeSolid + plan.AddedClusters} nativeCenterSlots={count} reservedCenters={combinedCenters} cap={CenterCapacity} addedNodes={plan.Deposits.Count} limit={plan.Limit} appendMs={timer.Elapsed.TotalMilliseconds:F2}"));
        }

        private static ReferenceCounts ReplaySolidReference(PlanetData planet, bool expandMag, uint excludedVeins)
        {
            PlanetData reference = PlanetData.GetUnloadedCopy(planet);
            try
            {
                reference.scale = 1f;
                // QueryHeight reads these immutable terrain buffers. The scratch
                // generation owns its grid, vegetation, and vein pool.
                PlanetRawData source = planet.data;
                reference.data = new PlanetRawData(source.precision)
                {
                    heightData = source.heightData,
                    vertices = source.vertices,
                    indexMap = source.indexMap
                };
                reference.aux = new PlanetAuxData(reference);
                PlanetModelingManager.Algorithm(reference).GenerateVeins();
                PlanetRawData result = reference.data;
                return CountGroups(result.veinPool, SolidGroupIndices(result.veinPool, result.veinCursor), expandMag, excludedVeins);
            }
            finally
            {
                PlanetData.ReleaseCopy(reference);
            }
        }

        private static readonly System.Reflection.MethodBase[] PureQueryHeightMethods =
        {
            PatchHelpers.DeclaredMethod(typeof(PlanetRawData), nameof(PlanetRawData.QueryHeight), typeof(Vector3)),
            PatchHelpers.DeclaredMethod(typeof(PlanetRawData), "PositionHash", typeof(Vector3), typeof(int)),
            PatchHelpers.DeclaredMethod(typeof(PlanetRawData), "trans", typeof(float), typeof(int)),
            PatchHelpers.DeclaredMethod(typeof(PlanetRawData), "get_stride"),
            PatchHelpers.DeclaredMethod(typeof(PlanetRawData), "get_dataLength")
        };

        internal static bool IsPureNativeQueryHeight(PlanetRawData data)
        {
            if (data == null || data.vertices == null || data.heightData == null || data.indexMap == null)
                return false;
            var eval = TitanWorlds.Compatibility.FeatureCompatibility.Current;
            if (eval == null || !eval.Get(TitanWorlds.Compatibility.FeatureId.NativeQueryHeight).Allowed)
                return false;
            for (int i = 0; i < PureQueryHeightMethods.Length; i++)
            {
                if (PureQueryHeightMethods[i] == null || OptionalPatchGroups.Foreign(PureQueryHeightMethods[i]))
                    return false;
            }
            return true;
        }

        internal static Plan Build(PlanetData planet, VeinData[] native, VeinData[] compacted,
            Vector3[] centers, int reservedCenters, Func<Vector3, float> queryNativeHeight, ReferenceCounts? reference = null,
            bool expandMag = true, uint excludedVeins = 0)
        {
            // Keep Build(Func<...>) strictly in original query count and order (center -> spacing -> rot -> deposits).
            return BuildCore(planet, native, compacted, centers, reservedCenters, queryNativeHeight,
                reference, expandMag, excludedVeins, allowEarlySpacing: false, directRaw: null, nativeQueryScale: 1f);
        }

        internal static Plan BuildCore(PlanetData planet, VeinData[] native, VeinData[] compacted,
            Vector3[] centers, int reservedCenters, Func<Vector3, float> queryNativeHeight, ReferenceCounts? reference,
            bool expandMag, uint excludedVeins, bool allowEarlySpacing, PlanetRawData directRaw, float nativeQueryScale)
        {
            float radius = planet.realRadius;
            var groups = SolidGroupIndices(native, native.Length);
            ReferenceCounts grown = CountGroups(native, groups, expandMag, excludedVeins);
            ReferenceCounts baseline = reference ?? grown;
            int nativeSolid = grown.Solid;
            int referenceSolid = baseline.Solid;
            int targetSolid = (int)Math.Round(referenceSolid * (double)planet.scale * planet.scale,
                MidpointRounding.AwayFromZero);
            int requested = Math.Max(0, targetSolid - nativeSolid);
            int capacity = CenterCapacity - reservedCenters;
            if (requested == 0 || capacity <= 0)
                return new Plan(nativeSolid, referenceSolid, targetSolid, requested > 0 ? "center-capacity" : "none");

            var templates = new List<ClusterTemplate>(nativeSolid);
            bool birth = planet.scale > 1f && planet.galaxy?.birthPlanetId == planet.id &&
                planet.birthPoint.sqrMagnitude > 0f;
            // One site for each reserved or newly placed center, plus the actual
            // snapped oil points and the optional landing exclusion zone.
            int extra = birth ? 1 : 0;
            for (int i = 1; i < native.Length; i++)
                if (native[i].id == i && native[i].type == EVeinType.Oil) extra++;
            int siteCap = CenterCapacity + extra;
            var siteX = new float[siteCap];
            var siteY = new float[siteCap];
            var siteZ = new float[siteCap];
            var siteExtent = new float[siteCap];
            int siteCount = 0;
            float maxSiteExtent = 0f;
            int normalTypes = 0;
            if (birth)
            {
                Vector3 bp = planet.birthPoint.normalized;
                siteX[siteCount] = bp.x;
                siteY[siteCount] = bp.y;
                siteZ[siteCount] = bp.z;
                siteExtent[siteCount] = BirthClearanceMeters;
                siteCount++;
                if (BirthClearanceMeters > maxSiteExtent) maxSiteExtent = BirthClearanceMeters;
                // The native generator reserves groups 1 and 2 for starter iron and copper.
                for (int id = 3; id <= reservedCenters; id++)
                    if (groups[id] is List<int> slots)
                        normalTypes |= 1 << (int)native[slots[0]].type;
            }
            int maxTemplateSlots = 0;
            for (int id = 1; id <= reservedCenters; id++)
            {
                Vector3 center = centers[id - 1].normalized;
                List<int> slots = groups[id];
                float extent = 0f;
                if (slots != null)
                {
                    foreach (int slot in slots)
                        extent = Math.Max(extent, (compacted[slot].pos.normalized - center).magnitude * radius);
                    EVeinType type = native[slots[0]].type;
                    int typeBit = 1 << (int)type;
                    if ((expandMag || type != EVeinType.Mag) && (excludedVeins & (uint)typeBit) == 0 &&
                        (baseline.Types & typeBit) != 0 && (id > 2 || (normalTypes & typeBit) == 0))
                    {
                        templates.Add(new ClusterTemplate(slots, native, center, planet.scale, radius));
                        if (slots.Count > maxTemplateSlots) maxTemplateSlots = slots.Count;
                    }
                }
                siteX[siteCount] = center.x;
                siteY[siteCount] = center.y;
                siteZ[siteCount] = center.z;
                siteExtent[siteCount] = extent;
                siteCount++;
                if (extent > maxSiteExtent) maxSiteExtent = extent;
            }
            // Oil is snapped after native center selection. Include the final
            // point in the spacing test as well as its reserved original center.
            for (int i = 1; i < native.Length; i++)
                if (native[i].id == i && native[i].type == EVeinType.Oil)
                {
                    Vector3 oil = native[i].pos.normalized;
                    siteX[siteCount] = oil.x;
                    siteY[siteCount] = oil.y;
                    siteZ[siteCount] = oil.z;
                    siteExtent[siteCount] = 0f;
                    siteCount++;
                }

            if (templates.Count == 0)
                return new Plan(nativeSolid, referenceSolid, targetSolid, "no-reference-templates");

            int seed = unchecked(planet.seed * 397 ^ planet.id * 7919 ^ 0x27D4EB2D) & int.MaxValue;
            var random = new DotNet35Random(seed);
            for (int i = templates.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (templates[i], templates[j]) = (templates[j], templates[i]);
            }
            var deposits = new Plan(nativeSolid, referenceSolid, targetSolid, "none");
            int goal = Math.Min(requested, capacity);
            int misses = 0;
            int next = 0;
            float defaultLimit = NativeSolidCenterSpacing / radius;
            float defaultLimitSq = defaultLimit * defaultLimit;
            float[] limitSq = new float[siteCap];
            var sample = new Vector3[maxTemplateSlots];
            float[] depX = directRaw != null ? new float[maxTemplateSlots] : null;
            float[] depY = directRaw != null ? new float[maxTemplateSlots] : null;
            float[] depZ = directRaw != null ? new float[maxTemplateSlots] : null;
            float[] depH = directRaw != null ? new float[maxTemplateSlots] : null;
            Vector3[] depDir = directRaw != null ? new Vector3[maxTemplateSlots] : null;
            bool usesBaseHeights = planet.algoId != 7;
            AstrophysicalSurface screeningSurface = null;
            if (usesBaseHeights) ScaledTerrainReliefPatches.TryGet(planet, out screeningSurface, forVeinScreening: true);
            while (deposits.AddedClusters < goal && misses < templates.Count)
            {
                ClusterTemplate template = templates[next++ % templates.Count];
                if (!TryPlace(planet, template, siteX, siteY, siteZ, siteExtent, siteCount, maxSiteExtent, defaultLimitSq, limitSq, sample,
                    screeningSurface, random, queryNativeHeight, allowEarlySpacing, directRaw, nativeQueryScale, depX, depY, depZ, depH, depDir,
                    out Vector3 center, out Vector3[] positions))
                {
                    misses++;
                    continue;
                }

                misses = 0;
                short id = (short)(reservedCenters + ++deposits.AddedClusters);
                for (int i = 0; i < positions.Length; i++)
                {
                    VeinData vein = native[template.Slots[i]];
                    vein.id = 0;
                    vein.groupIndex = id;
                    vein.pos = positions[i];
                    deposits.Deposits.Add(vein);
                }
                siteX[siteCount] = center.x;
                siteY[siteCount] = center.y;
                siteZ[siteCount] = center.z;
                siteExtent[siteCount] = template.Extent;
                siteCount++;
                if (template.Extent > maxSiteExtent) maxSiteExtent = template.Extent;
            }

            if (deposits.AddedClusters < goal)
                deposits.Limit = goal < requested ? "center-capacity+legal-terrain-or-spacing" : "legal-terrain-or-spacing";
            else if (goal < requested) deposits.Limit = "center-capacity";
            return deposits;
        }

        private static bool TryPlace(PlanetData planet, ClusterTemplate template,
            float[] siteX, float[] siteY, float[] siteZ, float[] siteExtent, int siteCount,
            float maxSiteExtent, float defaultLimitSq, float[] limitSq, Vector3[] sample,
            AstrophysicalSurface screeningSurface, DotNet35Random random, Func<Vector3, float> queryNativeHeight,
            bool allowEarlySpacing, PlanetRawData directRaw, float nativeQueryScale,
            float[] depX, float[] depY, float[] depZ, float[] depH, Vector3[] depDir,
            out Vector3 center, out Vector3[] positions)
        {
            center = Vector3.zero;
            positions = null;
            float bestSpacing = 0f;
            int valid = 0;
            int slotCount = template.Slots.Count;
            float radius = planet.realRadius;
            bool usesBaseHeights = planet.algoId != 7;
            float heightScale = usesBaseHeights ? planet.scale : 1f;
            float templateExtent = template.Extent;
            bool uniformLimit = templateExtent + maxSiteExtent + 2.1f <= NativeSolidCenterSpacing &&
                !float.IsNaN(templateExtent) && !float.IsNaN(maxSiteExtent);
            if (!uniformLimit)
            {
                for (int j = 0; j < siteCount; j++)
                {
                    float span = templateExtent + siteExtent[j] + 2.1f;
                    float limit = (span < NativeSolidCenterSpacing ? NativeSolidCenterSpacing : span) / radius;
                    limitSq[j] = limit * limit;
                }
            }
            bool useNative = NativeAccel.VeinEnabled && siteCount >= 16;
            float[] activeLimits = uniformLimit ? null : limitSq;
            for (int attempt = 0; attempt < PlacementAttempts && valid < CandidateChoices; attempt++)
            {
                double z = random.NextDouble() * 2d - 1d;
                double longitude = random.NextDouble() * 2d * Math.PI;
                double ring = Math.Sqrt(1d - z * z);
                var direction = new Vector3((float)(ring * Math.Cos(longitude)), (float)z,
                    (float)(ring * Math.Sin(longitude)));
                float minSpacing;
                if (allowEarlySpacing)
                {
                    // M3a: strict spacing rejection skips center QueryHeight ONLY when
                    // PlanetRawData.QueryHeight is profile-verified pure with zero foreign hooks.
                    minSpacing = ComputeMinSpacing(siteX, siteY, siteZ, activeLimits, limitSq, siteCount,
                        direction, defaultLimitSq, uniformLimit, useNative);
                    if (minSpacing == 0f) continue;

                    float centerHeight = directRaw != null
                        ? NativeAccel.QueryHeightOne(directRaw, direction, nativeQueryScale)
                        : -1f;
                    if (centerHeight < 0f) centerHeight = queryNativeHeight(direction);
                    if (usesBaseHeights && screeningSurface != null)
                        centerHeight = ScaledTerrainReliefPatches.UndampScreeningHeight(centerHeight, planet, screeningSurface);
                    if (!LegalCenter(planet.algoId, template.Type, centerHeight, planet.radius, planet.scale)) continue;
                }
                else
                {
                    float centerHeight = directRaw != null
                        ? NativeAccel.QueryHeightOne(directRaw, direction, nativeQueryScale)
                        : -1f;
                    if (centerHeight < 0f) centerHeight = queryNativeHeight(direction);
                    if (usesBaseHeights && screeningSurface != null)
                        centerHeight = ScaledTerrainReliefPatches.UndampScreeningHeight(centerHeight, planet, screeningSurface);
                    if (!LegalCenter(planet.algoId, template.Type, centerHeight, planet.radius, planet.scale)) continue;

                    minSpacing = ComputeMinSpacing(siteX, siteY, siteZ, activeLimits, limitSq, siteCount,
                        direction, defaultLimitSq, uniformLimit, useNative);
                    if (minSpacing == 0f) continue;
                }

                Tangents(direction, out Vector3 tangent, out Vector3 bitangent);
                double angle = random.NextDouble() * 2 * Math.PI;
                float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                Vector3 first = tangent * cos + bitangent * sin;
                Vector3 second = bitangent * cos - tangent * sin;
                int i = 0;
                if (directRaw != null && slotCount > 0)
                {
                    for (int k = 0; k < slotCount; k++)
                    {
                        Vector2 offset = template.Offsets[k];
                        Vector3 d = (direction + first * offset.x + second * offset.y).normalized;
                        depDir[k] = d;
                        depX[k] = d.x; depY[k] = d.y; depZ[k] = d.z;
                    }
                    bool batchOk = NativeAccel.QueryHeightBatch(directRaw, depX, depY, depZ, slotCount, nativeQueryScale, depH);
                    for (; i < slotCount; i++)
                    {
                        float height = batchOk ? depH[i] : -1f;
                        if (height < 0f) height = queryNativeHeight(depDir[i]);
                        if (!ValidHeight(height) || (usesBaseHeights && planet.waterItemId != 0 && height < planet.radius)) break;
                        sample[i] = depDir[i] * (height * heightScale);
                    }
                }
                else
                {
                    for (; i < slotCount; i++)
                    {
                        Vector2 offset = template.Offsets[i];
                        Vector3 deposit = (direction + first * offset.x + second * offset.y).normalized;
                        float height = queryNativeHeight(deposit);
                        if (!ValidHeight(height) || (usesBaseHeights && planet.waterItemId != 0 && height < planet.radius)) break;
                        sample[i] = deposit * (height * heightScale);
                    }
                }
                if (i != slotCount) continue;

                valid++;
                if (minSpacing <= bestSpacing) continue;
                bestSpacing = minSpacing;
                center = direction;
                positions ??= new Vector3[slotCount];
                Array.Copy(sample, positions, slotCount);
            }
            return positions != null;
        }

        private static float ComputeMinSpacing(float[] siteX, float[] siteY, float[] siteZ,
            float[] activeLimits, float[] limitSq, int siteCount, Vector3 direction,
            float defaultLimitSq, bool uniformLimit, bool useNative)
        {
            float minSpacing = useNative
                ? NativeAccel.VeinMinDistSqPre(siteX, siteY, siteZ, activeLimits, siteCount,
                    direction.x, direction.y, direction.z, defaultLimitSq)
                : -1f;
            if (minSpacing >= 0f) return minSpacing;
            minSpacing = float.PositiveInfinity;
            float dx0 = direction.x, dy0 = direction.y, dz0 = direction.z;
            if (uniformLimit)
            {
                for (int j = 0; j < siteCount; j++)
                {
                    float dx = dx0 - siteX[j];
                    float dy = dy0 - siteY[j];
                    float dz = dz0 - siteZ[j];
                    float distance = dx * dx + dy * dy + dz * dz;
                    if (distance < defaultLimitSq) return 0f;
                    if (distance < minSpacing || float.IsNaN(distance)) minSpacing = distance;
                }
            }
            else
            {
                for (int j = 0; j < siteCount; j++)
                {
                    float dx = dx0 - siteX[j];
                    float dy = dy0 - siteY[j];
                    float dz = dz0 - siteZ[j];
                    float distance = dx * dx + dy * dy + dz * dz;
                    if (distance < limitSq[j]) return 0f;
                    if (distance < minSpacing || float.IsNaN(distance)) minSpacing = distance;
                }
            }
            return minSpacing;
        }

        internal static bool LegalCenter(int algorithm, EVeinType type, float height, float rawRadius, float scale)
        {
            if (!ValidHeight(height) || type == EVeinType.Oil) return false;
            if (algorithm == 7) return type != EVeinType.Bamboo || height <= rawRadius * scale - 4f;
            if (height < rawRadius) return false;
            bool low = type == EVeinType.Iron || type == EVeinType.Copper;
            bool high = type == EVeinType.Silicium || type == EVeinType.Titanium;
            if (algorithm == 11 && ((low && height > rawRadius + 0.7f) || (high && height <= rawRadius + 0.7f))) return false;
            if (algorithm == 12 && type == EVeinType.Fireice && height < rawRadius + 1.2f) return false;
            return algorithm != 13 || !(low || high) || height <= rawRadius + 0.7f;
        }

        private static bool ValidHeight(float height) => height > 0f && !float.IsInfinity(height);

        private static void Tangents(Vector3 direction, out Vector3 tangent, out Vector3 bitangent)
        {
            Vector3 axis = Math.Abs(direction.y) < 0.9f ? Vector3.up : Vector3.right;
            tangent = Vector3.Cross(axis, direction).normalized;
            bitangent = Vector3.Cross(direction, tangent);
        }

        private static List<int>[] SolidGroupIndices(VeinData[] pool, int cursor)
        {
            var groups = new List<int>[CenterCapacity + 1];
            for (int i = 1; i < cursor; i++)
            {
                VeinData vein = pool[i];
                if (vein.id != i || vein.type <= EVeinType.None || vein.type >= EVeinType.Max ||
                    vein.type == EVeinType.Oil || vein.groupIndex <= 0 || vein.groupIndex > CenterCapacity) continue;
                (groups[vein.groupIndex] ??= new List<int>()).Add(i);
            }
            return groups;
        }

        private static ReferenceCounts CountGroups(VeinData[] pool, List<int>[] groups, bool expandMag, uint excludedVeins)
        {
            int count = 0;
            int types = 0;
            foreach (List<int> slots in groups)
            {
                if (slots == null) continue;
                EVeinType type = pool[slots[0]].type;
                if (!expandMag && type == EVeinType.Mag) continue;
                if ((excludedVeins & (1u << (int)type)) != 0) continue;
                count++;
                types |= 1 << (int)type;
            }
            return new ReferenceCounts(count, types);
        }
    }
}
