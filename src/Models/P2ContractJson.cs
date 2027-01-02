using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>Canonical JSON form of a P2 contract plus its deterministic fingerprints.</summary>
    public static class P2ContractJson
    {
        private const string MotionVersion = "titanworlds-master-motion-1";
        private const string HiveLayoutVersion = CombatHiveOrbitPlanner.Version;
        private const string DesignerDysonVersion = "titanworlds-designer-dyson-1";
        private const string VeinScreeningVersion = "titanworlds-vein-screening-1";
        private const string WideLayoutVersion = "titanworlds-wide-1";
        private static readonly HashSet<string> MasterFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "schema", "schemaVersion", "generatorVersion", "layoutVersion", "profile", "input",
            "effectiveThemeIds", "birthStarId", "birthPlanetId", "assemblySha256", "gameVersion",
            "inputFingerprint", "stars", "master", "contractSha256", "motionVersion"
        };
        private static readonly HashSet<string> LegacyBodyFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "index", "isMoon", "gas", "birth", "primaryOrdinal", "moonSlot", "orbitIndex",
            "parentOrdinal", "parentIndex", "radius", "gasScale", "infoSeed", "genSeed"
        };
        private static readonly HashSet<string> MultiplierBodyFields = new HashSet<string>(LegacyBodyFields, StringComparer.Ordinal)
        {
            "sizeCategory", "actualRadius", "themeId", "orbitRadiusAu", "orbitalPeriodSeconds"
        };

        public static string ToCanonicalJson(P2Contract contract)
        {
            JsonValue doc = ToJson(contract, true);
            return doc.ToJson();
        }

        /// <summary>Canonical contract document as a JSON value, for embedding in a sidecar.</summary>
        public static JsonValue FromRoundTrip(P2Contract contract)
        {
            // Keep the original numbers until the storage writer chooses their exact spelling.
            return ToJson(contract, true);
        }

        public static string ComputeContractSha256(P2Contract contract)
        {
            return Sha256(ToJson(contract, false).ToJson());
        }

        // Check storage representability while hashing the finalized preview or new
        // game, without changing the canonical digest or adding work to load/replay.
        internal static string ComputeNewWorldHash(P2Contract contract)
        {
            try { return Sha256(ToJson(contract, false).ToVerifiedCanonicalJson()); }
            catch (FormatException error)
            {
                throw new TitanWorldsGenerationException("Persistence", "contract.numbers",
                    "A generated quantity cannot be saved and restored exactly.", error);
            }
        }

        public static string ComputeInputFingerprint(P2Contract contract)
        {
            var doc = InputHeader(contract);
            AddWorld(doc, contract);
            return Sha256(doc.ToJson());
        }

        private static JsonValue InputHeader(P2Contract contract) => JsonValue.Object(2)
            .Add("input", InputJson(contract.Input)).Add("profile", contract.Profile.ToJson());

        // Both canonical objects end with the same ordered star and generation
        // fields. Render that large portion once per check. This never uses raw
        // file text or a previous world's results.
        internal static void ComputeStoredDigests(P2Contract world, out string fingerprint, out string contractHash)
        {
            var fields = JsonValue.Object(null);
            AddWorld(fields, world);
            string shared = fields.CanonicalMembers();
            fingerprint = Sha256("{" + InputHeader(world).CanonicalMembers() + "," + shared + "}");
            contractHash = Sha256("{" + ContractHeader(world).CanonicalMembers() + "," + shared + "}");
        }

        // The input and contract headers differ, but both end in exactly the
        // same stars and generation fields. Keep UTF-8 blocks for the two hashes
        // instead of materializing the entire galaxy as another UTF-16 string.
        internal static void ComputePreviewDigests(P2Contract world, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var blocks = new ArraySegment<byte>[world.Stars.Length + 1];
            try
            {
                var verified = new JsonValue.VerifiedNumbers();
                var text = new StringBuilder(",\"stars\":[", 20 * 1024);
                for (int i = 0; i < world.Stars.Length; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (i != 0) text.Append(',');
                    StarJson(world.Stars[i], world).AppendVerifiedCanonical(text, verified);
                    blocks[i] = EncodeBlock(text);
                    text.Clear();
                }
                cancellation.ThrowIfCancellationRequested();
                text.Append(']');
                var fields = JsonValue.Object(null);
                AddGenerationFields(fields, world);
                if (fields.Members.Count > 0)
                {
                    string rest = fields.ToVerifiedCanonicalJson();
                    text.Append(',').Append(rest, 1, rest.Length - 2);
                }
                text.Append('}');
                blocks[blocks.Length - 1] = EncodeBlock(text);
                string input = HashWithSuffix(InputHeader(world), blocks, cancellation);
                string digest = HashWithSuffix(ContractHeader(world, input), blocks, cancellation);
                cancellation.ThrowIfCancellationRequested();
                world.InputFingerprint = input;
                world.ContractSha256 = digest;
            }
            catch (FormatException error)
            {
                throw new TitanWorldsGenerationException("Persistence", "contract.numbers",
                    "A generated quantity cannot be saved and restored exactly.", error);
            }
            finally
            {
                foreach (var block in blocks)
                    if (block.Array != null) ArrayPool<byte>.Shared.Return(block.Array, clearArray: true);
            }
        }

        private static ArraySegment<byte> EncodeBlock(StringBuilder text)
        {
            char[] chars = ArrayPool<char>.Shared.Rent(text.Length);
            try
            {
                text.CopyTo(0, chars, 0, text.Length);
                var utf8 = SnapshotJson.Utf8NoBom;
                byte[] bytes = ArrayPool<byte>.Shared.Rent(utf8.GetByteCount(chars, 0, text.Length));
                try
                {
                    int written = utf8.GetBytes(chars, 0, text.Length, bytes, 0);
                    return new ArraySegment<byte>(bytes, 0, written);
                }
                catch
                {
                    ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
                    throw;
                }
            }
            finally { ArrayPool<char>.Shared.Return(chars, clearArray: true); }
        }

        private static string HashWithSuffix(JsonValue header, ArraySegment<byte>[] blocks, CancellationToken cancellation)
        {
            // Omit just the closing brace. The first block supplies the comma.
            byte[] prefix = SnapshotJson.Utf8NoBom.GetBytes(header.ToVerifiedCanonicalJson());
            using (var sha = SHA256.Create())
            {
                sha.TransformBlock(prefix, 0, prefix.Length - 1, null, 0);
                foreach (var block in blocks)
                {
                    cancellation.ThrowIfCancellationRequested();
                    sha.TransformBlock(block.Array, block.Offset, block.Count, null, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return SnapshotJson.ToHex(sha.Hash);
            }
        }

        private static int SchemaVersionOf(P2Contract c)
        {
            if (c.Upgrades != null) return c.Upgrades.SchemaVersion;
            if (c.Edits != null) return P2Contract.DesignerSchemaVersion;
            if (c.UsesNaturalLayout)
                return c.Master == null ? P2Contract.NaturalLayoutSchemaVersion : P2Contract.NaturalMasterLayoutSchemaVersion;
            if (c.UsesAstrophysicalRules)
                return c.Master == null ? P2Contract.AstrophysicalSchemaVersion : P2Contract.AstrophysicalMasterSchemaVersion;
            if (c.UsesCombatLayout)
                return c.Master == null ? P2Contract.CombatSchemaVersion : P2Contract.CombatMasterSchemaVersion;
            if (c.HasGalacticMultiplicity) return P2Contract.GalacticMasterSchemaVersion;
            if (c.HasCentralMultiStar) return P2Contract.CentralMasterSchemaVersion;
            if (c.UsesSizeMultipliers)
                return c.Master == null ? P2Contract.MultiplierSchemaVersion : P2Contract.MultiplierMasterSchemaVersion;
            if (c.Master == null) return P2Contract.SchemaVersion;
            return c.HasMovingHierarchy ? P2Contract.MovingMasterSchemaVersion : P2Contract.MasterSchemaVersion;
        }

        private static JsonValue StarsArrayJson(P2Contract c)
        {
            var stars = new List<JsonValue>(c.Stars.Length);
            foreach (StarContract star in c.Stars) stars.Add(StarJson(star, c));
            return JsonValue.Array(stars);
        }

        private static JsonValue ContractHeader(P2Contract c) => ContractHeader(c, c.InputFingerprint);

        private static JsonValue ContractHeader(P2Contract c, string fingerprint)
        {
            var doc = JsonValue.Object(16);
            doc.Add("schema", JsonValue.String(c.Master == null ? P2Contract.SchemaName : P2Contract.MasterSchemaName));
            doc.Add("schemaVersion", JsonValue.Number(SchemaVersionOf(c)));
            doc.Add("generatorVersion", JsonValue.String(c.GeneratorVersion));
            doc.Add("layoutVersion", JsonValue.Number(c.LayoutVersion));
            doc.Add("profile", c.Profile.ToJson());
            doc.Add("input", InputJson(c.Input));
            doc.Add("effectiveThemeIds", IntArray(c.EffectiveThemeIds));
            doc.Add("birthStarId", JsonValue.Number(c.BirthStarId));
            doc.Add("birthPlanetId", JsonValue.Number(c.BirthPlanetId));
            doc.Add("assemblySha256", JsonValue.String(c.AssemblySha256 ?? ""));
            doc.Add("gameVersion", JsonValue.String(c.GameVersion ?? ""));
            doc.Add("inputFingerprint", JsonValue.String(fingerprint ?? ""));
            return doc;
        }

        private static JsonValue ToJson(P2Contract c, bool includeContractHash)
        {
            JsonValue doc = ContractHeader(c, c.InputFingerprint);
            AddWorld(doc, c);
            if (includeContractHash) doc.Add("contractSha256", JsonValue.String(c.ContractSha256 ?? ""));
            return doc;
        }

        private static void AddWorld(JsonValue doc, P2Contract contract)
        {
            doc.Add("stars", StarsArrayJson(contract));
            AddGenerationFields(doc, contract);
        }

        private static void AddGenerationFields(JsonValue doc, P2Contract contract)
        {
            // Omit the field for old saves so both canonical hashes stay unchanged.
            if (contract.UsesUndampedVeinScreening) doc.Add("veinScreening", JsonValue.String(VeinScreeningVersion));
            if (contract.Edits != null) doc.Add("designer", contract.Edits.ToJson());
            if (contract.Upgrades != null) doc.Add("upgrades", contract.Upgrades.ToJson());
            if (contract.UsesDesignerDysonLimits) doc.Add("dysonClearance", JsonValue.String(DesignerDysonVersion));
            if (contract.NaturalBirthProfile != null)
                doc.Add("birthLayout", contract.NaturalBirthProfile.ToJson());
            if (contract.UsesCombatLayout) doc.Add("hiveLayout", JsonValue.String(HiveLayoutVersion));
            if (contract.UsesWideSystems)
                doc.Add("wideLayout", JsonValue.String(WideLayoutVersion));
            if (contract.Master != null) doc.Add("master", MasterDesignJson.ToJson(contract.Master));
            if (contract.HasMovingHierarchy)
                doc.Add("motionVersion", JsonValue.String(MotionVersion));
            if (contract.HasGalacticMultiplicity) doc.Add("galactic", contract.Galactic.ToJson());
            else if (contract.HasCentralMultiStar) doc.Add("central", contract.Central.ToJson());
        }

        public static P2Contract FromJson(JsonValue doc)
        {
            string schema = doc.Get("schema").AsString();
            bool isMaster = schema == P2Contract.MasterSchemaName;
            if (!isMaster && schema != P2Contract.SchemaName)
                throw Invalid("schema", "unsupported contract schema '" + schema + "'.");
            int schemaVersion = doc.Get("schemaVersion").AsInt();
            if (isMaster && schemaVersion == 4)
                throw Invalid("schemaVersion", "The unpublished shared Dyson design has been retired.");
            bool vanilla = isMaster && schemaVersion == SystemUpgrades.VanillaSchema;
            bool upgraded = vanilla || schemaVersion == SystemUpgrades.ExtendedSchema || isMaster && schemaVersion == SystemUpgrades.Schema;
            if (doc.Has("upgrades") != upgraded) throw Invalid("upgrades", "The upgrade and contract revision must match.");
            bool designer = upgraded || isMaster && schemaVersion == P2Contract.DesignerSchemaVersion;
            if (doc.Has("designer") != designer) throw Invalid("designer", "The design and Master revision must match.");
            string generator = doc.Get("generatorVersion").AsString();
            bool extended = vanilla || schemaVersion == SystemUpgrades.ExtendedSchema;
            if (extended && !P2Profile.IsMultiplierGenerator(generator))
                throw Invalid("generatorVersion", "Only multiplier worlds support this upgrade format.");
            bool natural = extended ? P2Profile.IsNaturalGenerator(generator) :
                designer || schemaVersion == (isMaster ? P2Contract.NaturalMasterLayoutSchemaVersion : P2Contract.NaturalLayoutSchemaVersion);
            bool astrophysicalSchema = extended ? generator == P2Profile.AstrophysicalGeneratorVersion :
                schemaVersion == (isMaster ? P2Contract.AstrophysicalMasterSchemaVersion : P2Contract.AstrophysicalSchemaVersion);
            bool combat = schemaVersion == (isMaster ? P2Contract.CombatMasterSchemaVersion : P2Contract.CombatSchemaVersion) ||
                (extended || astrophysicalSchema || natural) && doc.Has("hiveLayout");
            if (combat ? !doc.Has("hiveLayout") || doc.Get("hiveLayout").AsString() != HiveLayoutVersion : doc.Has("hiveLayout"))
                throw Invalid("hiveLayout", "missing, unsupported or unexpected combat hive layout.");
            JsonValue master = isMaster ? doc.Get("master") : null;
            bool galactic = isMaster && (schemaVersion == P2Contract.GalacticMasterSchemaVersion ||
                (extended || combat || astrophysicalSchema || natural) && master.Has("galactic"));
            bool central = isMaster && (schemaVersion == P2Contract.CentralMasterSchemaVersion ||
                (extended || combat || astrophysicalSchema || natural) && !galactic && master.Has("central"));
            bool astrophysical = P2Profile.IsAstrophysicalGenerator(generator);
            if (natural != P2Profile.IsNaturalGenerator(generator))
                throw Invalid("generatorVersion", "the planetary layout requires its matching contract schema.");
            if (astrophysicalSchema != (generator == P2Profile.AstrophysicalGeneratorVersion))
                throw Invalid("generatorVersion", "the astrophysical generator requires its matching contract schema.");
            bool variedSurface = generator == P2Profile.MasterVariedSurfaceGeneratorVersion;
            if (variedSurface && !galactic)
                throw Invalid("generatorVersion", "the varied surface generator requires a galaxy-wide multi-star contract.");
            bool multiplier = extended || astrophysical || natural || (combat ? P2Profile.IsMultiplierGenerator(generator) :
                galactic || central || schemaVersion == (isMaster ? P2Contract.MultiplierMasterSchemaVersion : P2Contract.MultiplierSchemaVersion));
            bool moving = isMaster && !combat && !central && !galactic && (schemaVersion == P2Contract.MovingMasterSchemaVersion ||
                multiplier && doc.Has("motionVersion"));
            if (!combat && !multiplier && !moving && schemaVersion != (isMaster ? P2Contract.MasterSchemaVersion : P2Contract.SchemaVersion))
                throw Invalid("schemaVersion",
                "unsupported contract schema version " + schemaVersion + ".");
            if (!isMaster && (doc.Has("master") || doc.Has("motionVersion") || doc.Has("barycentricDyson") ||
                doc.Has("central") || doc.Has("galactic") || doc.Has("wideLayout")))
                throw Invalid("master", "the P2 contract schema cannot contain a Master hierarchy or motion version.");
            var c = new P2Contract { UsesCombatLayout = combat, GeneratorVersion = generator };
            var designFields = designer ? new HashSet<string>(StringComparer.Ordinal) : null;
            foreach (var field in doc.Members)
            {
                if (designFields != null && !designFields.Add(field.Key))
                    throw Invalid(field.Key, "Duplicate field in a designer contract.");
                if (upgraded && !isMaster && !MasterFields.Contains(field.Key) &&
                    field.Key != "birthLayout" && field.Key != "upgrades" && field.Key != "designer" &&
                    field.Key != "hiveLayout" && field.Key != "veinScreening")
                    throw Invalid(field.Key, "Unexpected field in a single-star upgrade.");
                if (field.Key == "dysonClearance")
                {
                    if (!designer || field.Value.Type != JsonValue.Kind.String ||
                        field.Value.StringValue != DesignerDysonVersion)
                        throw Invalid("dysonClearance", "Duplicate, unsupported or unexpected designer Dyson rule.");
                    c.UsesDesignerDysonLimits = true;
                    continue;
                }
                if (field.Key != "veinScreening") continue;
                if (c.UsesUndampedVeinScreening || generator != P2Profile.BirthSizeAstrophysicalGeneratorVersion ||
                    field.Value.Type != JsonValue.Kind.String || field.Value.StringValue != VeinScreeningVersion)
                    throw Invalid("veinScreening", "duplicate, unsupported or unexpected vein screening version.");
                c.UsesUndampedVeinScreening = true;
            }
            if (doc.Has("birthLayout") != (natural && !isMaster))
                throw Invalid("birthLayout", "only non-Master planetary layout contracts require a separate birth layout.");
            if (natural && !isMaster)
                c.NaturalBirthProfile = P2Profile.FromJson(doc.Get("birthLayout"));
            if (isMaster)
            {
                foreach (var field in doc.Members)
                    if (!MasterFields.Contains(field.Key) && !(upgraded && field.Key == "upgrades") && !(designer && field.Key == "designer") && !(central && field.Key == "central") &&
                        !(galactic && field.Key == "galactic") && !(combat && field.Key == "hiveLayout") &&
                        !((central || galactic) && field.Key == "wideLayout") &&
                        !(c.UsesDesignerDysonLimits && field.Key == "dysonClearance") &&
                        !(c.UsesUndampedVeinScreening && field.Key == "veinScreening"))
                        throw Invalid(field.Key, "the Master contract contains an unknown field.");
                c.Master = MasterDesignJson.FromJson(master, central, galactic, variedSurface);
                if (c.Master.UsesWideSystems != doc.Has("wideLayout"))
                    throw Invalid("wideLayout", "wide systems need their layout version.");
                if (c.Master.UsesWideSystems)
                {
                    if (doc.Get("wideLayout").AsString() != WideLayoutVersion)
                        throw Invalid("wideLayout", "unsupported wide systems layout version.");
                }
                if (moving != c.HasMovingHierarchy)
                    throw Invalid("master.stars", "moving hierarchies require the moving Master contract schema.");
                if (moving)
                {
                    if (!doc.TryGet("motionVersion", out JsonValue revision) || revision.Type != JsonValue.Kind.String ||
                        revision.StringValue != MotionVersion)
                        throw Invalid("motionVersion", "unsupported or missing Master motion version.");
                }
                else if (doc.Has("motionVersion"))
                    throw Invalid("motionVersion", "Stationary Master contracts cannot contain a wide-orbit motion version.");
            }
            if (multiplier != c.UsesSizeMultipliers)
                throw Invalid("generatorVersion", "the contract schema and generator size semantics differ.");
            c.LayoutVersion = doc.Get("layoutVersion").AsInt();
            c.Profile = P2Profile.FromJson(doc.Get("profile"));
            c.Input = InputFromJson(doc.Get("input"));
            if (designer)
            {
                // Capacity first: a raised-capacity design must not fail as a designer error.
                if (NewGameSettings.TooManySystemsReason(c.Input.RequestedStarCount) is string capacity)
                    throw Invalid("input.starCount", capacity);
                if (upgraded)
                {
                    c.Upgrades = SystemUpgrades.Read(doc.Get("upgrades"));
                    if (c.Upgrades.SchemaVersion != schemaVersion)
                        throw Invalid("upgrades", "The upgrade revision differs from its contract schema.");
                }
                c.Edits = GalaxyEdits.Read(doc.Get("designer"), vanilla);
                c.Edits.Validate(c.Input.Seed, c.Input.RequestedStarCount, c.Master, c.Profile, c.Upgrades);
            }
            c.EffectiveThemeIds = IntArrayFrom(doc.Get("effectiveThemeIds"));
            c.Input.EffectiveThemeIds = c.EffectiveThemeIds;
            c.BirthStarId = doc.Get("birthStarId").AsInt();
            c.BirthPlanetId = doc.Get("birthPlanetId").AsInt();
            c.AssemblySha256 = doc.Get("assemblySha256").AsString();
            c.GameVersion = doc.Get("gameVersion").AsString();
            c.InputFingerprint = doc.Get("inputFingerprint").AsString();
            c.ContractSha256 = doc.Get("contractSha256").AsString();
            List<JsonValue> starItems = doc.Get("stars").AsArray();
            var stars = new StarContract[starItems.Count];
            for (int i = 0; i < starItems.Count; i++)
            {
                JsonValue item = starItems[i];
                List<JsonValue> bodyItems = item.Get("bodies").AsArray();
                var bodies = new BodyContract[bodyItems.Count];
                for (int b = 0; b < bodyItems.Count; b++) bodies[b] = BodyFromJson(bodyItems[b], multiplier, astrophysical);
                var star = new StarContract
                {
                    Index = item.Get("index").AsInt(),
                    Seed = item.Get("seed").AsInt(),
                    Bodies = bodies
                };
                bool native = c.RetainsNativeHost(i + 1);
                if (item.Has("nativeIdentity") != native)
                    throw Invalid("stars.nativeIdentity", "Unexpected or missing native system identity.");
                if (native) star.NativeIdentity = item.Get("nativeIdentity").AsString();
                if (combat) star.HiveOrbits = ReadHiveSlots(item.Get("hiveOrbits"), star.Index + 1, native);
                else if (item.Has("hiveOrbits"))
                    throw Invalid("stars.hiveOrbits", "unexpected combat slots in an older contract.");
                if (astrophysical)
                {
                    star.Evolution = ReadEvolution(item.Get("evolution"), "stars.evolution");
                    star.UnavailableReserves = ReadEvolution(item.Get("unavailableReserves"), "stars.unavailableReserves");
                }
                else if (item.Has("evolution") || item.Has("unavailableReserves"))
                    throw Invalid("stars.evolution", "unexpected evolution parameters in an older contract.");
                stars[i] = star;
            }
            c.Stars = stars;
            if (central) c.Central = CentralMultiStarContract.FromJson(doc.Get("central"), c.Master, c.Input.Seed);
            if (galactic) c.Galactic = GalacticCentralContract.FromJson(doc.Get("galactic"), c);
            if (c.UsesSizeMultipliers || combat) c.ValidateStructure();
            return c;
        }

        internal static JsonValue StarJson(StarContract star, P2Contract world)
        {
            var json = JsonValue.Object(null).Add("index", JsonValue.Number(star.Index)).Add("seed", JsonValue.Number(star.Seed));
            var bodies = new List<JsonValue>(star.Bodies.Length);
            bool multiplier = world.UsesSizeMultipliers;
            bool astrophysical = world.UsesAstrophysicalRules;
            foreach (BodyContract body in star.Bodies)
                bodies.Add(BodyJson(body, multiplier, astrophysical));
            json.Add("bodies", JsonValue.Array(bodies));
            if (world.RetainsNativeHost(star.Index + 1))
                json.Add("nativeIdentity", JsonValue.String(star.NativeIdentity));
            if (astrophysical)
            {
                json.Add("evolution", JsonValue.Number((int)star.Evolution));
                json.Add("unavailableReserves", JsonValue.Number((int)star.UnavailableReserves));
            }
            if (world.UsesCombatLayout)
            {
                var slots = new List<JsonValue>(star.HiveOrbits.Length);
                foreach (CombatHiveOrbit orbit in star.HiveOrbits) slots.Add(HiveOrbitJson(orbit));
                json.Add("hiveOrbits", JsonValue.Array(slots));
            }
            return json;
        }

        private static JsonValue HiveOrbitJson(CombatHiveOrbit orbit) => JsonValue.Object(null)
            .Add("radiusAu", JsonValue.Number(orbit.RadiusAu)).Add("inclinationDegrees", JsonValue.Number(orbit.InclinationDegrees))
            .Add("longitudeDegrees", JsonValue.Number(orbit.LongitudeDegrees)).Add("phaseDegrees", JsonValue.Number(orbit.PhaseDegrees))
            .Add("periodSeconds", JsonValue.Number(orbit.PeriodSeconds));

        private static bool IsCanonicalHiveOrbit(JsonValue orbit, CombatHiveOrbit expected)
        {
            if (orbit == null || orbit.Type != JsonValue.Kind.Object || orbit.Members.Count != 5) return false;
            var m = orbit.Members;
            return m[0].Key == "radiusAu" && JsonValue.SameCanonicalNumber(m[0].Value, expected.RadiusAu) &&
                m[1].Key == "inclinationDegrees" && JsonValue.SameCanonicalNumber(m[1].Value, expected.InclinationDegrees) &&
                m[2].Key == "longitudeDegrees" && JsonValue.SameCanonicalNumber(m[2].Value, expected.LongitudeDegrees) &&
                m[3].Key == "phaseDegrees" && JsonValue.SameCanonicalNumber(m[3].Value, expected.PhaseDegrees) &&
                m[4].Key == "periodSeconds" && JsonValue.SameCanonicalNumber(m[4].Value, expected.PeriodSeconds);
        }

        private static bool IsCanonicalSurface(JsonValue surface, AstrophysicalSurface expected)
        {
            if (surface == null || surface.Type != JsonValue.Kind.Object || surface.Members.Count != 5) return false;
            var m = surface.Members;
            return m[0].Key == "windStrength" && JsonValue.SameCanonicalNumber(m[0].Value, expected.WindStrength) &&
                m[1].Key == "geothermalFactor" && JsonValue.SameCanonicalNumber(m[1].Value, expected.GeothermalFactor) &&
                m[2].Key == "terrainFrequency" && JsonValue.SameCanonicalNumber(m[2].Value, expected.TerrainFrequency) &&
                m[3].Key == "terrainLandRelief" && JsonValue.SameCanonicalNumber(m[3].Value, expected.TerrainLandRelief) &&
                m[4].Key == "terrainSeabedRelief" && JsonValue.SameCanonicalNumber(m[4].Value, expected.TerrainSeabedRelief);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsCanonicalVeinGoal(JsonValue item, EvolutionVeinGoal expected)
        {
            if (item == null || item.Type != JsonValue.Kind.Object || item.Members.Count != 3) return false;
            var m = item.Members;
            return m[0].Key == "type" && JsonValue.SameCanonicalNumber(m[0].Value, (int)expected.Type) &&
                m[1].Key == "clusters" && JsonValue.SameCanonicalNumber(m[1].Value, expected.Clusters) &&
                m[2].Key == "guaranteed" && m[2].Value.Type == JsonValue.Kind.Bool && m[2].Value.BoolValue == expected.Guaranteed;
        }

        // Exact bit-for-bit comparison matching StarJson(a, wa).SameValue(StarJson(b, wb))
        // without allocating JSON trees.
        internal static bool SameStarExact(StarContract a, P2Contract wa, StarContract b, P2Contract wb)
        {
            if (a == null || b == null || wa == null || wb == null) return a == b;
            bool mult = wa.UsesSizeMultipliers;
            bool astro = wa.UsesAstrophysicalRules;
            bool combat = wa.UsesCombatLayout;
            bool native = wa.RetainsNativeHost(a.Index + 1);
            if (mult != wb.UsesSizeMultipliers || astro != wb.UsesAstrophysicalRules ||
                combat != wb.UsesCombatLayout || native != wb.RetainsNativeHost(b.Index + 1)) return false;
            if (a.Index != b.Index || a.Seed != b.Seed) return false;
            if (a.Bodies.Length != b.Bodies.Length) return false;
            for (int i = 0; i < a.Bodies.Length; i++)
                if (!SameBodyExact(a.Bodies[i], b.Bodies[i], mult, astro)) return false;
            if (native && !string.Equals(a.NativeIdentity ?? "", b.NativeIdentity ?? "", StringComparison.Ordinal))
                return false;
            if (astro && (a.Evolution != b.Evolution || a.UnavailableReserves != b.UnavailableReserves))
                return false;
            if (combat)
            {
                if (a.HiveOrbits.Length != b.HiveOrbits.Length) return false;
                for (int i = 0; i < a.HiveOrbits.Length; i++)
                {
                    CombatHiveOrbit x = a.HiveOrbits[i], y = b.HiveOrbits[i];
                    if (BitConverter.DoubleToInt64Bits(x.RadiusAu) != BitConverter.DoubleToInt64Bits(y.RadiusAu) ||
                        BitConverter.DoubleToInt64Bits(x.InclinationDegrees) != BitConverter.DoubleToInt64Bits(y.InclinationDegrees) ||
                        BitConverter.DoubleToInt64Bits(x.LongitudeDegrees) != BitConverter.DoubleToInt64Bits(y.LongitudeDegrees) ||
                        BitConverter.DoubleToInt64Bits(x.PhaseDegrees) != BitConverter.DoubleToInt64Bits(y.PhaseDegrees) ||
                        BitConverter.DoubleToInt64Bits(x.PeriodSeconds) != BitConverter.DoubleToInt64Bits(y.PeriodSeconds))
                        return false;
                }
            }
            return true;
        }

        private static bool SameBodyExact(BodyContract a, BodyContract b, bool multiplier, bool astrophysical)
        {
            if (a.Index != b.Index || a.IsMoon != b.IsMoon || a.Gas != b.Gas || a.Birth != b.Birth ||
                a.PrimaryOrdinal != b.PrimaryOrdinal || a.MoonSlot != b.MoonSlot || a.OrbitIndex != b.OrbitIndex ||
                a.ParentOrdinal != b.ParentOrdinal || a.ParentIndex != b.ParentIndex ||
                a.Radius != b.Radius || a.GasScale != b.GasScale ||
                a.InfoSeed != b.InfoSeed || a.GenSeed != b.GenSeed) return false;
            if (multiplier && (a.SizeCategory != b.SizeCategory ||
                BitConverter.DoubleToInt64Bits(a.ActualRadius) != BitConverter.DoubleToInt64Bits(b.ActualRadius) ||
                a.ThemeId != b.ThemeId ||
                BitConverter.DoubleToInt64Bits(a.OrbitRadiusAu) != BitConverter.DoubleToInt64Bits(b.OrbitRadiusAu) ||
                BitConverter.DoubleToInt64Bits(a.OrbitalPeriodSeconds) != BitConverter.DoubleToInt64Bits(b.OrbitalPeriodSeconds)))
                return false;
            return !astrophysical || SameAstrophysicalBodyExact(a, b);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SameAstrophysicalBodyExact(BodyContract a, BodyContract b)
        {
            AstrophysicalSurface sx = a.Surface, sy = b.Surface;
            if (BitConverter.DoubleToInt64Bits(sx.WindStrength) != BitConverter.DoubleToInt64Bits(sy.WindStrength) ||
                BitConverter.DoubleToInt64Bits(sx.GeothermalFactor) != BitConverter.DoubleToInt64Bits(sy.GeothermalFactor) ||
                BitConverter.DoubleToInt64Bits(sx.TerrainFrequency) != BitConverter.DoubleToInt64Bits(sy.TerrainFrequency) ||
                BitConverter.DoubleToInt64Bits(sx.TerrainLandRelief) != BitConverter.DoubleToInt64Bits(sy.TerrainLandRelief) ||
                BitConverter.DoubleToInt64Bits(sx.TerrainSeabedRelief) != BitConverter.DoubleToInt64Bits(sy.TerrainSeabedRelief))
                return false;
            EvolutionVeinGoal[] gx = a.EvolutionVeins, gy = b.EvolutionVeins;
            int lx = gx?.Length ?? 0, ly = gy?.Length ?? 0;
            if (lx != ly) return false;
            for (int i = 0; i < lx; i++)
                if (gx[i].Type != gy[i].Type || gx[i].Clusters != gy[i].Clusters || gx[i].Guaranteed != gy[i].Guaranteed)
                    return false;
            return true;
        }

        private static CombatHiveOrbit[] ReadHiveSlots(JsonValue doc, int hostId, bool native)
        {
            var slots = doc.AsArray();
            if (slots.Count != 8) throw Invalid("stars.hiveOrbits", "expected all eight hive orbit slots.");
            var result = new CombatHiveOrbit[slots.Count];
            for (int i = 0; i < result.Length; i++)
            {
                JsonValue orbit = slots[i];
                result[i] = new CombatHiveOrbit((float)orbit.Get("radiusAu").AsDouble(),
                    (float)orbit.Get("inclinationDegrees").AsDouble(), (float)orbit.Get("longitudeDegrees").AsDouble(),
                    (float)orbit.Get("phaseDegrees").AsDouble(), orbit.Get("periodSeconds").AsDouble());
                if (!IsCanonicalHiveOrbit(orbit, result[i]))
                    throw Invalid("stars.hiveOrbits[" + i + "]", "the hive slot is not a canonical native orbit.");
            }
            if (!native) CombatHiveOrbitPlanner.ValidateFrozen(hostId, result);
            return result;
        }

        internal static JsonValue InputJson(GenerationInput input)
        {
            var o = JsonValue.Object(null);
            o.Add("algorithmVersion", JsonValue.Number(input.AlgorithmVersion));
            o.Add("seed", JsonValue.Number(input.Seed));
            o.Add("requestedStarCount", JsonValue.Number(input.RequestedStarCount));
            o.Add("resourceMultiplier", JsonValue.Number(input.ResourceMultiplier));
            o.Add("creationVersion", JsonValue.String(input.CreationVersion ?? ""));
            o.Add("starNameLcid", JsonValue.Number(input.StarNameLcid));
            o.Add("playerProto", JsonValue.Number(input.PlayerProto));
            o.Add("isPeaceMode", JsonValue.Bool(input.IsPeaceMode));
            o.Add("isSandboxMode", JsonValue.Bool(input.IsSandboxMode));
            o.Add("requestedThemeIds", IntArray(input.RequestedThemeIds));
            var combat = input.Combat;
            var co = JsonValue.Object(null);
            if (combat != null)
            {
                co.Add("aggressiveness", JsonValue.Number(combat.Aggressiveness));
                co.Add("initialLevel", JsonValue.Number(combat.InitialLevel));
                co.Add("initialGrowth", JsonValue.Number(combat.InitialGrowth));
                co.Add("initialColonize", JsonValue.Number(combat.InitialColonize));
                co.Add("maxDensity", JsonValue.Number(combat.MaxDensity));
                co.Add("growthSpeedFactor", JsonValue.Number(combat.GrowthSpeedFactor));
                co.Add("powerThreatFactor", JsonValue.Number(combat.PowerThreatFactor));
                co.Add("battleThreatFactor", JsonValue.Number(combat.BattleThreatFactor));
                co.Add("battleExpFactor", JsonValue.Number(combat.BattleExpFactor));
            }
            o.Add("combat", co);
            return o;
        }

        private static GenerationInput InputFromJson(JsonValue o)
        {
            var input = new GenerationInput();
            input.AlgorithmVersion = o.Get("algorithmVersion").AsInt();
            input.Seed = o.Get("seed").AsInt();
            input.RequestedStarCount = o.Get("requestedStarCount").AsInt();
            input.ResourceMultiplier = o.Get("resourceMultiplier").AsDouble();
            input.CreationVersion = o.Get("creationVersion").AsString();
            input.StarNameLcid = o.Get("starNameLcid").AsInt();
            input.PlayerProto = o.Get("playerProto").AsInt();
            input.IsPeaceMode = o.Get("isPeaceMode").AsBool();
            input.IsSandboxMode = o.Get("isSandboxMode").AsBool();
            input.RequestedThemeIds = IntArrayFrom(o.Get("requestedThemeIds"));
            var co = o.Get("combat");
            if (!co.Has("aggressiveness"))
            {
                input.Combat = null;
                return input;
            }
            var combat = new CombatSnapshot();
            combat.Aggressiveness = co.Get("aggressiveness").AsDouble();
            combat.InitialLevel = co.Get("initialLevel").AsDouble();
            combat.InitialGrowth = co.Get("initialGrowth").AsDouble();
            combat.InitialColonize = co.Get("initialColonize").AsDouble();
            combat.MaxDensity = co.Get("maxDensity").AsDouble();
            combat.GrowthSpeedFactor = co.Get("growthSpeedFactor").AsDouble();
            combat.PowerThreatFactor = co.Get("powerThreatFactor").AsDouble();
            combat.BattleThreatFactor = co.Get("battleThreatFactor").AsDouble();
            combat.BattleExpFactor = co.Get("battleExpFactor").AsDouble();
            input.Combat = combat;
            return input;
        }

        private static JsonValue BodyJson(BodyContract b, bool multiplier, bool astrophysical)
        {
            var o = JsonValue.Object(astrophysical ? 20 : multiplier ? 18 : 13);
            o.Add("index", JsonValue.Number(b.Index));
            o.Add("isMoon", JsonValue.Bool(b.IsMoon));
            o.Add("gas", JsonValue.Bool(b.Gas));
            o.Add("birth", JsonValue.Bool(b.Birth));
            o.Add("primaryOrdinal", JsonValue.Number(b.PrimaryOrdinal));
            o.Add("moonSlot", JsonValue.Number(b.MoonSlot));
            o.Add("orbitIndex", JsonValue.Number(b.OrbitIndex));
            o.Add("parentOrdinal", JsonValue.Number(b.ParentOrdinal));
            o.Add("parentIndex", JsonValue.Number(b.ParentIndex));
            o.Add("radius", JsonValue.Number(b.Radius));
            o.Add("gasScale", JsonValue.Number(b.GasScale));
            o.Add("infoSeed", JsonValue.Number(b.InfoSeed));
            o.Add("genSeed", JsonValue.Number(b.GenSeed));
            if (multiplier)
            {
                o.Add("sizeCategory", JsonValue.String(SizeCategoryName(b.SizeCategory)));
                o.Add("actualRadius", JsonValue.Number(b.ActualRadius));
                o.Add("themeId", JsonValue.Number(b.ThemeId));
                o.Add("orbitRadiusAu", JsonValue.Number(b.OrbitRadiusAu));
                o.Add("orbitalPeriodSeconds", JsonValue.Number(b.OrbitalPeriodSeconds));
            }
            if (astrophysical) WriteAstrophysicalBody(o, b);
            return o;
        }

        // Keep legacy contract serialization usable in a managed process that
        // has no game assembly. Only the newer vein fields use native enums.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WriteAstrophysicalBody(JsonValue o, BodyContract body)
        {
            o.Add("surface", SurfaceJson(body.Surface));
            var goals = JsonValue.Array(null);
            if (body.EvolutionVeins != null)
                foreach (EvolutionVeinGoal goal in body.EvolutionVeins) goals.Items.Add(VeinGoalJson(goal));
            o.Add("evolutionVeins", goals);
        }

        private static JsonValue SurfaceJson(AstrophysicalSurface surface) => JsonValue.Object(5)
            .Add("windStrength", JsonValue.Number(surface.WindStrength))
            .Add("geothermalFactor", JsonValue.Number(surface.GeothermalFactor))
            .Add("terrainFrequency", JsonValue.Number(surface.TerrainFrequency))
            .Add("terrainLandRelief", JsonValue.Number(surface.TerrainLandRelief))
            .Add("terrainSeabedRelief", JsonValue.Number(surface.TerrainSeabedRelief));

        private static StellarEvolution ReadEvolution(JsonValue value, string path)
        {
            int bits = value.AsInt();
            const int known = (int)(StellarEvolution.Remnant | StellarEvolution.Exposed |
                StellarEvolution.WhiteDwarfCompanion | StellarEvolution.GiantCompanion);
            if ((bits & ~known) != 0) throw Invalid(path, "unknown stellar evolution flag.");
            return (StellarEvolution)bits;
        }

        private static JsonValue VeinGoalJson(EvolutionVeinGoal goal) => JsonValue.Object(null)
            .Add("type", JsonValue.Number((int)goal.Type))
            .Add("clusters", JsonValue.Number(goal.Clusters))
            .Add("guaranteed", JsonValue.Bool(goal.Guaranteed));

        private static BodyContract BodyFromJson(JsonValue o, bool multiplier, bool astrophysical)
        {
            var b = new BodyContract();
            b.Index = o.Get("index").AsInt();
            b.IsMoon = o.Get("isMoon").AsBool();
            b.Gas = o.Get("gas").AsBool();
            b.Birth = o.Get("birth").AsBool();
            b.PrimaryOrdinal = o.Get("primaryOrdinal").AsInt();
            b.MoonSlot = o.Get("moonSlot").AsInt();
            b.OrbitIndex = o.Get("orbitIndex").AsInt();
            b.ParentOrdinal = o.Get("parentOrdinal").AsInt();
            b.ParentIndex = o.Get("parentIndex").AsInt();
            b.Radius = o.Get("radius").AsInt();
            b.GasScale = o.Get("gasScale").AsInt();
            b.InfoSeed = o.Get("infoSeed").AsInt();
            b.GenSeed = o.Get("genSeed").AsInt();
            if (multiplier)
            {
                b.SizeCategory = ParseSizeCategory(o.Get("sizeCategory").AsString());
                b.ActualRadius = o.Get("actualRadius").AsDouble();
                b.ThemeId = o.Get("themeId").AsInt();
                b.OrbitRadiusAu = o.Get("orbitRadiusAu").AsDouble();
                b.OrbitalPeriodSeconds = o.Get("orbitalPeriodSeconds").AsDouble();
            }
            if (astrophysical) ReadAstrophysicalBody(o, b);
            HashSet<string> allowed = multiplier ? MultiplierBodyFields : LegacyBodyFields;
            foreach (var member in o.Members)
                if (!allowed.Contains(member.Key) && !(astrophysical && (member.Key == "surface" || member.Key == "evolutionVeins")))
                    throw Invalid("body." + member.Key, "unknown body contract field.");
            return b;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadAstrophysicalBody(JsonValue o, BodyContract body)
        {
            JsonValue surface = o.Get("surface");
            body.Surface = new AstrophysicalSurface((float)surface.Get("windStrength").AsDouble(),
                (float)surface.Get("geothermalFactor").AsDouble(), (float)surface.Get("terrainFrequency").AsDouble(),
                (float)surface.Get("terrainLandRelief").AsDouble(), (float)surface.Get("terrainSeabedRelief").AsDouble());
            if (!IsCanonicalSurface(surface, body.Surface))
                throw Invalid("body.surface", "expected canonical frozen float parameters.");
            List<JsonValue> goals = o.Get("evolutionVeins").AsArray();
            if (goals.Count >= (int)EVeinType.Max) throw Invalid("body.evolutionVeins", "too many vein types.");
            body.EvolutionVeins = new EvolutionVeinGoal[goals.Count];
            for (int i = 0; i < goals.Count; i++)
            {
                JsonValue item = goals[i];
                int type = item.Get("type").AsInt();
                if (type <= (int)EVeinType.None || type >= (int)EVeinType.Max)
                    throw Invalid("body.evolutionVeins.type", "unknown vein type.");
                var goal = new EvolutionVeinGoal((EVeinType)type, item.Get("clusters").AsInt(), item.Get("guaranteed").AsBool());
                if (!IsCanonicalVeinGoal(item, goal))
                    throw Invalid("body.evolutionVeins", "expected canonical frozen vein fields.");
                body.EvolutionVeins[i] = goal;
            }
        }

        private static string SizeCategoryName(PlanetSizeCategory category)
        {
            switch (category)
            {
                case PlanetSizeCategory.Rocky: return "Rocky";
                case PlanetSizeCategory.GasGiant: return "GasGiant";
                case PlanetSizeCategory.IceGiant: return "IceGiant";
                default: return category.ToString();
            }
        }

        private static PlanetSizeCategory ParseSizeCategory(string category)
        {
            switch (category)
            {
                case "Rocky": return PlanetSizeCategory.Rocky;
                case "GasGiant": return PlanetSizeCategory.GasGiant;
                case "IceGiant": return PlanetSizeCategory.IceGiant;
                default: throw Invalid("body.sizeCategory", "the final native size category is unsupported.");
            }
        }

        private static JsonValue IntArray(int[] values)
        {
            if (values == null) return JsonValue.Array(null);
            var list = new List<JsonValue>(values.Length);
            foreach (int v in values) list.Add(JsonValue.Number(v));
            return JsonValue.Array(list);
        }

        private static int[] IntArrayFrom(JsonValue value) => value.AsIntArrayOrNull();

        public static string Sha256(string text)
        {
            return SnapshotJson.ToHex(SaveFileHash.Compute(SnapshotJson.Utf8NoBom.GetBytes(text)));
        }

        private static TitanWorldsGenerationException Invalid(string path, string reason)
        {
            return new TitanWorldsGenerationException("Contract", path, reason);
        }
    }
}
