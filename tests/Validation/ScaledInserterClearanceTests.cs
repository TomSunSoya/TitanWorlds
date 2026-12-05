using System;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledInserterClearanceTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("scaled mixed sorter retains physical clearance at the tested endpoint", MixedEndpoint);
            run("native and homogeneous sorter minimum tests stay unchanged", NativeAndHomogeneous);
            run("an actually crowded mixed port remains below the minimum", CrowdedPort);
        }

        private static void MixedEndpoint()
        {
            const float mixedMinimum = 0.88f;
            // Prior Player evidence: a 5.292 m end-to-end arm was refused on
            // the 6.307 m pitch. This gives 0.839 angular cells on flat terrain.
            const float angularCells = 5.292f / 6.307f;
            float nativeSquared = angularCells * angularCells;
            if (nativeSquared >= mixedMinimum * mixedMinimum || ScaledInserterClearancePatches.MixedClearanceSquared(
                    nativeSquared, angularCells, mixedMinimum, 5f) <= mixedMinimum * mixedMinimum)
                throw new InvalidOperationException("The native angular minimum should only pass after physical normalization.");
        }

        private static void NativeAndHomogeneous()
        {
            const float nativeSquared = 0.72f;
            if (ScaledInserterClearancePatches.MixedClearanceSquared(nativeSquared, 0.8f, 0.88f, 1f) != nativeSquared ||
                ScaledInserterClearancePatches.MixedClearanceSquared(nativeSquared, 0.8f, 0.8f, 5f) != nativeSquared ||
                ScaledInserterClearancePatches.MixedClearanceSquared(nativeSquared, 0.8f, 1.451f, 5f) != nativeSquared)
                throw new InvalidOperationException("Vanilla and homogeneous sorter minima must keep their original inputs.");
        }

        private static void CrowdedPort()
        {
            const float angularCells = 0.1f;
            const float nativeSquared = angularCells * angularCells;
            if (ScaledInserterClearancePatches.MixedClearanceSquared(nativeSquared, angularCells, 0.88f, 5f) >= 0.88f * 0.88f)
                throw new InvalidOperationException("A tiny physical separation must still be rejected.");
        }
    }
}
