using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Keep the stock build overlay's depth window proportional to the gas surface.</summary>
    internal static class ScaledGasGridOverlay
    {
        private const float MaxGiantRadius = SizeChoices.GasGiantBaselineRadius * SizeChoices.MaximumHalfSteps / 2f;
        private static bool _shaderIdsInitialized;
        private static int _depthMinId;
        private static int _depthMaxId;

        private static readonly ConditionalWeakTable<UIBuildingGrid, NativeDepthWindow> DepthWindows =
            new ConditionalWeakTable<UIBuildingGrid, NativeDepthWindow>();

        private static void EnsureShaderIds()
        {
            if (_shaderIdsInitialized) return;
            _depthMinId = Shader.PropertyToID("_ZMin");
            _depthMaxId = Shader.PropertyToID("_ZMax");
            _shaderIdsInitialized = true;
        }

        internal static int Install(Harmony harmony)
        {
            MethodInfo update = typeof(UIBuildingGrid).GetMethod("Update", PatchHelpers.DeclaredFlags, null, Type.EmptyTypes, null);
            FieldInfo material = typeof(UIBuildingGrid).GetField("material", PatchHelpers.DeclaredFlags);
            if (update == null || update.ReturnType != typeof(void) || material?.FieldType != typeof(Material))
                throw new MissingMethodException("UIBuildingGrid.Update / material have changed.");

            harmony.Patch(update,
                prefix: PatchHelpers.Hook(typeof(ScaledGasGridOverlay), nameof(RestoreNativeWindow)),
                postfix: PatchHelpers.Hook(typeof(ScaledGasGridOverlay), nameof(ApplyGasWindow)));
            return 1;
        }

        private static void RestoreNativeWindow(UIBuildingGrid __instance)
        {
            if (!DepthWindows.TryGetValue(__instance, out NativeDepthWindow previous)) return;
            if (previous.Material != null)
            {
                EnsureShaderIds();
                previous.Material.SetFloat(_depthMinId, previous.Minimum);
                previous.Material.SetFloat(_depthMaxId, previous.Maximum);
            }
            // The next native Update can switch worlds, modes, or visibility.
            // Only the values authored by that frame may be scaled again.
            previous.Material = null;
        }

        private static void ApplyGasWindow(UIBuildingGrid __instance, Material ___material)
        {
            PlanetData planet = GameMain.localPlanet;
            if (planet == null || planet.type != EPlanetType.Gas ||
                !(planet.realRadius > SizeChoices.GasGiantBaselineRadius && planet.realRadius <= MaxGiantRadius)) return;

            if (__instance.gridRnd == null || !__instance.gridRnd.enabled || ___material == null ||
                GameMain.mainPlayer?.controller?.cmd.type != ECommand.Build ||
                !P2Contract.DescriptorIsCustom(GameMain.data?.gameDesc)) return;

            EnsureShaderIds();
            if (!___material.HasProperty(_depthMinId) || !___material.HasProperty(_depthMaxId)) return;

            float minimum = ___material.GetFloat(_depthMinId);
            float maximum = ___material.GetFloat(_depthMaxId);
            if (!TryScaleWindow(planet.realRadius, minimum, maximum, out float scaledMin, out float scaledMax))
                return;

            NativeDepthWindow previous = DepthWindows.GetOrCreateValue(__instance);
            previous.Material = ___material;
            previous.Minimum = minimum;
            previous.Maximum = maximum;
            ___material.SetFloat(_depthMinId, scaledMin);
            ___material.SetFloat(_depthMaxId, scaledMax);
        }

        internal static bool TryScaleWindow(float radius, float minimum, float maximum,
            out float scaledMinimum, out float scaledMaximum)
        {
            scaledMinimum = minimum;
            scaledMaximum = maximum;
            if (!(radius > SizeChoices.GasGiantBaselineRadius && radius <= MaxGiantRadius) ||
                !(minimum < 0f) || !(maximum > 0f)) return false;

            // The shader clips and fades scene depth minus the GeoSphereT50
            // proxy depth in world units. Both meshes follow the giant's diameter.
            float ratio = radius / SizeChoices.GasGiantBaselineRadius;
            float near = minimum * ratio, far = maximum * ratio;
            if (float.IsInfinity(near) || float.IsInfinity(far)) return false;
            scaledMinimum = near;
            scaledMaximum = far;
            return true;
        }

        private sealed class NativeDepthWindow
        {
            internal Material Material;
            internal float Minimum;
            internal float Maximum;
        }
    }
}
