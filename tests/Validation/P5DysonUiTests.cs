using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class P5DysonUiTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("P5 native Dyson UI fallback replaces only nine verified star-zero indices", WithReferences(TransformNativeFallbacks));
            run("P5 native Dyson UI fallback refuses an unexpected method shape", WithReferences(RejectChangedShape));
        }

        internal static Action WithReferences(Action action) => () =>
        {
            string managed = AppContext.GetData("TitanWorlds.Validation.ManagedDirectory") as string;
            string bepinex = AppContext.GetData("TitanWorlds.Validation.BepInExCore") as string;
            if (string.IsNullOrEmpty(managed) || !Directory.Exists(managed) ||
                string.IsNullOrEmpty(bepinex) || !Directory.Exists(bepinex))
            {
                throw new InvalidOperationException(
                    "Pass -p:GameCopy=<path-to-dsp-copy> and -p:BepInExCore=<path-to-bepinex-core> when building ValidationTests.");
            }
            Assembly Resolve(AssemblyLoadContext context, AssemblyName name)
            {
                foreach (string folder in new[] { managed, bepinex })
                {
                    string path = Path.Combine(folder, name.Name + ".dll");
                    if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
                }
                return null;
            }
            AssemblyLoadContext.Default.Resolving += Resolve;
            try
            {
                InitializeBepInExPaths(managed);
                action();
            }
            finally { AssemblyLoadContext.Default.Resolving -= Resolve; }
        };

        private static void InitializeBepInExPaths(string managed)
        {
            if (!string.IsNullOrEmpty(BepInEx.Paths.ConfigPath)) return;
            try
            {
                string root = Path.Combine(Path.GetTempPath(),
                    "tw-validation-bepinex-" + System.Diagnostics.Process.GetCurrentProcess().Id);
                MethodInfo setter = typeof(BepInEx.Paths).GetMethod("SetExecutablePath",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                setter?.Invoke(null, new object[] { "tw-validation.exe", root, managed, new[] { managed } });
            }
            catch
            {
                // Synthetic BepInEx paths are only needed by registry tests.
            }
        }

        internal static IList OriginalInstructions(MethodBase method)
        {
            Assembly harmony = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony"));
            Type instruction = harmony.GetType("HarmonyLib.CodeInstruction", true);
            IList result = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(instruction));
            var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null))
                .ToDictionary(op => unchecked((ushort)op.Value));
            byte[] bytes = method.GetMethodBody().GetILAsByteArray();
            int offset = 0;
            while (offset < bytes.Length)
            {
                ushort value = bytes[offset++];
                if (value == 0xfe) value = (ushort)(0xfe00 | bytes[offset++]);
                OpCode opcode = opcodes[value];
                object operand = ReadOperand(method, opcode.OperandType, bytes, ref offset);
                result.Add(Activator.CreateInstance(instruction, new[] { (object)opcode, operand }));
            }
            return result;
        }

        private static object ReadOperand(MethodBase method, OperandType kind, byte[] bytes, ref int offset)
        {
            int start = offset;
            switch (kind)
            {
                case OperandType.InlineNone: return null;
                case OperandType.ShortInlineI: offset++; return (sbyte)bytes[start];
                case OperandType.ShortInlineVar: offset++; return bytes[start];
                case OperandType.InlineVar: offset += 2; return BitConverter.ToUInt16(bytes, start);
                case OperandType.InlineI: offset += 4; return BitConverter.ToInt32(bytes, start);
                case OperandType.InlineI8: offset += 8; return BitConverter.ToInt64(bytes, start);
                case OperandType.ShortInlineR: offset += 4; return BitConverter.ToSingle(bytes, start);
                case OperandType.InlineR: offset += 8; return BitConverter.ToDouble(bytes, start);
                case OperandType.ShortInlineBrTarget: offset++; return offset + (sbyte)bytes[start];
                case OperandType.InlineBrTarget: offset += 4; return offset + BitConverter.ToInt32(bytes, start);
                case OperandType.InlineSwitch:
                    int count = BitConverter.ToInt32(bytes, start);
                    offset += 4 + count * 4;
                    var targets = new int[count];
                    for (int i = 0; i < count; i++) targets[i] = offset + BitConverter.ToInt32(bytes, start + 4 + i * 4);
                    return targets;
                case OperandType.InlineString:
                    offset += 4;
                    return method.Module.ResolveString(BitConverter.ToInt32(bytes, start));
                case OperandType.InlineSig:
                    offset += 4;
                    return method.Module.ResolveSignature(BitConverter.ToInt32(bytes, start));
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    offset += 4;
                    return method.Module.ResolveMember(BitConverter.ToInt32(bytes, start),
                        method.DeclaringType.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null);
                default: throw new InvalidOperationException("Unsupported native IL operand: " + kind);
            }
        }

        private static void TransformNativeFallbacks()
        {
            MethodInfo transform = typeof(VirtualAnchorDysonUi).GetMethod("UseOrdinaryFallback", BindingFlags.NonPublic | BindingFlags.Static);
            int total = 0;
            foreach (string name in new[] { "ResetDysonComboBox", "RefreshDysonComboBox", "UpdateViewStar", "_OnOpen" })
            {
                MethodInfo method = name == "_OnOpen"
                    ? typeof(UIDysonEditor).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    : typeof(UIDETopFunction).GetMethod(name, Type.EmptyTypes);
                IList original = OriginalInstructions(method);
                Type instruction = original[0].GetType();
                FieldInfo opcode = instruction.GetField("opcode"), operand = instruction.GetField("operand");
                var before = original.Cast<object>().Select(code => (Op: (OpCode)opcode.GetValue(code), Value: operand.GetValue(code))).ToArray();
                IList result;
                try { result = (IList)transform.Invoke(null, new object[] { original, method }); }
                catch (TargetInvocationException error)
                { throw new Exception("Production transform failed: " + error.InnerException); }
                Check(result.Count == before.Length, "transform retains native instruction count and control flow");
                int changed = 0;
                for (int i = 0; i < result.Count; i++)
                {
                    OpCode after = (OpCode)opcode.GetValue(result[i]);
                    object value = operand.GetValue(result[i]);
                    if (after == before[i].Op && Equals(value, before[i].Value)) continue;
                    Check(before[i].Op == OpCodes.Ldc_I4_0 && after == OpCodes.Call &&
                        value is MethodInfo replacement && replacement.DeclaringType == typeof(VirtualAnchorDysonUi) &&
                        replacement.Name == nameof(VirtualAnchorDysonUi.PreferredStarIndex),
                        "only a hard-coded native star index is replaced by the scoped fallback helper");
                    changed++;
                }
                Check(changed == (name == "_OnOpen" ? 1 : name == "UpdateViewStar" ? 2 : 3),
                    "all expected native fallback sites are covered");
                total += changed;
            }
            Check(total == 9, "all native initialization and opening fallback paths are guarded");
        }

        private static void RejectChangedShape()
        {
            MethodInfo source = typeof(UIDETopFunction).GetMethod("ResetDysonComboBox", Type.EmptyTypes);
            IList code = OriginalInstructions(source);
            FieldInfo operand = code[0].GetType().GetField("operand");
            for (int i = 1; i < code.Count; i++)
                if (operand.GetValue(code[i]) is MethodInfo method && method.Name == nameof(GameData.CreateDysonSphere))
                {
                    code.RemoveAt(i - 1);
                    break;
                }
            MethodInfo transform = typeof(VirtualAnchorDysonUi).GetMethod("UseOrdinaryFallback", BindingFlags.NonPublic | BindingFlags.Static);
            try { transform.Invoke(null, new object[] { code, source }); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { return; }
            catch (TargetInvocationException error)
            { throw new Exception("Production transform failed: " + error.InnerException); }
            throw new Exception("An unexpected native fallback body was accepted.");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
    }
}
