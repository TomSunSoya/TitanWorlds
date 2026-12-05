using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    /// <summary>Orbital collectors may be built at any latitude; only the native equator read changes.</summary>
    internal static class CollectorLatitudeTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("collector latitude lift inserts one call after each native equator read",
                P5DysonUiTests.WithReferences(ExactEquatorReads));
            run("collector latitude lift refuses a changed native build check",
                P5DysonUiTests.WithReferences(RejectChangedShape));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactEquatorReads()
        {
            Check(typeof(BuildTool_Click).Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"),
                "The original assembly is not the verified build.");
            foreach (Type tool in new[] { typeof(BuildTool_Click), typeof(BuildTool_BlueprintPaste) })
            {
                MethodInfo method = Method(tool);
                var before = Snapshot(P5DysonUiTests.OriginalInstructions(method));
                var after = Snapshot(Transform(P5DysonUiTests.OriginalInstructions(method)));
                Check(after.Length == before.Length + 1, tool.Name + " gains exactly one instruction");
                int inserted = Enumerable.Range(0, before.Length).First(i => !after[i].Equals(before[i]));
                Check(after.Skip(inserted + 1).SequenceEqual(before.Skip(inserted)), tool.Name + " keeps every other native instruction");
                Check(after[inserted].Op == OpCodes.Call && after[inserted].Operand is MethodInfo hook &&
                    hook.DeclaringType == typeof(CollectorLatitudePatches) && hook.Name == "CollectorAxisOffset",
                    tool.Name + " inserts the latitude hook");
                Check(before[inserted - 1].Operand is FieldInfo y && y.Name == "y" &&
                    before[inserted - 2].Op == OpCodes.Ldflda && before[inserted - 2].Operand is FieldInfo cursor && cursor.Name == "cursorTarget" &&
                    before[inserted].Op == OpCodes.Stloc_S && before[inserted + 2].Op == OpCodes.Ldc_R4 && (float)before[inserted + 2].Operand == 0.1f,
                    tool.Name + " changes the cursor axial read compared with 0.1");
                int equator = Array.FindIndex(before, c => (c.Op == OpCodes.Ldc_I4_S || c.Op == OpCodes.Ldc_I4) &&
                    Convert.ToInt32(c.Operand) == (int)EBuildCondition.BuildInEquator);
                Check(equator > inserted && equator - inserted < 12, tool.Name + " read feeds the BuildInEquator condition");
            }
            // Without the plugin instance the native latitude passes through unchanged.
            Check(CollectorLatitudePatches.CollectorAxisOffset(0.75f) == 0.75f, "inactive plugin keeps the native check");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RejectChangedShape()
        {
            IList code = P5DysonUiTests.OriginalInstructions(Method(typeof(BuildTool_Click)));
            FieldInfo opcode = code[0].GetType().GetField("opcode"), operand = code[0].GetType().GetField("operand");
            for (int i = 0; i < code.Count; i++)
                if ((OpCode)opcode.GetValue(code[i]) == OpCodes.Ldc_I4_S && Convert.ToInt32(operand.GetValue(code[i])) == (int)EBuildCondition.BuildInEquator)
                {
                    code.RemoveAt(i);
                    break;
                }
            try
            {
                Transform(code);
                throw new InvalidOperationException("A changed collector check was patched.");
            }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }
        }

        private static MethodInfo Method(Type tool) => tool.GetMethod(nameof(BuildTool_Click.CheckBuildConditions),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);

        private static IList Transform(IList original) =>
            ((IEnumerable)typeof(CollectorLatitudePatches).GetMethod("UseAnyLatitude", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { original })).Cast<object>().ToList();

        private static (OpCode Op, object Operand)[] Snapshot(IList code)
        {
            FieldInfo opcode = code[0].GetType().GetField("opcode"), operand = code[0].GetType().GetField("operand");
            return code.Cast<object>().Select(c => ((OpCode)opcode.GetValue(c), operand.GetValue(c))).ToArray();
        }

        private static void Check(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException(detail);
        }
    }
}
