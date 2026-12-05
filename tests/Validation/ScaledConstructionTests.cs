using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledConstructionTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("instant reconstruction rejects out-of-range prebuilds even in the query bucket",
                P5DysonUiTests.WithReferences(ReconstructionDistance));
            run("spraycoater shape reads the active grid and real radius without changing the 1x shape",
                P5DysonUiTests.WithReferences(HighLatitudeShape));
            run("construction patches replace only the verified rebuild, preview and physical projection call sites",
                P5DysonUiTests.WithReferences(NativeAnchors));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReconstructionDistance()
        {
            var center = new Vector3(800.4f, 480.24f, 360.18f);
            var far = new Vector3(360, 480, 800);
            var near = new Vector3(799.87f, 480.04f, 361.57f);
            Check(Mathf.Abs((far - center).magnitude - 622.410f) < 0.001f, "known bucket-17 counterexample");
            foreach (float range in new[] { 50f, 80f })
            {
                Check(!ReconstructionRangePatches.WithinRange(far, center, range), "out-of-range prebuild remains destroyed");
                Check(ReconstructionRangePatches.WithinRange(near, center, range), "in-range prebuild remains eligible");
                var flat = new Vector3(0, 1000, 0);
                Check(ReconstructionRangePatches.WithinRange(flat + new Vector3(0, range, 0), flat, range) &&
                    !ReconstructionRangePatches.WithinRange(flat + new Vector3(0, range + 0.01f, 0), flat, range),
                    "the exact range is inclusive and accounts for elevation");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HighLatitudeShape()
        {
            const float Latitude = 88.128f * (MathF.PI / 180f);
            var direction = new Vector3(Mathf.Cos(Latitude), Mathf.Sin(Latitude), 0f);
            var planet = new PlanetData { radius = 200, scale = 1, type = EPlanetType.Desert };
            planet.aux = new PlanetAuxData(planet);
            Vector3 vanilla = SpraycoaterComponent.GetReshapeData(direction * 200f, Quaternion.identity);
            Check(Mathf.Abs(Mathf.Abs(vanilla.x) - 0.2953f) < 0.0002f && Mathf.Abs(vanilla.x) > 0.265f,
                "verified original shape falsely rejects the 5x position");
            Check(ScaledSpraycoaterPatches.ShapeOnPlanet(direction * 200f, Quaternion.identity, planet) == vanilla,
                "the R200 grid follows the original implementation exactly");

            planet.scale = 5;
            planet.aux.customGrids.Add(new PlanetGrid(EGridType.LatitudeLongitude, 500, Quaternion.identity));
            planet.aux.activeGridIndex = 1;
            Vector3 actual = ScaledSpraycoaterPatches.ShapeOnPlanet(direction * 1000f, Quaternion.identity, planet);
            Check(Mathf.Abs(Mathf.Abs(actual.x) - 0.14795f) < 0.0002f && Mathf.Abs(actual.y) < 0.265f,
                "80 longitude cells admit the verified high-latitude shape");
            Check(Mathf.Abs(actual.z - 0.05236f) < 0.006f, "the physical rear offset uses R1000 and both grid spacings");

            const float FurtherNorth = 89.32f * (MathF.PI / 180f);
            var narrowBand = new Vector3(Mathf.Cos(FurtherNorth), Mathf.Sin(FurtherNorth), 0f);
            Vector3 rejected = ScaledSpraycoaterPatches.ShapeOnPlanet(narrowBand * 1000f, Quaternion.identity, planet);
            Check(Mathf.Abs(rejected.x) > 0.265f, "the actual 20-cell band still fails the original skew limit");
            planet.aux.activeGridIndex = 0;
            Vector3 legacyGrid = ScaledSpraycoaterPatches.ShapeOnPlanet(direction * 1000f, Quaternion.identity, planet);
            Check(Mathf.Abs(legacyGrid.x) > 0.265f, "a legacy 200-segment grid actually has the coarser arc");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeAnchors()
        {
            Check(typeof(SpraycoaterComponent).Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"),
                "uses the verified original DSP build");
            var rebuild = typeof(ConstructionModuleComponent).GetMethod(nameof(ConstructionModuleComponent.AutoReconstructAllInstantly));
            var (original, rebuilt) = Transformed(rebuild, typeof(ReconstructionRangePatches), "RequireServiceRange");
            Check(rebuilt.Length == original + 2 && Calls(rebuilt, typeof(ReconstructionRangePatches), "ReconstructWithinRange") == 1 &&
                Calls(rebuilt, typeof(PlanetFactory), nameof(PlanetFactory.HasDestroyedPrebuildUnder)) == 1 &&
                Calls(rebuilt, typeof(HashSystem), nameof(HashSystem.ClearActiveBuckets)) == 1,
                "range guard preserves native bucket and stacked-prebuild behavior");

            foreach (Type tool in new[] { typeof(BuildTool_Addon), typeof(BuildTool_BlueprintPaste) })
            {
                var (count, preview) = Transformed(tool.GetMethod("CheckBuildConditions"), typeof(ScaledSpraycoaterPatches), "UseOwningShape");
                Check(preview.Length == count + 1 && Calls(preview, typeof(ScaledSpraycoaterPatches), "BuildShape") == 1 &&
                    preview.Count(i => i.Op == OpCodes.Ldc_R4 && Equals(i.Operand, 0.265f)) == 2,
                    tool.Name + " substitutes geometry while retaining both native skew comparisons");
            }

            var reshape = typeof(SpraycoaterComponent).GetMethod(nameof(SpraycoaterComponent.Reshape));
            var (_, shape) = Transformed(reshape, typeof(ScaledSpraycoaterPatches), "UseOwningShape");
            Check(Calls(shape, typeof(ScaledSpraycoaterPatches), "ProjectionRadius") == 14 &&
                Calls(shape, typeof(ScaledSpraycoaterPatches), "FactoryShape") == 1 &&
                shape.Count(i => i.Op == OpCodes.Ldc_R4 && Equals(i.Operand, 200f)) == 2,
                "all physical projections adapt and both animation factors remain stock");
        }

        private static (int, (OpCode Op, object Operand)[]) Transformed(MethodInfo target, Type patch, string name)
        {
            IList original = P5DysonUiTests.OriginalInstructions(target);
            var result = (IEnumerable)patch.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, BindingFlags.DoNotWrapExceptions, null, new object[] { original, target }, null);
            return (original.Count, result.Cast<object>()
                .Select(instruction => ((OpCode)instruction.GetType().GetField("opcode").GetValue(instruction),
                    instruction.GetType().GetField("operand").GetValue(instruction))).ToArray());
        }

        private static int Calls((OpCode Op, object Operand)[] code, Type owner, string method) =>
            code.Count(c => c.Operand is MethodInfo called && called.DeclaringType == owner && called.Name == method);

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
