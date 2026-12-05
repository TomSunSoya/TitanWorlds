using System;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledBlueprintBeltTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("blueprint belt length accepts adjacent scaled cells", AdjacentCells);
            run("blueprint belt length retains the base-grid range", LongSpan);
            run("blueprint belt length retains the physical lift range", VerticalSeparation);
            run("blueprint belt length leaves vanilla and smaller grids unchanged", UnchangedGrid);
        }

        private static void AdjacentCells()
        {
            Check(WithinNativeLimit(2.523f, 0.03f, 2f), "2× neighboring belt cells");
            Check(WithinNativeLimit(6.307f, 0.04f, 5f), "5× neighboring belt cells");
            Check(WithinNativeLimit(6.056f, 0.04f, 5f), "5× neighboring high latitude belt cells");
        }

        private static void LongSpan()
        {
            Check(!WithinNativeLimit(2 * 2.523f, 0f, 2f), "2× overlong two-cell straight link");
            Check(!WithinNativeLimit(2 * 6.307f, 0f, 5f), "5× overlong two-cell straight link");
        }

        private static void VerticalSeparation()
        {
            Check(WithinNativeLimit(6.307f, 1.3333333f, 5f), "one native belt layer stays in range");
            Check(!WithinNativeLimit(0f, 2.6666667f, 5f), "excessive radial jump still exceeds the vanilla range");
        }

        private static void UnchangedGrid()
        {
            Check(ScaledBlueprintBeltPatches.SquaredInBaseGridUnits(6.25f, 1f, 1f) == 6.25f, "1× squared world distance unchanged");
            Check(ScaledBlueprintBeltPatches.SquaredInBaseGridUnits(6.25f, 1f, 0.8f) == 6.25f, "sub-1× squared world distance unchanged");
        }

        private static bool WithinNativeLimit(float angularDistance, float radialDifference, float scale) =>
            ScaledBlueprintBeltPatches.SquaredInBaseGridUnits(
                angularDistance * angularDistance + radialDifference * radialDifference, radialDifference, scale) <= 5.3f;

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
    }
}
