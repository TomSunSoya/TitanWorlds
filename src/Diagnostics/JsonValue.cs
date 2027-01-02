using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TitanWorlds.Diagnostics
{
    /// <summary>
    /// Minimal strict JSON reader/writer used for the versioned P2 profile and save
    /// contract. It is deliberately independent of Unity JSON helpers so the same
    /// parser is exercised by the pure unit tests. Only the JSON subset needed by
    /// the documented schemas is accepted. Retained objects reject duplicate
    /// names and preserve member order for schema checks and serialization.
    /// </summary>
    public sealed class JsonValue
    {
        public enum Kind { Null, Bool, Number, String, Array, Object }

        public Kind Type { get; private set; }
        public bool BoolValue { get; private set; }
        public double NumberValue { get; private set; }
        public string StringValue { get; private set; }
        public List<JsonValue> Items { get; private set; }
        public List<KeyValuePair<string, JsonValue>> Members { get; private set; }

        public static JsonValue Null() { return new JsonValue { Type = Kind.Null }; }
        public static JsonValue Bool(bool value) { return new JsonValue { Type = Kind.Bool, BoolValue = value }; }
        public static JsonValue Number(double value) { return new JsonValue { Type = Kind.Number, NumberValue = value }; }
        public static JsonValue String(string value) { return new JsonValue { Type = Kind.String, StringValue = value ?? "" }; }
        public static JsonValue Array(List<JsonValue> items) { return new JsonValue { Type = Kind.Array, Items = items ?? new List<JsonValue>() }; }
        internal static JsonValue Object(int capacity) => Object(new List<KeyValuePair<string, JsonValue>>(capacity));
        public static JsonValue Object(List<KeyValuePair<string, JsonValue>> members)
        {
            return new JsonValue { Type = Kind.Object, Members = members ?? new List<KeyValuePair<string, JsonValue>>() };
        }

        public JsonValue Add(string name, JsonValue value)
        {
            if (Type != Kind.Object) throw new InvalidOperationException("not a JSON object");
            Members.Add(new KeyValuePair<string, JsonValue>(name, value));
            return this;
        }

        public bool Has(string name)
        {
            return TryGet(name, out _);
        }

        public bool TryGet(string name, out JsonValue value)
        {
            value = null;
            if (Type != Kind.Object) return false;
            foreach (var pair in Members)
            {
                if (pair.Key == name)
                {
                    value = pair.Value;
                    return true;
                }
            }
            return false;
        }

        public JsonValue Get(string name)
        {
            JsonValue value;
            if (!TryGet(name, out value)) throw new FormatException("missing JSON member: " + name);
            return value;
        }

        public int AsInt()
        {
            if (Type != Kind.Number) throw new FormatException("JSON number expected");
            double value = NumberValue;
            if (value != Math.Floor(value) || value < int.MinValue || value > int.MaxValue)
                throw new FormatException("JSON integer expected");
            return (int)value;
        }

        public long AsLong()
        {
            if (Type != Kind.Number) throw new FormatException("JSON number expected");
            double value = NumberValue;
            if (value != Math.Floor(value) || value < long.MinValue || value > long.MaxValue)
                throw new FormatException("JSON integer expected");
            return (long)value;
        }

        public double AsDouble()
        {
            if (Type != Kind.Number) throw new FormatException("JSON number expected");
            return NumberValue;
        }

        public bool AsBool()
        {
            if (Type != Kind.Bool) throw new FormatException("JSON boolean expected");
            return BoolValue;
        }

        public string AsString()
        {
            if (Type != Kind.String) throw new FormatException("JSON string expected");
            return StringValue;
        }

        public List<JsonValue> AsArray()
        {
            if (Type != Kind.Array) throw new FormatException("JSON array expected");
            return Items;
        }

        public int[] AsIntArrayOrNull()
        {
            if (Type == Kind.Null) return null;
            List<JsonValue> items = AsArray();
            var result = new int[items.Count];
            for (int i = 0; i < items.Count; i++) result[i] = items[i].AsInt();
            return result;
        }

        public static JsonValue Parse(string text)
        {
            return Parse(text, 64);
        }

        public static JsonValue Parse(string text, int maximumDepth) => Parse(text, maximumDepth, int.MaxValue);

        internal static JsonValue Parse(string text, int maximumDepth, int maximumRootMembers) =>
            ParseDocument(text, maximumDepth, Retain.All, maximumRootMembers);

        /// <summary>Keep root members and check nested syntax without building nested containers.</summary>
        internal static JsonValue ParseShallow(string text, int maximumDepth, int maximumRootMembers = int.MaxValue) =>
            ParseDocument(text, maximumDepth, Retain.Root, maximumRootMembers);

        internal sealed class RootMemberLimitException : FormatException
        {
            internal RootMemberLimitException() : base("Too many root JSON members.") { }
        }

        // What a parse keeps: everything, the root and its scalar members, a root member, or nothing.
        private enum Retain { All, Root, Member, None }

        private static JsonValue ParseDocument(string text, int maximumDepth, Retain retain, int maximumRootMembers)
        {
            if (text == null) throw new FormatException("JSON document is missing");
            int index = 0;
            JsonValue value = ParseValue(text, ref index, maximumDepth, retain, maximumRootMembers);
            SkipWhitespace(text, ref index);
            if (index != text.Length) throw new FormatException("trailing JSON data at offset " + index);
            return value;
        }

        private static JsonValue ParseValue(string text, ref int index, int remainingDepth, Retain retain,
            int maximumRootMembers = int.MaxValue)
        {
            SkipWhitespace(text, ref index);
            if (index >= text.Length) throw new FormatException("unexpected end of JSON");
            char c = text[index];
            switch (c)
            {
                case '{':
                case '[':
                    if (remainingDepth <= 0) throw new FormatException("JSON nesting is too deep.");
                    return c == '{'
                        ? ParseObject(text, ref index, remainingDepth - 1, retain, maximumRootMembers)
                        : ParseArray(text, ref index, remainingDepth - 1, retain);
                case '"':
                    string str = ParseString(text, ref index, retain != Retain.None);
                    return str == null ? null : JsonValue.String(str);
                case 't': Expect(text, ref index, "true"); return retain == Retain.None ? null : JsonValue.Bool(true);
                case 'f': Expect(text, ref index, "false"); return retain == Retain.None ? null : JsonValue.Bool(false);
                case 'n': Expect(text, ref index, "null"); return retain == Retain.None ? null : JsonValue.Null();
                default:
                    if (c == '-' || (c >= '0' && c <= '9'))
                    {
                        double number = ParseNumber(text, ref index);
                        return retain == Retain.None ? null : JsonValue.Number(number);
                    }
                    throw new FormatException("unexpected JSON character '" + c + "' at offset " + index);
            }
        }

        // Only the document root gets the caller's limit. Nested layouts and save contracts
        // have independent schemas. Discarded containers need no member list or name index.
        private static JsonValue ParseObject(string text, ref int index, int remainingDepth, Retain retain, int maximumMembers)
        {
            const int HashThreshold = 16;
            bool keep = retain == Retain.All || retain == Retain.Root;
            Retain child = retain == Retain.All ? Retain.All : retain == Retain.Root ? Retain.Member : Retain.None;
            var members = keep ? new List<KeyValuePair<string, JsonValue>>() : null;
            HashSet<string> names = null;
            index++; // {
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == '}') { index++; return Container(members, retain); }
            while (true)
            {
                SkipWhitespace(text, ref index);
                if (index >= text.Length || text[index] != '"') throw new FormatException("JSON object key expected at offset " + index);
                if (keep && members.Count >= maximumMembers) throw new RootMemberLimitException();
                string key = ParseString(text, ref index, keep);
                if (keep)
                {
                    if (names != null)
                    {
                        if (!names.Add(key)) throw new FormatException("duplicate JSON member: " + key);
                    }
                    else if (members.Count < HashThreshold)
                    {
                        for (int i = 0; i < members.Count; i++)
                            if (string.Equals(members[i].Key, key, StringComparison.Ordinal))
                                throw new FormatException("duplicate JSON member: " + key);
                    }
                    else
                    {
                        names = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < members.Count; i++) names.Add(members[i].Key);
                        if (!names.Add(key)) throw new FormatException("duplicate JSON member: " + key);
                    }
                }
                SkipWhitespace(text, ref index);
                if (index >= text.Length || text[index] != ':') throw new FormatException("JSON ':' expected at offset " + index);
                index++;
                JsonValue value = ParseValue(text, ref index, remainingDepth, child);
                if (keep) members.Add(new KeyValuePair<string, JsonValue>(key, value));
                SkipWhitespace(text, ref index);
                if (index >= text.Length) throw new FormatException("unterminated JSON object");
                if (text[index] == ',') { index++; continue; }
                if (text[index] == '}') { index++; return Container(members, retain); }
                throw new FormatException("JSON ',' or '}' expected at offset " + index);
            }
        }

        private static JsonValue ParseArray(string text, ref int index, int remainingDepth, Retain retain)
        {
            var items = retain == Retain.All ? new List<JsonValue>() : null;
            Retain child = retain == Retain.All ? Retain.All : Retain.None;
            index++; // [
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == ']') { index++; return Container(items, retain); }
            while (true)
            {
                JsonValue item = ParseValue(text, ref index, remainingDepth, child);
                if (retain == Retain.All) items.Add(item);
                SkipWhitespace(text, ref index);
                if (index >= text.Length) throw new FormatException("unterminated JSON array");
                if (text[index] == ',') { index++; continue; }
                if (text[index] == ']') { index++; return Container(items, retain); }
                throw new FormatException("JSON ',' or ']' expected at offset " + index);
            }
        }

        // The finished object: whole at All and Root, empty at Member, nothing at None.
        private static JsonValue Container(List<KeyValuePair<string, JsonValue>> members, Retain retain) =>
            retain == Retain.None ? null : JsonValue.Object(retain == Retain.Member ? null : members);

        private static JsonValue Container(List<JsonValue> items, Retain retain) =>
            retain == Retain.None ? null : JsonValue.Array(retain == Retain.All ? items : null);

        // Without keep the string is only validated: nothing is built and null is returned.
        private static string ParseString(string text, ref int index, bool keep)
        {
            int start = ++index; // skip opening quote
            StringBuilder sb = null;
            while (index < text.Length)
            {
                char c = text[index++];
                if (c == '"')
                {
                    int end = index - 1;
                    if (!keep) return null;
                    if (sb == null) return text.Substring(start, end - start);
                    return sb.ToString();
                }
                if (c < 0x20) throw new FormatException("unescaped JSON control character at offset " + (index - 1));
                if (c != '\\')
                {
                    sb?.Append(c);
                    continue;
                }
                if (keep && sb == null)
                {
                    sb = new StringBuilder();
                    int prefix = index - 1 - start;
                    if (prefix > 0) sb.Append(text, start, prefix);
                }
                if (index >= text.Length) throw new FormatException("unterminated JSON escape");
                char escape = text[index++];
                switch (escape)
                {
                    case '"': sb?.Append('"'); break;
                    case '\\': sb?.Append('\\'); break;
                    case '/': sb?.Append('/'); break;
                    case 'b': sb?.Append('\b'); break;
                    case 'f': sb?.Append('\f'); break;
                    case 'n': sb?.Append('\n'); break;
                    case 'r': sb?.Append('\r'); break;
                    case 't': sb?.Append('\t'); break;
                    case 'u':
                        if (index + 4 > text.Length) throw new FormatException("truncated JSON unicode escape");
                        // Exactly four hex digits, as JSON requires.
                        int code = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            char digit = text[index++];
                            if (!Uri.IsHexDigit(digit)) throw new FormatException("invalid JSON unicode escape");
                            code = code * 16 + Uri.FromHex(digit);
                        }
                        sb?.Append((char)code);
                        break;
                    default: throw new FormatException("invalid JSON escape '\\" + escape + "'");
                }
            }
            throw new FormatException("unterminated JSON string");
        }

        private static double ParseNumber(string text, ref int index)
        {
            int start = index;
            if (text[index] == '-') index++;
            if (index < text.Length && text[index] == '0') index++;
            else ReadDigits(text, ref index);
            // Common IDs, counts and seeds have already passed the integer
            // grammar. Up to 15 decimal digits fit exactly into a double.
            // Leave negative zero and any fraction/exponent to the runtime.
            int digits = text[start] == '-' ? start + 1 : start;
            if (index - digits <= 15 && (digits == start || text[digits] != '0') &&
                (index == text.Length || text[index] != '.' && text[index] != 'e' && text[index] != 'E'))
            {
                long integer = 0;
                for (int i = digits; i < index; i++) integer = integer * 10 + (text[i] - '0');
                return digits == start ? integer : -integer;
            }
            if (index < text.Length && text[index] == '.')
            {
                index++;
                ReadDigits(text, ref index);
            }
            if (index < text.Length && (text[index] == 'e' || text[index] == 'E'))
            {
                index++;
                if (index < text.Length && (text[index] == '+' || text[index] == '-')) index++;
                ReadDigits(text, ref index);
            }
            string slice = text.Substring(start, index - start);
            double value;
            if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new FormatException("invalid JSON number: " + slice);
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new FormatException("JSON numbers must be finite");
            return value;
        }

        private static void ReadDigits(string text, ref int index)
        {
            int start = index;
            while (index < text.Length && text[index] >= '0' && text[index] <= '9') index++;
            if (start == index) throw new FormatException("JSON digit expected at offset " + index);
        }

        private static void Expect(string text, ref int index, string literal)
        {
            if (index + literal.Length > text.Length || string.CompareOrdinal(text, index, literal, 0, literal.Length) != 0)
                throw new FormatException("invalid JSON literal at offset " + index);
            index += literal.Length;
        }

        private static void SkipWhitespace(string text, ref int index)
        {
            while (index < text.Length && (text[index] == ' ' || text[index] == '\t' || text[index] == '\r' || text[index] == '\n')) index++;
        }

        private enum Numbers { Canonical, VerifiedCanonical, Storage }

        public string ToJson(bool indented = false) => Encode(indented, Numbers.Canonical);

        // Preserve the canonical spelling used by all existing fingerprints. Only
        // persisted numbers need a spelling verified against this runtime's parser.
        internal string ToStorageJson(bool indented = false) => Encode(indented, Numbers.Storage);
        internal string ToVerifiedCanonicalJson() => Encode(false, Numbers.VerifiedCanonical);
        // Owned by a single preview. Only a successful exact round trip can add
        // a spelling. Never reuse this cache in the storage or legacy hash writers.
        internal sealed class VerifiedNumbers
        {
            private const int Limit = 256;
            private readonly Dictionary<double, string> _text = new Dictionary<double, string>(Limit);

            internal string Format(double value)
            {
                if (_text.TryGetValue(value, out string formatted)) return formatted;
                formatted = FormatNumber(value, Numbers.VerifiedCanonical);
                if (_text.Count < Limit) _text.Add(value, formatted);
                return formatted;
            }
        }

        // Owned by a single storage write call. Keyed by exact IEEE-754 bits so
        // -0.0 and +0.0 or adjacent doubles never collide. Never share across calls.
        private sealed class StorageNumbers
        {
            private const int Limit = 512;
            private readonly Dictionary<long, string> _text = new Dictionary<long, string>();

            internal string Format(double value)
            {
                long bits = BitConverter.DoubleToInt64Bits(value);
                if (_text.TryGetValue(bits, out string formatted)) return formatted;
                formatted = FormatNumber(value, Numbers.Storage);
                if (_text.Count < Limit) _text.Add(bits, formatted);
                return formatted;
            }
        }

        internal void AppendVerifiedCanonical(StringBuilder target, VerifiedNumbers verified) =>
            Write(target, false, 0, Numbers.VerifiedCanonical, verified);

        // Encode the last member first, at its normal nesting depth. The header
        // is only available after an independent I/O operation completes.
        internal Func<JsonValue, string> PrepareStorageMember(string name, out JsonValue restored)
        {
            var body = new StringBuilder();
            Write(body, true, 1, Numbers.Storage, null, new StorageNumbers());
            string payload = body.ToString();
            restored = Parse(payload, 63);
            return header =>
            {
                if (header.Type != Kind.Object || header.TryGet(name, out _))
                    throw new InvalidOperationException("Invalid JSON envelope.");
                var prefix = new StringBuilder("{");
                header.WriteMembers(prefix, true, 0, Numbers.Storage, null, new StorageNumbers());
                if (header.Members.Count > 0) prefix.Append(',');
                NewLine(prefix, true, 1);
                WriteString(prefix, name);
                prefix.Append(": ");
                return prefix.ToString() + payload + "\n}";
            };
        }

        // Compare the entire parsed value, including member order and exact
        // numeric bits. Canonical string comparisons can miss one-ULP changes.
        internal bool SameValue(JsonValue other)
        {
            if (Type != other.Type) return false;
            switch (Type)
            {
                case Kind.Null: return true;
                case Kind.Bool: return BoolValue == other.BoolValue;
                case Kind.String: return StringValue == other.StringValue;
                case Kind.Number: return BitConverter.DoubleToInt64Bits(NumberValue) ==
                    BitConverter.DoubleToInt64Bits(other.NumberValue);
                case Kind.Array:
                    if (Items.Count != other.Items.Count) return false;
                    for (int i = 0; i < Items.Count; i++)
                        if (!Items[i].SameValue(other.Items[i])) return false;
                    return true;
                case Kind.Object:
                    if (Members.Count != other.Members.Count) return false;
                    for (int i = 0; i < Members.Count; i++)
                        if (Members[i].Key != other.Members[i].Key ||
                            !Members[i].Value.SameValue(other.Members[i].Value)) return false;
                    return true;
                default: return false;
            }
        }

        // Equivalent to ToJson(false) == other.ToJson(false) without allocating
        // intermediate JSON strings for matching trees. Normalizes -0.0 and +0.0
        // and preserves member order and exact types.
        internal bool SameCanonical(JsonValue other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || Type != other.Type) return false;
            switch (Type)
            {
                case Kind.Null: return true;
                case Kind.Bool: return BoolValue == other.BoolValue;
                case Kind.String: return string.Equals(StringValue, other.StringValue, StringComparison.Ordinal);
                case Kind.Number: return SameCanonicalDouble(NumberValue, other.NumberValue);
                case Kind.Array:
                    if (Items.Count != other.Items.Count) return false;
                    for (int i = 0; i < Items.Count; i++)
                        if (!Items[i].SameCanonical(other.Items[i])) return false;
                    return true;
                case Kind.Object:
                    if (Members.Count != other.Members.Count) return false;
                    for (int i = 0; i < Members.Count; i++)
                        if (!string.Equals(Members[i].Key, other.Members[i].Key, StringComparison.Ordinal) ||
                            !Members[i].Value.SameCanonical(other.Members[i].Value)) return false;
                    return true;
                default: return false;
            }
        }

        internal static bool SameCanonicalNumber(JsonValue value, double expected) =>
            value != null && value.Type == Kind.Number && SameCanonicalDouble(value.NumberValue, expected);

        private static bool SameCanonicalDouble(double left, double right)
        {
            if (BitConverter.DoubleToInt64Bits(left) == BitConverter.DoubleToInt64Bits(right) || left == right)
                return true;
            if (double.IsNaN(left) && double.IsNaN(right)) return true;
            return FormatNumber(left, Numbers.Canonical) == FormatNumber(right, Numbers.Canonical);
        }

        private string Encode(bool indented, Numbers numbers)
        {
            var sb = new StringBuilder();
            Write(sb, indented, 0, numbers, null, numbers == Numbers.Storage ? new StorageNumbers() : null);
            return sb.ToString();
        }

        private void Write(StringBuilder sb, bool indented, int depth, Numbers numbers, VerifiedNumbers verified = null,
            StorageNumbers storage = null)
        {
            switch (Type)
            {
                case Kind.Null: sb.Append("null"); return;
                case Kind.Bool: sb.Append(BoolValue ? "true" : "false"); return;
                case Kind.String: WriteString(sb, StringValue); return;
                case Kind.Number:
                    sb.Append(verified != null && numbers == Numbers.VerifiedCanonical
                        ? verified.Format(NumberValue)
                        : storage != null && numbers == Numbers.Storage
                            ? storage.Format(NumberValue)
                            : FormatNumber(NumberValue, numbers));
                    return;
                case Kind.Array:
                    sb.Append('[');
                    for (int i = 0; i < Items.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        NewLine(sb, indented, depth + 1);
                        Items[i].Write(sb, indented, depth + 1, numbers, verified, storage);
                    }
                    if (Items.Count > 0) NewLine(sb, indented, depth);
                    sb.Append(']');
                    return;
                default:
                    sb.Append('{');
                    WriteMembers(sb, indented, depth, numbers, verified, storage);
                    if (Members.Count > 0) NewLine(sb, indented, depth);
                    sb.Append('}');
                    return;
            }
        }

        private void WriteMembers(StringBuilder sb, bool indented, int depth, Numbers numbers, VerifiedNumbers verified = null,
            StorageNumbers storage = null)
        {
            for (int i = 0; i < Members.Count; i++)
            {
                if (i > 0) sb.Append(',');
                NewLine(sb, indented, depth + 1);
                WriteString(sb, Members[i].Key);
                sb.Append(':');
                if (indented) sb.Append(' ');
                Members[i].Value.Write(sb, indented, depth + 1, numbers, verified, storage);
            }
        }

        // A contiguous group of fields in a canonical, unindented object.
        internal string CanonicalMembers()
        {
            if (Type != Kind.Object || Members.Count == 0)
                throw new InvalidOperationException("Expected a non-empty JSON object.");
            var sb = new StringBuilder();
            WriteMembers(sb, false, 0, Numbers.Canonical);
            return sb.ToString();
        }

        private static void NewLine(StringBuilder sb, bool indented, int depth)
        {
            if (!indented) return;
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        private static string FormatNumber(double value, Numbers numbers)
        {
            // Contract integers (including either sign of zero) have always been normalized.
            if (value == Math.Floor(value) && value >= -1e15 && value <= 1e15)
                return ((long)value).ToString(CultureInfo.InvariantCulture);
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            if (numbers == Numbers.Canonical || IsExact(value, text)) return text;

            // Unity Mono can round "R" to the adjacent double on input.
            string precise = value.ToString("G17", CultureInfo.InvariantCulture);
            if (IsExact(value, precise)) return numbers == Numbers.Storage ? precise : text;
            throw new FormatException("A save number cannot be read back exactly on this runtime.");
        }

        private static bool IsExact(double value, string text) =>
            !double.IsNaN(value) && !double.IsInfinity(value) &&
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            BitConverter.DoubleToInt64Bits(parsed) == BitConverter.DoubleToInt64Bits(value);

        private static void WriteString(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
