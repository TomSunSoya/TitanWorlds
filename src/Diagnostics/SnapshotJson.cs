using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TitanWorlds.Models;

namespace TitanWorlds.Diagnostics
{
    /// <summary>
    /// Minimal deterministic JSON writer/reader-free canonicalizer. It avoids
    /// Newtonsoft/Unity dependencies, uses invariant round-trip numbers and stable
    /// property order so a snapshot hash depends only on the generation data.
    /// </summary>
    public sealed class DeterministicJsonWriter
    {
        private readonly StringBuilder _builder;
        private Frame[] _frames = new Frame[16];
        private int _depth;
        private readonly bool _allowNonFiniteNumbers;

        public DeterministicJsonWriter(bool allowNonFiniteNumbers = false)
            : this(8192, allowNonFiniteNumbers)
        {
        }

        internal DeterministicJsonWriter(int initialCapacity, bool allowNonFiniteNumbers = false)
        {
            _builder = new StringBuilder(initialCapacity);
            _allowNonFiniteNumbers = allowNonFiniteNumbers;
        }

        private struct Frame
        {
            public bool IsArray;
            public int Count;
            public bool HasName;
        }

        public void BeginObject()
        {
            PrepareValue();
            _builder.Append('{');
            PushFrame(false);
        }

        public void EndObject()
        {
            Pop('}');
        }

        public void BeginArray()
        {
            PrepareValue();
            _builder.Append('[');
            PushFrame(true);
        }

        public void EndArray()
        {
            Pop(']');
        }

        private void PushFrame(bool isArray)
        {
            if (_depth == _frames.Length) Array.Resize(ref _frames, _frames.Length * 2);
            _frames[_depth++] = new Frame { IsArray = isArray };
        }

        public void Name(string name)
        {
            if (_depth == 0)
            {
                throw new InvalidOperationException("JSON property name outside an object.");
            }
            ref Frame frame = ref _frames[_depth - 1];
            if (frame.IsArray || frame.HasName)
            {
                throw new InvalidOperationException("JSON property name in an invalid position.");
            }
            if (frame.Count > 0)
            {
                _builder.Append(',');
            }
            AppendQuoted(name);
            _builder.Append(':');
            frame.HasName = true;
        }

        public void Value(string value)
        {
            PrepareValue();
            if (value == null)
            {
                _builder.Append("null");
            }
            else
            {
                AppendQuoted(value);
            }
        }

        public void Value(bool value)
        {
            PrepareValue();
            _builder.Append(value ? "true" : "false");
        }

        public void Value(int value)
        {
            PrepareValue();
            _builder.Append(value.ToString(CultureInfo.InvariantCulture));
        }

        public void Value(long value)
        {
            PrepareValue();
            _builder.Append(value.ToString(CultureInfo.InvariantCulture));
        }

        public void Value(double value)
        {
            if (_allowNonFiniteNumbers && (double.IsNaN(value) || double.IsInfinity(value)))
            {
                // Fault diagnostics must retain the invalid input that caused the
                // failure. Strings are valid JSON without pretending it was finite.
                Value(double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity");
                return;
            }
            RequireFinite(value);
            PrepareValue();
            _builder.Append(value.ToString("R", CultureInfo.InvariantCulture));
        }

        public void Null()
        {
            PrepareValue();
            _builder.Append("null");
        }

        /// <summary>Writes an already canonical JSON fragment as this value.</summary>
        public void RawValue(string json)
        {
            if (json == null)
            {
                throw new ArgumentNullException("json");
            }
            PrepareValue();
            _builder.Append(json);
        }

        public void Property(string name, string value)
        {
            Name(name);
            Value(value);
        }

        public void Property(string name, bool value)
        {
            Name(name);
            Value(value);
        }

        public void Property(string name, int value)
        {
            Name(name);
            Value(value);
        }

        public void Property(string name, long value)
        {
            Name(name);
            Value(value);
        }

        public void Property(string name, double value)
        {
            Name(name);
            Value(value);
        }

        public void PropertyOrNull(string name, string value)
        {
            Name(name);
            if (value == null)
            {
                Null();
            }
            else
            {
                Value(value);
            }
        }

        public void IntArray(string name, int[] values)
        {
            Name(name);
            if (values == null)
            {
                Null();
                return;
            }
            BeginArray();
            foreach (int value in values)
            {
                Value(value);
            }
            EndArray();
        }

        public void DoubleArray(string name, double[] values)
        {
            Name(name);
            if (values == null)
            {
                Null();
                return;
            }
            BeginArray();
            foreach (double value in values)
            {
                Value(value);
            }
            EndArray();
        }

        public string ToJson()
        {
            if (_depth != 0)
            {
                throw new InvalidOperationException("Unclosed JSON container.");
            }
            return _builder.ToString();
        }

        private void Pop(char close)
        {
            if (_depth == 0)
            {
                throw new InvalidOperationException("Closing a JSON container that was never opened.");
            }
            ref Frame frame = ref _frames[_depth - 1];
            if (!frame.IsArray && frame.HasName)
            {
                throw new InvalidOperationException("JSON property name without a value.");
            }
            _depth--;
            _builder.Append(close);
        }

        private void PrepareValue()
        {
            if (_depth == 0)
            {
                return;
            }
            ref Frame frame = ref _frames[_depth - 1];
            if (frame.IsArray)
            {
                if (frame.Count > 0)
                {
                    _builder.Append(',');
                }
                frame.Count++;
                return;
            }
            if (!frame.HasName)
            {
                throw new InvalidOperationException("JSON object value without a property name.");
            }
            frame.HasName = false;
            frame.Count++;
        }

        private static void RequireFinite(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new InvalidOperationException("Non-finite numbers cannot be written as canonical JSON.");
            }
        }

