using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Size adaptation for expanded bodies. The parameters are deliberately kept
    /// distinct:
    ///   * radius                physical base radius used by terrain data and grids
    ///   * scale                 PlanetData.scale; realRadius = radius * scale
    ///   * precision / segment   raw sampling and mesh subdivision (never inferred
    ///                           from radius; each supported combination is explicit)
    /// 200 keeps the exact vanilla terrain triple. Expanded terrestrial planets
    /// grow through scale while retaining radius-200 / precision-200 / segment-5
    /// raw sampling. The versioned construction lattice is derived separately
    /// by RockyBuildGridPatches. Legacy saves keep their original size and grid.
    /// </summary>
    internal static class SizePatches
    {
        internal static void ApplyExpandedPlanetSize(PlanetData planet, BodyContract body, bool useSizeMultipliers,
            bool preserveGenOneTerrain = false)
        {
            if (body.Gas)
            {
                planet.type = EPlanetType.Gas;
                planet.radius = 80f;
                planet.scale = useSizeMultipliers ? (float)(body.ActualRadius / planet.radius) : body.GasScale;
                planet.precision = 64;
                planet.segment = 2;
            }
            else if (preserveGenOneTerrain)
            {
                // gen-1 saved reform nibbles in the original raw sample lattice.
                planet.radius = body.Radius;
                planet.scale = 1f;
                planet.precision = body.Radius;
                planet.segment = 5;
            }
            else
            {
                // Preserve unsigned raw heights and mesh subdivision as the
                // effective physical radius grows. This does not select the
                // independent building and platform lattice.
                planet.radius = 200f;
                planet.scale = (float)((useSizeMultipliers ? body.ActualRadius : body.Radius) / planet.radius);
                planet.precision = 200;
                planet.segment = 5;
            }
            AstroData[] astros = planet.star?.galaxy?.astrosData;
            if (astros != null && planet.id >= 0 && planet.id < astros.Length)
            {
                astros[planet.id].uRadius = planet.realRadius;
            }
        }

        /// <summary>
        /// Foundation plane values are absolute centimetres in the vanilla signed
        /// short. For true large radii (precision 400) the value cannot fit a short,
        /// so consumers are redirected to this wide helper that returns the same
        /// absolute centimetres as a float (derived from raw precision so vanilla
        /// precision 200 produces the identical 20020).
        /// </summary>
        internal static float FoundationPlaneCm(PlanetRawData data, int index)
        {
            if (data == null || data.modData == null) return 0f;
            return data.precision * 100f + 20f + ModPlaneLevel(data.modData, index) * 133f;
        }

        internal static short ExpandedModPlane(PlanetRawData data, int index)
        {
            if (data == null) return 0;
            int baseHeight = data.precision * 100 + 20;
            if (baseHeight > short.MaxValue) return short.MaxValue;
            return (short)(baseHeight + ModPlaneLevel(data.modData, index) * 133);
        }

        private static int ModPlaneLevel(byte[] modData, int index) =>
            (modData[index >> 1] >> (((index & 1) << 2) + 2)) & 3;
    }
}
