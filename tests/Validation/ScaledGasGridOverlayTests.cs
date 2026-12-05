using System;
using System.Reflection;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledGasGridOverlayTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("scaled giant build depth accepts an equivalent 5x chord without broadening normal worlds",
                P5DysonUiTests.WithReferences(EquivalentProxyDepth));
            run("scaled giant build depth uses finite stock material bounds with non-accumulating scale",
                P5DysonUiTests.WithReferences(AuthoredDepthBounds));
            run("scaled giant overlay binds to the native building grid's private material and update",
                P5DysonUiTests.WithReferences(NativeTarget));
        }

        private static void EquivalentProxyDepth()
        {
            // At a fixed incidence this sample of the verified T50 proxy face
            // has a −0.1766 depth difference at 1× and −0.8831 at 5×.
            const double localFaceRadius = 0.4999448034272062;
            const double incidenceCosine = 0.5;
            double standardDepth = -(0.5 - localFaceRadius) * 1600 / incidenceCosine;
            double scaledDepth = standardDepth * 5;
            if (!(standardDepth > -0.5 && scaledDepth < -0.5))
                throw new InvalidOperationException("The fixture must expose the stock clip at 5× only.");
            if (!ScaledGasGridOverlay.TryScaleWindow(4000, -0.5f, 1f, out float near, out float far) ||
                scaledDepth <= near || near != -2.5f || far != 5f)
                throw new InvalidOperationException("Expected a 5× view-space depth window.");
            if (ScaledGasGridOverlay.TryScaleWindow(800, -0.5f, 1f, out near, out far) ||
                near != -0.5f || far != 1f)
                throw new InvalidOperationException("The 1× gas overlay should retain the stock window.");
        }

        private static void AuthoredDepthBounds()
        {
            if (!ScaledGasGridOverlay.TryScaleWindow(2000, -1.5f, 2f, out float near, out float far) ||
                near != -3.75f || far != 5f)
                throw new InvalidOperationException("The 2.5× factor should preserve authored window proportions.");
            if (!ScaledGasGridOverlay.TryScaleWindow(4000, -0.5f, 1f, out near, out far) ||
                near != -2.5f || far != 5f)
                throw new InvalidOperationException("A later overlay should be calculated from its own native values.");
            if (ScaledGasGridOverlay.TryScaleWindow(float.NaN, -0.5f, 1f, out _, out _) ||
                ScaledGasGridOverlay.TryScaleWindow(4001, -0.5f, 1f, out _, out _) ||
                ScaledGasGridOverlay.TryScaleWindow(4000, -0.5f, float.PositiveInfinity, out _, out _) ||
                ScaledGasGridOverlay.TryScaleWindow(4000, 0.5f, 1f, out _, out _))
                throw new InvalidOperationException("Invalid or unsupported bounds must pass through.");
        }

        private static void NativeTarget()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            MethodInfo update = typeof(UIBuildingGrid).GetMethod("Update", flags, null, Type.EmptyTypes, null);
            FieldInfo material = typeof(UIBuildingGrid).GetField("material", flags);
            if (update?.GetMethodBody() == null || update.ReturnType != typeof(void) ||
                material?.FieldType != typeof(Material) ||
                typeof(UIBuildingGrid).GetField(nameof(UIBuildingGrid.gridRnd))?.FieldType != typeof(Renderer))
                throw new InvalidOperationException("The targeted native UI shape has changed.");
        }
    }
}
