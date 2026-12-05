using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class BlueprintCameraTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("blueprint framing uses effective rocky radii and retains stock fallback",
                P5DysonUiTests.WithReferences(EffectiveRadius));
            run("blueprint regular entry clears a 5× surface and radius transitions preserve zoom",
                P5DysonUiTests.WithReferences(SurfaceEntryAndTransition));
            run("blueprint globe entry preserves the incoming distance within its native zoom limits",
                P5DysonUiTests.WithReferences(GlobeEntry));
            run("blueprint picking reaches the expanded view and keeps the vanilla ranges at 1×",
                P5DysonUiTests.WithReferences(PickDistances));
            run("blueprint picking extends only the original ground and object ray ranges",
                P5DysonUiTests.WithReferences(ExactPickPatchPoints));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EffectiveRadius()
        {
            var rocky = new PlanetData { radius = 200f, scale = 5f, type = EPlanetType.Desert };
            Near(1000f, BlueprintCameraPatches.CameraRadius(rocky), "5× rocky effective radius");
            rocky.scale = 1.25f;
            Near(250f, BlueprintCameraPatches.CameraRadius(rocky), "fractional effective radius");
            rocky.radius = 320f;
            rocky.scale = 1f;
            Near(320f, BlueprintCameraPatches.CameraRadius(rocky), "legacy larger rocky radius");
            rocky.radius = 200f;
            Near(200f, BlueprintCameraPatches.CameraRadius(rocky), "stock rocky radius");
            rocky.radius = 100f;
            Near(200f, BlueprintCameraPatches.CameraRadius(rocky), "legacy smaller moon uses stock framing");
            var giant = new PlanetData { radius = 80f, scale = 50f, type = EPlanetType.Gas };
            Near(200f, BlueprintCameraPatches.CameraRadius(giant), "native giant blueprint restriction");
            Near(200f, BlueprintCameraPatches.CameraRadius(null), "no local planet");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SurfaceEntryAndTransition()
        {
            GraticulePoser poser = Poser(70f, 80f);
            // In the unpatched radial pose the camera is at 270, inside the 1000-unit planet.
            Check(poser.planetRadius + poser.altitude < 1000f, "the stock radius reproduces a camera inside the planet");
            BlueprintCameraPatches.SetEntryAltitude(poser, 1000f, fromGlobe: false);
            Near(1000f, poser.planetRadius, "5× entry radius");
            Near(350f, poser.altitude, "5× entry current altitude");
            Near(400f, poser.altitudeWanted, "5× entry target altitude");
            Near(200f, poser.altitudeMin, "5× native minimum");
            Near(2300f, poser.altitudeMax, "5× native maximum");
            foreach (float pitch in new[] { -12f, 0f, 5.3f })
            {
                // GraticulePoser.Calculate adds a radial radius to a pitched altitude vector.
                double outward = poser.planetRadius + poser.altitude * Math.Cos(pitch * Math.PI / 180.0);
                Check(outward > 1000.6, "5× entry clears the surface and native near clip across native pitches");
            }

            poser.altitude = 620f;
            poser.altitudeWanted = 1860f;
            BlueprintCameraPatches.SyncRadius(poser, 1000f);
            Near(620f, poser.altitude, "regular frame does not scale current altitude again");
            Near(1860f, poser.altitudeWanted, "regular frame does not scale target again");
            BlueprintCameraPatches.SyncRadius(poser, 200f);
            Near(200f, poser.planetRadius, "return to 1× radius");
            Near(124f, poser.altitude, "return to 1× current altitude");
            Near(372f, poser.altitudeWanted, "return to 1× target altitude");
            Near(40f, poser.altitudeMin, "return to stock minimum");
            Near(460f, poser.altitudeMax, "return to stock maximum");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GlobeEntry()
        {
            foreach (var (incoming, expected) in new[] { (100f, 200f), (700f, 700f), (3200f, 2300f) })
            {
                GraticulePoser poser = Poser(70f, incoming);
                BlueprintCameraPatches.SetEntryAltitude(poser, 1000f, fromGlobe: true);
                Near(350f, poser.altitude, "globe entry scales the native current altitude");
                Near(expected, poser.altitudeWanted, "globe entry clamps the already-scaled incoming distance");
            }

            GraticulePoser stock = Poser(70f, 20f);
            BlueprintCameraPatches.SetEntryAltitude(stock, 200f, fromGlobe: true);
            Near(70f, stock.altitude, "1× current altitude remains native");
            Near(20f, stock.altitudeWanted, "1× globe entry defers clamping to the native frame");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PickDistances()
        {
            foreach (float radius in new[] { 200f, 250f, 320f, 1000f })
            {
                float groundRange = BlueprintCameraPatches.EffectiveGroundPickDistance(800f, radius);
                float objectRange = BlueprintCameraPatches.EffectiveObjectPickDistance(480f, radius);
                Near(4f * radius, groundRange, "ground pick range");
                Near(2.4f * radius, objectRange, "copy object pick range");
                GraticulePoser poser = Poser(70f, 80f);
                BlueprintCameraPatches.SyncRadius(poser, radius);
                double centerDistance = radius + poser.altitudeMax;
                double horizonDistance = Math.Sqrt(centerDistance * centerDistance - (double)radius * radius);
                Check(groundRange > horizonDistance, "ground reach covers every sphere hit at maximum zoom");
                Check(objectRange > poser.altitudeMax, "object reach includes the view center at maximum zoom");
            }

            Near(4000f, BlueprintCameraPatches.EffectiveGroundPickDistance(2400f, 1000f),
                "5x ground distance is not multiplied on top of BlueprintTweaks");
            Near(2400f, BlueprintCameraPatches.EffectiveGroundPickDistance(2400f, 200f),
                "1x preserves BlueprintTweaks extended pick distance");
            Near(9600f, BlueprintCameraPatches.EffectiveGroundPickDistance(9600f, 200f),
                "gas giant extended pick distance stays intact");
            Near(3000f, BlueprintCameraPatches.EffectiveObjectPickDistance(3000f, 1000f),
                "larger third-party object pick distance is preserved");
            var giant = new PlanetData { radius = 80f, scale = 50f, type = EPlanetType.Gas };
            Near(9600f, BlueprintCameraPatches.GasCopyObjectPickDistance(480f, giant, giant, 4000f),
                "5x local gas object picks follow the active upstream blueprint camera");
            Near(10000f, BlueprintCameraPatches.GasCopyObjectPickDistance(10000f, giant, giant, 4000f),
                "preserve an already longer gas object pick distance");
            Near(480f, BlueprintCameraPatches.GasCopyObjectPickDistance(480f, giant, giant, 200f),
                "a native or stale camera radius does not enable expanded gas picks");
            Near(480f, BlueprintCameraPatches.GasCopyObjectPickDistance(480f, giant, null, 4000f),
                "only the active local gas giant may extend object picks");
        }

        private static float SampleGasGiantCastDistance() => 9600f;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactPickPatchPoints()
        {
            Check(typeof(BuildTool_BlueprintCopy).Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"),
                "The game assembly must be the verified DSP build.");
            MethodInfo transpiler = typeof(BlueprintCameraPatches).GetMethod("ExtendPickDistance", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo sampleDistance = typeof(BlueprintCameraTests).GetMethod(nameof(SampleGasGiantCastDistance),
                BindingFlags.Static | BindingFlags.NonPublic);
            var targets = new[]
            {
                (typeof(BuildTool_BlueprintCopy).GetMethod(nameof(BuildTool_BlueprintCopy.UpdateRaycast)), 800f, "GroundRaycast", false),
                (typeof(BuildTool_BlueprintPaste).GetMethod(nameof(BuildTool_BlueprintPaste.UpdateRaycast)), 800f, "GroundRaycast", false),
                (typeof(RaycastLogic).GetMethod(nameof(RaycastLogic.GameTick)), 480f, "CopyObjectPickDistance", true)
            };
            foreach (var (method, distance, hookName, objectPick) in targets)
            {
                IList code = P5DysonUiTests.OriginalInstructions(method);
                var before = Snapshot(code);
                var patched = (IEnumerable)transpiler.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                    new object[] { code, method }, null);
                var after = Snapshot(patched.Cast<object>().ToList());
                if (objectPick)
                {
                    int index = Array.FindIndex(before, c => c.Op == OpCodes.Ldc_R4 && Equals(c.Operand, distance));
                    Check(index >= 0 && after.Length == before.Length + 2, method + " has one extended range");
                    Check(after.Take(index + 1).SequenceEqual(before.Take(index + 1)) &&
                        after.Skip(index + 3).SequenceEqual(before.Skip(index + 1)), method + " keeps every other native instruction");
                    Check(after[index + 1].Op == OpCodes.Ldarg_0 && after[index + 2].Op == OpCodes.Call &&
                        after[index + 2].Operand is MethodInfo hook && hook.DeclaringType == typeof(BlueprintCameraPatches) && hook.Name == hookName,
                        method + " extends the verified range in the right pick path");
                    continue;
                }

                int literal = Array.FindIndex(before, c => c.Op == OpCodes.Ldc_R4 && Equals(c.Operand, distance));
                Check(literal >= 0, method + " retains the native 800f literal");
                Check(after.Length == before.Length + 1 &&
                    after.Count(c => c.Op == OpCodes.Call && c.Operand is MethodInfo hook &&
                        hook.DeclaringType == typeof(BlueprintCameraPatches) && hook.Name == hookName) == 1 &&
                    after.Any(c => c.Op == OpCodes.Ldc_R4 && Equals(c.Operand, distance)),
                    method + " wraps the ground Physics.Raycast without consuming the 800f literal");

                IList constantOverride = P5DysonUiTests.OriginalInstructions(method);
                FieldInfo opcodeField = constantOverride[0].GetType().GetField("opcode");
                FieldInfo operandField = constantOverride[0].GetType().GetField("operand");
                operandField.SetValue(constantOverride[literal], 2400f);
                var afterConstant = Snapshot(((IEnumerable)transpiler.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                    new object[] { constantOverride, method }, null)).Cast<object>().ToList());
                Check(afterConstant.Count(c => c.Op == OpCodes.Call && c.Operand is MethodInfo hook &&
                    hook.DeclaringType == typeof(BlueprintCameraPatches) && hook.Name == hookName) == 1,
                    method + " still installs after another mod supplies a larger fixed distance");

                IList tweaks1613 = P5DysonUiTests.OriginalInstructions(method);
                opcodeField.SetValue(tweaks1613[literal], OpCodes.Call);
                operandField.SetValue(tweaks1613[literal], sampleDistance);
                var after1613 = Snapshot(((IEnumerable)transpiler.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                    new object[] { tweaks1613, method }, null)).Cast<object>().ToList());
                Check(after1613.Count(c => c.Op == OpCodes.Call && c.Operand is MethodInfo hook &&
                    hook.DeclaringType == typeof(BlueprintCameraPatches) && hook.Name == hookName) == 1,
                    method + " still installs after BlueprintTweaks 1.6.13 supplies its dynamic camera distance");
            }
        }

        private static GraticulePoser Poser(float altitude, float wanted)
        {
            var poser = (GraticulePoser)RuntimeHelpers.GetUninitializedObject(typeof(GraticulePoser));
            poser.planetRadius = 200f;
            poser.altitude = altitude;
            poser.altitudeWanted = wanted;
            return poser;
        }

        private static (OpCode Op, object Operand)[] Snapshot(IList code)
        {
            FieldInfo opcode = code[0].GetType().GetField("opcode");
            FieldInfo operand = code[0].GetType().GetField("operand");
            return code.Cast<object>().Select(c => ((OpCode)opcode.GetValue(c), operand.GetValue(c))).ToArray();
        }

        private static void Near(float expected, float actual, string detail) =>
            Check(Math.Abs(expected - actual) < 0.001f, detail + " expected=" + expected + " actual=" + actual);

        private static void Check(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException(detail);
        }
    }
}