        private void AppendQuoted(string value)
        {
            _builder.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': _builder.Append("\\\""); break;
                    case '\\': _builder.Append("\\\\"); break;
                    case '\b': _builder.Append("\\b"); break;
                    case '\f': _builder.Append("\\f"); break;
                    case '\n': _builder.Append("\\n"); break;
                    case '\r': _builder.Append("\\r"); break;
                    case '\t': _builder.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            AppendUnicodeEscape(c);
                        }
                        else if (char.IsHighSurrogate(c))
                        {
                            if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                            {
                                _builder.Append(c);
                                _builder.Append(value[++i]);
                            }
                            else
                            {
                                AppendUnicodeEscape(c);
                            }
                        }
                        else if (char.IsLowSurrogate(c))
                        {
                            AppendUnicodeEscape(c);
                        }
                        else
                        {
                            _builder.Append(c);
                        }
                        break;
                }
            }
            _builder.Append('"');
        }

        private void AppendUnicodeEscape(char c)
        {
            _builder.Append("\\u");
            _builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
        }
    }

    public static class SnapshotJson
    {
        public const string Schema = "titanworlds-p1-snapshot-v1";

        public static string WriteSnapshot(GalaxySnapshot snapshot)
        {
            return WriteSnapshot(snapshot, null);
        }

        internal static string WriteExpandedFragment(string contractSha256, string inputFingerprint, string profileName)
        {
            var writer = new DeterministicJsonWriter(256);
            writer.BeginObject();
            writer.Property("mode", "expanded");
            writer.Property("contractSha256", contractSha256);
            writer.Property("inputFingerprint", inputFingerprint);
            writer.Property("profile", profileName);
            writer.EndObject();
            return writer.ToJson();
        }

        /// <summary>
        /// Canonical snapshot writer. A null p2 fragment produces exactly the P1 document
        /// (so vanilla snapshot hashes are unchanged); an expanded generation appends
        /// one deterministic "p2" object with the contract identity.
        /// </summary>
        public static string WriteSnapshot(GalaxySnapshot snapshot, string p2Fragment)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException("snapshot");
            }
            var writer = new DeterministicJsonWriter();
            writer.BeginObject();
            writer.Property("schema", Schema);
            writer.Property("schemaVersion", snapshot.SchemaVersion);
            writer.Name("input");
            WriteInput(writer, snapshot.Input);
            writer.Property("starCount", snapshot.StarCount);
            writer.Property("birthStarId", snapshot.BirthStarId);
            writer.Property("birthPlanetId", snapshot.BirthPlanetId);
            writer.Name("stars");
            writer.BeginArray();
            if (snapshot.Stars != null)
            {
                foreach (StarSnapshot star in snapshot.Stars)
                {
                    WriteStar(writer, star);
                }
            }
            writer.EndArray();
            if (p2Fragment != null)
            {
                writer.Name("p2");
                writer.RawValue(p2Fragment);
            }
            writer.EndObject();
            return writer.ToJson();
        }

        private const string HexDigits = "0123456789abcdef";
        internal static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        internal static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string Hash(string canonicalJson)
        {
            if (canonicalJson == null)
            {
                throw new ArgumentNullException("canonicalJson");
            }
            using (var sha = SHA256.Create())
            {
                byte[] bytes = StrictUtf8.GetBytes(canonicalJson);
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        public static string WriteInputFragment(GenerationInput input)
        {
            var writer = new DeterministicJsonWriter(512);
            WriteInput(writer, input);
            return writer.ToJson();
        }

        /// <summary>
        /// Diagnostic-only input: non-finite numbers are explicit JSON strings.
        /// Canonical snapshots and WriteInputFragment remain strict.
        /// </summary>
        public static string WriteDiagnosticInputFragment(GenerationInput input)
        {
            var writer = new DeterministicJsonWriter(512, allowNonFiniteNumbers: true);
            WriteInput(writer, input);
            return writer.ToJson();
        }

        public static string ToHex(byte[] bytes)
        {
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                chars[i * 2] = HexDigits[b >> 4];
                chars[i * 2 + 1] = HexDigits[b & 0xF];
            }
            return new string(chars);
        }

        private static void WriteInput(DeterministicJsonWriter writer, GenerationInput input)
        {
            writer.BeginObject();
            if (input == null)
            {
                writer.EndObject();
                return;
            }
            writer.Property("algorithmVersion", input.AlgorithmVersion);
            writer.Property("seed", input.Seed);
            writer.Property("requestedStarCount", input.RequestedStarCount);
            writer.Property("resourceMultiplier", input.ResourceMultiplier);
            writer.IntArray("requestedThemeIds", input.RequestedThemeIds);
            writer.IntArray("effectiveThemeIds", input.EffectiveThemeIds);
            writer.PropertyOrNull("creationVersion", input.CreationVersion);
            writer.Property("starNameLcid", input.StarNameLcid);
            writer.Property("playerProto", input.PlayerProto);
            writer.Property("isPeaceMode", input.IsPeaceMode);
            writer.Property("isSandboxMode", input.IsSandboxMode);
            writer.Name("combat");
            writer.BeginObject();
            if (input.Combat != null)
            {
                writer.Property("aggressiveness", input.Combat.Aggressiveness);
                writer.Property("initialLevel", input.Combat.InitialLevel);
                writer.Property("initialGrowth", input.Combat.InitialGrowth);
                writer.Property("initialColonize", input.Combat.InitialColonize);
                writer.Property("maxDensity", input.Combat.MaxDensity);
                writer.Property("growthSpeedFactor", input.Combat.GrowthSpeedFactor);
                writer.Property("powerThreatFactor", input.Combat.PowerThreatFactor);
                writer.Property("battleThreatFactor", input.Combat.BattleThreatFactor);
                writer.Property("battleExpFactor", input.Combat.BattleExpFactor);
            }
            writer.EndObject();
            writer.EndObject();
        }

        private static void WriteStar(DeterministicJsonWriter writer, StarSnapshot star)
        {
            writer.BeginObject();
            if (star == null)
            {
                writer.EndObject();
                return;
            }
            writer.Property("id", star.Id);
            writer.Property("index", star.Index);
            writer.Property("seed", star.Seed);
            writer.PropertyOrNull("type", star.Type);
            writer.PropertyOrNull("spectralType", star.SpectralType);
            writer.Property("positionX", star.X);
            writer.Property("positionY", star.Y);
            writer.Property("positionZ", star.Z);
            writer.Property("mass", star.Mass);
            writer.Property("lifetime", star.Lifetime);
            writer.Property("age", star.Age);
            writer.Property("temperature", star.Temperature);
            writer.Property("luminosity", star.Luminosity);
            writer.Property("radius", star.Radius);
            writer.Property("habitableRadius", star.HabitableRadius);
            writer.Property("lightBalanceRadius", star.LightBalanceRadius);
            writer.Property("dysonRadius", star.DysonRadius);
            writer.Property("orbitScaler", star.OrbitScaler);
            writer.Property("resourceCoefficient", star.ResourceCoefficient);
            writer.Property("safetyFactor", star.SafetyFactor);
            writer.Property("initialHiveCount", star.InitialHiveCount);
            writer.Property("maxHiveCount", star.MaxHiveCount);
            writer.Property("planetCount", star.PlanetCount);
            writer.Property("galaxyBackReferenceValid", star.GalaxyBackReferenceValid);
            writer.Name("astro");
            writer.BeginObject();
            writer.Property("present", star.AstroPresent);
            writer.Property("recordId", star.AstroRecordId);
            writer.PropertyOrNull("type", star.AstroType);
            writer.Property("parentId", star.AstroParentId);
            writer.Property("radius", star.AstroRadius);
            writer.EndObject();
            writer.Name("graphNode");
            writer.BeginObject();
            writer.Property("present", star.GraphNodePresent);
            writer.Property("index", star.GraphNodeIndex);
            writer.Property("positionX", star.GraphNodeX);
            writer.Property("positionY", star.GraphNodeY);
            writer.Property("positionZ", star.GraphNodeZ);
            writer.EndObject();
            writer.Name("planets");
            writer.BeginArray();
            if (star.Planets != null)
            {
                foreach (PlanetSnapshot planet in star.Planets)
                {
                    WritePlanet(writer, planet);
                }
            }
            writer.EndArray();
            writer.EndObject();
        }

        private static void WritePlanet(DeterministicJsonWriter writer, PlanetSnapshot planet)
        {
            writer.BeginObject();
            if (planet == null)
            {
                writer.EndObject();
                return;
            }
            writer.Property("id", planet.Id);
            writer.Property("index", planet.Index);
            writer.Property("seed", planet.Seed);
            writer.Property("infoSeed", planet.InfoSeed);
            writer.Property("hostStarId", planet.HostStarId);
            writer.Property("parentPlanetId", planet.ParentPlanetId);
            writer.Property("number", planet.Number);
            writer.Property("orbitAround", planet.OrbitAround);
            writer.Property("orbitIndex", planet.OrbitIndex);
            writer.PropertyOrNull("type", planet.Type);
            writer.PropertyOrNull("singularity", planet.Singularity);
            writer.Property("theme", planet.Theme);
            writer.Property("themeResolvable", planet.ThemeResolvable);
            writer.Property("algorithmId", planet.AlgorithmId);
            writer.Property("style", planet.Style);
            writer.Property("precision", planet.Precision);
            writer.Property("segment", planet.Segment);
            writer.Property("radius", planet.Radius);
            writer.Property("scale", planet.Scale);
            writer.Property("realRadius", planet.RealRadius);
            writer.Property("sunDistance", planet.SunDistance);
            writer.Property("orbitRadius", planet.OrbitRadius);
            writer.Property("orbitInclination", planet.OrbitInclination);
            writer.Property("orbitLongitude", planet.OrbitLongitude);
            writer.Property("orbitalPeriod", planet.OrbitalPeriod);
            writer.Property("orbitPhase", planet.OrbitPhase);
            writer.Property("obliquity", planet.Obliquity);
            writer.Property("rotationPeriod", planet.RotationPeriod);
            writer.Property("rotationPhase", planet.RotationPhase);
            writer.Property("modX", planet.ModX);
            writer.Property("modY", planet.ModY);
            writer.Property("windStrength", planet.WindStrength);
            writer.Property("luminosity", planet.Luminosity);
            writer.Property("waterHeight", planet.WaterHeight);
            writer.Property("waterItemId", planet.WaterItemId);
            writer.Property("gasTotalHeat", planet.GasTotalHeat);
            writer.Name("gas");
            writer.BeginObject();
            writer.IntArray("items", planet.GasItems);
            writer.DoubleArray("speeds", planet.GasSpeeds);
            writer.DoubleArray("heats", planet.GasHeatValues);
            writer.EndObject();
            writer.Name("astro");
            writer.BeginObject();
            writer.Property("present", planet.AstroPresent);
            writer.Property("recordId", planet.AstroRecordId);
            writer.PropertyOrNull("type", planet.AstroType);
            writer.Property("parentId", planet.AstroParentId);
            writer.Property("radius", planet.AstroRadius);
            writer.EndObject();
            writer.Name("backReferences");
            writer.BeginObject();
            writer.Property("hostStar", planet.HostStarBackReferenceValid);
            writer.Property("galaxy", planet.GalaxyBackReferenceValid);
            writer.Property("parentPlanetNull", planet.ParentPlanetReferenceNull);
            writer.Property("parentPlanet", planet.ParentPlanetBackReferenceValid);
            writer.EndObject();
            writer.EndObject();
        }
    }
}
