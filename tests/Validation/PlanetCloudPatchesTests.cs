using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class PlanetCloudPatchesTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("scaled planet cloud formulas keep 1x exact and stay within native buffer limits",
                P5DysonUiTests.WithReferences(ScalingFormulas));
            run("cloud renderer transpiler replaces only the two native 32768 constants",
                P5DysonUiTests.WithReferences(RenderTranspiler));
            run("cloud and atmosphere variants wrap negative styles without changing nonnegative selection",
                P5DysonUiTests.WithReferences(VariantSelection));
            run("cloud indirect arguments fit the upload, counter and native draw offsets",
                P5DysonUiTests.WithReferences(IndirectArguments));
            run("cloud initialization transfers buffer ownership and guards failed setup",
                P5DysonUiTests.WithReferences(BufferOwnership));
        }

        private static MethodBase[] Calls(MethodInfo method)
        {
            var code = P5DysonUiTests.OriginalInstructions(method);
            var operand = code[0].GetType().GetField("operand");
            return code.Cast<object>().Select(i => operand.GetValue(i)).OfType<MethodBase>().ToArray();
        }

        private static MethodInfo Patch(string name) =>
            typeof(PlanetCloudPatches).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(name);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VariantSelection()
        {
            Check(ReferenceEquals(PlanetCloudPatches.ThemeVariant(null, -1), null), "missing variants");
            Check(ReferenceEquals(PlanetCloudPatches.ThemeVariant(Array.Empty<Material>(), int.MinValue), null), "empty variants");
            foreach (int length in new[] { 1, 2, 3, 7 })
            {
                // Only identity matters. Never invoke a native Unity constructor or equality operator here.
                var variants = Enumerable.Range(0, length)
                    .Select(_ => (Material)RuntimeHelpers.GetUninitializedObject(typeof(Material))).ToArray();
                foreach (int style in new[] { int.MinValue, -61, -length, -1, 0, 1, length, 59, int.MaxValue })
                {
                    int expected = (int)(((long)style % length + length) % length);
                    Check(ReferenceEquals(PlanetCloudPatches.ThemeVariant(variants, style), variants[expected]),
                        $"wrong variant for style {style} with {length} choices");
                }
            }
            var select = Patch(nameof(PlanetCloudPatches.ThemeVariant));
            Check(Calls(Patch("TryGetBaseAtmosphereThickness")).Count(m => m == select) == 1, "atmosphere variant");
            Check(Calls(Patch("ApplyCloudMaterialScale")).Count(m => m == select) == 2, "cloud and nephogram variants");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void BufferOwnership()
        {
            // The desktop harness has no Unity GPU. Check the real cleanup contract
            // and the order of the compiled allocation, transfer and failure paths.
            var free = typeof(CloudRenderer).GetMethod(nameof(CloudRenderer.Free), Type.EmptyTypes);
            var init = Patch("InitScaledCloudRenderer");
            var attach = Patch("AttachBuffer");
            var calls = Calls(init);
            Check(Calls(free).Count(m => m.DeclaringType == typeof(ComputeBuffer) && m.Name == "Release") == 3,
                "native Free must release all three buffers");
            Check(calls.Count(m => m == attach) == 3 && calls.Count(m => m == free) == 2,
                "one owner for each buffer, native cleanup for reuse and failure");
            int first = Array.IndexOf(calls, attach);
            int kernel = Array.FindIndex(calls, m => m.Name == "GetKernelThreadGroupSizes");
            int upload = Array.FindLastIndex(calls, m => m.DeclaringType == typeof(ComputeBuffer) && m.Name == "SetData");
            Check(kernel >= 0 && kernel < first && Array.IndexOf(calls, free) < first &&
                upload > Array.LastIndexOf(calls, attach) && Array.LastIndexOf(calls, free) > upload,
                "prepare shaders and release old buffers before allocation, guard uploads");
            var transfer = Calls(attach);
            Check(transfer.First() is ConstructorInfo ctor && ctor.DeclaringType == typeof(ComputeBuffer) &&
                transfer.Any(m => m.Name == "SetValue") && transfer.Last().Name == "Release",
                "release the unowned allocation if reflection fails");
            foreach (var method in new[] { init, attach })
                Check(method.GetMethodBody().ExceptionHandlingClauses.Any(c => c.Flags == ExceptionHandlingClauseOptions.Clause),
                    method.Name + " must clean up on failure");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ScalingFormulas()
        {
            const float thickness = 70f;
            const float vanillaHeight = thickness * PlanetCloudPatches.CloudHeightFraction;
            Check(PlanetCloudPatches.EffectiveCloudHeight(0f, 5f) == 0f, "zero thickness gives zero height");
            Check(PlanetCloudPatches.EffectiveCloudHeight(thickness, 1f) == vanillaHeight, "1x cloud height unchanged");
            Check(PlanetCloudPatches.EffectiveCloudHeight(thickness, 0.5f) == vanillaHeight, "sub-1x cloud height unchanged");

            float h15 = PlanetCloudPatches.EffectiveCloudHeight(thickness, 1.5f);
            float h2 = PlanetCloudPatches.EffectiveCloudHeight(thickness, 2f);
            float h5 = PlanetCloudPatches.EffectiveCloudHeight(thickness, 5f);
            Check(h15 > vanillaHeight && h2 > h15 && h5 > h2, "cloud height grows monotonically");
            Check(h5 < thickness * PlanetCloudPatches.CloudHeightFraction * 1.6f && h5 < 40f,
                "5x cloud height stays close to surface instead of stretching 5x");

            Check(PlanetCloudPatches.CloudRadiusRatio(200f, 200f, thickness, 1f) == 1f, "1x radius ratio is 1");
            float r5 = PlanetCloudPatches.CloudRadiusRatio(200f, 1000f, thickness, 5f);
            Near(r5, (1000f + h5) / (200f + vanillaHeight), 1e-4f, "5x radius ratio uses effective cloud sphere");

            const float tileW = 0.009f;
            Check(PlanetCloudPatches.ScaledTileW(tileW, 1f) == tileW, "1x tileW unchanged");
            Near(PlanetCloudPatches.ScaledTileW(tileW, r5), tileW / r5, 1e-6f, "5x tileW preserves world-scale cloud texture");

            Check(PlanetCloudPatches.ScaledParticleCount(1f) == 32768, "1x particle count unchanged");
            Check(PlanetCloudPatches.ScaledParticleCount(1.5f) == 73728, "1.5x particle count scales by area");
            Check(PlanetCloudPatches.ScaledParticleCount(2f) == 131072, "2x particle count hits native append buffer cap");
            Check(PlanetCloudPatches.ScaledParticleCount(5f) == 131072, "5x particle count stays within append buffer cap");
            foreach (float scale in new[] { 1.1f, 1.3f, 1.5f, 1.75f, 2f, 2.5f, 3f, 5f })
            {
                int count = PlanetCloudPatches.ScaledParticleCount(scale);
                Check(count >= PlanetCloudPatches.NativeCloudParticleCount &&
                      count <= PlanetCloudPatches.MaxCloudParticleCount &&
                      count % 64 == 0,
                      "particle count aligned and bounded for scale " + scale);
            }

            const float authoredSize = 2f;
            Check(PlanetCloudPatches.ScaledParticleSizeMultiplier(authoredSize, 1f, 32768) == authoredSize,
                "1x billboard size unchanged");
            float size5 = PlanetCloudPatches.ScaledParticleSizeMultiplier(authoredSize, r5, 131072);
            Check(size5 > authoredSize && size5 <= authoredSize * 2.25f,
                "5x billboard size compensates capped density within safe bounds");

            Check(PlanetCloudPatches.ScaledAltitudeJitterHalfSpan(1f) == 3.5, "1x altitude jitter unchanged");
            double jitter5 = PlanetCloudPatches.ScaledAltitudeJitterHalfSpan(5f);
            Near((float)jitter5, (float)(3.5 * Math.Pow(5.0, 0.25)), 1e-4f, "5x altitude jitter scales gently");
        }

        private static (OpCode Op, object Val)[] Read(IEnumerable seq)
        {
            object[] items = seq.Cast<object>().ToArray();
            Type ciType = items[0].GetType();
            FieldInfo opField = ciType.GetField("opcode");
            FieldInfo valField = ciType.GetField("operand");
            return items.Select(c => ((OpCode)opField.GetValue(c), valField.GetValue(c))).ToArray();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void IndirectArguments()
        {
            var init = Read(P5DysonUiTests.OriginalInstructions(Patch("InitScaledCloudRenderer")));
            int args = Array.FindIndex(init, c => c.Op == OpCodes.Newarr && Equals(c.Val, typeof(uint)));
            Check(args > 0 && init[args - 1].Op == OpCodes.Ldc_I4_5, "keep the five-word GPU readback array");
            var attach = Patch("AttachBuffer");
            int allocation = Array.FindLastIndex(init, c => Equals(c.Val, attach));
            Check(allocation >= 5 && init[allocation - 2].Op == OpCodes.Ldc_I4_4 &&
                Equals(init[allocation - 1].Val, (int)ComputeBufferType.IndirectArguments) &&
                init[allocation - 4].Op == OpCodes.Ldlen && init[allocation - 3].Op == OpCodes.Conv_I4,
                "allocate one four-byte element per argument");

            // The desktop harness cannot allocate GPU buffers. Check the actual native consumers.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var render = typeof(CloudRenderer).GetMethod(nameof(CloudRenderer.Render), flags, null,
                new[] { typeof(float), typeof(float), typeof(float) }, null);
            var draw = Read(P5DysonUiTests.OriginalInstructions(render));
            int copy = Array.FindIndex(draw, c => c.Val is MethodInfo m && m.Name == "CopyCount");
            int call = Array.FindIndex(draw, c => c.Val is MethodInfo m && m.Name == "DrawProceduralIndirectNow" &&
                m.GetParameters().Length == 3);
            var buffer = typeof(CloudRenderer).GetField("argBuffer", flags);
            Check(buffer != null && copy >= 2 && Equals(draw[copy - 2].Val, buffer) &&
                draw[copy - 1].Op == OpCodes.Ldc_I4_4, "counter writes the second word");
            Check(call > copy && Equals(draw[call - 2].Val, buffer) && draw[call - 1].Op == OpCodes.Ldc_I4_0,
                "draw reads from byte zero");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RenderTranspiler()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            MethodInfo render = typeof(CloudRenderer).GetMethod(nameof(CloudRenderer.Render), flags, null,
                new[] { typeof(float), typeof(float), typeof(float) }, null);
            MethodInfo transpiler = typeof(PlanetCloudPatches).GetMethod("UseActualParticleCount", BindingFlags.Static | BindingFlags.NonPublic);
            FieldInfo instArr = typeof(CloudRenderer).GetField("instArr", BindingFlags.Instance | BindingFlags.NonPublic);
            Check(render != null && transpiler != null && instArr != null, "required CloudRenderer reflection members exist");

            IList source = P5DysonUiTests.OriginalInstructions(render);
            var before = Read(source);
            var after = Read((IEnumerable)transpiler.Invoke(null, new object[] { source }));
            Check(after.Length == before.Length + 6, "exactly two constants expanded (+3 instructions each)");

            int intSite = Array.FindIndex(before, c => c.Op == OpCodes.Ldc_I4 && c.Val is int i && i == 32768);
            int floatSite = Array.FindIndex(before, c => c.Op == OpCodes.Ldc_R4 && c.Val is float f && f == 32768f);
            Check(intSite >= 0 && floatSite > intSite, "found both native 32768 constants");
            Check(!after.Any(c => (c.Op == OpCodes.Ldc_I4 && c.Val is int i && i == 32768) ||
                                  (c.Op == OpCodes.Ldc_R4 && c.Val is float f && f == 32768f)),
                "no hardcoded 32768 constants remain");

            Check(after.Take(intSite).SequenceEqual(before.Take(intSite)), "prefix before int site unchanged");
            Check(after[intSite].Equals((OpCodes.Ldarg_0, null)) &&
                  after[intSite + 1].Equals((OpCodes.Ldfld, instArr)) &&
                  after[intSite + 2].Op == OpCodes.Ldlen &&
                  after[intSite + 3].Op == OpCodes.Conv_I4, "int site loads instArr.Length as int");
            Check(after.Skip(intSite + 4).Take(floatSite - intSite - 1)
                .SequenceEqual(before.Skip(intSite + 1).Take(floatSite - intSite - 1)), "middle region unchanged");
            int shiftedFloat = floatSite + 3;
            Check(after[shiftedFloat].Equals((OpCodes.Ldarg_0, null)) &&
                  after[shiftedFloat + 1].Equals((OpCodes.Ldfld, instArr)) &&
                  after[shiftedFloat + 2].Op == OpCodes.Ldlen &&
                  after[shiftedFloat + 3].Op == OpCodes.Conv_R4, "float site loads instArr.Length as float");
            Check(after.Skip(shiftedFloat + 4).SequenceEqual(before.Skip(floatSite + 1)), "tail after float site unchanged");

            // A changed native method missing one constant must fail loudly.
            IList broken = P5DysonUiTests.OriginalInstructions(render);
            broken.RemoveAt(floatSite);
            try
            {
                ((IEnumerable)transpiler.Invoke(null, new object[] { broken })).Cast<object>().ToArray();
                throw new InvalidOperationException("Broken CloudRenderer.Render was unexpectedly accepted.");
            }
            catch (TargetInvocationException err) when (err.InnerException is InvalidOperationException) { }
        }

        private static void Near(float actual, float expected, float tolerance, string message)
        {
            if (Mathf.Abs(actual - expected) > tolerance)
                throw new InvalidOperationException($"{message} (expected {expected}, got {actual}).");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
