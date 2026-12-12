using System;
using System.Collections.Generic;
using System.Reflection;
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
            PatchCapture(typeof(PlanetModelingManager), "ModelingPlanetMain");
            PatchCapture(typeof(PlanetFactory), nameof(PlanetFactory.RenderLocalPlanetHeightmap));

            void PatchCapture(Type owner, string method)
            {
                try
                {
                    harmony.Patch(AccessTools.DeclaredMethod(owner, method),
                        transpiler: new HarmonyMethod(typeof(ScaledPlanetHeightmap), nameof(ExtendCaptureRange)));
                }
                catch (Exception e)
                {
                    warnings.Add("expanded heightmap range patch skipped for " + owner.Name + "." + method + ": " + e.Message);
                }
            }
        }

        private static IEnumerable<CodeInstruction> ExtendCaptureRange(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var capture = AccessTools.DeclaredMethod(typeof(Camera), nameof(Camera.RenderToCubemap),
                new[] { typeof(RenderTexture), typeof(int) });
            var code = new List<CodeInstruction>(instructions);
            int index = code.FindIndex(instruction => instruction.Calls(capture));
            if (index < 0 || code.FindIndex(index + 1, instruction => instruction.Calls(capture)) >= 0)
                throw new InvalidOperationException("Expected one planet heightmap cubemap capture in " + original.Name + ".");

            if (original.DeclaringType == typeof(PlanetModelingManager))
            {
                // Keep any incoming labels on the load of the modeled planet.
                code[index].opcode = OpCodes.Ldarg_0;
                code[index].operand = null;
                code.Insert(index + 1, CodeInstruction.Call(typeof(ScaledPlanetHeightmap), nameof(RenderHeightmap)));
            }
            else
            {
                code[index].opcode = OpCodes.Call;
                code[index].operand = AccessTools.DeclaredMethod(typeof(ScaledPlanetHeightmap), nameof(RenderLocalHeightmap));
            }
            return code;
        }

        private static bool RenderLocalHeightmap(Camera camera, RenderTexture texture, int faceMask) =>
            RenderHeightmap(camera, texture, faceMask, GameMain.localPlanet);

        private static bool RenderHeightmap(Camera camera, RenderTexture texture, int faceMask, PlanetData planet)
        {
            float previousFarClip = camera.farClipPlane;
            float requiredFarClip = RequiredFarClip(previousFarClip, planet);
            if (requiredFarClip <= previousFarClip) return camera.RenderToCubemap(texture, faceMask);
            camera.farClipPlane = requiredFarClip;
            try { return camera.RenderToCubemap(texture, faceMask); }
            finally { camera.farClipPlane = previousFarClip; }
        }

        internal static float RequiredFarClip(float currentFarClip, PlanetData planet)
        {
            // Leave vanilla and legacy-gen3 sizes on the original capture path.
            if (planet == null || (planet.type == EPlanetType.Gas ? planet.scale <= P2Profile.MaximumGasScale : planet.scale <= 2f))
                return currentFarClip;

            int peakCm = 0;
            ushort[] heightsCm = planet.data?.heightData;
            if (heightsCm != null)
                foreach (ushort height in heightsCm) peakCm = Math.Max(peakCm, height);
            // Raw heights exclude raised foundations. Reserve ten base units for
            // reform geometry and ten world units beyond the taller surface.
            float furthestVertex = Math.Max(peakCm * 0.01f * planet.scale, planet.realRadius + 10f * planet.scale);
            return Math.Max(currentFarClip, furthestVertex + 10f);
        }
    }
}
