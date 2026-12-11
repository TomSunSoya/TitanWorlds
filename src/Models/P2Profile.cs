using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>
    /// P2 generation profile: a versioned preset selected explicitly before a new game.
    /// It never contains a seed, star count, flags or theme set; those come from the
    /// game descriptor. The profile is validated before generation and frozen into the
    /// save contract, so changing the profile later cannot change an existing world.
    /// </summary>
    public sealed class P2Profile
    {
        public const int SchemaVersion = 1;
        public const int MultiplierSchemaVersion = 2;
        public const int AstrophysicalSchemaVersion = 3;
        public const int NaturalSchemaVersion = 4;
        public const string SchemaName = "titanworlds-p2-profile";
        public const int LayoutVersion = 1;
        public const string GeneratorVersion = "titanworlds-gen-4";
        public const string SurfaceGeneratorVersion = "titanworlds-gen-5";
        public const string MasterVariedSurfaceGeneratorVersion = "titanworlds-master-varied-surface-1";
        public const string AstrophysicalGeneratorVersion = "titanworlds-astro-1";
        public const string NaturalGeneratorVersion = "titanworlds-layout-1";
        public const string NaturalAstrophysicalGeneratorVersion = "titanworlds-layout-1-astro";
        public const string RandomSizeGeneratorVersion = "titanworlds-layout-2";
        public const string RandomSizeAstrophysicalGeneratorVersion = "titanworlds-layout-2-astro";
        public const string OrderedSizeGeneratorVersion = "titanworlds-layout-3";
        public const string OrderedSizeAstrophysicalGeneratorVersion = "titanworlds-layout-3-astro";
        public const string BirthSizeGeneratorVersion = "titanworlds-layout-4";
        public const string BirthSizeAstrophysicalGeneratorVersion = "titanworlds-layout-4-astro";
        public const string ScaledGeneratorVersion = "titanworlds-gen-3";
        public const string LegacyGeneratorVersion = "titanworlds-gen-1";

        public string Name = "default";
        public int BodiesPerSystem = 14;
        public int GasGiantsPerSystem = 1;
        public int GasGiantScale = 10;      // effective gas radius = 80 * scale (vanilla 800)
        public int MoonsPerSystem = 5;
        public int MaxMoonsPerParent = 3;
        public int TerrestrialRadius = 200; // 200/260/320/400; 510 is rejected on purpose
        public int MoonRadius = 100;
        public int BirthPlanetRadius = 200; // fixed-radius profiles keep the vanilla birth radius
        public string GeneratorVersionStamp = ScaledGeneratorVersion;
        public int TerrestrialSizeSteps = 2;
        public int GiantSizeSteps = 2;
        public PlanetaryLayout PlanetaryLayout;
        public bool UsesSizeMultipliers => IsMultiplierGenerator(GeneratorVersionStamp);
        internal bool UsesNaturalLayout => IsNaturalGenerator(GeneratorVersionStamp);
        internal bool UsesAstrophysicalRules => IsAstrophysicalGenerator(GeneratorVersionStamp);
        internal bool UsesVariedSurface => GeneratorVersionStamp == AstrophysicalGeneratorVersion ||
            GeneratorVersionStamp == MasterVariedSurfaceGeneratorVersion;
        internal bool DefersInnerMoons => UsesVariedSurface || UsesNaturalLayout;

        public const int MinimumBodies = 10;
        public const int MaximumBodies = 18;
        public const int MinimumGasGiants = 1;
        public const int MaximumGasGiants = 2;
        public const int MinimumGasScale = 9;
        public const int MaximumGasScale = 11;
        public const int MaximumMoonsPerParent = 3;
        public const int MaximumPrimaries = 9;

        public static readonly int[] SupportedTerrestrialRadii = { 200, 260, 320, 400 };

        public P2Profile Clone()
        {
            var copy = (P2Profile)MemberwiseClone();
            copy.PlanetaryLayout = PlanetaryLayout?.Clone();
            return copy;
        }

        public static P2Profile CreateDefault() { return new P2Profile(); }

        public static P2Profile CreateNewGeneration() => CreateNewGeneration(null);

        internal static P2Profile CreateNewGeneration(PlanetaryLayout planetaryLayout) => new P2Profile
        {
            GeneratorVersionStamp = GeneratorVersion, MoonRadius = SizeChoices.RockyBaselineRadius,
            PlanetaryLayout = planetaryLayout
        };

        public static bool IsKnownGeneratorVersion(string value)
        {
            return IsMultiplierGenerator(value) || value == ScaledGeneratorVersion || value == LegacyGeneratorVersion;
        }

        internal static bool IsMultiplierGenerator(string value) =>
            value == GeneratorVersion || value == SurfaceGeneratorVersion || value == MasterVariedSurfaceGeneratorVersion ||
            value == AstrophysicalGeneratorVersion || IsNaturalGenerator(value);

        internal static bool IsNaturalGenerator(string value) =>
            value == NaturalGeneratorVersion || value == NaturalAstrophysicalGeneratorVersion || IsRandomSizeGenerator(value);

        internal static bool IsRandomSizeGenerator(string value) =>
            value == RandomSizeGeneratorVersion || value == RandomSizeAstrophysicalGeneratorVersion || IsOrderedSizeGenerator(value);

        internal static bool IsOrderedSizeGenerator(string value) =>
            value == OrderedSizeGeneratorVersion || value == OrderedSizeAstrophysicalGeneratorVersion || IsBirthSizeGenerator(value);

        internal static bool IsBirthSizeGenerator(string value) =>
            value == BirthSizeGeneratorVersion || value == BirthSizeAstrophysicalGeneratorVersion;

        internal static bool IsAstrophysicalGenerator(string value) =>
            value == AstrophysicalGeneratorVersion || value == NaturalAstrophysicalGeneratorVersion ||
            value == RandomSizeAstrophysicalGeneratorVersion || value == OrderedSizeAstrophysicalGeneratorVersion ||
            value == BirthSizeAstrophysicalGeneratorVersion;

        public bool IsSupportedTerrestrialRadius() { return Contains(SupportedTerrestrialRadii, TerrestrialRadius); }

        public int PrimaryPlanetCount { get { return BodiesPerSystem - MoonsPerSystem; } }

        /// <summary>Strict validation with data-path style reasons.</summary>
        public static void Validate(P2Profile p)
        {
            Require(p != null, "profile", "generation profile is missing.");
            Require(!string.IsNullOrEmpty(p.Name), "profile.name", "profile name is missing.");
            Require(SafeName(p.Name), "profile.name", "profile name must be [A-Za-z0-9_.-] and at most 64 characters.");
            Require(p.PlanetaryLayout != null || !p.UsesNaturalLayout, "profile.planetaryLayout",
                "the planetary layout is missing.");
            if (p.PlanetaryLayout != null)
            {
                Require(p.UsesNaturalLayout || p.GeneratorVersionStamp == GeneratorVersion, "profile.generatorVersion",
                    "the planetary layout requires the matching generator.");
                Require(!p.UsesNaturalLayout || p.GeneratorVersionStamp == p.PlanetaryLayout.GeneratorVersion(p.UsesAstrophysicalRules),
                    "profile.planetaryLayout.version", "The frozen layout and generator must use the same size rules.");
                p.PlanetaryLayout.Validate(birth: false);
                return;
            }
            Require(p.BodiesPerSystem >= MinimumBodies && p.BodiesPerSystem <= MaximumBodies,
                "profile.bodiesPerSystem", "total bodies per system must be 10..18.");
            Require(p.GasGiantsPerSystem >= MinimumGasGiants && p.GasGiantsPerSystem <= MaximumGasGiants,
                "profile.gasGiantsPerSystem", "the supported gas-giant count is 1 or 2 per system.");
            if (p.UsesSizeMultipliers)
            {
                Require(p.TerrestrialSizeSteps >= SizeChoices.MinimumHalfSteps && p.TerrestrialSizeSteps <= SizeChoices.MaximumHalfSteps,
                    "profile.terrestrialSizeSteps", "choose a rocky-primary multiplier from 1× to 5× in half steps.");
                Require(p.GiantSizeSteps >= SizeChoices.MinimumHalfSteps && p.GiantSizeSteps <= SizeChoices.MaximumHalfSteps,
                    "profile.giantSizeSteps", "choose a gas/ice giant multiplier from 1× to 5× in half steps.");
            }
            else
                Require(p.GasGiantScale >= MinimumGasScale && p.GasGiantScale <= MaximumGasScale,
                    "profile.gasGiantScale", "supported gas-giant scales are 9, 10 (vanilla 800) and 11.");
            Require(p.MoonsPerSystem > 0, "profile.moonsPerSystem", "at least one moon is required (the birth moon).");
            Require(p.MaxMoonsPerParent > 0 && p.MaxMoonsPerParent <= MaximumMoonsPerParent,
                "profile.maxMoonsPerParent", "supported moons per parent are 1..3.");
            if (!p.UsesSizeMultipliers)
            {
                Require(p.IsSupportedTerrestrialRadius(), "profile.terrestrialRadius",
                    "legacy terrestrial radii are 200, 260, 320 and 400; 510 is disabled.");
                Require(p.MoonRadius == 100, "profile.moonRadius", "legacy generation requires radius-100 moons.");
            }
            Require(p.BirthPlanetRadius == 200, "profile.birthPlanetRadius",
                "This generator requires the vanilla birth radius of 200.");
            int primaries = p.PrimaryPlanetCount;
            Require(primaries >= p.GasGiantsPerSystem + 1, "profile.bodies",
                "total bodies must leave at least one terrestrial planet besides the configured gas giants.");
            Require(primaries <= MaximumPrimaries, "profile.primaries",
                "primary-planet count exceeds the audited nine main-orbit slots.");
            int parents = primaries;
            Require(p.MoonsPerSystem <= parents * p.MaxMoonsPerParent, "profile.moons",
                "moon count exceeds the configured per-parent capacity.");
        }

        private static bool SafeName(string value)
        {
            if (value.Length == 0 || value.Length > 64) return false;
            foreach (char c in value)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                          (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
                if (!ok) return false;
            }
            return true;
        }

        private static bool Contains(int[] values, int value)
        {
            foreach (int item in values) if (item == value) return true;
            return false;
        }

        internal static void Require(bool condition, string path, string reason)
        {
            if (!condition) throw new TitanWorldsGenerationException("Profile", path, reason);
        }

        public JsonValue ToJson()
        {
            var obj = JsonValue.Object(null);
            obj.Add("schema", JsonValue.String(SchemaName));
            obj.Add("schemaVersion", JsonValue.Number(PlanetaryLayout != null ? NaturalSchemaVersion :
                UsesAstrophysicalRules ? AstrophysicalSchemaVersion :
                UsesSizeMultipliers ? MultiplierSchemaVersion : SchemaVersion));
            obj.Add("layoutVersion", JsonValue.Number(LayoutVersion));
            obj.Add("generatorVersion", JsonValue.String(GeneratorVersionStamp));
            if (GeneratorVersionStamp == AstrophysicalGeneratorVersion) obj.Add("astrophysicalRules", JsonValue.Bool(true));
            obj.Add("name", JsonValue.String(Name));
            if (PlanetaryLayout != null)
            {
                obj.Add("planetaryLayout", PlanetaryLayout.ToJson());
                return obj;
            }
            obj.Add("bodiesPerSystem", JsonValue.Number(BodiesPerSystem));
            obj.Add("gasGiantsPerSystem", JsonValue.Number(GasGiantsPerSystem));
            if (!UsesSizeMultipliers) obj.Add("gasGiantScale", JsonValue.Number(GasGiantScale));
            obj.Add("moonsPerSystem", JsonValue.Number(MoonsPerSystem));
            obj.Add("maxMoonsPerParent", JsonValue.Number(MaxMoonsPerParent));
            if (UsesSizeMultipliers)
            {
                obj.Add("terrestrialSizeSteps", JsonValue.Number(TerrestrialSizeSteps));
                obj.Add("giantSizeSteps", JsonValue.Number(GiantSizeSteps));
            }
            else
            {
                obj.Add("terrestrialRadius", JsonValue.Number(TerrestrialRadius));
                obj.Add("moonRadius", JsonValue.Number(MoonRadius));
                obj.Add("birthPlanetRadius", JsonValue.Number(BirthPlanetRadius));
            }
            return obj;
        }

        internal static readonly HashSet<string> LegacyJsonFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "schema", "schemaVersion", "layoutVersion", "generatorVersion", "name", "bodiesPerSystem",
            "gasGiantsPerSystem", "gasGiantScale", "moonsPerSystem", "maxMoonsPerParent",
            "terrestrialRadius", "moonRadius", "birthPlanetRadius"
        };

        internal static readonly HashSet<string> MultiplierJsonFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "schema", "schemaVersion", "layoutVersion", "generatorVersion", "name", "bodiesPerSystem",
            "gasGiantsPerSystem", "moonsPerSystem", "maxMoonsPerParent", "terrestrialSizeSteps", "giantSizeSteps"
        };
        private static readonly HashSet<string> AstrophysicalJsonFields = new HashSet<string>(MultiplierJsonFields, StringComparer.Ordinal)
        {
            "astrophysicalRules"
        };
        internal static readonly HashSet<string> NaturalJsonFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "schema", "schemaVersion", "layoutVersion", "generatorVersion", "name", "planetaryLayout"
        };

        public static P2Profile FromJson(JsonValue value)
        {
            string schema = value.Get("schema").AsString();
            if (schema != SchemaName) throw new TitanWorldsGenerationException("Profile", "profile.schema",
                "unsupported profile schema '" + schema + "'.");
            int schemaVersion = value.Get("schemaVersion").AsInt();
            if (schemaVersion != SchemaVersion && schemaVersion != MultiplierSchemaVersion &&
                schemaVersion != AstrophysicalSchemaVersion && schemaVersion != NaturalSchemaVersion)
                throw new TitanWorldsGenerationException("Profile", "profile.schemaVersion",
                "unsupported profile schema version " + schemaVersion + ".");
            int layoutVersion = value.Get("layoutVersion").AsInt();
            if (layoutVersion != LayoutVersion) throw new TitanWorldsGenerationException("Profile", "profile.layoutVersion",
                "unsupported profile layout version " + layoutVersion + ".");
            string generator = value.Get("generatorVersion").AsString();
            if (!IsKnownGeneratorVersion(generator)) throw new TitanWorldsGenerationException("Profile", "profile.generatorVersion",
                "unsupported profile generator version '" + generator + "'.");
            bool astrophysical = generator == AstrophysicalGeneratorVersion;
            bool natural = schemaVersion == NaturalSchemaVersion;
            if (IsMultiplierGenerator(generator) != (schemaVersion != SchemaVersion) ||
                astrophysical != (schemaVersion == AstrophysicalSchemaVersion) ||
                IsNaturalGenerator(generator) && !natural || natural && !IsNaturalGenerator(generator) && generator != GeneratorVersion)
                throw new TitanWorldsGenerationException("Profile", "profile.schemaVersion", "the size semantics require their matching profile schema.");
            if (astrophysical && !value.Get("astrophysicalRules").AsBool())
                throw new TitanWorldsGenerationException("Profile", "profile.astrophysicalRules", "the frozen generator requires astrophysical rules.");
            var p = new P2Profile();
            p.GeneratorVersionStamp = generator;
            p.Name = value.Get("name").AsString();
            if (natural)
            {
                foreach (var member in value.Members)
                    Require(NaturalJsonFields.Contains(member.Key), "profile." + member.Key, "unknown profile field.");
                p.PlanetaryLayout = PlanetaryLayout.FromJson(value.Get("planetaryLayout"));
                Validate(p);
                return p;
            }
            p.BodiesPerSystem = value.Get("bodiesPerSystem").AsInt();
            p.GasGiantsPerSystem = value.Get("gasGiantsPerSystem").AsInt();
            if (!p.UsesSizeMultipliers) p.GasGiantScale = value.Get("gasGiantScale").AsInt();
            p.MoonsPerSystem = value.Get("moonsPerSystem").AsInt();
            p.MaxMoonsPerParent = value.Get("maxMoonsPerParent").AsInt();
            if (p.UsesSizeMultipliers)
            {
                p.TerrestrialSizeSteps = value.Get("terrestrialSizeSteps").AsInt();
                p.GiantSizeSteps = value.Get("giantSizeSteps").AsInt();
                p.MoonRadius = SizeChoices.RockyBaselineRadius;
            }
            else
            {
                p.TerrestrialRadius = value.Get("terrestrialRadius").AsInt();
                p.MoonRadius = value.Get("moonRadius").AsInt();
                p.BirthPlanetRadius = value.Get("birthPlanetRadius").AsInt();
            }
            HashSet<string> allowed = astrophysical ? AstrophysicalJsonFields :
                p.UsesSizeMultipliers ? MultiplierJsonFields : LegacyJsonFields;
            foreach (var member in value.Members)
                if (!allowed.Contains(member.Key)) throw new TitanWorldsGenerationException("Profile", "profile." + member.Key, "unknown profile field.");
            Validate(p);
            return p;
        }
    }
}




