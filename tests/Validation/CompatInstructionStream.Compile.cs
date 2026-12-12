using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace TitanWorlds.ValidationTests
{
    internal static partial class CompatInstructionStream
    {
        // Compile the actual DSP control flow. Tests supply bindings only for
        // engine calls that need a Unity Player or a per-instance test fixture.
        internal static T Compile<T>(MethodInfo method, Func<IList, ILGenerator, MethodInfo, IList> transform = null,
            Func<MethodInfo, MethodInfo> substitute = null) where T : Delegate
        {
            var copy = new DynamicMethod(method.Name + "Validation", method.ReturnType,
                typeof(T).GetMethod("Invoke").GetParameters().Select(p => p.ParameterType).ToArray(),
                typeof(CompatInstructionStream), true);
            ILGenerator il = copy.GetILGenerator();
            var body = method.GetMethodBody();
            foreach (var local in body.LocalVariables) il.DeclareLocal(local.LocalType, local.IsPinned);
            var offsets = new Dictionary<int, object>();
            IList code = Read(method, offsets.Add);
            var boundaries = new Dictionary<object, Action>();
            foreach (var clause in body.ExceptionHandlingClauses)
            {
                if (clause.Flags != ExceptionHandlingClauseOptions.Finally)
                    throw new NotSupportedException("Unsupported native exception clause in " + method);
                boundaries.Add(offsets[clause.TryOffset], () => il.BeginExceptionBlock());
                boundaries.Add(offsets[clause.HandlerOffset], il.BeginFinallyBlock);
                boundaries.Add(offsets[clause.HandlerOffset + clause.HandlerLength], il.EndExceptionBlock);
            }
            if (transform != null) code = transform(code, il, method);
            var labels = code.Cast<object>().SelectMany(i => Labels(i).Cast<Label>()).ToDictionary(l => l, l => il.DefineLabel());
            foreach (object instruction in code)
            {
                if (boundaries.TryGetValue(instruction, out var enterOrLeave)) enterOrLeave();
                foreach (Label label in Labels(instruction)) il.MarkLabel(labels[label]);
                OpCode op = Opcode(instruction);
                object arg = Operand(instruction);
                if (arg is MethodInfo call)
                {
                    var replacement = substitute?.Invoke(call);
                    il.Emit(replacement == null ? op : OpCodes.Call, replacement ?? call);
                }
                else if (arg is Label label)
                {
                    // Transpilers can grow a native short branch beyond 127 bytes.
                    if (op.OperandType == OperandType.ShortInlineBrTarget)
                        op = (OpCode)typeof(OpCodes).GetField(op.Name.Substring(0, op.Name.Length - 2).Replace('.', '_'),
                            BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Static).GetValue(null);
                    il.Emit(op, labels[label]);
                }
                else if (arg is Label[] targets) il.Emit(op, targets.Select(l => labels[l]).ToArray());
                else if (op == OpCodes.Endfinally) continue; // EndExceptionBlock emits it.
                else if (arg == null) il.Emit(op);
                else il.Emit(op, (dynamic)arg);
            }
            return (T)copy.CreateDelegate(typeof(T));
        }
    }
}
