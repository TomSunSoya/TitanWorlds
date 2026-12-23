using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TitanWorlds.Compatibility
{
    /// <summary>
    /// Portable, metadata-independent method and field-shape fingerprints. Only
    /// digests and canonical signatures are published; raw IL never leaves this
    /// class. Every instruction operand that refers to metadata is replaced by
    /// its full type/member signature, and branch targets by instruction indices.
    /// </summary>
    public static class MethodFingerprint
    {
        public sealed class Result
        {
            public string Key = "";
            public string Digest = "";
            public string Error;
            public bool Valid => string.IsNullOrEmpty(Error) && Digest.Length != 0;
        }

        private sealed class Decoded
        {
            internal int Offset;
            internal OpCode Opcode;
            internal object Operand;
            internal int[] Targets;
        }

        private static readonly Dictionary<ushort, OpCode> OpCodeMap = BuildOpCodeMap();
        private static readonly string[] EmptyFields = new string[0];

        private static Dictionary<ushort, OpCode> BuildOpCodeMap()
        {
            var map = new Dictionary<ushort, OpCode>();
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.FieldType != typeof(OpCode)) continue;
                var code = (OpCode)field.GetValue(null);
                map[unchecked((ushort)code.Value)] = code;
            }
            return map;
        }

        public static string MethodKey(MethodBase method)
        {
            if (method == null) return "";
            Type declaring = method.DeclaringType;
            string owner = declaring == null ? "<module>" : TypeName(declaring);
            string name = method.IsConstructor ? (method.IsStatic ? ".cctor" : ".ctor") : method.Name;
            if (method.IsGenericMethodDefinition || method.IsGenericMethod)
                name += "``" + method.GetGenericArguments().Length;
            ParameterInfo[] parameters = method.GetParameters();
            var text = new StringBuilder(owner).Append("::").Append(name).Append('(');
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i != 0) text.Append(',');
                text.Append(TypeName(parameters[i].ParameterType));
            }
            return text.Append(')').ToString();
        }

        public static string TypeName(Type type)
        {
            if (type == null) return "null";
            if (type.IsByRef) return TypeName(type.GetElementType()) + "&";
            if (type.IsPointer) return TypeName(type.GetElementType()) + "*";
            if (type.IsArray)
            {
                int rank = type.GetArrayRank();
                string suffix = rank == 1 ? "[]" : "[" + new string(',', rank - 1) + "]";
                return TypeName(type.GetElementType()) + suffix;
            }
            if (type.IsGenericParameter)
                return (type.DeclaringMethod != null ? "!!" : "!") + type.GenericParameterPosition.ToString(CultureInfo.InvariantCulture);
            if (type.IsGenericType)
            {
                Type definition = type.GetGenericTypeDefinition();
                string name = definition.FullName ?? definition.Name;
                int tick = name.LastIndexOf('`');
                if (tick >= 0 && (tick == name.Length - 2 || tick == name.Length - 3))
                    name = name.Substring(0, tick);
                Type[] arguments = type.GetGenericArguments();
                return name + "<" + string.Join(",", arguments.Select(TypeName)) + ">";
            }
            string full = type.FullName ?? type.Name;
            return full;
        }

        public static Result Compute(MethodBase method)
        {
            var result = new Result();
            if (method == null)
            {
                result.Error = "method not found";
                return result;
            }
            result.Key = MethodKey(method);
            try
            {
                MethodBody body = method.GetMethodBody();
                if (body == null)
                {
                    result.Error = "method has no IL body";
                    return result;
                }
                byte[] bytes = body.GetILAsByteArray();
                if (bytes == null)
                {
                    result.Error = "method IL bytes are unavailable";
                    return result;
                }
                List<Decoded> instructions = Decode(method, bytes);
                var offsets = new Dictionary<int, int>();
                for (int i = 0; i < instructions.Count; i++) offsets[instructions[i].Offset] = i;

                var canonical = new StringBuilder();
                canonical.Append("sig|").Append(MethodKey(method)).Append('|')
                    .Append(TypeName(method is MethodInfo info ? info.ReturnType : typeof(void))).Append('|')
                    .Append(method.IsStatic ? "static" : "instance").Append('|')
                    .Append(method.IsVirtual ? "virtual" : "direct").Append('|')
                    .Append(method.IsAbstract ? "abstract" : "concrete").Append('\n');
                canonical.Append("locals|").Append(body.InitLocals ? "init" : "zero").Append('|');
                foreach (LocalVariableInfo local in body.LocalVariables)
                    canonical.Append(TypeName(local.LocalType)).Append(local.IsPinned ? " pinned;" : ";");
                canonical.Append('\n');

                for (int i = 0; i < instructions.Count; i++)
                {
                    Decoded item = instructions[i];
                    canonical.Append(i).Append(':').Append(item.Opcode.Name);
                    if (item.Targets != null)
                    {
                        canonical.Append(" [");
                        for (int t = 0; t < item.Targets.Length; t++)
                        {
                            if (t != 0) canonical.Append(',');
                            if (!offsets.TryGetValue(item.Targets[t], out int target))
                            {
                                result.Error = "branch target is not an instruction boundary at " + i;
                                return result;
                            }
                            canonical.Append(target.ToString(CultureInfo.InvariantCulture));
                        }
                        canonical.Append(']');
                    }
                    else if (item.Opcode.OperandType != OperandType.InlineNone)
                    {
                        string operand = CanonicalOperand(method, item.Opcode.OperandType, item.Operand, offsets);
                        canonical.Append(' ').Append(operand);
                    }
                    canonical.Append('\n');
                }

                var clauses = new List<string>();
                var handlerOffsets = new Dictionary<int, int>(offsets);
                handlerOffsets[bytes.Length] = instructions.Count; // exclusive method end
                foreach (ExceptionHandlingClause clause in body.ExceptionHandlingClauses)
                {
                    if (!offsets.TryGetValue(clause.TryOffset, out int tryStart) ||
                        !offsets.TryGetValue(clause.HandlerOffset, out int handlerStart))
                    {
                        result.Error = "exception handler boundary is not an instruction";
                        return result;
                    }
                    if (!handlerOffsets.TryGetValue(clause.TryOffset + clause.TryLength, out int tryEnd) ||
                        !handlerOffsets.TryGetValue(clause.HandlerOffset + clause.HandlerLength, out int handlerEnd))
                    {
                        result.Error = "exception handler end is not an instruction boundary";
                        return result;
                    }
                    string filter = clause.Flags == ExceptionHandlingClauseOptions.Filter
                        ? "@" + OffsetIndex(offsets, clause.FilterOffset, result)
                        : "";
                    if (filter == null) return result;
                    string catchType = clause.Flags == ExceptionHandlingClauseOptions.Clause
                        ? TypeName(clause.CatchType)
                        : "";
                    clauses.Add("try=" + tryStart + ".." + tryEnd + ";kind=" + clause.Flags +
                        ";handler=" + handlerStart + ".." + handlerEnd + ";catch=" + catchType + filter);
                }
                clauses.Sort(StringComparer.Ordinal);
                canonical.Append("handlers|").Append(string.Join("|", clauses)).Append('\n');
                result.Digest = Sha256(canonical.ToString());
                return result;
            }
            catch (Exception e)
            {
                result.Error = "decode failed: " + e.GetType().Name + ": " + e.Message;
                return result;
            }
        }

        private static string OffsetIndex(Dictionary<int, int> offsets, int offset, Result result)
        {
            if (offsets.TryGetValue(offset, out int index)) return index.ToString(CultureInfo.InvariantCulture);
            result.Error = "filter boundary is not an instruction";
            return null;
        }

        private static List<Decoded> Decode(MethodBase method, byte[] bytes)
        {
            var result = new List<Decoded>();
            int offset = 0;
            while (offset < bytes.Length)
            {
                int start = offset;
                ushort value = bytes[offset++];
                if (value == 0xfe)
                {
                    if (offset >= bytes.Length) throw new InvalidOperationException("truncated two-byte opcode");
                    value = (ushort)(0xfe00 | bytes[offset++]);
                }
                if (!OpCodeMap.TryGetValue(value, out OpCode opcode))
                    throw new InvalidOperationException("unknown opcode 0x" + value.ToString("x4", CultureInfo.InvariantCulture));
                object operand = null;
                int[] targets = null;
                var item = new Decoded { Offset = start, Opcode = opcode };
                Type[] typeArgs = method.DeclaringType?.GetGenericArguments();
                Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
                switch (opcode.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineI:
                        operand = opcode == OpCodes.Ldc_I4_S ? (object)(int)(sbyte)bytes[offset] : unchecked((byte)bytes[offset]);
                        offset += 1; break;
                    case OperandType.ShortInlineVar:
                        operand = (int)bytes[offset]; offset += 1; break;
                    case OperandType.InlineVar:
                        operand = (int)BitConverter.ToUInt16(bytes, offset); offset += 2; break;
                    case OperandType.InlineI:
                        operand = BitConverter.ToInt32(bytes, offset); offset += 4; break;
                    case OperandType.InlineI8:
                        operand = BitConverter.ToInt64(bytes, offset); offset += 8; break;
                    case OperandType.ShortInlineR:
                        operand = BitConverter.ToSingle(bytes, offset); offset += 4; break;
                    case OperandType.InlineR:
                        operand = BitConverter.ToDouble(bytes, offset); offset += 8; break;
                    case OperandType.ShortInlineBrTarget:
                        targets = new[] { offset + 1 + (sbyte)bytes[offset] };
                        offset += 1; break;
                    case OperandType.InlineBrTarget:
                        targets = new[] { offset + 4 + BitConverter.ToInt32(bytes, offset) };
                        offset += 4; break;
                    case OperandType.InlineSwitch:
                        int count = BitConverter.ToInt32(bytes, offset);
                        if (count < 0 || count > (bytes.Length - offset) / 4) throw new InvalidOperationException("invalid switch table");
                        offset += 4;
                        int baseOffset = offset + count * 4;
                        targets = new int[count];
                        for (int i = 0; i < count; i++)
                            targets[i] = baseOffset + BitConverter.ToInt32(bytes, offset + i * 4);
                        offset += count * 4;
                        break;
                    case OperandType.InlineString:
                        operand = method.Module.ResolveString(BitConverter.ToInt32(bytes, offset));
                        offset += 4; break;
                    case OperandType.InlineSig:
                        operand = method.Module.ResolveSignature(BitConverter.ToInt32(bytes, offset));
                        offset += 4; break;
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineType:
                    case OperandType.InlineTok:
                        operand = method.Module.ResolveMember(BitConverter.ToInt32(bytes, offset), typeArgs, methodArgs);
                        offset += 4; break;
                    default:
                        throw new InvalidOperationException("unsupported operand type " + opcode.OperandType);
                }
                item.Operand = operand;
                item.Targets = targets;
                result.Add(item);
            }
            if (result.Count == 0) throw new InvalidOperationException("empty method body");
            return result;
        }

        private static string CanonicalOperand(MethodBase context, OperandType kind, object operand,
            Dictionary<int, int> offsets)
        {
            switch (kind)
            {
                case OperandType.ShortInlineBrTarget:
                case OperandType.InlineBrTarget:
                case OperandType.InlineSwitch:
                    // Branch operands are emitted through Targets instead.
                    return "";
                case OperandType.InlineString:
                    return "str:" + Escape((string)operand);
                case OperandType.ShortInlineI:
                case OperandType.InlineI:
                    return "i:" + Convert.ToInt64(operand, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case OperandType.InlineI8:
                    return "i8:" + ((long)operand).ToString(CultureInfo.InvariantCulture);
                case OperandType.ShortInlineR:
                    return "r4:" + BitConverter.ToInt32(BitConverter.GetBytes((float)operand), 0)
                        .ToString("x8", CultureInfo.InvariantCulture);
                case OperandType.InlineR:
                    return "r8:" + BitConverter.ToInt64(BitConverter.GetBytes((double)operand), 0)
                        .ToString("x16", CultureInfo.InvariantCulture);
                case OperandType.ShortInlineVar:
                case OperandType.InlineVar:
                    return "var:" + Convert.ToInt32(operand, CultureInfo.InvariantCulture);
                case OperandType.InlineSig:
                    return "sig:" + Hex((byte[])operand);
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    return MemberOperand(operand);
                default:
                    throw new InvalidOperationException("operand kind " + kind + " cannot be canonicalized");
            }
        }

        private static string MemberOperand(object operand)
        {
            if (operand is MethodBase method)
            {
                string prefix = method.IsConstructor ? "ctor:" : "method:";
                return prefix + MethodKey(method) + ":" + TypeName(method is MethodInfo info ? info.ReturnType : typeof(void));
            }
            if (operand is FieldInfo field)
                return "field:" + TypeName(field.DeclaringType) + "::" + field.Name + ":" +
                    TypeName(field.FieldType) + ":" + (field.IsStatic ? "static" : "instance");
            if (operand is Type type) return "type:" + TypeName(type);
            throw new InvalidOperationException("unsupported metadata operand " + (operand?.GetType().FullName ?? "null"));
        }

        private static string Escape(string value)
        {
            var text = new StringBuilder();
            foreach (char c in value ?? "")
            {
                if (c == '\\') text.Append("\\\\");
                else if (c == '\n') text.Append("\\n");
                else if (c == '\r') text.Append("\\r");
                else if (c == '\t') text.Append("\\t");
                else if (c < 32 || c > 126) text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else text.Append(c);
            }
            return text.ToString();
        }

        // ---- Field/type layout shapes -----------------------------------------

        public sealed class ShapeResult
        {
            public string Key = "";
            public string Digest = "";
            public string Error;
            public bool Valid => string.IsNullOrEmpty(Error) && Digest.Length != 0;
        }

        public static string ShapeKey(Type type, IEnumerable<string> fields) =>
            TypeName(type) + "{" + string.Join(",", fields ?? EmptyFields) + "}";

        /// <summary>
        /// Digest of declared field ordering and layout for the selected field names.
        /// A reorder, insertion, type change, static flip or layout attribute change
        /// changes the digest.
        /// </summary>
        public static string DescribeFieldShape(Type type, IEnumerable<string> fieldNames, out string error)
        {
            error = null;
            string[] names = (fieldNames ?? EmptyFields).ToArray();
            if (type == null)
            {
                error = "type not found";
                return null;
            }
            try
            {
                var canonical = new StringBuilder();
                canonical.Append("type|").Append(TypeName(type)).Append('|')
                    .Append(TypeName(type.BaseType)).Append('|').Append(type.IsValueType ? "struct" : "class").Append('|')
                    .Append(TypeName(type.DeclaringType)).Append('\n');
                canonical.Append("layout|").Append((int)(type.Attributes & TypeAttributes.LayoutMask)).Append('|');
                string explicitLayout = "";
                foreach (CustomAttributeData data in type.GetCustomAttributesData())
                {
                    if (data.AttributeType.FullName != "System.Runtime.InteropServices.StructLayoutAttribute") continue;
                    var layoutParts = new List<string>();
                    foreach (CustomAttributeTypedArgument arg in data.ConstructorArguments)
                        layoutParts.Add(Convert.ToString(arg.Value, CultureInfo.InvariantCulture));
                    foreach (CustomAttributeNamedArgument arg in data.NamedArguments.OrderBy(a => a.MemberName, StringComparer.Ordinal))
                        layoutParts.Add(arg.MemberName + "=" + Convert.ToString(arg.TypedValue.Value, CultureInfo.InvariantCulture));
                    explicitLayout = string.Join(",", layoutParts);
                    break;
                }
                canonical.Append(explicitLayout).Append('\n');
                FieldInfo[] all = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
                // Different CLR runtimes enumerate reflection fields in different
                // orders. Metadata row order (normalized to dense ordinals) is stable
                // across them and still detects field insertion or reordering.
                Array.Sort(all, (left, right) => left.MetadataToken.CompareTo(right.MetadataToken));
                var byName = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);
                var ordinal = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < all.Length; i++)
                {
                    if (!byName.ContainsKey(all[i].Name))
                    {
                        byName[all[i].Name] = all[i];
                        ordinal[all[i].Name] = i;
                    }
                }
                foreach (string name in names)
                {
                    if (!byName.TryGetValue(name, out FieldInfo field))
                    {
                        error = "field " + TypeName(type) + "." + name + " not found";
                        return null;
                    }
                    string constant = "";
                    if (field.IsLiteral)
                    {
                        object value = field.GetRawConstantValue();
                        constant = value == null ? "null" : Convert.ToString(value, CultureInfo.InvariantCulture);
                    }
                    canonical.Append("field|").Append(ordinal[name]).Append('|').Append(name).Append('|')
                        .Append(field.IsStatic ? "static" : "instance").Append('|')
                        .Append(field.IsLiteral ? "const:" + constant : "").Append('|')
                        .Append(field.IsInitOnly ? "readonly" : "").Append('|')
                        .Append(TypeName(field.FieldType)).Append('\n');
                }
                return canonical.ToString();
            }
            catch (Exception e)
            {
                error = "shape decode failed: " + e.GetType().Name + ": " + e.Message;
                return null;
            }
        }

        public static ShapeResult ComputeFieldShape(Type type, IEnumerable<string> fieldNames)
        {
            string[] names = (fieldNames ?? EmptyFields).ToArray();
            var result = new ShapeResult { Key = ShapeKey(type, names) };
            string text = DescribeFieldShape(type, names, out string error);
            if (text == null)
            {
                result.Error = error;
                return result;
            }
            result.Digest = Sha256(text);
            return result;
        }

        public static string Sha256(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                return Hex(hash);
            }
        }

        private static string Hex(byte[] bytes)
        {
            var text = new StringBuilder(bytes.Length * 2);
            foreach (byte value in bytes) text.Append(value.ToString("x2", CultureInfo.InvariantCulture));
            return text.ToString();
        }
    }
}
