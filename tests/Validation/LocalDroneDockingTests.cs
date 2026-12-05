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
    internal static class LocalDroneDockingTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("expanded drone docks use planet-relative shader height on all four station legs",
                P5DysonUiTests.WithReferences(PlanetRelativeDockHeight));
            run("drone docking staging preserves vanilla, cruise, and stationary or invalid routes",
                P5DysonUiTests.WithReferences(KeepOtherSamples));
            run("native local drone renderer adjusts only the copied buffer before upload",
                P5DysonUiTests.WithReferences(NativeUpload));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlanetRelativeDockHeight()
        {
            foreach (float planetRadius in new[] { 260f, 600f, 1000f })
                foreach (float phase in new[] { 0.0001f, 0.125f, 0.75f, 1.5f })
                    foreach (bool atStart in new[] { true, false })
                        foreach (float direction in new[] { 1f, -1f })
                        {
                            const float max = 417.25f;
                            float t = atStart ? -phase : max + phase;
                            var native = Drone(planetRadius, t, max, direction);
                            var stations = new[] { native };
                            var staging = new DroneData[1];
                            Array.Copy(stations, staging, 1);

                            LocalDroneDockingPatches.AdjustDockSamples(staging, 0, 1, planetRadius);
                            DroneData view = staging[0];
                            float radiusAtDock = planetRadius + (atStart ? 9f : 5f);
                            float realPhase = Math.Abs(t - Math.Clamp(t, 0f, max));
                            float k = 0.4f * MathF.Pow(realPhase, 1.5f);
                            // Both native DXBC vertex shaders share this endpoint formula.
                            float uploadedRadius = (atStart ? view.begin : view.end).magnitude;
                            float shadedRadius = uploadedRadius + 8f - k * (uploadedRadius - 200f);
                            float expectedRadius = radiusAtDock + 8f - k * (radiusAtDock - planetRadius);
                            Check(Math.Abs(shadedRadius - expectedRadius) < 0.001f,
                                $"R={planetRadius} phase={realPhase} dock radius {shadedRadius} != {expectedRadius}");
                            Check(view.begin.y == 0f && view.begin.z == 0f && view.end.x == 0f && view.end.y == 0f &&
                                Math.Abs((view.begin.x - native.begin.x) - (view.end.z - native.end.z)) < 0.001f,
                                "render offsets must keep both radial directions and preserve the difference in docking heights");
                            Check(view.t == native.t && view.maxt == native.maxt && view.direction == native.direction &&
                                view.endId == native.endId && view.itemId == native.itemId &&
                                view.itemCount == native.itemCount && view.inc == native.inc && view.gene == native.gene,
                                "display compensation must not change the route phase, order or payload");
                            Check(stations[0].Equals(native), "render updates must not mutate the actual station data");
                        }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void KeepOtherSamples()
        {
            foreach (float radius in new[] { 80f, 200f, 1000f, float.NaN, float.PositiveInfinity })
            {
                const float max = 20f;
                var invalid = Drone(1000f, -1f, max, -1f);
                invalid.end = Vector3.zero;
                var buffer = new[]
                {
                    Drone(1000f, -1f, max, 1f), // Not in the uploaded range.
                    Drone(1000f, 0f, max, 1f), Drone(1000f, 10f, max, 1f), Drone(1000f, max, max, -1f),
                    Drone(1000f, 0f, 0f, 0f), Drone(1000f, -1f, 0f, 0f), Drone(1000f, -1f, max, 0f),
                    Drone(1000f, float.NaN, max, 1f), Drone(1000f, -4f, max, 1f), invalid,
                    Drone(1000f, max + 0.75f, max, -1f),
                    Drone(1000f, -1f, max, 1f), // Not in the uploaded range.
                };
                var before = buffer.ToArray();
                LocalDroneDockingPatches.AdjustDockSamples(buffer, 1, buffer.Length - 2, radius);
                for (int i = 0; i < buffer.Length; i++)
                {
                    bool expectedChange = radius == 1000f && i == buffer.Length - 2;
                    Check(buffer[i].Equals(before[i]) != expectedChange,
                        $"Unexpected radius correction for sample {i}, R={radius}");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeUpload()
        {
            var renderer = typeof(LogisticDroneRenderer);
            MethodInfo update = renderer.GetMethod(nameof(LogisticDroneRenderer.Update));
            IList native = P5DysonUiTests.OriginalInstructions(update);
            FieldInfo operand = native[0].GetType().GetField("operand");
            FieldInfo opcode = native[0].GetType().GetField("opcode");
            MethodInfo transform = typeof(LocalDroneDockingPatches).GetMethod("AdjustStagingUpload",
                BindingFlags.Static | BindingFlags.NonPublic);
            var patched = (IList)transform.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                new object[] { native }, null);
            var steps = patched.Cast<object>().Select(x => (op: (OpCode)opcode.GetValue(x), arg: operand.GetValue(x))).ToArray();
            int index = Array.FindIndex(steps, x => x.arg is MethodInfo m && m.DeclaringType == typeof(LocalDroneDockingPatches) &&
                m.Name == "Upload");
            Check(index > 2 && steps[index].op == OpCodes.Call && steps[index - 2].op == OpCodes.Ldarg_0 &&
                Equals(steps[index - 1].arg, renderer.GetField(nameof(LogisticDroneRenderer.transport))) &&
                steps.Count(x => x.arg is MethodInfo m && m.DeclaringType == typeof(Array) && m.Name == nameof(Array.Copy)) == 1 &&
                patched.Count == native.Count + 2,
                "the native station-to-staging copy must remain in place and only the existing GPU upload gets a transport");
        }

        private static DroneData Drone(float radius, float t, float max, float direction) => new DroneData
        {
            begin = new Vector3(radius + 9f, 0f, 0f), end = new Vector3(0f, 0f, radius + 5f),
            t = t, maxt = max, direction = direction, endId = 6, gene = 12, inc = 9, itemCount = 43, itemId = 1002
        };

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
