using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Adapts cloud-layer altitude, procedural pattern tiling, particle density and
    /// billboard size for scaled rocky planets (scale &gt; 1) while leaving 1x worlds
    /// and gas giants completely untouched.
    /// </summary>
    internal static class PlanetCloudPatches
    {
        internal const int NativeCloudParticleCount = 32768;
        internal const int MaxCloudParticleCount = 131072;
        internal const float CloudHeightFraction = 0.355f;
        private const int ThreadGroupAlignment = 64;
        private const string PlanetRadiusProperty = "_PlanetRadius";
        private const string TileSettingsProperty = "_TileSettings";
        private const string SizeMultiplierProperty = "_SizeMultiplier";

        private static readonly FieldInfo PlanetField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "planet");
        private static readonly FieldInfo InstArrField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "instArr");
        private static readonly FieldInfo InstBufferField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "instBuffer");
        private static readonly FieldInfo IndexBufferField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "indexBuffer");
        private static readonly FieldInfo ArgBufferField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "argBuffer");
        private static readonly FieldInfo ArgsField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "args");
        private static readonly FieldInfo KernelIdField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "csKernelId");
        private static readonly FieldInfo ThreadsField = PatchHelpers.DeclaredField(typeof(CloudRenderer), "csThreads");
        private static readonly MethodInfo SetMaterialMethod =
            typeof(CloudRenderer).GetProperty(nameof(CloudRenderer.material), PatchHelpers.DeclaredFlags)?.GetSetMethod(true)
            ?? throw new MissingMethodException(typeof(CloudRenderer).FullName, "set_material");
        private static readonly MethodInfo SetComputeShaderMethod =
            typeof(CloudRenderer).GetProperty(nameof(CloudRenderer.cs), PatchHelpers.DeclaredFlags)?.GetSetMethod(true)
            ?? throw new MissingMethodException(typeof(CloudRenderer).FullName, "set_cs");

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(PlanetCloudPatches);
            harmony.Patch(PatchHelpers.DeclaredGetter(typeof(CloudSimulator), "cloudHeight"),
                postfix: PatchHelpers.Hook(patch, nameof(AdjustCloudHeight)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(CloudSimulator), "OnEnable", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(patch, nameof(ApplyCloudMaterialScale)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(CloudRenderer), nameof(CloudRenderer.Init), typeof(PlanetData)),
                prefix: PatchHelpers.Hook(patch, nameof(InitScaledCloudRenderer)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(CloudRenderer), nameof(CloudRenderer.Render),
                    typeof(float), typeof(float), typeof(float)),
                transpiler: PatchHelpers.Hook(patch, nameof(UseActualParticleCount)));
            return 4;
        }

        // ---- Pure scaling formulas ---------------------------------------------

        internal static float EffectiveCloudHeight(float baseAtmosphereThickness, float scale)
        {
            if (!(baseAtmosphereThickness > 0f)) return 0f;
            float baseHeight = baseAtmosphereThickness * CloudHeightFraction;
            return scale > 1f ? baseHeight * Mathf.Pow(scale, 0.25f) : baseHeight;
        }

        internal static float CloudRadiusRatio(float vanillaRadius, float actualRadius, float baseAtmosphereThickness, float scale)
        {
            if (!(scale > 1f)) return 1f;
            float vanillaCloudRadius = vanillaRadius + baseAtmosphereThickness * CloudHeightFraction;
            float actualCloudRadius = actualRadius + EffectiveCloudHeight(baseAtmosphereThickness, scale);
            return vanillaCloudRadius > 0f && actualCloudRadius > 0f ? actualCloudRadius / vanillaCloudRadius : scale;
        }

        internal static float ScaledTileW(float authoredTileW, float cloudRadiusRatio) =>
            cloudRadiusRatio > 1f ? authoredTileW / cloudRadiusRatio : authoredTileW;

        internal static int ScaledParticleCount(float scale)
        {
            if (!(scale > 1f)) return NativeCloudParticleCount;
            int raw = Mathf.RoundToInt(NativeCloudParticleCount * scale * scale);
            int clamped = Math.Max(NativeCloudParticleCount, Math.Min(MaxCloudParticleCount, raw));
            int rounded = ((clamped + ThreadGroupAlignment / 2) / ThreadGroupAlignment) * ThreadGroupAlignment;
            return Math.Max(NativeCloudParticleCount, Math.Min(MaxCloudParticleCount, rounded));
        }

        internal static float ScaledParticleSizeMultiplier(float authoredSize, float cloudRadiusRatio, int particleCount)
        {
            if (!(cloudRadiusRatio > 1f) || particleCount <= 0) return authoredSize;
            float densityRatio = (float)particleCount / NativeCloudParticleCount;
            float spacingRatio = cloudRadiusRatio / Mathf.Sqrt(densityRatio);
            float sizeScale = Mathf.Clamp(1f + (spacingRatio - 1f) * 0.75f, 1f, 2.25f);
            return authoredSize * sizeScale;
        }

        internal static double ScaledAltitudeJitterHalfSpan(float scale) =>
            scale > 1f ? 3.5 * Math.Pow(scale, 0.25) : 3.5;

        // ---- Material & theme helpers ------------------------------------------

        private static bool TryGetBaseAtmosphereThickness(PlanetData planet, out float thickness)
        {
            thickness = 0f;
            if (planet == null) return false;
            ThemeProto theme = LDB.themes?.Select(planet.theme);
            Material source = ThemeVariant(theme?.atmosMat, planet.style);
            if (source != null && source.HasProperty(PlanetRadiusProperty))
            {
                Vector4 radii = source.GetVector(PlanetRadiusProperty);
                if (radii.x > 0f && radii.z > radii.x)
                {
                    thickness = radii.z - radii.x;
                    return true;
                }
            }
            float fallback = planet.atmosphereHeight / Mathf.Max(1f, planet.scale);
            if (fallback > 0f)
            {
                thickness = fallback;
                return true;
            }
            return false;
        }

        internal static Material ThemeVariant(Material[] variants, int style)
        {
            if (variants == null || variants.Length == 0) return null;
            int index = style % variants.Length;
            return variants[index < 0 ? index + variants.Length : index];
        }

        // ---- Harmony hooks -----------------------------------------------------

        private static void AdjustCloudHeight(CloudSimulator __instance, ref float __result)
        {
            PlanetData planet = __instance?.planet;
            if (planet == null || planet.type == EPlanetType.Gas || !(planet.scale > 1f)) return;
            if (TryGetBaseAtmosphereThickness(planet, out float thickness) && thickness > 0f)
                __result = EffectiveCloudHeight(thickness, planet.scale);
        }

        private static void ApplyCloudMaterialScale(CloudSimulator __instance)
        {
            PlanetData planet = __instance?.planet;
            if (planet == null || planet.type == EPlanetType.Gas || !(planet.scale > 1f)) return;
            if (!TryGetBaseAtmosphereThickness(planet, out float thickness) || !(thickness > 0f)) return;

            ThemeProto theme = LDB.themes?.Select(planet.theme);
            if (theme == null) return;

            float radiusRatio = CloudRadiusRatio(planet.radius, planet.realRadius, thickness, planet.scale);
            int particleCount = ScaledParticleCount(planet.scale);

            Material sourceNephogram = ThemeVariant(theme.nephogramMat, planet.style);
            if (planet.nephogramMaterial != null && sourceNephogram != null &&
                sourceNephogram.HasProperty(TileSettingsProperty) &&
                planet.nephogramMaterial.HasProperty(TileSettingsProperty))
            {
                Vector4 tile = sourceNephogram.GetVector(TileSettingsProperty);
                tile.w = ScaledTileW(tile.w, radiusRatio);
                planet.nephogramMaterial.SetVector(TileSettingsProperty, tile);
            }

            Material sourceCloud = ThemeVariant(theme.cloudMat, planet.style);
            if (planet.cloudMaterial != null && sourceCloud != null)
            {
                if (sourceCloud.HasProperty(TileSettingsProperty) &&
                    planet.cloudMaterial.HasProperty(TileSettingsProperty))
                {
                    Vector4 tile = sourceCloud.GetVector(TileSettingsProperty);
                    tile.w = ScaledTileW(tile.w, radiusRatio);
                    planet.cloudMaterial.SetVector(TileSettingsProperty, tile);
                }
                if (sourceCloud.HasProperty(SizeMultiplierProperty) &&
                    planet.cloudMaterial.HasProperty(SizeMultiplierProperty))
                {
                    float scaledSize = ScaledParticleSizeMultiplier(
                        sourceCloud.GetFloat(SizeMultiplierProperty), radiusRatio, particleCount);
                    planet.cloudMaterial.SetFloat(SizeMultiplierProperty, scaledSize);
                }
            }
        }

        private static bool InitScaledCloudRenderer(CloudRenderer __instance, PlanetData _planet)
        {
            if (_planet == null || _planet.type == EPlanetType.Gas || !(_planet.scale > 1f))
                return true;
            if (!TryGetBaseAtmosphereThickness(_planet, out float thickness) || !(thickness > 0f))
                return true;

            int count = ScaledParticleCount(_planet.scale);
            float baseRadius = _planet.realRadius + EffectiveCloudHeight(thickness, _planet.scale);
            double jitterHalf = ScaledAltitudeJitterHalfSpan(_planet.scale);
            double jitterSpan = jitterHalf * 2.0;

            var rng = new System.Random(_planet.seed);
            var particles = new CloudParticle[count];
            for (int i = 0; i < count; i++)
            {
                double x, y, z, lenSq;
                do
                {
                    x = rng.NextDouble() * 2.0 - 1.0;
                    y = rng.NextDouble() * 2.0 - 1.0;
                    z = rng.NextDouble() * 2.0 - 1.0;
                    lenSq = x * x + y * y + z * z;
                }
                while (lenSq > 1.0 || lenSq < 0.0001);

                double radial = (baseRadius + (rng.NextDouble() * jitterSpan - jitterHalf)) / Math.Sqrt(lenSq);
                particles[i].pos.x = (float)(x * radial);
                particles[i].pos.y = (float)(y * radial);
                particles[i].pos.z = (float)(z * radial);
            }

            uint[] args = { 6u, (uint)count, 0u, 0u, 0u };
            ComputeShader cs = Configs.GPGPU.CloudCullingShader;
            int kernelId = cs.FindKernel("AppendMain");
            cs.GetKernelThreadGroupSizes(kernelId, out uint threadsX, out _, out _);

            // OnEnable normally supplies a fresh renderer. Direct reinitialization
            // must also release and clear the previous native buffers.
            if (InstBufferField.GetValue(__instance) != null || IndexBufferField.GetValue(__instance) != null ||
                ArgBufferField.GetValue(__instance) != null)
                __instance.Free();
            try
            {
                var instances = AttachBuffer(__instance, InstBufferField, count, 16, ComputeBufferType.Default);
                AttachBuffer(__instance, IndexBufferField, MaxCloudParticleCount, 4, ComputeBufferType.Append);
                // The draw uses four words, but CloudRenderer.GpuAnalysis reads back the full five-word array.
                var arguments = AttachBuffer(__instance, ArgBufferField, args.Length, sizeof(uint),
                    ComputeBufferType.IndirectArguments);
                instances.SetData(particles, 0, 0, count);
                arguments.SetData(args, 0, 0, args.Length);

                PlanetField.SetValue(__instance, _planet);
                InstArrField.SetValue(__instance, particles);
                ArgsField.SetValue(__instance, args);
                SetMaterialMethod.Invoke(__instance, new object[] { _planet.cloudMaterial });
                SetComputeShaderMethod.Invoke(__instance, new object[] { cs });
                KernelIdField.SetValue(__instance, kernelId);
                ThreadsField.SetValue(__instance, threadsX);
            }
            catch
            {
                __instance.Free();
                throw;
            }
            return false;
        }

        private static ComputeBuffer AttachBuffer(CloudRenderer renderer, FieldInfo field, int count, int stride,
            ComputeBufferType type)
        {
            var buffer = new ComputeBuffer(count, stride, type);
            try
            {
                field.SetValue(renderer, buffer);
                return buffer;
            }
            catch
            {
                // Free() can only see buffers already attached to the renderer.
                buffer.Release();
                throw;
            }
        }

        private static IEnumerable<CodeInstruction> UseActualParticleCount(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int intReplacements = 0;
            int floatReplacements = 0;
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction instruction = code[i];
                if (instruction.opcode == OpCodes.Ldc_I4 && instruction.operand is int intVal && intVal == NativeCloudParticleCount)
                {
                    // Replace anchor in place so any branch labels remain attached.
                    instruction.opcode = OpCodes.Ldarg_0;
                    instruction.operand = null;
                    code.InsertRange(i + 1, new[]
                    {
                        new CodeInstruction(OpCodes.Ldfld, InstArrField),
                        new CodeInstruction(OpCodes.Ldlen),
                        new CodeInstruction(OpCodes.Conv_I4)
                    });
                    i += 3;
                    intReplacements++;
                }
                else if (instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float floatVal && floatVal == NativeCloudParticleCount)
                {
                    instruction.opcode = OpCodes.Ldarg_0;
                    instruction.operand = null;
                    code.InsertRange(i + 1, new[]
                    {
                        new CodeInstruction(OpCodes.Ldfld, InstArrField),
                        new CodeInstruction(OpCodes.Ldlen),
                        new CodeInstruction(OpCodes.Conv_R4)
                    });
                    i += 3;
                    floatReplacements++;
                }
            }
            if (intReplacements != 1 || floatReplacements != 1)
                throw new InvalidOperationException(
                    $"Expected one int and one float 32768 constant in CloudRenderer.Render (found int={intReplacements}, float={floatReplacements}).");
            return code;
        }
    }
}
