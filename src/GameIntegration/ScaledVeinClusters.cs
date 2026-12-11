using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Keep solid ore clusters near their native physical size on opted-in larger planets.</summary>
    internal static class ScaledVeinClusters
    {
        private static readonly ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, (bool Area, int Parent)>> RefinedPlanets =
            new ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, (bool Area, int Parent)>>();

        internal static void Register(PlanetData planet, bool usesAreaVeins = false)
        {
            if (planet?.galaxy != null && planet.type != EPlanetType.Gas && planet.scale > 1f)
                RefinedPlanets.GetOrCreateValue(planet.galaxy).TryAdd(planet.id, (usesAreaVeins, planet.orbitAround));
        }

        internal static bool UsesCompactClusters(PlanetData planet) =>
            planet?.galaxy != null && planet.factory == null && planet.type != EPlanetType.Gas &&
            planet.scale > 1f && RefinedPlanets.TryGetValue(planet.galaxy, out var ids) &&
            ids.TryGetValue(planet.id, out var registered) && registered.Parent == planet.orbitAround;

        internal static bool UsesAreaVeins(PlanetData planet) => UsesCompactClusters(planet) &&
            RefinedPlanets.TryGetValue(planet.galaxy, out var ids) &&
            ids.TryGetValue(planet.id, out var registered) && registered.Area;

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(ScaledVeinClusters);
            HarmonyMethod eraseHook = PatchHelpers.Hook(patch, nameof(DeferVegetationErasure));
            HarmonyMethod clusterHook = PatchHelpers.Hook(patch, nameof(AfterGenerateVeins));
            HarmonyMethod areaHook = PatchHelpers.Hook(patch, nameof(AppendAreaAfterNative));
            Type[] types = { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm7), typeof(PlanetAlgorithm11),
                typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13) };
            foreach (Type type in types)
            {
                MethodInfo generate = PatchHelpers.DeclaredMethod(type, nameof(PlanetAlgorithm.GenerateVeins), Type.EmptyTypes);
                harmony.Patch(generate, transpiler: eraseHook, postfix: clusterHook);
                harmony.Patch(generate, transpiler: areaHook);
            }
            return types.Length;
        }

        private static IEnumerable<CodeInstruction> DeferVegetationErasure(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo erase = typeof(PlanetRawData).GetMethod(nameof(PlanetRawData.EraseVegetableAtPoint), new[] { typeof(Vector3) });
            FieldInfo planet = typeof(PlanetAlgorithm).GetField("planet", PatchHelpers.DeclaredFlags);
            if (erase == null || planet?.FieldType != typeof(PlanetData))
                throw new InvalidOperationException("Missing native vein-generation vegetation members.");
            MethodInfo adapter = PatchHelpers.DeclaredMethod(typeof(ScaledVeinClusters), nameof(EraseNativeVegetation));

            int matches = 0;
            var code = new List<CodeInstruction>(instructions);
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction instruction = code[i];
                if ((instruction.opcode != OpCodes.Call && instruction.opcode != OpCodes.Callvirt) ||
                    !Equals(instruction.operand, erase))
                    continue;
                instruction.opcode = OpCodes.Ldarg_0;
                instruction.operand = null;
                code.InsertRange(i + 1, new[]
                {
                    new CodeInstruction(OpCodes.Ldfld, planet),
                    new CodeInstruction(OpCodes.Call, adapter)
                });
                matches++;
                i += 2;
            }
            if (matches != 1) throw new InvalidOperationException("Expected one vegetation erasure in native vein generation.");
            return code;
        }

        private static void EraseNativeVegetation(PlanetRawData data, Vector3 position, PlanetData planet)
        {
            if (!UsesCompactClusters(planet) || !ReferenceEquals(data, planet.data))
                data.EraseVegetableAtPoint(position);
        }

        private static void AfterGenerateVeins(PlanetData ___planet)
        {
            if (!UsesCompactClusters(___planet) || UsesAreaVeins(___planet)) return;
            CompactNativePool(___planet);
        }

        internal static void CompactNativePool(PlanetData planet)
        {
            PlanetRawData data = planet.data;
            if (data?.veinPool == null) return;

            // The original algorithm has admitted these entries to the raw pool.
            // Both native workers summarize it afterwards, and the factory copies it
            // only on first generation. QueryHeight uses the registered world scale.
            CompactPool(data.veinPool, data.veinCursor, planet.scale, planet.realRadius,
                planet.waterItemId != 0, data.QueryHeight, data.EraseVegetableAtPoint,
                planet.galaxy?.birthPlanetId == planet.id ? planet : null);
        }

        private static IEnumerable<CodeInstruction> AppendAreaAfterNative(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo clear = PatchHelpers.DeclaredMethod(typeof(List<Vector2>), nameof(List<Vector2>.Clear));
            int lastClear = code.FindLastIndex(instruction => instruction.Calls(clear));
            if (lastClear < 0 || code.FindAll(instruction => instruction.Calls(clear)).Count != 3)
                throw new InvalidOperationException("Expected the final scratch-list Clear inside native vein generation.");

            // The last Clear follows all native RNG draws and pool insertions. The
            // native monitor is still held, and its caller has yet to summarize.
            Type algorithm = __originalMethod.DeclaringType;
            code.InsertRange(lastClear + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(PlanetAlgorithm), "planet")),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(algorithm, "veinVectors")),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(algorithm, "veinVectorTypes")),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(algorithm, "veinVectorCount")),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(AreaVeinClusters), nameof(AreaVeinClusters.AfterNative)))
            });
            return code;
        }

        internal static void CompactPool(VeinData[] pool, int cursor, float scale, float radius, bool hasWater,
            Func<Vector3, float> queryWorldHeight, Action<Vector3> eraseVegetation, PlanetData birth = null)
        {
            if (!(scale > 1f) || float.IsInfinity(scale)) return;
            var groups = new Dictionary<short, List<int>>();
            for (int i = 1; i < cursor; i++)
            {
                ref VeinData item = ref pool[i];
                if (item.id != i || item.type == EVeinType.Oil || item.groupIndex <= 0) continue;
                if (!groups.TryGetValue(item.groupIndex, out var slots))
                    groups.Add(item.groupIndex, slots = new List<int>());
                slots.Add(i);
            }

            foreach (var group in groups)
            {
                Vector3 anchor = default;
                if (birth != null)
                {
                    if (group.Key == 1) anchor = birth.birthResourcePoint0;
                    else if (group.Key == 2) anchor = birth.birthResourcePoint1;
                }
                CompactGroup(pool, group.Value, 1f / scale, radius, hasWater, queryWorldHeight,
                    anchor, birth?.birthPoint.normalized ?? default);
            }
            for (int i = 1; i < cursor; i++)
                if (pool[i].id == i) eraseVegetation(pool[i].pos);
        }

        private static void CompactGroup(VeinData[] pool, List<int> group, float fraction, float radius, bool hasWater,
            Func<Vector3, float> queryWorldHeight, Vector3 anchor, Vector3 pad)
        {
            bool starter = anchor.sqrMagnitude > 0f;
            if (group.Count < 2 && !starter) return;
            var directions = new Vector3[group.Count];
            var center = Vector3.zero;
            for (int i = 0; i < directions.Length; i++)
            {
                directions[i] = pool[group[i]].pos.normalized;
                if (directions[i].sqrMagnitude == 0f) return;
                center += directions[i];
            }
            center.Normalize();
            if (center.sqrMagnitude == 0f) return;

            // Native starter offsets grow on 2.1 * scale metre steps. Their centroid can
            // wander inside the landing pad even after a group is compacted in place.
            Vector3 destination = starter ? anchor.normalized : center;
            float padClearanceSq = 14f / radius * (14f / radius);
            var proposed = new Vector3[directions.Length];
            // Try four orientations around the dry starter anchor. Ordinary clusters
            // keep the native centroid and retry at progressively wider spacings.
            // Only commit a complete dry group, retaining the original as a last resort.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                float retained = starter ? fraction : 1f - (1f - fraction) / (1 << attempt);
                int i = 0;
                for (; i < directions.Length; i++)
                {
                    Vector3 delta = directions[i] - center;
                    if (starter && attempt != 0)
                    {
                        if (attempt >= 2) delta = Vector3.Cross(destination, delta);
                        if ((attempt & 1) != 0) delta = -delta;
                    }
                    Vector3 direction = (destination + delta * retained).normalized;
                    if (starter && (direction - pad).sqrMagnitude < padClearanceSq) break;
                    float height = queryWorldHeight(direction);
                    if (!(height > 0f) || float.IsInfinity(height) || (hasWater && height < radius)) break;
                    proposed[i] = direction * height;
                }
                if (i != directions.Length) continue;
                for (i = 0; i < directions.Length; i++)
                    pool[group[i]].pos = proposed[i];
                return;
            }
        }
    }
}
