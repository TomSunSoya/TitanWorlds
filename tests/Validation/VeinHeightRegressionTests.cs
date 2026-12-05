using System;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class VeinHeightRegressionTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("5x lowland ore candidates pass native algorithm 13", LandCandidate);
            run("5x submerged and high candidates still fail native algorithm 13", InvalidCandidates);
            run("vein filtering and insertion preserve native positions at 1x", VanillaCoordinates);
            run("5x accepted ore reaches the same physical surface as the player query", WorldCoordinates);
            run("Fly can transition to Walk at a raised 5x surface", RaisedTerrainLanding);
        }

        private static void LandCandidate()
        {
            // Native algorithm 13 accepts iron/copper/silicon/titanium from
            // planet.radius through planet.radius + 0.7f, inclusive.
            const float lowland = 200.25f;
            Assert(LowlandOre(lowland * GeometryCompatibilityPatches.HeightScaleForUnits(5f, true)),
                "expected viable terrain to survive the native lowland band");
            Assert(!LowlandOre(lowland * 5f), "0.6.0's global profile scale rejects the same sample");
        }

        private static void InvalidCandidates()
        {
            float nativeScale = GeometryCompatibilityPatches.HeightScaleForUnits(5f, true);
            Assert(!LowlandOre(199.9f * nativeScale), "submerged ore remains rejected");
            Assert(!LowlandOre(201f * nativeScale), "high ore remains rejected");
            // Algorithm 13 also requires oil to be at least 0.5 raw units above its base radius.
            Assert(200.25f * nativeScale < (200f + 0.5f) && 200.75f * nativeScale >= (200f + 0.5f),
                "oil thresholds remain in native units");
        }

        private static void VanillaCoordinates()
        {
            Assert(GeometryCompatibilityPatches.HeightScaleForUnits(1f, true) == 1f &&
                GeometryCompatibilityPatches.HeightScaleForUnits(1f, false) == 1f,
                "the vanilla raw and world units coincide");
        }

        private static void WorldCoordinates()
        {
            const float rawHeight = 200.25f;
            float nativeVeinHeight = rawHeight * GeometryCompatibilityPatches.HeightScaleForUnits(5f, true);
            float worldScale = GeometryCompatibilityPatches.HeightScaleForUnits(5f, false);
            float storedVeinHeight = nativeVeinHeight * worldScale;
            float playerHeight = rawHeight * worldScale;
            Assert(storedVeinHeight == 1001.25f && playerHeight == storedVeinHeight,
                "the base candidate is converted once when inserted");
        }

        private static bool LowlandOre(float height) => height >= 200f && height <= 200f + 0.7f;

        private static void RaisedTerrainLanding()
        {
            Assert(GeometryCompatibilityPatches.WalkAltitudeAboveTerrain(6f, 1000f, 1005.5f) == 0.5f,
                "a 6-unit radial clearance can be just above a valid scaled surface");
            Assert(GeometryCompatibilityPatches.WalkAltitudeAboveTerrain(9f, 1000f, 1005.5f) == 3.5f,
                "a player more than 3 units above the terrain is not ready to walk");
            Assert(GeometryCompatibilityPatches.WalkAltitudeAboveTerrain(6f, 1000f, 999f) == 6f,
                "lower terrain never delays an otherwise native walk transition");
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
