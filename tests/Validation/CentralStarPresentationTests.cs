using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralStarPresentationTests
    {
        internal static void Register(Action<string, Action> run) => run(
            "central rendering changes only the two native star fields and the natural sunlight direction",
            P5DysonUiTests.WithReferences(ExactVisualTranspilers));

        private static void ExactVisualTranspilers()
        {
            const BindingFlags native = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            MethodInfo update = typeof(StarSimulator).GetMethod(nameof(StarSimulator.UpdateUniversalPosition),
                new[] { typeof(Vector3), typeof(VectorLF3), typeof(Vector3), typeof(Quaternion) });
            MethodInfo late = typeof(StarSimulator).GetMethod("LateUpdate", native);
            Check(update.MetadataToken == 0x060052e5 && late.MetadataToken == 0x060052e6 &&
                update.Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"),
                "The original StarSimulator is not the verified build.");

            VerifyInsertions(Instructions(update), Instructions(update, "UseMemberAppearance"),
                (OpCodes.Ldfld, typeof(StarData).GetField(nameof(StarData.uPosition)), "ReadVisualPosition"),
                (OpCodes.Ldfld, typeof(StarData).GetField(nameof(StarData.luminosity)), "ReadVisualLuminosity"));

            var originalLight = Instructions(late);
            var mappedLight = Instructions(late, "UseCenterSunDirection");
            var forward = typeof(Transform).GetProperty(nameof(Transform.forward)).GetGetMethod();
            Check(originalLight.Count(code => Equals(code.Operand, forward)) == 2 &&
                mappedLight.Count(code => Equals(code.Operand, forward)) == 1, "The white mode must retain its native forward read.");
            VerifyInsertions(originalLight, mappedLight, (OpCodes.Callvirt, forward, "ReadCenterDirection"));
        }

        private static (OpCode Op, object Operand)[] Instructions(MethodInfo original, string transpiler = null)
        {
            IList instructions = P5DysonUiTests.OriginalInstructions(original);
            Type instruction = instructions[0].GetType();
            FieldInfo opcode = instruction.GetField("opcode"), operand = instruction.GetField("operand");
            IEnumerable sequence = instructions;
            if (transpiler != null)
            {
                MethodInfo transform = typeof(CentralStarPresentation).GetMethod(transpiler,
                    BindingFlags.Static | BindingFlags.NonPublic);
                sequence = (IEnumerable)transform.Invoke(null, new object[] { instructions });
            }
            return sequence.Cast<object>().Select(code => ((OpCode)opcode.GetValue(code), operand.GetValue(code))).ToArray();
        }

        private static void VerifyInsertions((OpCode Op, object Operand)[] before, (OpCode Op, object Operand)[] after,
            params (OpCode Op, object Operand, string Replacement)[] expected)
        {
            int inserted = 0;
            Check(after.Length == before.Length + expected.Length, "Only exact native input reads may expand.");
            for (int i = 0; i < before.Length; i++)
            {
                var current = after[i + inserted];
                if (current.Equals(before[i])) continue;
                Check(inserted < expected.Length && current.Op == OpCodes.Ldarg_0 &&
                    before[i].Op == expected[inserted].Op && Equals(before[i].Operand, expected[inserted].Operand),
                    "The visual transpiler altered a different native instruction.");
                var call = after[i + ++inserted];
                Check(call.Op == OpCodes.Call && call.Operand is MethodInfo method &&
                    method.DeclaringType == typeof(CentralStarPresentation) && method.Name == expected[inserted - 1].Replacement,
                    "Unexpected visual reader method.");
            }
            Check(inserted == expected.Length, "A required native visual input read was not replaced.");
        }

        private static void Check(bool result, string detail)
        {
            if (!result) throw new InvalidOperationException(detail);
        }
    }
}
