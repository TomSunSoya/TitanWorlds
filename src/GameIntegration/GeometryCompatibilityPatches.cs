using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Size-combination compatibility for the documented radius-400 representation
    /// (radius 200 + scale 2). The game's aux/surface helpers were written when
    /// radius == realRadius on every landable planet, so they use PlanetData.radius
    /// directly. For expanded terrestrial worlds the physical surface is realRadius.
    /// This patch replaces those surface-radius reads with an explicit helper that
    /// returns realRadius for terrestrial bodies and radius for gas giants, and makes
    /// the raw height queries scale-aware. Vanilla worlds (scale 1) get identical
    /// values, and gas giants keep their radius-80 behaviour.
    /// </summary>
    internal static class GeometryCompatibilityPatches
    {
        private sealed class ScaleBox { public float Scale; }

        private static readonly ConditionalWeakTable<PlanetRawData, ScaleBox> Scales =
            new ConditionalWeakTable<PlanetRawData, ScaleBox>();

        [ThreadStatic] private static PlanetRawData baseVeinHeightQuery;
        [ThreadStatic] private static PlanetRawData baseModifiedHeightQuery;
        private static FieldInfo _radiusField;
        private static MethodInfo _surfaceRadius;
        private static int _replacedRadiusCount;

        internal static int InstalledMethodCount { get; private set; }
        internal static int RadiusReplacementCount { get; private set; }
        internal static bool RawHeightPostfixInstalled { get; private set; }

        internal static void Register(PlanetRawData data, float scale)
        {
            if (data == null) return;
            Scales.GetValue(data, _ => new ScaleBox()).Scale = scale <= 0f ? 1f : scale;
        }

        internal static float ScaleOf(PlanetRawData data)
        {
            ScaleBox box;
            return data != null && Scales.TryGetValue(data, out box) ? box.Scale : 1f;
        }

        internal static float ActiveRawQueryScale(PlanetRawData data) =>
            (!RawHeightPostfixInstalled || ReferenceEquals(baseVeinHeightQuery, data)) ? 1f : ScaleOf(data);

        /// <summary>Surface radius used by aux placement code.</summary>
        public static float SurfaceRadius(PlanetData planet)
        {
            return planet == null ? 0f : (planet.type == EPlanetType.Gas ? planet.radius : planet.realRadius);
        }

        internal static void Install(Harmony harmony, List<string> warnings)
        {
            FieldInfo radiusField = typeof(PlanetData).GetField("radius", BindingFlags.Public | BindingFlags.Instance);
            if (radiusField == null)
            {
                warnings.Add("PlanetData.radius field not found; radius-400 aux placement is not adapted");
                return;
            }
            var patch = typeof(GeometryCompatibilityPatches);
            _radiusField = radiusField;
            _surfaceRadius = PatchHelpers.DeclaredMethod(patch, nameof(SurfaceRadius));
            _replacedRadiusCount = 0;

            HarmonyMethod transpiler = PatchHelpers.Hook(patch, nameof(ReplaceRadius));
            int count = 0;
            foreach (MethodInfo method in typeof(PlanetAuxData).GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.IsAbstract || method.ContainsGenericParameters) continue;
                try
                {
                    harmony.Patch(method, transpiler: transpiler);
                    count++;
                }
                catch (Exception e)
                {
                    warnings.Add("aux geometry patch skipped " + method.Name + ": " + e.GetType().Name);
                }
            }
            InstalledMethodCount = count;
            RadiusReplacementCount = _replacedRadiusCount;
            if (_replacedRadiusCount == 0)
            {
                warnings.Add("no PlanetAuxData radius reads were replaced");
            }

            var ctor = typeof(PlanetAuxData).GetConstructor(new[] { typeof(PlanetData) });
            if (ctor != null) harmony.Patch(ctor, postfix: PatchHelpers.Hook(patch, nameof(AuxCtorPostfix)));
            var queryHeight = typeof(PlanetRawData).GetMethod("QueryHeight", new[] { typeof(Vector3) });
            var queryModified = typeof(PlanetRawData).GetMethod("QueryModifiedHeight", new[] { typeof(Vector3) });
            if (queryHeight != null)
            {
                harmony.Patch(queryHeight, postfix: PatchHelpers.Hook(patch, nameof(RawHeightPostfix)));
                RawHeightPostfixInstalled = true;

                HarmonyMethod veinTranspiler = PatchHelpers.Hook(patch, nameof(UseBaseVeinHeights));
                // These four implementations compare raw samples against planet.radius.
                // Algorithm 7 instead compares Bamboo heights against realRadius - 4.
                foreach (Type type in new[] { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm11),
                    typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13) })
                {
                    harmony.Patch(PatchHelpers.DeclaredMethod(type, nameof(PlanetAlgorithm.GenerateVeins)),
                        transpiler: veinTranspiler);
                }
            }
            if (queryModified != null)
            {
                harmony.Patch(queryModified, postfix: PatchHelpers.Hook(patch, nameof(HeightPostfix)));

                // The sail controller is the native consumer that explicitly applies
                // scale after this query. Keep its fallback for unregistered data.
                PatchHelpers.Transpiler(harmony, typeof(PlayerController), "UpdatePhysicsDirect",
                    patch, nameof(UseWorldLandingHeight));
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlayerMove_Fly), nameof(PlayerMove_Fly.GameTick), typeof(long)),
                    transpiler: PatchHelpers.Hook(patch, nameof(UseTerrainWalkThreshold)));
            }
        }

        private static void AuxCtorPostfix(PlanetData _planet)
        {
            if (_planet != null && _planet.type != EPlanetType.Gas) Register(_planet.data, _planet.scale);
        }

        private static void HeightPostfix(PlanetRawData __instance, ref float __result)
        {
            if (ReferenceEquals(baseModifiedHeightQuery, __instance)) return;
            float scale = ScaleOf(__instance);
            if (scale != 1f) __result *= scale;
        }

        private static void RawHeightPostfix(PlanetRawData __instance, ref float __result)
        {
            if (ReferenceEquals(baseVeinHeightQuery, __instance)) return;
            float scale = ScaleOf(__instance);
            if (scale != 1f) __result *= scale;
        }

        internal static float HeightScaleForUnits(float scale, bool baseUnits) => baseUnits ? 1f : scale;

        internal static float QueryBaseModifiedHeight(PlanetRawData data, Vector3 position)
        {
            PlanetRawData previous = baseModifiedHeightQuery;
            try
            {
                baseModifiedHeightQuery = data;
                return data.QueryModifiedHeight(position);
            }
            finally { baseModifiedHeightQuery = previous; }
        }

        internal static PlanetRawData EnterBaseVeinHeightScope(PlanetRawData data)
        {
            PlanetRawData previous = baseVeinHeightQuery;
            baseVeinHeightQuery = data;
            return previous;
        }

        internal static void ExitBaseVeinHeightScope(PlanetRawData previous)
        {
            baseVeinHeightQuery = previous;
        }

        internal static float QueryBaseVeinHeight(PlanetRawData data, Vector3 position)
        {
            PlanetRawData previous = baseVeinHeightQuery;
            try
            {
                baseVeinHeightQuery = data;
                return data.QueryHeight(position);
            }
            finally { baseVeinHeightQuery = previous; }
        }

        internal static float QueryScreeningVeinHeight(PlanetRawData data, Vector3 position, PlanetData planet) =>
            ScreeningVeinHeight(QueryBaseVeinHeight(data, position), planet);

        internal static float ScreeningVeinHeight(float baseHeight, PlanetData planet) =>
            ScaledTerrainReliefPatches.TryGet(planet, out var surface, forVeinScreening: true)
                ? ScaledTerrainReliefPatches.UndampScreeningHeight(baseHeight, planet, surface) : baseHeight;

        internal static float ScreeningVeinHeight(float baseHeight, PlanetData planet, Models.AstrophysicalSurface surface) =>
            surface != null ? ScaledTerrainReliefPatches.UndampScreeningHeight(baseHeight, planet, surface) : baseHeight;

        private static int AddWorldVein(PlanetRawData data, VeinData vein)
        {
            float scale = ScaleOf(data);
            if (scale != 1f) vein.pos *= scale;
            return data.AddVeinData(vein);
        }

        private static IEnumerable<CodeInstruction> UseBaseVeinHeights(IEnumerable<CodeInstruction> instructions)
        {
            var query = AccessTools.DeclaredMethod(typeof(PlanetRawData), nameof(PlanetRawData.QueryHeight),
                new[] { typeof(Vector3) });
            var insert = AccessTools.DeclaredMethod(typeof(PlanetRawData), nameof(PlanetRawData.AddVeinData),
                new[] { typeof(VeinData) });
            var baseQuery = AccessTools.DeclaredMethod(typeof(GeometryCompatibilityPatches), nameof(QueryBaseVeinHeight));
            var screening = AccessTools.DeclaredMethod(typeof(GeometryCompatibilityPatches), nameof(QueryScreeningVeinHeight));
            var planet = PatchHelpers.DeclaredField(typeof(PlanetAlgorithm), "planet");
            var worldInsert = AccessTools.DeclaredMethod(typeof(GeometryCompatibilityPatches), nameof(AddWorldVein));
            var code = new List<CodeInstruction>(instructions);
            int queries = 0;
            int inserts = 0;
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction instruction = code[i];
                if (instruction.Calls(query))
                {
                    queries++;
                    if (queries == 1)
                    {
                        // Leave existing labels and exception markers on the first instruction.
                        instruction.opcode = OpCodes.Ldarg_0;
                        instruction.operand = null;
                        code.Insert(++i, new CodeInstruction(OpCodes.Ldfld, planet));
                        code.Insert(++i, new CodeInstruction(OpCodes.Call, screening));
                    }
                    else
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = baseQuery;
                    }
                }
                else if (instruction.Calls(insert))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = worldInsert;
                    inserts++;
                }
            }
            if (queries != 2 || inserts != 1)
                throw new InvalidOperationException("Expected two vein height queries and one raw-pool insertion.");
            return code;
        }

        private static float LandingHeightScale(PlanetData planet) =>
            RemainingHeightScale(planet.scale, ScaleOf(planet.data));

        internal static float RemainingHeightScale(float planetScale, float queryScale) => planetScale / queryScale;

        private static float WalkTransitionAltitude(PlayerMove_Fly fly)
        {
            PlanetData planet = fly.player.planetData;
            float altitude = fly.currentAltitude;
            if (altitude < 3f || planet?.data == null || planet.type == EPlanetType.Gas || ScaleOf(planet.data) <= 1f)
                return altitude;
            return WalkAltitudeAboveTerrain(altitude, planet.realRadius, planet.data.QueryModifiedHeight(fly.player.position));
        }

        internal static float WalkAltitudeAboveTerrain(float nativeAltitude, float radius, float terrainHeight) =>
            nativeAltitude - Math.Max(0f, terrainHeight - radius);

        private static IEnumerable<CodeInstruction> UseTerrainWalkThreshold(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var altitude = AccessTools.Field(typeof(PlayerMove_Fly), nameof(PlayerMove_Fly.currentAltitude));
            var helper = AccessTools.DeclaredMethod(typeof(GeometryCompatibilityPatches), nameof(WalkTransitionAltitude));
            int matches = 0;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Ldfld || !Equals(code[i].operand, altitude) ||
                    code[i + 1].opcode != OpCodes.Ldc_R4 || !Equals(code[i + 1].operand, 3f)) continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = helper;
                matches++;
            }
            if (matches != 1) throw new InvalidOperationException("Expected one Fly-to-Walk altitude comparison.");
            return code;
        }

        private static IEnumerable<CodeInstruction> UseWorldLandingHeight(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var query = AccessTools.DeclaredMethod(typeof(PlanetRawData), "QueryModifiedHeight",
                new[] { typeof(UnityEngine.Vector3) });
            var gameData = AccessTools.Field(typeof(PlayerController), "gameData");
            var localPlanet = AccessTools.PropertyGetter(typeof(GameData), "localPlanet");
            var scale = AccessTools.Field(typeof(PlanetData), "scale");
            var helper = AccessTools.DeclaredMethod(typeof(GeometryCompatibilityPatches), nameof(LandingHeightScale));
            int matches = 0;
            for (int i = 0; i + 5 < code.Count; i++)
            {
                // Exact build: QueryModifiedHeight -> load local planet -> load scale -> multiply.
                if (!code[i].Calls(query) || code[i + 1].opcode != OpCodes.Ldarg_0 ||
                    code[i + 2].opcode != OpCodes.Ldfld || !Equals(code[i + 2].operand, gameData) ||
                    !code[i + 3].Calls(localPlanet) || code[i + 4].opcode != OpCodes.Ldfld ||
                    !Equals(code[i + 4].operand, scale) || code[i + 5].opcode != OpCodes.Mul) continue;
                code[i + 4].opcode = OpCodes.Call;
                code[i + 4].operand = helper;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Expected one explicit terrain height scale in UpdatePhysicsDirect.");
            return code;
        }

        private static IEnumerable<CodeInstruction> ReplaceRadius(IEnumerable<CodeInstruction> instructions)
        {
            FieldInfo radiusField = _radiusField ?? typeof(PlanetData).GetField("radius", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo helper = _surfaceRadius ?? PatchHelpers.DeclaredMethod(typeof(GeometryCompatibilityPatches), nameof(SurfaceRadius));
            var list = new List<CodeInstruction>(instructions);
            if (radiusField == null) return list;
            int replaced = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].opcode == OpCodes.Ldfld && Equals(list[i].operand, radiusField))
                {
                    list[i] = new CodeInstruction(OpCodes.Call, helper);
                    replaced++;
                }
            }
            _replacedRadiusCount += replaced;
            return list;
        }
    }
}
