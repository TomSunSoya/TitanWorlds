using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledSpraycoaterPatches
    {
        private const float NativeRadius = 200f;
        private const int NativeGridSegment = 200;

        internal static int Install(Harmony harmony)
        {
            var type = typeof(ScaledSpraycoaterPatches);
            HarmonyMethod shape = PatchHelpers.Hook(type, nameof(UseOwningShape));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_Addon), nameof(BuildTool_Addon.CheckBuildConditions)),
                transpiler: shape);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CheckBuildConditions)),
                transpiler: shape);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(SpraycoaterComponent), nameof(SpraycoaterComponent.Reshape),
                typeof(PlanetFactory), typeof(AnimData[])), transpiler: shape);
            var refresh = PatchHelpers.Hook(type, nameof(AfterFactoryImport));
            refresh.priority = Priority.Last; // Read final belt pivots after LegacyBeltPlane.AfterImport.
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.Import), typeof(int),
                typeof(GameData), typeof(Stream), typeof(BinaryReader)), postfix: refresh);
            return 4;
        }

        private static IEnumerable<CodeInstruction> UseOwningShape(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo native = PatchHelpers.DeclaredMethod(typeof(SpraycoaterComponent),
                nameof(SpraycoaterComponent.GetReshapeData), typeof(Vector3), typeof(Quaternion));
            int shape = code.FindIndex(instruction => instruction.Calls(native));
            if (shape < 0 || shape != code.FindLastIndex(instruction => instruction.Calls(native)))
                throw new InvalidOperationException("Expected one native spraycoater shape calculation in " + __originalMethod.Name);

            bool factoryMethod = __originalMethod.DeclaringType == typeof(SpraycoaterComponent);
            code[shape].opcode = factoryMethod ? OpCodes.Ldarg_1 : OpCodes.Ldarg_0;
            code[shape].operand = null;
            MethodInfo adapted = PatchHelpers.DeclaredMethod(typeof(ScaledSpraycoaterPatches),
                factoryMethod ? nameof(FactoryShape) : nameof(BuildShape));
            code.Insert(shape + 1, new CodeInstruction(OpCodes.Call, adapted));
            if (factoryMethod) UsePhysicalProjection(code);
            return code;
        }

        private static void UsePhysicalProjection(List<CodeInstruction> code)
        {
            MethodInfo multiply = PatchHelpers.DeclaredMethod(typeof(Vector3), "op_Multiply", typeof(Vector3), typeof(float));
            ConstructorInfo vector = typeof(Vector3).GetConstructor(new[] { typeof(float), typeof(float), typeof(float) });
            MethodInfo radius = PatchHelpers.DeclaredMethod(typeof(ScaledSpraycoaterPatches), nameof(ProjectionRadius));
            int projections = 0;
            int poles = 0;
            for (int i = code.Count - 3; i > 0; i--)
            {
                bool positive = PatchHelpers.IsFloat(code[i], NativeRadius);
                if (!positive && !PatchHelpers.IsFloat(code[i], -NativeRadius)) continue;
                if (positive && code[i + 1].Calls(multiply)) projections++;
                else if (PatchHelpers.IsFloat(code[i - 1], 0f) && PatchHelpers.IsFloat(code[i + 1], 0f) &&
                    code[i + 2].opcode == OpCodes.Newobj && Equals(code[i + 2].operand, vector)) poles++;
                else continue;

                code[i].opcode = OpCodes.Ldarg_1;
                code[i].operand = null;
                code.Insert(i + 1, new CodeInstruction(OpCodes.Call, radius));
                if (!positive) code.Insert(i + 2, new CodeInstruction(OpCodes.Neg));
            }
            // The two final 200 factors encode the bends into AnimData. They are not world lengths.
            if (projections != 12 || poles != 2)
                throw new InvalidOperationException("Expected twelve native spraycoater projections and two pole radii.");
        }

        private static Vector3 BuildShape(Vector3 position, Quaternion rotation, BuildTool tool) =>
            ShapeOnPlanet(position, rotation, tool.planet);

        private static Vector3 FactoryShape(Vector3 position, Quaternion rotation, PlanetFactory factory) =>
            ShapeOnPlanet(position, rotation, factory.planet);

        private static float ProjectionRadius(PlanetFactory factory) =>
            factory.planet is PlanetData planet && planet.type != EPlanetType.Gas && planet.realRadius > 0f
                ? planet.realRadius : NativeRadius;

        internal static Vector3 ShapeOnPlanet(Vector3 position, Quaternion rotation, PlanetData planet)
        {
            if (planet == null || planet.type == EPlanetType.Gas || !(planet.realRadius > 0f))
                return SpraycoaterComponent.GetReshapeData(position, rotation);
            int segment = GridSegment(planet);
            if (planet.realRadius == NativeRadius && segment == NativeGridSegment)
                return SpraycoaterComponent.GetReshapeData(position, rotation);

            Vector3 normal = position.normalized;
            float horizontalSquared = normal.x * normal.x + normal.z * normal.z;
            if (horizontalSquared <= 1e-6f) return Vector3.zero;
            Vector3 east = Vector3.Cross(normal, normal.y > 0f ? Vector3.up - normal : -Vector3.up - normal).normalized;
            // The original cross product has this length because its second operand
            // points to the nearest pole along a chord, rather than along a tangent.
            float eastFactor = Mathf.Sqrt((1f + Mathf.Abs(normal.y)) * 0.5f);
            float alignment = Vector3.Dot(east, rotation.Forward()) * eastFactor;
            int longitudeCells = PlanetGrid.DetermineLngSegmentCountFromRad(Mathf.Asin(normal.y), segment) * 5;
            return CalculateShape(planet.realRadius, segment, longitudeCells, Mathf.Sqrt(horizontalSquared), alignment);
        }

        internal static Vector3 CalculateShape(float radius, int segment, int longitudeCells, float horizontal, float alignment)
        {
            const float circle = MathF.PI * 2f;
            float nominalSpacing = circle * radius / (segment * 5);
            float longitudeSpacing = circle * radius * horizontal / longitudeCells;
            float rearExtension = (longitudeSpacing - nominalSpacing) * Mathf.Abs(alignment);
            float bend = -Mathf.Sin(circle / longitudeCells * MathF.PI * 0.25f) * alignment;
            return new Vector3(2.4f * bend, (2.4f + rearExtension) * bend, rearExtension);
        }

        private static int GridSegment(PlanetData planet)
        {
            PlanetGrid grid = planet.aux?.activeGrid ?? planet.aux?.mainGrid;
            return grid != null && grid.segment > 0 ? grid.segment :
                (int)(RockyBuildGridPatches.SegmentRadius(planet) / 4f + 0.1f) * 4;
        }

        private static void AfterFactoryImport(PlanetFactory __instance)
        {
            PlanetData planet = __instance.planet;
            if (planet == null || planet.type == EPlanetType.Gas || planet.realRadius == NativeRadius) return;
            CargoTraffic traffic = __instance.cargoTraffic;
            if (traffic?.spraycoaterPool == null) return;
            for (int id = 1; id < traffic.spraycoaterCursor; id++)
            {
                ref SpraycoaterComponent coater = ref traffic.spraycoaterPool[id];
                int entity = coater.entityId;
                if (coater.id == id && entity > 0 && entity < __instance.entityCursor &&
                    __instance.entityPool[entity].id == entity && __instance.entityPool[entity].spraycoaterId == id &&
                    HasBeltEntity(traffic, coater.cargoBeltId) && HasBeltEntity(traffic, coater.incBeltId))
                    coater.Reshape(__instance, __instance.entityAnimPool);
            }
        }

        private static bool HasBeltEntity(CargoTraffic traffic, int beltId)
        {
            if (beltId == 0) return true;
            if (beltId < 0 || beltId >= traffic.beltCursor || traffic.beltPool[beltId].id != beltId) return false;
            PlanetFactory factory = traffic.factory;
            int entity = traffic.beltPool[beltId].entityId;
            return entity > 0 && entity < factory.entityCursor && factory.entityPool[entity].id == entity &&
                factory.entityPool[entity].beltId == beltId;
        }
    }
}
