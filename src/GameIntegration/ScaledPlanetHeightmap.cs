using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledPlanetHeightmap
    {
        internal static void Install(Harmony harmony, List<string> warnings)
        {
            try
            {
                harmony.Patch(AccessTools.DeclaredMethod(typeof(PlanetModelingManager), "ModelingPlanetMain"),
                    transpiler: new HarmonyMethod(typeof(ScaledPlanetHeightmap), nameof(ExtendCaptureRange)));
            }
            catch (Exception e)
            {
                warnings.Add("expanded heightmap range patch skipped: " + e.GetType().Name);
            }
        }

        private static IEnumerable<CodeInstruction> ExtendCaptureRange(IEnumerable<CodeInstruction> instructions)
        {
            var capture = AccessTools.DeclaredMethod(typeof(Camera), nameof(Camera.RenderToCubemap),
                new[] { typeof(RenderTexture), typeof(int) });
            var replacement = AccessTools.DeclaredMethod(typeof(ScaledPlanetHeightmap), nameof(RenderHeightmap));
            var code = new List<CodeInstruction>(instructions);
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(capture)) continue;
                // ModelingPlanetMain is static and arg 0 is the planet. Insert it
                // after the native camera, RenderTexture and face mask arguments.
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.Insert(++i, new CodeInstruction(OpCodes.Call, replacement));
                matches++;
            }
            if (matches != 1) throw new InvalidOperationException("Expected one planet heightmap cubemap capture.");
            return code;
        }

        private static bool RenderHeightmap(Camera camera, RenderTexture texture, int faceMask, PlanetData planet)
        {
            // Leave vanilla and legacy-gen3 sizes on the original capture path.
            if (planet.type == EPlanetType.Gas ? planet.scale <= P2Profile.MaximumGasScale : planet.scale <= 2f)
                return camera.RenderToCubemap(texture, faceMask);

            float previousFarClip = camera.farClipPlane;
            float requiredFarClip = RequiredFarClip(previousFarClip, planet.realRadius, planet.scale, planet.data?.heightData);
            if (requiredFarClip <= previousFarClip) return camera.RenderToCubemap(texture, faceMask);
            camera.farClipPlane = requiredFarClip;
            try { return camera.RenderToCubemap(texture, faceMask); }
            finally { camera.farClipPlane = previousFarClip; }
        }

        internal static float RequiredFarClip(float currentFarClip, float radius, float scale, ushort[] heightsCm)
        {
            int peakCm = 0;
            if (heightsCm != null)
                foreach (ushort height in heightsCm) peakCm = Math.Max(peakCm, height);
            // The mesh interpolates between raw heights and at most three reforms
            // of ~1.33 base units. Include the reform surface and a small clip pad.
            float furthestVertex = Math.Max(peakCm * 0.01f * scale, radius + 4.5f * scale);
            return Math.Max(currentFarClip, furthestVertex + 1f);
        }
    }
}
