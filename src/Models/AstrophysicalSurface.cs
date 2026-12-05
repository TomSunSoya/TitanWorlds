namespace TitanWorlds.Models
{
    /// <summary>Effective per-body parameters fixed at creation and restored from the save sidecar.</summary>
    internal sealed class AstrophysicalSurface
    {
        internal AstrophysicalSurface(float windStrength, float geothermalFactor, float terrainFrequency,
            float terrainLandRelief, float terrainSeabedRelief)
        {
            WindStrength = windStrength;
            GeothermalFactor = geothermalFactor;
            TerrainFrequency = terrainFrequency;
            TerrainLandRelief = terrainLandRelief;
            TerrainSeabedRelief = terrainSeabedRelief;
        }

        internal readonly float WindStrength;
        internal readonly float GeothermalFactor;
        internal readonly float TerrainFrequency;
        internal readonly float TerrainLandRelief;
        internal readonly float TerrainSeabedRelief;

        internal bool IsValid(bool enlargedRock) => WindStrength >= 0f && WindStrength < float.PositiveInfinity &&
            (enlargedRock
                ? GeothermalFactor > 1f && GeothermalFactor <= 2f && TerrainFrequency > 1f && TerrainFrequency < 2f &&
                    TerrainLandRelief > 0f && TerrainLandRelief < 1f && TerrainSeabedRelief > 0f && TerrainSeabedRelief < 1f
                : GeothermalFactor == 1f && TerrainFrequency == 1f && TerrainLandRelief == 1f && TerrainSeabedRelief == 1f);
    }
}
