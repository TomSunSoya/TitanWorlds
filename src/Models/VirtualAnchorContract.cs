using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>A stationary, hidden native birth host; this is not a starless topology.</summary>
    public sealed class VirtualAnchorContract
    {
        public const int CustomGalaxyAlgorithm = 20260501;
        public const int NativeGalaxyAlgorithm = 20200403;
        public const string SchemaName = "titanworlds-p5-virtual-anchor-contract";
        public const int SchemaVersion = 1;
        public const string RuntimeVersion = "stationary-virtual-anchor-1";
        public const int CombatSchemaVersion = 2;
        public const string CombatRuntimeVersion = "stationary-virtual-anchor-combat-1";
        public int Version { get; private set; } = SchemaVersion;
        public string NativeHiveLayoutSha256 { get; private set; }
        public GenerationInput Input;
        public int AnchorStarId = 1;
        public int BirthPlanetId;
        public string AssemblySha256;
        public string GameVersion;
        public string NativeTopologySha256;
        public string ContractSha256;

        public static VirtualAnchorContract Create(GalaxySnapshot nativeSnapshot, string assemblySha256,
            string gameVersion, bool requirePeace = true) =>
            Create(nativeSnapshot, assemblySha256, gameVersion, requirePeace, null);

        internal static VirtualAnchorContract CreateCombat(GalaxySnapshot nativeSnapshot, string assemblySha256,
            string gameVersion, string hiveLayoutSha256)
        {
            if (!IsHash(hiveLayoutSha256)) throw Invalid("hives", "the frozen native hive slot hash is required.");
            return Create(nativeSnapshot, assemblySha256, gameVersion, true, hiveLayoutSha256);
        }

        private static VirtualAnchorContract Create(GalaxySnapshot nativeSnapshot, string assemblySha256,
            string gameVersion, bool requirePeace, string hiveLayoutSha256)
        {
            if (nativeSnapshot == null) throw Invalid("galaxy", "the native generation snapshot is missing.");
            var contract = new VirtualAnchorContract
            {
                Input = CopyInput(nativeSnapshot.Input), BirthPlanetId = nativeSnapshot.BirthPlanetId,
                AssemblySha256 = assemblySha256, GameVersion = gameVersion,
                NativeTopologySha256 = ComputeNativeTopologySha256(nativeSnapshot),
                Version = hiveLayoutSha256 == null ? SchemaVersion : CombatSchemaVersion,
                NativeHiveLayoutSha256 = hiveLayoutSha256
            };
            if (nativeSnapshot.BirthStarId != contract.AnchorStarId)
                throw Invalid("birthStarId", "the virtual anchor must retain the native birth host.");
            contract.ContractSha256 = contract.ComputeContractSha256();
            contract.Validate(requirePeace);
            return contract;
        }

        public void Validate(bool requirePeace = true)
        {
            if (Input == null || Input.AlgorithmVersion != CustomGalaxyAlgorithm)
                throw Invalid("input.algorithmVersion", "the virtual-anchor identity marker is missing.");
            if (NewGameSettings.TooManySystemsReason(Input.RequestedStarCount) is string tooMany) throw Invalid("input", tooMany);
            if (Input.Seed < 0 || Input.Seed > NewGameSettings.MaxSeed ||
                Input.RequestedStarCount < NewGameSettings.MinStarCount || Input.RequestedStarCount > NewGameSettings.MaxStarCount)
                throw Invalid("input", "the virtual-anchor seed or star count is outside the supported range.");
            if (Version == SchemaVersion)
            {
                if (requirePeace && !Input.IsPeaceMode)
                    throw Invalid("input.isPeaceMode", "the original virtual-anchor contract requires Peace mode.");
            }
            else if (Version != CombatSchemaVersion || Input.IsPeaceMode || Input.Combat == null ||
                !IsHash(NativeHiveLayoutSha256))
                throw Invalid("hives", "a combat virtual anchor requires Dark Fog, its original settings and the frozen native slots.");
            if (!(Input.ResourceMultiplier > 0) || double.IsInfinity(Input.ResourceMultiplier) ||
                Input.CreationVersion == null || Input.EffectiveThemeIds == null || Input.EffectiveThemeIds.Length == 0)
                throw Invalid("input", "the original generation settings or theme order are missing or invalid.");
            CheckThemes(Input.EffectiveThemeIds, false);
            if (Input.RequestedThemeIds != null) CheckThemes(Input.RequestedThemeIds, true);
            if (AnchorStarId != 1 || BirthPlanetId <= 100 || BirthPlanetId >= 200)
                throw Invalid("anchorStarId", "the virtual anchor must keep the native birth star and planet IDs.");
            if (!IsHash(AssemblySha256) || string.IsNullOrEmpty(GameVersion) || !IsHash(NativeTopologySha256))
                throw Invalid("identity", "the exact game identity and native topology hash are required.");
            // The strict writer also rejects every non-finite combat setting.
            SnapshotJson.WriteInputFragment(Input);
            if (!IsHash(ContractSha256) || ComputeContractSha256() != ContractSha256)
                throw Invalid("contractSha256", "the immutable virtual-anchor contract changed.");
        }

        private static void CheckThemes(int[] ids, bool requested)
        {
            if (ids.Length == 0) throw Invalid("input.themes", "the generation theme set is empty.");
            var seen = new HashSet<int>();
            foreach (int id in ids)
                if (id <= 0 || (!requested && !seen.Add(id)))
                    throw Invalid("input.themes", "the generation theme order is invalid.");
        }

        public string ComputeContractSha256() { return SnapshotJson.Hash(ToJson(false).ToJson()); }

        public JsonValue ToJson(bool includeHash = true)
        {
            var doc = JsonValue.Object(null);
            doc.Add("schema", JsonValue.String(SchemaName));
            doc.Add("schemaVersion", JsonValue.Number(Version));
            doc.Add("runtimeVersion", JsonValue.String(Version == CombatSchemaVersion ? CombatRuntimeVersion : RuntimeVersion));
            doc.Add("anchorStarId", JsonValue.Number(AnchorStarId));
            doc.Add("birthPlanetId", JsonValue.Number(BirthPlanetId));
            doc.Add("assemblySha256", JsonValue.String(AssemblySha256));
            doc.Add("gameVersion", JsonValue.String(GameVersion));
            doc.Add("nativeTopologySha256", JsonValue.String(NativeTopologySha256));
            if (Version == CombatSchemaVersion) doc.Add("nativeHiveLayoutSha256", JsonValue.String(NativeHiveLayoutSha256));
            doc.Add("input", JsonValue.Parse(SnapshotJson.WriteInputFragment(Input)));
            if (includeHash) doc.Add("contractSha256", JsonValue.String(ContractSha256));
            return doc;
        }

        public static VirtualAnchorContract FromJson(JsonValue doc)
        {
            int version = doc.Get("schemaVersion").AsInt();
            bool combat = version == CombatSchemaVersion;
            var fields = new List<string> { "schema", "schemaVersion", "runtimeVersion", "anchorStarId", "birthPlanetId",
                "assemblySha256", "gameVersion", "nativeTopologySha256", "input", "contractSha256" };
            if (combat) fields.Add("nativeHiveLayoutSha256");
            RequireFields(doc, fields.ToArray());
            if (doc.Get("schema").AsString() != SchemaName || version != SchemaVersion && !combat ||
                doc.Get("runtimeVersion").AsString() != (combat ? CombatRuntimeVersion : RuntimeVersion))
                throw Invalid("schema", "unsupported virtual-anchor contract version.");
            var result = new VirtualAnchorContract
            {
                Version = version,
                NativeHiveLayoutSha256 = combat ? doc.Get("nativeHiveLayoutSha256").AsString() : null,
                AnchorStarId = doc.Get("anchorStarId").AsInt(), BirthPlanetId = doc.Get("birthPlanetId").AsInt(),
                AssemblySha256 = doc.Get("assemblySha256").AsString(), GameVersion = doc.Get("gameVersion").AsString(),
                NativeTopologySha256 = doc.Get("nativeTopologySha256").AsString(),
                ContractSha256 = doc.Get("contractSha256").AsString(), Input = ReadInput(doc.Get("input"))
            };
            result.Validate();
            return result;
        }

        /// <summary>Normalize only the metadata marker, leaving every native body/resource field intact.</summary>
        public static string ComputeNativeTopologySha256(GalaxySnapshot snapshot, GenerationInput frozenInput = null)
        {
            GenerationInput input = CopyInput(frozenInput ?? snapshot.Input);
            input.AlgorithmVersion = NativeGalaxyAlgorithm;
            var canonical = new GalaxySnapshot
            {
                SchemaVersion = snapshot.SchemaVersion, Input = input, StarCount = snapshot.StarCount,
                BirthStarId = snapshot.BirthStarId, BirthPlanetId = snapshot.BirthPlanetId, Stars = snapshot.Stars
            };
            return SnapshotJson.Hash(SnapshotJson.WriteSnapshot(canonical));
        }

        public static bool SameGenerationInput(GenerationInput expected, GenerationInput actual)
        {
            if (expected == null || actual == null) return false;
            GenerationInput comparison = CopyInput(actual);
            // Native death flow can convert an existing world to sandbox; this does not regenerate it.
            comparison.IsSandboxMode = expected.IsSandboxMode;
            return SnapshotJson.WriteInputFragment(expected) == SnapshotJson.WriteInputFragment(comparison);
        }

        public static GenerationInput CopyInput(GenerationInput input)
        {
            if (input == null) throw Invalid("input", "the generation input is missing.");
            var copy = new GenerationInput
            {
                AlgorithmVersion = input.AlgorithmVersion,
                Seed = input.Seed,
                RequestedStarCount = input.RequestedStarCount,
                ResourceMultiplier = RequireFinite(input.ResourceMultiplier),
                RequestedThemeIds = (int[])input.RequestedThemeIds?.Clone(),
                EffectiveThemeIds = (int[])input.EffectiveThemeIds?.Clone(),
                CreationVersion = input.CreationVersion ?? throw new FormatException("JSON string expected"),
                StarNameLcid = input.StarNameLcid,
                PlayerProto = input.PlayerProto,
                IsPeaceMode = input.IsPeaceMode,
                IsSandboxMode = input.IsSandboxMode
            };
            if (input.Combat != null)
            {
                copy.Combat = new CombatSnapshot
                {
                    Aggressiveness = RequireFinite(input.Combat.Aggressiveness),
                    InitialLevel = RequireFinite(input.Combat.InitialLevel),
                    InitialGrowth = RequireFinite(input.Combat.InitialGrowth),
                    InitialColonize = RequireFinite(input.Combat.InitialColonize),
                    MaxDensity = RequireFinite(input.Combat.MaxDensity),
                    GrowthSpeedFactor = RequireFinite(input.Combat.GrowthSpeedFactor),
                    PowerThreatFactor = RequireFinite(input.Combat.PowerThreatFactor),
                    BattleThreatFactor = RequireFinite(input.Combat.BattleThreatFactor),
                    BattleExpFactor = RequireFinite(input.Combat.BattleExpFactor)
                };
            }
            return copy;
        }

        private static double RequireFinite(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidOperationException("Non-finite numbers cannot be written as canonical JSON.");
            return value;
        }

        private static readonly string[] InputFields =
        {
            "algorithmVersion", "seed", "requestedStarCount", "resourceMultiplier", "requestedThemeIds",
            "effectiveThemeIds", "creationVersion", "starNameLcid", "playerProto", "isPeaceMode", "isSandboxMode", "combat"
        };

        private static readonly string[] CombatFields =
        {
            "aggressiveness", "initialLevel", "initialGrowth", "initialColonize", "maxDensity",
            "growthSpeedFactor", "powerThreatFactor", "battleThreatFactor", "battleExpFactor"
        };

        private static GenerationInput ReadInput(JsonValue doc)
        {
            RequireFields(doc, InputFields);
            var input = new GenerationInput
            {
                AlgorithmVersion = doc.Get("algorithmVersion").AsInt(), Seed = doc.Get("seed").AsInt(),
                RequestedStarCount = doc.Get("requestedStarCount").AsInt(), ResourceMultiplier = doc.Get("resourceMultiplier").AsDouble(),
                RequestedThemeIds = ReadIds(doc.Get("requestedThemeIds")), EffectiveThemeIds = ReadIds(doc.Get("effectiveThemeIds")),
                CreationVersion = doc.Get("creationVersion").AsString(), StarNameLcid = doc.Get("starNameLcid").AsInt(),
                PlayerProto = doc.Get("playerProto").AsInt(), IsPeaceMode = doc.Get("isPeaceMode").AsBool(),
                IsSandboxMode = doc.Get("isSandboxMode").AsBool()
            };
            JsonValue combat = doc.Get("combat");
            if (combat.Type != JsonValue.Kind.Object) throw Invalid("input.combat", "combat settings must be an object.");
            if (combat.Members.Count == 0) return input;
            RequireFields(combat, CombatFields);
            input.Combat = new CombatSnapshot
            {
                Aggressiveness = combat.Get("aggressiveness").AsDouble(), InitialLevel = combat.Get("initialLevel").AsDouble(),
                InitialGrowth = combat.Get("initialGrowth").AsDouble(), InitialColonize = combat.Get("initialColonize").AsDouble(),
                MaxDensity = combat.Get("maxDensity").AsDouble(), GrowthSpeedFactor = combat.Get("growthSpeedFactor").AsDouble(),
                PowerThreatFactor = combat.Get("powerThreatFactor").AsDouble(), BattleThreatFactor = combat.Get("battleThreatFactor").AsDouble(),
                BattleExpFactor = combat.Get("battleExpFactor").AsDouble()
            };
            return input;
        }

        private static int[] ReadIds(JsonValue value) => value.AsIntArrayOrNull();

        internal static void RequireFields(JsonValue doc, params string[] names)
        {
            if (doc.Type != JsonValue.Kind.Object) throw Invalid("json", "a JSON object is required.");
            var allowed = new HashSet<string>(names, StringComparer.Ordinal);
            foreach (var member in doc.Members)
                if (!allowed.Remove(member.Key)) throw Invalid(member.Key, "unknown or duplicate virtual-anchor field.");
            if (allowed.Count != 0) throw Invalid("json", "a required virtual-anchor field is missing.");
        }

        private static bool IsHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }

        private static TitanWorldsGenerationException Invalid(string path, string reason)
        { return new TitanWorldsGenerationException("VirtualAnchor", path, reason); }
    }
}
