using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Configuration
{
    public enum UserProfileFormatError
    {
        Empty,
        TooLarge,
        MalformedJson,
        WrongSchema,
        UnsupportedVersion,
        InvalidField,
        UnknownField,
        WideMasterRetired
    }

    public sealed class UserProfileFormatException : FormatException
    {
        internal UserProfileFormatException(UserProfileFormatError error, string message, string field = null,
            Exception inner = null) : base(message, inner)
        {
            Error = error;
            Field = field;
        }

        public UserProfileFormatError Error { get; }
        public string Field { get; }
    }

    /// <summary>Portable new-game settings. The local filename is the display name.</summary>
    public static class UserProfileJson
    {
        public const string Schema = "titanworlds-user-profile";
        public const int SchemaVersion = 1;
        public const int MasterSchemaVersion = 2;
        public const int MultiplierSchemaVersion = 3;
        public const int MultiplierMasterSchemaVersion = 4;
        public const int BarycentricMasterSchemaVersion = 5;
        public const int CentralMasterSchemaVersion = 6;
        public const int GalacticMasterSchemaVersion = 7;
        public const int VariedSurfaceMasterSchemaVersion = 8;
        public const int AstrophysicalSchemaVersion = 9;
        public const int NaturalLayoutSchemaVersion = 10;
        public const int RandomSizeSchemaVersion = 11;
        public const int OrderedSizeSchemaVersion = 12;
        public const int BirthSizeSchemaVersion = 13;
        public const int MaximumLength = 16 * 1024;
        internal const int DesignerVersion = 14;

        /// <summary>The longest single host edit the designer validation admits.</summary>
        internal static readonly int MaximumHostLength = HostEdit.Widest(NewGameSettings.CeilingStarCount).ToJson().ToJson().Length;

        /// <summary>The longest designer profile for this many systems: profile overhead plus a widest host (and comma) each.</summary>
        internal static int DesignLengthFor(int hosts) =>
            MaximumLength + Math.Clamp(hosts, 0, NewGameSettings.CeilingStarCount) * (MaximumHostLength + 1);

        private static readonly HashSet<string> Fields = new HashSet<string>(StringComparer.Ordinal)
        {
            "schema", "schemaVersion", "mode", "expanded", "seed", "starCount", "layout"
        };
        private static readonly HashSet<string> MasterFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "schema", "schemaVersion", "mode", "expanded", "seed", "starCount", "layout", "master"
        };
        private static readonly HashSet<string> AstrophysicalFields = new HashSet<string>(MasterFields, StringComparer.Ordinal)
        {
            "astrophysicalRules", "variedSurface"
        };

        private static readonly HashSet<string> DesignerFields = new HashSet<string>(AstrophysicalFields, StringComparer.Ordinal) { "designer" };

        public static string Serialize(NewGameSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (settings.Mode == GenerationMode.Master && settings.Master?.Stars?.Length > 1 && !settings.Master.IsCentral)
                throw WideMasterRetired();
            settings.Validate();
            if (settings.VirtualAnchor)
                throw new TitanWorldsGenerationException("Profile", "virtualAnchor",
                    "The experimental virtual-anchor choice is selected for one new world. Turn it off before saving or exporting a user profile.");
            bool isMaster = settings.Mode == GenerationMode.Master;
            var doc = JsonValue.Object(null)
                .Add("schema", JsonValue.String(Schema))
                .Add("schemaVersion", JsonValue.Number(ComputeSchemaVersion(settings, isMaster)))
                .Add("mode", JsonValue.String(isMaster ? "master" : settings.Mode == GenerationMode.Simple ? "simple" : "expert"))
                .Add("expanded", JsonValue.Bool(settings.Expanded))
                .Add("seed", JsonValue.Number(settings.Seed))
                .Add("starCount", JsonValue.Number(settings.StarCount))
                .Add("layout", settings.Layout.ToJson());
            if (isMaster) doc.Add("master", MasterDesignJson.ToJson(settings.Master));
            if (settings.AstrophysicalRules.HasValue || settings.Layout.PlanetaryLayout != null)
            {
                doc.Add("astrophysicalRules", JsonValue.Bool(settings.AstrophysicalRules == true));
                if (settings.Layout.PlanetaryLayout == null && settings.Master?.UsesVariedSurface == true && isMaster)
                    doc.Add("variedSurface", JsonValue.Bool(true));
            }
            if (settings.Edits != null) doc.Add("designer", settings.Edits.ToJson());
            string result = doc.ToJson(settings.Edits == null);
            if (result.Length > (settings.Edits == null ? MaximumLength : DesignLengthFor(settings.StarCount)))
                throw new UserProfileFormatException(UserProfileFormatError.TooLarge, "The configuration is too large to import.");
            return result;
        }

        private static int PlanetarySchemaVersion(PlanetaryLayout layout) => layout.UsesBirthSize ? BirthSizeSchemaVersion :
            layout.OrderParentSizes ? OrderedSizeSchemaVersion : layout.RandomizeAllSizes ? RandomSizeSchemaVersion : NaturalLayoutSchemaVersion;

        private static bool IsNaturalSchemaVersion(double version) => version == NaturalLayoutSchemaVersion ||
            version == DesignerVersion || version == RandomSizeSchemaVersion || version == OrderedSizeSchemaVersion || version == BirthSizeSchemaVersion;

        private static int ComputeSchemaVersion(NewGameSettings settings, bool isMaster)
        {
            if (settings.Edits != null) return DesignerVersion;
            if (settings.Layout.PlanetaryLayout != null)
                return PlanetarySchemaVersion(settings.Layout.PlanetaryLayout);
            if (settings.AstrophysicalRules.HasValue) return AstrophysicalSchemaVersion;
            if (isMaster)
            {
                if (settings.Master.UsesVariedSurface) return VariedSurfaceMasterSchemaVersion;
                if (settings.Master.UsesGalaxyMultiplicity) return GalacticMasterSchemaVersion;
                if (settings.Master.IsCentral) return CentralMasterSchemaVersion;
                return settings.Layout.UsesSizeMultipliers ? MultiplierMasterSchemaVersion : MasterSchemaVersion;
            }
            return settings.Layout.UsesSizeMultipliers ? MultiplierSchemaVersion : SchemaVersion;
        }

        public static NewGameSettings Parse(string json) => ParseCore(json, false, out _);

        internal static NewGameSettings ParseLobby(string json, out string capacityError) =>
            ParseCore(json, true, out capacityError);

        private const int ParseDepth = 9;

        // DesignerFields is the union of all supported profile root fields. Apply the same
        // ceiling on the shallow admission pass, full parse and legacy depth check.
        private static UserProfileFormatException ParseError(FormatException error) =>
            error is JsonValue.RootMemberLimitException
                ? new UserProfileFormatException(UserProfileFormatError.TooLarge,
                    "The configuration contains too many fields.", inner: error)
                : new UserProfileFormatException(UserProfileFormatError.MalformedJson,
                    "The configuration JSON could not be read. Copy the complete JSON export and try again.", inner: error);

        // The only place that admits a document over MaximumLength: a designer profile within its hosts' bound.
        private static void AdmitLong(string json)
        {
            JsonValue root;
            try { root = JsonValue.ParseShallow(json, ParseDepth, DesignerFields.Count); }
            catch (FormatException error) { throw ParseError(error); }
            bool admitted = root.Type == JsonValue.Kind.Object &&
                root.TryGet("schema", out JsonValue schema) && schema.Type == JsonValue.Kind.String && schema.StringValue == Schema &&
                root.TryGet("schemaVersion", out JsonValue version) && version.Type == JsonValue.Kind.Number &&
                version.NumberValue == DesignerVersion &&
                root.TryGet("designer", out JsonValue designer) && designer.Type == JsonValue.Kind.Object;
            if (admitted)
            {
                int hosts = 0;
                if (root.TryGet("starCount", out JsonValue count))
                {
                    try { hosts = count.AsInt(); }
                    catch (FormatException) { } // not an integer: no hosts
                }
                admitted = json.Length <= DesignLengthFor(hosts);
            }
            if (!admitted) throw new UserProfileFormatException(UserProfileFormatError.TooLarge, "The configuration is too large.");
        }

        private static NewGameSettings ParseCore(string json, bool lobby, out string capacityError)
        {
            capacityError = null;
            // Absolute bound before any tree is built.
            if (json != null && (json.Length > DesignLengthFor(NewGameSettings.CeilingStarCount) ||
                json.Length > MaximumLength && string.IsNullOrWhiteSpace(json)))
                throw new UserProfileFormatException(UserProfileFormatError.TooLarge,
                    "The configuration is too large. Copy a JSON export from Titan Worlds.");
            if (!string.IsNullOrEmpty(json) && json[0] == '\uFEFF') json = json.Substring(1);
            if (string.IsNullOrWhiteSpace(json))
                throw new UserProfileFormatException(UserProfileFormatError.Empty,
                    "No configuration JSON was found. Copy a JSON export from Titan Worlds.");

            if (json.Length > MaximumLength) AdmitLong(json);
            JsonValue doc;
            try
            {
                doc = JsonValue.Parse(json, ParseDepth, DesignerFields.Count);
                if (doc.Type != JsonValue.Kind.Object || !doc.TryGet("schemaVersion", out JsonValue revision) ||
                    revision.Type != JsonValue.Kind.Number || !IsNaturalSchemaVersion(revision.NumberValue))
                    doc = JsonValue.Parse(json, 5, DesignerFields.Count);
            }
            catch (FormatException error)
            {
                throw ParseError(error);
            }
            if (!doc.TryGet("schema", out JsonValue schema) || schema.Type != JsonValue.Kind.String || schema.AsString() != Schema)
                throw new UserProfileFormatException(UserProfileFormatError.WrongSchema,
                    "The JSON is not a Titan Worlds user configuration. Copy a JSON export from Titan Worlds.");
            int version = Read(doc, "schemaVersion", value => value.AsInt());
            bool designer = version == DesignerVersion;
            bool natural = IsNaturalSchemaVersion(version);
            bool astrophysical = natural || version == AstrophysicalSchemaVersion;
            JsonValue design = astrophysical && doc.Has("master") ? doc.Get("master") : null;
            bool central = version == CentralMasterSchemaVersion || design?.Has("central") == true;
            bool variedSurface = version == VariedSurfaceMasterSchemaVersion ||
                !natural && astrophysical && doc.Has("variedSurface") && Read(doc, "variedSurface", value => value.AsBool());
            bool galactic = version == GalacticMasterSchemaVersion || version == VariedSurfaceMasterSchemaVersion ||
                design?.Has("galactic") == true;
            bool retiredShared = version == BarycentricMasterSchemaVersion;
            bool isMaster = design != null || galactic || central || retiredShared ||
                version == MasterSchemaVersion || version == MultiplierMasterSchemaVersion;
            bool multipliers = galactic || central || version == MultiplierSchemaVersion || version == MultiplierMasterSchemaVersion;
            if (!astrophysical && !isMaster && version != SchemaVersion && version != MultiplierSchemaVersion)
                throw UnsupportedVersion("schemaVersion");
            RequireKnownFields(doc, designer ? DesignerFields : astrophysical ? AstrophysicalFields : isMaster ? MasterFields : Fields, null);
            if (astrophysical && doc.Has("variedSurface") && (!variedSurface || !galactic))
                throw InvalidField("variedSurface");

            GenerationMode mode;
            switch (Read(doc, "mode", value => value.AsString()))
            {
                case "simple" when !isMaster: mode = GenerationMode.Simple; break;
                case "expert" when !isMaster: mode = GenerationMode.Expert; break;
                case "master" when isMaster: mode = GenerationMode.Master; break;
                case "simple":
                case "expert":
                case "master": throw UnsupportedVersion("schemaVersion");
                default: throw InvalidField("mode");
            }
            if (retiredShared) throw WideMasterRetired();

            // Use the bounded profile document. Report missing capacity before normal range validation.
            int starCount = Read(doc, "starCount", value => value.AsInt());
            if (lobby && NewGameSettings.TooManySystemsReason(starCount) is string reason)
            {
                capacityError = reason;
                return null;
            }

            var settings = new NewGameSettings
            {
                Mode = mode,
                Expanded = Read(doc, "expanded", value => value.AsBool()),
                Seed = Read(doc, "seed", value => value.AsInt()),
                StarCount = starCount,
                AstrophysicalRules = astrophysical ? Read(doc, "astrophysicalRules", value => value.AsBool()) : (bool?)null,
                Layout = Read(doc, "layout", ReadLayout)
            };
            if (natural != (settings.Layout.PlanetaryLayout != null) ||
                natural && !designer && version != PlanetarySchemaVersion(settings.Layout.PlanetaryLayout))
                throw UnsupportedVersion("layout.schemaVersion");
            if (designer) settings.Edits = Read(doc, "designer", GalaxyEdits.Read);
            if (isMaster)
            {
                settings.Master = Read(doc, "master", value => MasterDesignJson.FromJson(value, central, galactic, variedSurface));
                if (!settings.Master.IsCentral && settings.Master.Stars.Length > 1) throw WideMasterRetired();
            }
            if (!astrophysical && multipliers != settings.Layout.UsesSizeMultipliers)
                throw UnsupportedVersion("layout.generatorVersion");
            settings.Validate();
            return settings;
        }

        private static P2Profile ReadLayout(JsonValue layout)
        {
            if (layout.Type != JsonValue.Kind.Object) throw InvalidField("layout");
            RequireKnownFields(layout, layout.Get("schemaVersion").AsInt() switch
            {
                P2Profile.NaturalSchemaVersion => P2Profile.NaturalJsonFields,
                P2Profile.MultiplierSchemaVersion => P2Profile.MultiplierJsonFields,
                _ => P2Profile.LegacyJsonFields
            }, "layout");
            P2Profile profile;
            try { profile = P2Profile.FromJson(layout); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == "profile.schema" ||
                error.DataPath == "profile.schemaVersion" || error.DataPath == "profile.layoutVersion" ||
                error.DataPath == "profile.generatorVersion")
            {
                throw UnsupportedVersion("layout." + error.DataPath.Substring("profile.".Length));
            }
            if (!profile.UsesSizeMultipliers &&
                profile.GeneratorVersionStamp != P2Profile.ScaledGeneratorVersion)
                throw UnsupportedVersion("layout.generatorVersion");
            return profile;
        }

        private static T Read<T>(JsonValue obj, string field, Func<JsonValue, T> convert)
        {
            try { return convert(obj.Get(field)); }
            catch (FormatException error) when (!(error is UserProfileFormatException))
            {
                throw InvalidField(field, error);
            }
        }

        private static UserProfileFormatException UnsupportedVersion(string field)
        {
            return new UserProfileFormatException(UserProfileFormatError.UnsupportedVersion,
                "This configuration version is unsupported. Check the Titan Worlds version that exported it.", field);
        }

        private static UserProfileFormatException WideMasterRetired() => new UserProfileFormatException(
            UserProfileFormatError.WideMasterRetired,
            "Wide multi-star new-game designs are retired. Choose a central multi-star template in Master mode.", "master");

        private static UserProfileFormatException InvalidField(string field, Exception inner = null)
        {
            return new UserProfileFormatException(UserProfileFormatError.InvalidField,
                "The configuration field " + field + " is missing or invalid. Check the JSON export and try again.", field, inner);
        }

        private static void RequireKnownFields(JsonValue obj, HashSet<string> fields, string field)
        {
            foreach (var member in obj.Members)
            {
                if (!fields.Contains(member.Key))
                    throw new UserProfileFormatException(UserProfileFormatError.UnknownField,
                        "The JSON contains fields this Titan Worlds version does not recognize. Check the exporting version.", field);
            }
        }
    }
}
