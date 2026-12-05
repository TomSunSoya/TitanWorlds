using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class RadiusConstantPatchTests
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        internal static void Register(Action<string, Action> run)
        {
            run("radius audit identifies all 21 literals in the verified DSP assembly",
                P5DysonUiTests.WithReferences(AuditOriginalLiterals));
            run("radius transpilers replace only proven references and keep the surrounding native instructions",
                P5DysonUiTests.WithReferences(ExactTransforms));
            run("radius transpiler diagnoses a missing or ambiguous original IL site",
                P5DysonUiTests.WithReferences(DiagnoseShapeChanges));
            run("native navigation keeps the planet-relative 200-unit margin at R=200 and R=1000",
                P5DysonUiTests.WithReferences(NavigationUsesFixedMargin));
            run("capsule altitude and belt grid geometry use the owning planet at R=200 and R=1000",
                P5DysonUiTests.WithReferences(ActualRadiusBehavior));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AuditOriginalLiterals()
        {
            using var file = File.OpenRead(typeof(PlayerNavigation).Assembly.Location);
            Check(Convert.ToHexString(SHA256.HashData(file)) ==
                "EF314425DADE51F529F184F07BE136CD3C2660A6A81515603C7226FBE7AB1D8C", "DSP assembly SHA-256");

            MatchLegacySites(Method(typeof(BlueprintUtils), nameof(BlueprintUtils.GetNormalizedDir), typeof(Vector3), typeof(int)), 0x16);
            MatchLegacySites(Method(typeof(BlueprintUtils), nameof(BlueprintUtils.GetNormalizedPos), typeof(Vector3), typeof(int)), 0x16);
            MatchLegacySites(Method(typeof(PlayerNavigation), nameof(PlayerNavigation.Init)), 0x5a);
            MatchLegacySites(Method(typeof(PlayerNavigation), nameof(PlayerNavigation.DetermineArrive)), 0xee);
            MatchLegacySites(Method(typeof(PlanetEnvironment), "LateUpdate"), 0x3d2, 0x51a, 0x68f);
            MatchLegacySites(Method(typeof(PlayerAction_Plant), nameof(PlayerAction_Plant.UpdateRaycast)), 0x9f, 0xbc);
            MatchLegacySites(Method(typeof(PlayerAction_Navigate), nameof(PlayerAction_Navigate.GameTick), typeof(long)), 0x36);
            MatchLegacySites(Method(typeof(BuildTool_Reform), nameof(BuildTool_Reform.UpdateRaycastAndReform)), 0x9a, 0xbb);
            MatchLegacySites(Method(typeof(BuildTool_Upgrade), nameof(BuildTool_Upgrade.UpdateRaycast)), 0x99, 0xba);
            MatchLegacySites(Method(typeof(BuildTool_Path), nameof(BuildTool_Path.UpdateRaycast)), 0x13a, 0x15b);
            MatchLegacySites(Method(typeof(BuildTool_Path), nameof(BuildTool_Path.GetGridWidth), typeof(Vector3), typeof(Vector3)),
                0x31, 0x74, 0xa7, 0xde);
            MatchLegacySites(Method(typeof(SpaceCapsule), "LateUpdate"), 0x46);
        }

        private static void MatchLegacySites(MethodInfo method, params int[] expected)
        {
            float[] previousFloats = { 196f, 197.5f, 197.6f, 198.5f, 200f, 200.22f, 200.5f, 201f, 202f, 206f, 212f, 225f, 228f, 255f };
            double[] previousDoubles = { 196.0, 197.5, 197.6, 198.5, 200.0, 200.22, 200.5, 201.0, 202.0, 206.0, 212.0, 225.0, 228.0, 255.0 };
            int[] previousInts = { 196, 197, 198, 200, 201, 202, 206, 212, 225, 228, 255 };
            int[] matched = Snapshot(P5DysonUiTests.OriginalInstructions(method))
                .Where(c => (c.Op == OpCodes.Ldc_R4 && previousFloats.Contains((float)c.Operand)) ||
                            (c.Op == OpCodes.Ldc_R8 && previousDoubles.Contains((double)c.Operand)) ||
                            (c.Op == OpCodes.Ldc_I4 && previousInts.Contains((int)c.Operand)))
                .Select(c => c.Offset).ToArray();
            Check(matched.SequenceEqual(expected), "Unexpected original literals in " + method.DeclaringType.Name + "." + method.Name);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactTransforms()
        {
            foreach (string name in new[] { nameof(BlueprintUtils.GetNormalizedDir), nameof(BlueprintUtils.GetNormalizedPos) })
                CheckTransform(Method(typeof(BlueprintUtils), name, typeof(Vector3), typeof(int)), "UseBlueprintSegment",
                    (0x16, new[] { (OpCodes.Ldarg_1, (object)null) }));

            CheckTransform(Method(typeof(BuildTool_Path), nameof(BuildTool_Path.GetGridWidth), typeof(Vector3), typeof(Vector3)),
                "UsePathGridDimensions", (0x2a, InstanceCall("PathMeridianWidth")), (0xa7, InstanceCall("PathGridSegment")),
                (0xde, InstanceCall("PathSurfaceRadius")), (0x107, InstanceCall("PathMeridianWidth")));

            CheckTransform(Method(typeof(SpaceCapsule), "LateUpdate"), "UseCapsuleTargetRadius",
                (0x46, new[]
                {
                    (OpCodes.Ldarg_0, (object)null),
                    (OpCodes.Ldfld, typeof(SpaceCapsule).GetField(nameof(SpaceCapsule.targetPlanet))),
                    (OpCodes.Call, Method(typeof(RadiusConstantPatches), nameof(RadiusConstantPatches.CapsuleSurfaceReference), typeof(PlanetData)))
                }));
        }

        private static (OpCode, object)[] InstanceCall(string name) => new[]
        {
            (OpCodes.Ldarg_0, (object)null), (OpCodes.Call, Method(typeof(RadiusConstantPatches), name, typeof(BuildTool_Path)))
        };

        private static void CheckTransform(MethodInfo original, string patch, params (int Offset, (OpCode, object)[] Output)[] replacements)
        {
            IList native = P5DysonUiTests.OriginalInstructions(original);
            var replacementByOffset = replacements.ToDictionary(r => r.Offset, r => r.Output);
            var expected = Snapshot(native).SelectMany(c => replacementByOffset.TryGetValue(c.Offset, out var instructions)
                ? instructions : new[] { (c.Op, c.Operand) }).ToArray();
            var actual = Snapshot(Transform(native, original, patch)).Select(c => (c.Op, c.Operand)).ToArray();
            Check(expected.SequenceEqual(actual), "Unexpected rewritten instructions in " + original);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DiagnoseShapeChanges()
        {
            MethodInfo original = Method(typeof(SpaceCapsule), "LateUpdate");
            IList code = P5DysonUiTests.OriginalInstructions(original);
            int index = Array.FindIndex(Snapshot(code), i => i.Offset == 0x46);
            object literal = code[index];
            code.RemoveAt(index);
            CheckShapeError(code, original, "missing IL shape");
            code.Insert(index, literal);
            for (int i = index - 1; i <= index + 2; i++) code.Add(code[i]);
            CheckShapeError(code, original, "ambiguous IL shape");
        }

        private static void CheckShapeError(IList code, MethodInfo original, string reason)
        {
            try { Transform(code, original, "UseCapsuleTargetRadius"); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException &&
                error.InnerException.Message.Contains("SpaceCapsule.LateUpdate") && error.InnerException.Message.Contains(reason))
            {
                return;
            }
            throw new InvalidOperationException("Expected a method-specific diagnostic for " + reason + ".");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NavigationUsesFixedMargin()
        {
            MethodInfo arrive = Method(typeof(PlayerNavigation), nameof(PlayerNavigation.DetermineArrive));
            var native = Snapshot(P5DysonUiTests.OriginalInstructions(arrive)).ToDictionary(c => c.Offset);
            Check(native[0x66].Operand is FieldInfo radius && radius.DeclaringType == typeof(AstroData) && radius.Name == nameof(AstroData.uRadius),
                "navigation reads the astro record's own radius");
            Check(native[0xf3].Op == OpCodes.Add && native[0x116].Op == OpCodes.Bge_Un,
                "navigation adds the margin and uses a strict comparison");

            // Execute the exact native arithmetic since getting the full method's Player.position requires Unity's Transform.
            var compare = new DynamicMethod("NativeArrivalComparison", typeof(bool), new[] { typeof(float), typeof(float) });
            ILGenerator il = compare.GetILGenerator();
            Label outside = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(native[0xee].Op, (float)native[0xee].Operand);
            il.Emit(native[0xf3].Op);
            il.Emit(native[0x116].Op, outside);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(outside);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            var arrived = (Func<float, float, bool>)compare.CreateDelegate(typeof(Func<float, float, bool>));
            Check(!arrived(200, 400) && arrived(200, 399), "radius 200 uses a strict 400-unit center threshold");
            Check(!arrived(1000, 1500) && !arrived(1000, 1200) && arrived(1000, 1199),
                "radius 1000 uses a strict 1200-unit center threshold");

            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var navigation = (PlayerNavigation)RuntimeHelpers.GetUninitializedObject(typeof(PlayerNavigation));
            typeof(Player).GetField("_planetId", Declared).SetValue(player, 101);
            typeof(PlayerNavigation).GetProperty("player", Declared).SetValue(navigation, player);
            navigation.naviAstroId = 102;
            Check(!navigation.DetermineArrive(), "the native method must reject a different planetary target");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ActualRadiusBehavior()
        {
            Check(RadiusConstantPatches.CapsuleSurfaceReference(null) == 201f, "capsule's native fallback");
            foreach (float radius in new[] { 200f, 1000f })
            {
                var target = new PlanetData { radius = 200, scale = radius / 200f };
                Check(radius + 3f - RadiusConstantPatches.CapsuleSurfaceReference(target) == 2f,
                    "the capsule's original one-unit offset at radius " + radius);
                target.aux = new PlanetAuxData(target);
                var tool = new BuildTool_Path { planet = target };
                object[] args = { tool };
                var legacyWidth = (float)Method(typeof(RadiusConstantPatches), "PathMeridianWidth", typeof(BuildTool_Path)).Invoke(null, args);
                float expected = radius == 200f ? 1.254f : 6.27f;
                Check(MathF.Abs(expected - legacyWidth) < 0.00001f, "legacy meridian width uses the active grid's segment count");
                if (radius == 200f) continue;

                RockyBuildGridPatches.Register(target);
                target.aux.activeGrid.segment = 500;
                object[] prefixArguments = { tool, Vector3.back, Vector3.up, 0f };
                MethodInfo prefix = Method(typeof(RockyBuildGridPatches), "BeforePathWidth", typeof(BuildTool_Path),
                    typeof(Vector3), typeof(Vector3), typeof(float).MakeByRefType());
                Check(!(bool)prefix.Invoke(null, prefixArguments) && MathF.Abs((float)prefixArguments[3] - 2.5132742f) < 0.00001f,
                    "refined-grid prefix still bypasses the native path body with the 500-segment width");
            }
        }

        private static MethodInfo Method(Type type, string name, params Type[] parameters) =>
            type.GetMethod(name, Declared, null, parameters, null) ?? throw new MissingMethodException(type.FullName, name);

        private static IList Transform(IList native, MethodInfo original, string patch) =>
            ((IEnumerable)typeof(RadiusConstantPatches).GetMethod(patch, Declared)
                .Invoke(null, new object[] { native, original })).Cast<object>().ToArray();

        private static (int Offset, OpCode Op, object Operand)[] Snapshot(IList code)
        {
            FieldInfo opcode = code[0].GetType().GetField("opcode"), operand = code[0].GetType().GetField("operand");
            int offset = 0;
            return code.Cast<object>().Select(instruction =>
            {
                var op = (OpCode)opcode.GetValue(instruction);
                object value = operand.GetValue(instruction);
                int start = offset;
                offset += op.Size + (op.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineVar or OperandType.ShortInlineI or OperandType.ShortInlineBrTarget => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + ((int[])value).Length * 4,
                    _ => 4
                });
                return (start, op, value);
            }).ToArray();
        }

        private static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
    }
}
