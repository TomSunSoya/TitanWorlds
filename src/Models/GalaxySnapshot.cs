using System;

namespace TitanWorlds.Models
{
    /// <summary>
    /// Diagnostic value objects. They are independent of Unity and of the mutable
    /// live game objects; the adapter captures one generation result and validation
    /// never changes it.
    /// </summary>
    public sealed class GalaxySnapshot
    {
        public int SchemaVersion = 1;
        public GenerationInput Input;
        public int StarCount;
        public int BirthStarId;
        public int BirthPlanetId;
        public StarSnapshot[] Stars;
        public bool VirtualAnchor;
        internal MasterDesign Master;
        internal CentralMultiStarContract Central;
        internal GalacticCentralContract Galactic;
        internal bool Expanded;
        internal bool UsesNaturalLayout;
        internal StarContract[] AstrophysicalSystems;
        internal string MasterStartBlockReason;
    }

    /// <summary>
    /// The generation inputs that are observable from the vanilla GameDesc. P1 does
    /// not invent extra parameters; the fields below are exactly the descriptor data
    /// that reaches UniverseGen.CreateGalaxy and the saved theme set.
    /// </summary>
    public sealed class GenerationInput
    {
        public int AlgorithmVersion;
        public int Seed;
        public int RequestedStarCount;
        public double ResourceMultiplier;
        public int[] RequestedThemeIds; // null when the vanilla generation falls back to the current LDB theme order
        public int[] EffectiveThemeIds; // the current LDB theme order used by the vanilla fallback
        public string CreationVersion;
        public int StarNameLcid;
        public int PlayerProto;
        public bool IsPeaceMode;
        public bool IsSandboxMode;
        public CombatSnapshot Combat;
    }

    public sealed class CombatSnapshot
    {
        public double Aggressiveness;
        public double InitialLevel;
        public double InitialGrowth;
        public double InitialColonize;
        public double MaxDensity;
        public double GrowthSpeedFactor;
        public double PowerThreatFactor;
        public double BattleThreatFactor;
        public double BattleExpFactor;
    }

    public sealed class StarSnapshot
    {
        public int Id, Index, Seed;
        internal string DisplayName;
        public bool GalaxyBackReferenceValid;
        public string Type, SpectralType;
        public double X, Y, Z;
        public double Mass, Lifetime, Age, Temperature, Luminosity, Radius;
        public double HabitableRadius, LightBalanceRadius, DysonRadius, OrbitScaler, ResourceCoefficient, SafetyFactor;
        public int InitialHiveCount, MaxHiveCount;
        public int PlanetCount;
        public int AstroId;
        public bool AstroPresent;
        public int AstroRecordId;
        public string AstroType;
        public int AstroParentId;
        public double AstroRadius;
        public bool GraphNodePresent;
        public int GraphNodeIndex;
        public double GraphNodeX, GraphNodeY, GraphNodeZ;
        public PlanetSnapshot[] Planets;
    }

    public sealed class PlanetSnapshot
    {
        public int Id, Index, Seed, InfoSeed, HostStarId, ParentPlanetId, Number, OrbitAround, OrbitIndex;
        public string Type, Singularity;
        public int Theme, AlgorithmId, Style, Precision, Segment;
        public bool ThemeResolvable;
        public double Radius, Scale, RealRadius, SunDistance;
        public double OrbitRadius, OrbitInclination, OrbitLongitude, OrbitalPeriod, OrbitPhase;
        public double Obliquity, RotationPeriod, RotationPhase;
        public double ModX, ModY, WindStrength, Luminosity, WaterHeight, GasTotalHeat;
        public int WaterItemId;
        public int[] GasItems;
        public double[] GasSpeeds, GasHeatValues;

        // Structural facts observed on the real game objects, not inferred from the
        // numbers above. The validator must not rely on DTO integers alone.
        public bool HostStarBackReferenceValid;
        public bool GalaxyBackReferenceValid;
        public bool ParentPlanetReferenceNull;
        public bool ParentPlanetBackReferenceValid;
        public bool AstroPresent;
        public int AstroRecordId;
        public string AstroType;
        public int AstroParentId;
        public double AstroRadius;
    }
}
