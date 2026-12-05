using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class LocalDroneDockingPatches
    {
        private const float VanillaRadius = 200f;

        internal static int Install(Harmony harmony)
        {
            PatchHelpers.Transpiler(harmony, typeof(LogisticDroneRenderer), nameof(LogisticDroneRenderer.Update),
                typeof(LocalDroneDockingPatches), nameof(AdjustStagingUpload));
            return 1;
        }

        private static IEnumerable<CodeInstruction> AdjustStagingUpload(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var nativeUpload = PatchHelpers.DeclaredMethod(typeof(ComputeBuffer), nameof(ComputeBuffer.SetData),
                typeof(Array), typeof(int), typeof(int), typeof(int));
            var snapshotCopy = PatchHelpers.DeclaredMethod(typeof(Array), nameof(Array.Copy),
                typeof(Array), typeof(int), typeof(Array), typeof(int), typeof(int));
            var renderer = typeof(LogisticDroneRenderer);
            var buffer = PatchHelpers.DeclaredField(renderer, "dronesBuffer");
            var staging = PatchHelpers.DeclaredField(renderer, "dronesArr");
            var count = PatchHelpers.DeclaredField(renderer, "droneCount");
            var transport = PatchHelpers.DeclaredField(renderer, nameof(LogisticDroneRenderer.transport));
            int upload = -1;
            int copies = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].Calls(snapshotCopy)) copies++;
                if (!code[i].Calls(nativeUpload)) continue;
                if (upload != -1 || i < 8 || !code[i - 7].LoadsField(buffer) ||
                    !code[i - 5].LoadsField(staging) || code[i - 4].opcode != OpCodes.Ldc_I4_0 ||
                    code[i - 3].opcode != OpCodes.Ldc_I4_0 || !code[i - 1].LoadsField(count))
                    throw new InvalidOperationException("Unexpected local drone renderer upload in DSP 29151.");
                upload = i;
            }
            if (upload < 0 || copies != 1)
                throw new InvalidOperationException("Missing native station snapshot or local drone GPU upload.");

            // Re-purpose the original instruction so native branch and block metadata stays on the entry.
            code[upload].opcode = OpCodes.Ldarg_0;
            code[upload].operand = null;
            code.Insert(upload + 1, new CodeInstruction(OpCodes.Ldfld, transport));
            code.Insert(upload + 2, new CodeInstruction(OpCodes.Call,
                PatchHelpers.DeclaredMethod(typeof(LocalDroneDockingPatches), nameof(Upload))));
            return code;
        }

        private static void Upload(ComputeBuffer buffer, DroneData[] staging, int managedStart, int gpuStart,
            int count, PlanetTransport transport)
        {
            PlanetData planet = transport?.factory?.planet;
            if (planet != null && planet.type != EPlanetType.Gas)
                AdjustDockSamples(staging, managedStart, count, planet.realRadius);
            buffer.SetData((Array)staging, managedStart, gpuStart, count);
        }

        internal static void AdjustDockSamples(DroneData[] staging, int start, int count, float planetRadius)
        {
            if (!(planetRadius > VanillaRadius && planetRadius < float.PositiveInfinity)) return;

            // The original body and effect shaders both render a dock-phase drop of
            // k * (dockRadius - 200), with k = .4 * abs(t - clamp(t, 0, maxt))^1.5.
            // Correct only the renderer's per-frame value copies. Adding an offset d
            // moves the shader result by (1 - k) * d, so the exact inverse substitutes
            // this planet's real radius for 200 while retaining the station phase,
            // endpoint directions, cruise arc, and simulation/serialization untouched.
            float radiusDifference = planetRadius - VanillaRadius;
            for (int i = start, end = start + count; i < end; i++)
            {
                ref DroneData drone = ref staging[i];
                float max = drone.maxt;
                if (!(max > 0f && max < float.PositiveInfinity) || drone.direction == 0f) continue;
                float t = drone.t;
                float phase = t < 0f ? -t : t > max ? t - max : 0f;
                if (!(phase > 0f && phase <= 1.50001f)) continue;

                float beginRadius = drone.begin.magnitude;
                float endRadius = drone.end.magnitude;
                if (!(beginRadius > 0f && beginRadius < float.PositiveInfinity &&
                    endRadius > 0f && endRadius < float.PositiveInfinity)) continue;

                float k = 0.4f * phase * Mathf.Sqrt(phase);
                float extra = k * radiusDifference / (1f - k);
                drone.begin *= 1f + extra / beginRadius;
                drone.end *= 1f + extra / endRadius;
            }
        }
    }
}
