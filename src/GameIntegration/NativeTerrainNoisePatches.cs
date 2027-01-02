using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Native;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Optional, fingerprint-gated batch SimplexNoise acceleration for
    /// PlanetAlgorithm1, 2, 4 and 8 GenerateTerrain. Leaves ScaledTerrainReliefPatches
    /// AfterTerrain Postfix running normally and explicitly preserves ScaleSampling
    /// horizontal frequency scaling. Any mismatch or error falls back to native code.
    /// Shared dependency conflicts disable the whole group; private algorithm
    /// conflicts isolate only that algorithm while preserving foreign and relief patches.
    /// </summary>
    internal static class NativeTerrainNoisePatches
    {
        private static readonly FieldInfo PermField =
            typeof(SimplexNoise).GetField("perm", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo PermMod12Field =
            typeof(SimplexNoise).GetField("permMod12", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo Grad3Field =
            typeof(SimplexNoise).GetField("grad3", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo F3Field =
            typeof(SimplexNoise).GetField("F3", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo G3Field =
            typeof(SimplexNoise).GetField("G3", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo PField =
            typeof(SimplexNoise).GetField("p", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo Algo4CirclesField =
            typeof(PlanetAlgorithm4).GetField("circles", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo Algo4HeightsField =
            typeof(PlanetAlgorithm4).GetField("heights", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo Algo10EllipsesField =
            typeof(PlanetAlgorithm10).GetField("ellipses", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo Algo10EccentricitiesField =
            typeof(PlanetAlgorithm10).GetField("eccentricities", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo Algo10HeightsField =
            typeof(PlanetAlgorithm10).GetField("heights", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly double[][] ExpectedGrad3 =
        {
            new[] { 1.0, 1.0, 0.0 }, new[] { -1.0, 1.0, 0.0 }, new[] { 1.0, -1.0, 0.0 }, new[] { -1.0, -1.0, 0.0 },
            new[] { 1.0, 0.0, 1.0 }, new[] { -1.0, 0.0, 1.0 }, new[] { 1.0, 0.0, -1.0 }, new[] { -1.0, 0.0, -1.0 },
            new[] { 0.0, 1.0, 1.0 }, new[] { 0.0, -1.0, 1.0 }, new[] { 0.0, 1.0, -1.0 }, new[] { 0.0, -1.0, -1.0 }
        };

        private static readonly (int AlgoId, Type AlgoType, string PrefixName)[] AlgoSpecs =
        {
            (1, typeof(PlanetAlgorithm1), nameof(PrefixAlgo1)),
            (2, typeof(PlanetAlgorithm2), nameof(PrefixAlgo2)),
            (3, typeof(PlanetAlgorithm3), nameof(PrefixAlgo3)),
            (4, typeof(PlanetAlgorithm4), nameof(PrefixAlgo4)),
            (5, typeof(PlanetAlgorithm5), nameof(PrefixAlgo5)),
            (6, typeof(PlanetAlgorithm6), nameof(PrefixAlgo6)),
            (7, typeof(PlanetAlgorithm7), nameof(PrefixAlgo7)),
            (8, typeof(PlanetAlgorithm8), nameof(PrefixAlgo8)),
            (9, typeof(PlanetAlgorithm9), nameof(PrefixAlgo9)),
            (10, typeof(PlanetAlgorithm10), nameof(PrefixAlgo10)),
            (11, typeof(PlanetAlgorithm11), nameof(PrefixAlgo11)),
            (12, typeof(PlanetAlgorithm12), nameof(PrefixAlgo12)),
            (13, typeof(PlanetAlgorithm13), nameof(PrefixAlgo13)),
            (14, typeof(PlanetAlgorithm14), nameof(PrefixAlgo14))
        };

        // Published atomically at install/revalidate/uninstall; hot paths read without locks.
        private static volatile int _activeAlgoMask;
        private static volatile int _isolatedAlgoMask;

        internal static int ActiveAlgoMask => _activeAlgoMask;
        internal static int IsolatedAlgoMask => _isolatedAlgoMask;

        internal static string ActiveAlgosLabel()
        {
            int mask = _activeAlgoMask;
            if (mask == 0) return "none";
            var ids = new List<string>();
            foreach (var spec in AlgoSpecs)
                if ((mask & (1 << spec.AlgoId)) != 0) ids.Add(spec.AlgoId.ToString());
            return ids.Count == 0 ? "none" : string.Join(",", ids);
        }

        internal static MethodBase[] SharedConflictMethods()
        {
            MethodBase[] methods =
            {
                TryMethod(typeof(SimplexNoise), nameof(SimplexNoise.Noise), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(SimplexNoise), nameof(SimplexNoise.Noise3DFBM),
                    typeof(double), typeof(double), typeof(double), typeof(int), typeof(double), typeof(double)),
                TryMethod(typeof(SimplexNoise), nameof(SimplexNoise.Noise3DFBMInitialAmp),
                    typeof(double), typeof(double), typeof(double), typeof(int), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(SimplexNoise), nameof(SimplexNoise.RidgedNoise),
                    typeof(double), typeof(double), typeof(double), typeof(int), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(SimplexNoise), "fastfloor", typeof(double)),
                TryMethod(typeof(SimplexNoise), "dot", typeof(SimplexNoise.Grad), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(SimplexNoise), "InitMember", typeof(int)),
                typeof(SimplexNoise).TypeInitializer,
                TryMethod(typeof(Maths), nameof(Maths.Levelize), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(Maths), nameof(Maths.Levelize2), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(Maths), nameof(Maths.Levelize3), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(Maths), nameof(Maths.Levelize4), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(PlanetAlgorithm3), "Lerp", typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(PlanetAlgorithm10), "Max", typeof(double), typeof(double)),
                TryMethod(typeof(PlanetAlgorithm10), "Remap", typeof(double), typeof(double), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(PlanetAlgorithm11), "Remap", typeof(double), typeof(double), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(PlanetAlgorithm12), "Remap", typeof(double), typeof(double), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(PlanetAlgorithm12), "CurveEvaluate", typeof(double)),
                TryMethod(typeof(PlanetAlgorithm13), "Remap", typeof(double), typeof(double), typeof(double), typeof(double), typeof(double))
            };
            return methods;
        }

        internal static MethodBase[] AllTargetMethods()
        {
            return AlgoSpecs.Select(s =>
                TryMethod(s.AlgoType, nameof(PlanetAlgorithm.GenerateTerrain), typeof(double), typeof(double))).ToArray();
        }

        internal static MethodBase[] AllDeclaredConflictMethods()
        {
            return AllTargetMethods().Concat(SharedConflictMethods()).Where(m => m != null).Distinct().ToArray();
        }

        internal static MethodBase TargetMethodForAlgo(int algoId)
        {
            foreach (var spec in AlgoSpecs)
                if (spec.AlgoId == algoId)
                    return TryMethod(spec.AlgoType, nameof(PlanetAlgorithm.GenerateTerrain), typeof(double), typeof(double));
            return null;
        }

        internal static int AlgoIdForTarget(MethodBase method)
        {
            if (method == null) return -1;
            foreach (var spec in AlgoSpecs)
                if (method.DeclaringType == spec.AlgoType) return spec.AlgoId;
            return -1;
        }

        internal static void MarkUninstalled()
        {
            _activeAlgoMask = 0;
            _isolatedAlgoMask = 0;
            NativeAccel.SetTerrainGroupStatus("off", "none");
        }

        internal static void UpdateInstalledMask(IEnumerable<int> activeIds, IEnumerable<int> isolatedIds)
        {
            int active = 0;
            int isolated = 0;
            foreach (int id in activeIds) active |= 1 << id;
            foreach (int id in isolatedIds) isolated |= 1 << id;
            _activeAlgoMask = active;
            _isolatedAlgoMask = isolated;
            NativeAccel.SetTerrainGroupStatus(active != 0 ? "on" : "off", ActiveAlgosLabel());
        }

        private static MethodBase TryMethod(Type type, string name, params Type[] parameters)
        {
            try { return PatchHelpers.DeclaredMethod(type, name, parameters); }
            catch { return null; }
        }

        internal static string ValidateStaticSimplexState()
        {
            if (Grad3Field == null || F3Field == null || G3Field == null || PField == null)
                return "missing SimplexNoise static table or constant fields.";
            object f3Obj = F3Field.GetValue(null);
            object g3Obj = G3Field.GetValue(null);
            if (!(f3Obj is double f3) || BitConverter.DoubleToInt64Bits(f3) != BitConverter.DoubleToInt64Bits(1.0 / 3.0))
                return "SimplexNoise.F3 constant differs from verified baseline.";
            if (!(g3Obj is double g3) || BitConverter.DoubleToInt64Bits(g3) != BitConverter.DoubleToInt64Bits(1.0 / 6.0))
                return "SimplexNoise.G3 constant differs from verified baseline.";
            if (!(PField.GetValue(null) is short[] pArr) || pArr.Length != 256)
                return "SimplexNoise.p permutation table layout changed.";
            if (!(Grad3Field.GetValue(null) is SimplexNoise.Grad[] grads) || grads.Length != ExpectedGrad3.Length)
                return "SimplexNoise.grad3 table layout changed.";
            for (int i = 0; i < ExpectedGrad3.Length; i++)
            {
                SimplexNoise.Grad g = grads[i];
                if (g == null ||
                    BitConverter.DoubleToInt64Bits(g.x) != BitConverter.DoubleToInt64Bits(ExpectedGrad3[i][0]) ||
                    BitConverter.DoubleToInt64Bits(g.y) != BitConverter.DoubleToInt64Bits(ExpectedGrad3[i][1]) ||
                    BitConverter.DoubleToInt64Bits(g.z) != BitConverter.DoubleToInt64Bits(ExpectedGrad3[i][2]))
                    return "SimplexNoise.grad3 table contents differ from verified baseline.";
            }
            return null;
        }

        internal static string ValidateRuntimePrerequisites()
        {
            NativeAccel.EnsureInitialized();
            if (!NativeAccel.TerrainEnabled)
                return "native terrain library unavailable (" + NativeAccel.FallbackReason + ").";
            if (PermField == null || PermMod12Field == null)
                return "missing SimplexNoise permutation table fields.";
            string staticErr = ValidateStaticSimplexState();
            if (staticErr != null)
                return staticErr;
            if (Marshal.SizeOf<Vector3>() != 12)
                return "unexpected Vector3 layout.";
            return null;
        }

        internal static void Install(Harmony harmony, RewriteAudit audit, MethodBase[] targets)
        {
            Type patch = typeof(NativeTerrainNoisePatches);
            var activeIds = new List<int>();
            var isolatedIds = new List<int>();
            var targetSet = new HashSet<MethodBase>(targets ?? Array.Empty<MethodBase>());
            foreach (var spec in AlgoSpecs)
            {
                MethodBase method = TargetMethodForAlgo(spec.AlgoId);
                if (method == null || !targetSet.Contains(method))
                {
                    isolatedIds.Add(spec.AlgoId);
                    continue;
                }
                if (spec.AlgoId == 4 && (Algo4CirclesField == null || Algo4HeightsField == null))
                {
                    isolatedIds.Add(spec.AlgoId);
                    continue;
                }
                if (spec.AlgoId == 10 && (Algo10EllipsesField == null || Algo10EccentricitiesField == null || Algo10HeightsField == null))
                {
                    isolatedIds.Add(spec.AlgoId);
                    continue;
                }
                harmony.Patch(method, prefix: PatchHelpers.Hook(patch, spec.PrefixName));
                RewriteAudit.Match(1);
                RewriteAudit.Rewrite(1);
                activeIds.Add(spec.AlgoId);
            }
            UpdateInstalledMask(activeIds, isolatedIds);
        }

        private static readonly ConditionalWeakTable<GalaxyData, object> ExpandedGalaxies =
            new ConditionalWeakTable<GalaxyData, object>();
        private static readonly object ExpandedMarker = new object();

        internal static void RegisterExpandedGalaxy(GalaxyData galaxy)
        {
            if (galaxy != null) ExpandedGalaxies.GetValue(galaxy, _ => ExpandedMarker);
        }

        internal static void UnregisterExpandedGalaxy(GalaxyData galaxy)
        {
            if (galaxy != null) ExpandedGalaxies.Remove(galaxy);
        }

        private static bool Active(PlanetData planet, int algoId) =>
            NativeAccel.TerrainEnabled &&
            (_activeAlgoMask & (1 << algoId)) != 0 &&
            planet != null && planet.galaxy != null &&
            (P2Runtime.ContractFor(planet.galaxy) != null ||
             ExpandedGalaxies.TryGetValue(planet.galaxy, out _)) &&
            OptionalPatchGroups.IsAvailable(FeatureId.NativeTerrainNoise);

        private static void RecordHit(PlanetData planet, int algoId)
        {
            NativeAccel.RecordTerrainHit(algoId);
            WorldFeatureState.Snapshot world = WorldFeatureState.Published;
            if (world != null && ReferenceEquals(world.Galaxy, planet.galaxy))
                WorldFeatureState.MarkTriggered(world, FeatureId.NativeTerrainNoise,
                    "native SIMD terrain noise accelerated generation");
        }

        private static bool TryWidenTables(int seed, out int[] perm32, out int[] permMod12_32)
        {
            var noise = new SimplexNoise(seed);
            var perm = PermField.GetValue(noise) as short[];
            var mod = PermMod12Field.GetValue(noise) as short[];
            if (perm == null || mod == null || perm.Length != 512 || mod.Length != 512)
            {
                perm32 = null;
                permMod12_32 = null;
                return false;
            }
            perm32 = new int[512];
            permMod12_32 = new int[512];
            for (int i = 0; i < 512; i++)
            {
                perm32[i] = perm[i];
                permMod12_32[i] = mod[i];
            }
            return true;
        }

        private static double Levelize(double f, double p, double o)
        {
            f = f / p - o;
            double fl = Math.Floor(f);
            double t = f - fl;
            t = (3.0 - t - t) * t * t;
            return (fl + t + o) * p;
        }

        private static double Levelize2(double f, double p, double o)
        {
            f = f / p - o;
            double fl = Math.Floor(f);
            double t = f - fl;
            t = (3.0 - t - t) * t * t;
            t = (3.0 - t - t) * t * t;
            return (fl + t + o) * p;
        }

        private static double Levelize3(double f, double p, double o)
        {
            f = f / p - o;
            double fl = Math.Floor(f);
            double t = f - fl;
            t = (3.0 - t - t) * t * t;
            t = (3.0 - t - t) * t * t;
            t = (3.0 - t - t) * t * t;
            return (fl + t + o) * p;
        }

        private static double Levelize4(double f, double p, double o)
        {
            f = f / p - o;
            double fl = Math.Floor(f);
            double t = f - fl;
            t = (3.0 - t - t) * t * t;
            t = (3.0 - t - t) * t * t;
            t = (3.0 - t - t) * t * t;
            t = (3.0 - t - t) * t * t;
            return (fl + t + o) * p;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Algo3Lerp(double a, double b, double t) => a + (b - a) * t;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Remap(double sourceMin, double sourceMax, double targetMin, double targetMax, double x) =>
            (x - sourceMin) / (sourceMax - sourceMin) * (targetMax - targetMin) + targetMin;

        private static bool PrefixAlgo1(PlanetData ___planet)
        {
            if (!Active(___planet, 1) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;

            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;

            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            double[] n2 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                if (!NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        0.01, 0.012, 0.01, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.5, 2.0, n0) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.0025, 0.0025, 0.0025, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 3, 0.5, 0.5, 2.0, n1) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.01, 0.012, 0.01, 1, 2.5, 8.0, 2.5, applyFreq, freq,
                        NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n2))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                double rad = radius;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double h = n0[i] * 3.0 + (-0.2);
                    double d = n1[i] * 3.0 * 0.9 + 0.5;
                    double d2 = d > 0.0 ? d * 0.5 : d;
                    double v = h + d2;
                    double v2 = v > 0.0 ? v * 0.5 : v * 1.6;
                    double finalH = v2 > 0.0 ? Levelize3(v2, 0.7, 0.0) : Levelize2(v2, 0.5, 0.0);
                    double m = n2[i] * 0.6 - 0.3;
                    double bio = v2 * 2.5 + m + 0.3;
                    double finalB = bio >= 1.0 ? (bio - 1.0) * 0.8 + 1.0 : bio;
                    heights[i] = (ushort)((rad + finalH + 0.2) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(finalB * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 1);
                return false;
            }
            catch
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
                ArrayPool<double>.Shared.Return(n2);
            }
        }

        private static bool PrefixAlgo2(PlanetData ___planet, double modX, double modY)
        {
            if (!Active(___planet, 2) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;

            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;

            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            modX = (3.0 - modX - modX) * modX * modX;
            double s0 = 0.0035;
            double s1 = 0.025 * modX + 0.0035 * (1.0 - modX);
            double s2 = 0.0035;
            const double c3 = 3.0;
            double m = 1.0 + 1.3 * modY;
            s0 *= m; s1 *= m; s2 *= m;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                if (!NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        s0, s1, s2, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.45, 1.8, n0) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        s0, s1, s2, 1, 2.0, 2.0, 2.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 3, 0.5, 0.5, 2.0, n1))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                double rad = radius;
                Vector3[] verts = raw.vertices;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double vy = verts[i].y;
                    double h0 = n0[i] * c3 + c3 * 0.4;
                    double r = 0.6 / (Math.Abs(h0) + 0.6) - 0.25;
                    double finalH = r < 0.0 ? r * 0.3 : r;
                    double lat = Math.Pow(Math.Abs(vy * 1.01), 3.0) * 1.0;
                    double n1c = n1[i] < 0.0 ? 0.0 : n1[i];
                    double latc = lat > 1.0 ? 1.0 : lat;
                    double finalB = finalH * 1.5 + n1c * 1.0 + latc;
                    heights[i] = (ushort)((rad + finalH + 0.1) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(finalB * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 2);
                return false;
            }
            catch
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
            }
        }

        private static bool PrefixAlgo4(PlanetAlgorithm4 __instance, PlanetData ___planet)
        {
            if (!Active(___planet, 4) || __instance == null || ___planet?.data?.vertices == null ||
                ___planet.data.heightData == null || ___planet.data.biomoData == null)
                return true;

            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;

            var circles = Algo4CirclesField?.GetValue(__instance) as Vector4[];
            var craterHeights = Algo4HeightsField?.GetValue(__instance) as double[];
            if (circles == null || craterHeights == null || circles.Length < 80 || craterHeights.Length < 80)
                return true;

            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                if (!NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        0.007, 0.007, 0.007, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 4, 0.5, 0.45, 1.8, n0) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.007, 0.007, 0.007, 1, 5.0, 5.0, 5.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 4, 0.5, 0.5, 2.0, n1))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                int cseed = rng.Next();
                for (int k = 0; k < 80; k++)
                {
                    VectorLF3 sn = RandomTable.SphericNormal(ref cseed, 1.0);
                    Vector4 v = new Vector4((float)sn.x, (float)sn.y, (float)sn.z);
                    v.Normalize();
                    v *= radius;
                    v.w = (float)sn.magnitude * 8f + 8f;
                    v.w *= v.w;
                    circles[k] = v;
                    craterHeights[k] = rng.NextDouble() * 0.4 + (double)0.2f;
                }

                double rad = radius;
                Vector3[] verts = raw.vertices;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double vx = verts[i].x * radius;
                    double vy = verts[i].y * radius;
                    double vz = verts[i].z * radius;
                    double v20 = n1[i];
                    double v21 = n0[i] * 1.5;
                    double v22 = v20 * 0.2;
                    double v23 = v21 * 0.08 + v22 * 2.0;
                    double v24 = 0.0;
                    for (int k = 0; k < 80; k++)
                    {
                        double dx = (double)circles[k].x - vx;
                        double dy = (double)circles[k].y - vy;
                        double dz = (double)circles[k].z - vz;
                        double d2 = dx * dx + dy * dy + dz * dz;
                        double cw = circles[k].w;
                        if (d2 > cw) continue;
                        double u = d2 / cw + v22 * 1.2;
                        if (u < 0.0) u = 0.0;
                        double u2 = u * u;
                        double u3 = u2 * u;
                        double cr = -15.0 * u3 + 21.833333333334 * u2 - 7.533333333333 * u + 0.7 + v22;
                        if (cr < 0.0) cr = 0.0;
                        cr = cr * cr * craterHeights[k];
                        if (cr > v24) v24 = cr;
                    }
                    double finalH = v24 + v23 + 0.2;
                    double bio = v21 * 2.0 + 0.8;
                    if (bio > 2.0) bio = 2.0;
                    else if (bio < 0.0) bio = 0.0;
                    bio = bio + (bio > 1.5 ? -v24 : v24) * 0.5;
                    bio = bio + v20 * 0.63;
                    heights[i] = (ushort)((rad + finalH + 0.1) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(bio * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 4);
                return false;
            }
            catch
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
            }
        }

        private static bool PrefixAlgo8(PlanetData ___planet, double modX, double modY)
        {
            if (!Active(___planet, 8) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;

            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;

            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            double s0 = 0.002 * modX;
            double s1 = 0.002 * modX * modX * 6.66667;
            double s2 = 0.002 * modX;
            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                if (!NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        s0, s1, s2, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.45, 1.8, n0))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                double rad = radius;
                float modYf = (float)modY * 0.01f;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                const float piF = 3.1415927f;
                for (int i = 0; i < len; i++)
                {
                    float n = Mathf.Clamp((float)n0[i] + 1f + modYf, 0f, 2f);
                    float v;
                    if ((double)n < 1.0)
                    {
                        float c = Mathf.Cos(n * piF) * 1.1f;
                        c = Mathf.Sign(c) * Mathf.Pow(c, 4f);
                        c = Mathf.Clamp(c, -1f, 1f);
                        v = 1f - (c + 1f) * 0.5f;
                    }
                    else
                    {
                        float c = Mathf.Cos((n - 1f) * piF) * 1.1f;
                        c = Mathf.Sign(c) * Mathf.Pow(c, 4f);
                        c = Mathf.Clamp(c, -1f, 1f);
                        v = 2f - (c + 1f) * 0.5f;
                    }
                    double finalH = v;
                    double b = v;
                    b = b < 1.0 ? Math.Max(b - 0.2, 0.0) * 1.25 : b;
                    b = b > 1.0 ? Math.Min(b * b, 2.0) : b;
                    b = Levelize2(b, 1.0, 0.0);
                    heights[i] = (ushort)((rad + finalH + 0.1) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(b * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 8);
                return false;
            }
            catch
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
            }
        }

        private static bool PrefixAlgo3(PlanetData ___planet, double modX)
        {
            if (!Active(___planet, 3) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;

            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;

            int widen = NativeAccel.WidenBeforeRadiusMul;
            if (widen < 0) return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] wx = ArrayPool<double>.Shared.Rent(len);
            double[] wy = ArrayPool<double>.Shared.Rent(len);
            double[] wz = ArrayPool<double>.Shared.Rent(len);
            double[] px = ArrayPool<double>.Shared.Rent(len);
            double[] py = ArrayPool<double>.Shared.Rent(len);
            double[] pz = ArrayPool<double>.Shared.Rent(len);
            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            double[] n2 = ArrayPool<double>.Shared.Rent(len);
            double[] n3 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                double rad = radius;
                Vector3[] verts = raw.vertices;
                for (int i = 0; i < len; i++)
                {
                    double vx = widen != 0 ? (double)verts[i].x * rad : (double)(verts[i].x * radius);
                    double vy = widen != 0 ? (double)verts[i].y * rad : (double)(verts[i].y * radius);
                    double vz = widen != 0 ? (double)verts[i].z * rad : (double)(verts[i].z * radius);
                    vx += Math.Sin(vy * 0.15) * 3.0;
                    vy += Math.Sin(vz * 0.15) * 3.0;
                    vz += Math.Sin(vx * 0.15) * 3.0;
                    wx[i] = vx; wy[i] = vy; wz[i] = vz;
                }

                // Call 0: s0.Noise3DFBM(vx*0.007*1.0, vy*0.007*1.1, vz*0.007*1.0, 6, 0.5, 1.8)
                for (int i = 0; i < len; i++)
                {
                    double x = wx[i] * 0.007 * 1.0;
                    double y = wy[i] * 0.007 * 1.1;
                    double z = wz[i] * 0.007 * 1.0;
                    px[i] = hasFreq ? x * freq : x;
                    py[i] = hasFreq ? y * freq : y;
                    pz[i] = hasFreq ? z * freq : z;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 6, 0.5, 0.5, 1.8, n0))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                // Call 1: s1.Noise3DFBM(vx*0.007*1.3+0.5, vy*0.007*2.8+0.2, vz*0.007*1.3+0.7, 3, 0.5, 2.0)
                for (int i = 0; i < len; i++)
                {
                    double x = wx[i] * 0.007 * 1.3 + 0.5;
                    double y = wy[i] * 0.007 * 2.8 + 0.2;
                    double z = wz[i] * 0.007 * 1.3 + 0.7;
                    px[i] = hasFreq ? x * freq : x;
                    py[i] = hasFreq ? y * freq : y;
                    pz[i] = hasFreq ? z * freq : z;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 3, 0.5, 0.5, 2.0, n1))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                // Call 2: s1.Noise3DFBM(vx*0.007*6.0, vy*0.007*12.0, vz*0.007*6.0, 2, 0.5, 2.0)
                for (int i = 0; i < len; i++)
                {
                    double x = wx[i] * 0.007 * 6.0;
                    double y = wy[i] * 0.007 * 12.0;
                    double z = wz[i] * 0.007 * 6.0;
                    px[i] = hasFreq ? x * freq : x;
                    py[i] = hasFreq ? y * freq : y;
                    pz[i] = hasFreq ? z * freq : z;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n2))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                // Call 3: s1.Noise3DFBM(vx*0.007*0.8, vy*0.007*0.8, vz*0.007*0.8, 2, 0.5, 2.0)
                for (int i = 0; i < len; i++)
                {
                    double x = wx[i] * 0.007 * 0.8;
                    double y = wy[i] * 0.007 * 0.8;
                    double z = wz[i] * 0.007 * 0.8;
                    px[i] = hasFreq ? x * freq : x;
                    py[i] = hasFreq ? y * freq : y;
                    pz[i] = hasFreq ? z * freq : z;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n3))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double num13 = n1[i] * 2.0;
                    double num14 = n2[i] * 2.0;
                    num14 = Algo3Lerp(num14, num14 * 0.1, modX);
                    double num15 = n3[i] * 2.0;
                    double num16 = n0[i] * 2.0 + 0.92;
                    double num17 = num13 * (double)Mathf.Abs((float)num15 + 0.5f);
                    num16 += (double)Mathf.Clamp01((float)(num17 - 0.35) * 1f);
                    if (num16 < 0.0) num16 *= 2.0;
                    double num18 = Levelize2(num16, 1.0, 0.0);
                    if (num18 > 0.0)
                    {
                        num18 = Levelize2(num16, 1.0, 0.0);
                        num18 = Algo3Lerp(Levelize4(num18, 1.0, 0.0), num18, modX);
                    }

                    double num19;
                    if (num18 <= 0.0) num19 = (double)Mathf.Lerp(-1f, 0f, (float)num18 + 1f);
                    else if (num18 <= 1.0) num19 = (double)Mathf.Lerp(0f, 0.3f, (float)num18) + num14 * 0.1;
                    else if (num18 <= 2.0) num19 = (double)Mathf.Lerp(0.3f, 1.2f, (float)num18 - 1f) + num14 * 0.12;
                    else num19 = (double)Mathf.Lerp(1.2f, 2f, (float)num18 - 2f) + num14 * 0.12;

                    double num20;
                    if (num18 <= 0.0) num20 = (double)Mathf.Lerp(-4f, 0f, (float)num18 + 1f);
                    else if (num18 <= 1.0) num20 = (double)Mathf.Lerp(0f, 0.3f, (float)num18) + num14 * 0.1;
                    else if (num18 <= 2.0) num20 = (double)Mathf.Lerp(0.3f, 1.4f, (float)num18 - 1f) + num14 * 0.12;
                    else num20 = (double)Mathf.Lerp(1.4f, 2.7f, (float)num18 - 2f) + num14 * 0.12;

                    double num11 = Algo3Lerp(num20, num19, modX);
                    if (num16 < 0.0) num16 *= 2.0;
                    if (num16 < 1.0) num16 = Levelize(num16, 1.0, 0.0);
                    double num12 = (double)Mathf.Abs((float)num16);
                    if (num12 <= 0.0) num12 = 0.0;
                    else if (num12 > 2.0) num12 = 2.0;
                    num12 += num12 <= 1.8 ? num14 * 0.2 : -num14 * 0.8;

                    heights[i] = (ushort)((rad + num11 + 0.2) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(num12 * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 3);
                return false;
            }
            catch
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(wx);
                ArrayPool<double>.Shared.Return(wy);
                ArrayPool<double>.Shared.Return(wz);
                ArrayPool<double>.Shared.Return(px);
                ArrayPool<double>.Shared.Return(py);
                ArrayPool<double>.Shared.Return(pz);
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
                ArrayPool<double>.Shared.Return(n2);
                ArrayPool<double>.Shared.Return(n3);
            }
        }

        private static bool PrefixAlgo5(PlanetData ___planet)
        {
            if (!Active(___planet, 5) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;

            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;

            int widen = NativeAccel.WidenBeforeRadiusMul;
            if (widen < 0) return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] ax = ArrayPool<double>.Shared.Rent(len);
            double[] ay = ArrayPool<double>.Shared.Rent(len);
            double[] az = ArrayPool<double>.Shared.Rent(len);
            double[] lx = ArrayPool<double>.Shared.Rent(len);
            double[] ly = ArrayPool<double>.Shared.Rent(len);
            double[] lz = ArrayPool<double>.Shared.Rent(len);
            double[] px = ArrayPool<double>.Shared.Rent(len);
            double[] py = ArrayPool<double>.Shared.Rent(len);
            double[] pz = ArrayPool<double>.Shared.Rent(len);
            double[] nA = ArrayPool<double>.Shared.Rent(len);
            double[] nB = ArrayPool<double>.Shared.Rent(len);
            double[] nC = ArrayPool<double>.Shared.Rent(len);
            double[] n3 = ArrayPool<double>.Shared.Rent(len);
            double[] n4 = ArrayPool<double>.Shared.Rent(len);
            double[] n5 = ArrayPool<double>.Shared.Rent(len);
            double[] n6 = ArrayPool<double>.Shared.Rent(len);
            double[] n7 = ArrayPool<double>.Shared.Rent(len);
            double[] hBuf = ArrayPool<double>.Shared.Rent(len);
            int[] condIdx = ArrayPool<int>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                double rad = radius;
                Vector3[] verts = raw.vertices;
                for (int i = 0; i < len; i++)
                {
                    double vx = widen != 0 ? (double)verts[i].x * rad : (double)(verts[i].x * radius);
                    double vy = widen != 0 ? (double)verts[i].y * rad : (double)(verts[i].y * radius);
                    double vz = widen != 0 ? (double)verts[i].z * rad : (double)(verts[i].z * radius);
                    ax[i] = vx; ay[i] = vy; az[i] = vz;
                    double sx = vx * 0.05;
                    double sy = vy * 0.05;
                    double sz = vz * 0.05;
                    px[i] = hasFreq ? sx * freq : sx;
                    py[i] = hasFreq ? sy * freq : sy;
                    pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nA))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }
                // Call 1: (vy*0.05, vz*0.05, vx*0.05)
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.05;
                    double sy = az[i] * 0.05;
                    double sz = ax[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx;
                    py[i] = hasFreq ? sy * freq : sy;
                    pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nB))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }
                // Call 2: (vz*0.05, vx*0.05, vy*0.05)
                for (int i = 0; i < len; i++)
                {
                    double sx = az[i] * 0.05;
                    double sy = ax[i] * 0.05;
                    double sz = ay[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx;
                    py[i] = hasFreq ? sy * freq : sy;
                    pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nC))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }
                // Warped coords + Call 3: s1.Noise(x0, y0, z0)
                for (int i = 0; i < len; i++)
                {
                    double x0 = Levelize(ax[i] * 0.007, 1.0, 0.0) + nA[i] * 0.04;
                    double y0 = Levelize(ay[i] * 0.007, 1.0, 0.0) + nB[i] * 0.04;
                    double z0 = Levelize(az[i] * 0.007, 1.0, 0.0) + nC[i] * 0.04;
                    lx[i] = x0; ly[i] = y0; lz[i] = z0;
                    px[i] = hasFreq ? x0 * freq : x0;
                    py[i] = hasFreq ? y0 * freq : y0;
                    pz[i] = hasFreq ? z0 * freq : z0;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, n3))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }
                // Call 4: s0.Noise3DFBM(vy*0.005, vz*0.005, vx*0.005, 4, 0.5, 2.0)
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.005;
                    double sy = az[i] * 0.005;
                    double sz = ax[i] * 0.005;
                    px[i] = hasFreq ? sx * freq : sx;
                    py[i] = hasFreq ? sy * freq : sy;
                    pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 4, 0.5, 0.5, 2.0, n4))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }
                // Call 5: s1.Noise3DFBM(x0*1.5, y0*1.5, z0*1.5, 2, 0.5, 2.0)
                for (int i = 0; i < len; i++)
                {
                    double sx = lx[i] * 1.5;
                    double sy = ly[i] * 1.5;
                    double sz = lz[i] * 1.5;
                    px[i] = hasFreq ? sx * freq : sx;
                    py[i] = hasFreq ? sy * freq : sy;
                    pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n5))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }
                // Call 6: s0.Noise3DFBM(vz*0.06, vy*0.06, vx*0.06, 2, 0.5, 2.0)
                for (int i = 0; i < len; i++)
                {
                    double sx = az[i] * 0.06;
                    double sy = ay[i] * 0.06;
                    double sz = ax[i] * 0.06;
                    px[i] = hasFreq ? sx * freq : sx;
                    py[i] = hasFreq ? sy * freq : sy;
                    pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n6))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                // First synthesis pass + gather conditional Call 7 indices (num18 > 0.0)
                int condCount = 0;
                for (int i = 0; i < len; i++)
                {
                    double num13 = Math.Abs(n3[i]);
                    double num14 = (0.16 - num13) * 10.0;
                    if (num14 <= 0.0) num14 = 0.0;
                    else if (num14 > 1.0) num14 = 1.0;
                    num14 *= num14;
                    double num15 = (n4[i] + 0.22) * 5.0;
                    if (num15 <= 0.0) num15 = 0.0;
                    else if (num15 > 1.0) num15 = 1.0;
                    double num16 = Math.Abs(n5[i]);
                    double h = 0.0 - num14 * 1.2 * num15;
                    if (!(h < 0.0)) h += num13 * 0.25 + num16 * 0.6;
                    h -= 0.1;
                    hBuf[i] = h;
                    double num18 = -0.3 - h;
                    if (num18 > 0.0)
                    {
                        condIdx[condCount] = i;
                        double sx = ax[i] * 0.16;
                        double sy = ay[i] * 0.16;
                        double sz = az[i] * 0.16;
                        px[condCount] = hasFreq ? sx * freq : sx;
                        py[condCount] = hasFreq ? sy * freq : sy;
                        pz[condCount] = hasFreq ? sz * freq : sz;
                        condCount++;
                    }
                }
                if (condCount > 0 &&
                    !NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, condCount, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, n7))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                // Atomic commit to game buffers after all native calls succeed.
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int c = 0; c < condCount; c++)
                {
                    int i = condIdx[c];
                    double num18 = -0.3 - hBuf[i];
                    double num19 = n7[c] - 1.0;
                    if (num18 > 1.0) num18 = 1.0;
                    num18 = (3.0 - num18 - num18) * num18 * num18;
                    hBuf[i] = -0.3 - num18 * (double)3.7f + num18 * num18 * num18 * num18 * num19 * 0.5;
                }
                for (int i = 0; i < len; i++)
                {
                    double num13 = Math.Abs(n3[i]);
                    double num9 = num13 * 2.1;
                    if (num9 < 0.0) num9 *= 5.0;
                    if (num9 <= -1.0) num9 = -1.0;
                    else if (num9 > 2.0) num9 = 2.0;
                    num9 += n6[i] * 0.6 * num9;
                    heights[i] = (ushort)((rad + hBuf[i] + 0.2) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(num9 * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 5);
                return false;
            }
            catch
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(ax);
                ArrayPool<double>.Shared.Return(ay);
                ArrayPool<double>.Shared.Return(az);
                ArrayPool<double>.Shared.Return(lx);
                ArrayPool<double>.Shared.Return(ly);
                ArrayPool<double>.Shared.Return(lz);
                ArrayPool<double>.Shared.Return(px);
                ArrayPool<double>.Shared.Return(py);
                ArrayPool<double>.Shared.Return(pz);
                ArrayPool<double>.Shared.Return(nA);
                ArrayPool<double>.Shared.Return(nB);
                ArrayPool<double>.Shared.Return(nC);
                ArrayPool<double>.Shared.Return(n3);
                ArrayPool<double>.Shared.Return(n4);
                ArrayPool<double>.Shared.Return(n5);
                ArrayPool<double>.Shared.Return(n6);
                ArrayPool<double>.Shared.Return(n7);
                ArrayPool<double>.Shared.Return(hBuf);
                ArrayPool<int>.Shared.Return(condIdx);
            }
        }

        private static bool PrefixAlgo11(PlanetData ___planet, double modX, double modY)
        {
            if (!Active(___planet, 11) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;

            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;

            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            double n0x = 0.002 * modX;
            double n0y = 0.002 * modX * 4.0;
            double n0z = 0.002 * modX;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            int seed3 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2) ||
                !TryWidenTables(seed3, out int[] p3, out int[] m3))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            double[] n2 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                // Call 0: s2.Noise3DFBM(vx*0.007*4.0, vy*0.007*8.0, vz*0.007*4.0, 3, 0.5, 2.0)
                // Call 1: s1.Noise3DFBM(vx*0.007*0.6, vy*0.007*1.5*2.5, vz*0.007*0.6, 6, 0.45, 1.8)
                // Call 2: s3.Noise3DFBM(vx*n0x, vy*n0y, vz*n0z, 5, 0.55, 2.0)
                if (!NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.007, 0.007, 0.007, 1, 4.0, 8.0, 4.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 3, 0.5, 0.5, 2.0, n0) ||
                    !NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        0.007, 0.007, 0.007, 1, 0.6, 1.5 * 2.5, 0.6, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.45, 1.8, n1) ||
                    !NativeAccel.EvalSimplexVec3Exact(p3, m3, raw.vertices, len, radius,
                        n0x, n0y, n0z, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 5, 0.5, 0.55, 2.0, n2))
                {
                    NativeAccel.RecordTerrainFallback();
                    return true;
                }

                double rad = radius;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double num20 = n1[i] * 0.95 + n0[i] * 0.05;
                    num20 = Remap(-1.0, 1.0, 0.0, 1.0, num20);
                    num20 = Math.Pow(num20, modY);
                    num20 += 1.0;
                    num20 = Levelize2(num20, 1.0, 0.0);

                    double num21 = Remap(-1.0, 1.0, 0.0, 1.0, n2[i]);
                    num21 = Math.Pow(num21, 0.65);
                    double num17 = Levelize3(num21, 1.0, 0.0) * num20;
                    double num16 = (num17 - 0.4) * 0.9;
                    num16 = Math.Max(-0.3, num16);

                    heights[i] = (ushort)((rad + num16) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(num17 * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 11);
                return false;
            }
            catch
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
                ArrayPool<double>.Shared.Return(n2);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Algo10Max(double a, double b) => a > b ? a : b;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Algo12CurveEvaluate(double t)
        {
            t /= 0.6;
            if (!(t < 1.0)) return 0.0;
            return Math.Pow(1.0 - t, 3.0) + Math.Pow(1.0 - t, 2.0) * 3.0 * t;
        }

        private static bool PrefixAlgo6(PlanetData ___planet)
        {
            if (!Active(___planet, 6) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;
            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;
            int widen = NativeAccel.WidenBeforeRadiusMul;
            if (widen < 0) return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            {
                NativeAccel.RecordTerrainFallback();
                return true;
            }

            double[] ax = ArrayPool<double>.Shared.Rent(len);
            double[] ay = ArrayPool<double>.Shared.Rent(len);
            double[] az = ArrayPool<double>.Shared.Rent(len);
            double[] lx = ArrayPool<double>.Shared.Rent(len);
            double[] ly = ArrayPool<double>.Shared.Rent(len);
            double[] lz = ArrayPool<double>.Shared.Rent(len);
            double[] px = ArrayPool<double>.Shared.Rent(len);
            double[] py = ArrayPool<double>.Shared.Rent(len);
            double[] pz = ArrayPool<double>.Shared.Rent(len);
            double[] nA = ArrayPool<double>.Shared.Rent(len);
            double[] nB = ArrayPool<double>.Shared.Rent(len);
            double[] nC = ArrayPool<double>.Shared.Rent(len);
            double[] n3 = ArrayPool<double>.Shared.Rent(len);
            double[] n4 = ArrayPool<double>.Shared.Rent(len);
            double[] n5 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                double rad = radius;
                Vector3[] verts = raw.vertices;
                for (int i = 0; i < len; i++)
                {
                    double vx = widen != 0 ? (double)verts[i].x * rad : (double)(verts[i].x * radius);
                    double vy = widen != 0 ? (double)verts[i].y * rad : (double)(verts[i].y * radius);
                    double vz = widen != 0 ? (double)verts[i].z * rad : (double)(verts[i].z * radius);
                    ax[i] = vx; ay[i] = vy; az[i] = vz;
                    double sx = vx * 0.05, sy = vy * 0.05, sz = vz * 0.05;
                    px[i] = hasFreq ? sx * freq : sx;
                    py[i] = hasFreq ? sy * freq : sy;
                    pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nA))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.05, sy = az[i] * 0.05, sz = ax[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nB))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = az[i] * 0.05, sy = ax[i] * 0.05, sz = ay[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nC))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double x0 = Levelize(ax[i] * 0.007, 1.0, 0.0) + nA[i] * 0.04;
                    double y0 = Levelize(ay[i] * 0.007, 1.0, 0.0) + nB[i] * 0.04;
                    double z0 = Levelize(az[i] * 0.007, 1.0, 0.0) + nC[i] * 0.04;
                    lx[i] = x0; ly[i] = y0; lz[i] = z0;
                    px[i] = hasFreq ? x0 * freq : x0; py[i] = hasFreq ? y0 * freq : y0; pz[i] = hasFreq ? z0 * freq : z0;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, n3))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.005, sy = az[i] * 0.005, sz = ax[i] * 0.005;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 4, 0.5, 0.5, 2.0, n4))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = lx[i] * 1.5, sy = ly[i] * 1.5, sz = lz[i] * 1.5;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n5))
                { NativeAccel.RecordTerrainFallback(); return true; }

                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double num13 = Math.Abs(n3[i]);
                    double num14 = (0.16 - num13) * 10.0;
                    if (num14 <= 0.0) num14 = 0.0; else if (num14 > 1.0) num14 = 1.0;
                    num14 *= num14;
                    double num15 = (n4[i] + 0.22) * 5.0;
                    if (num15 <= 0.0) num15 = 0.0; else if (num15 > 1.0) num15 = 1.0;
                    double num16 = Math.Abs(n5[i]);
                    double h = 0.0 - num14 * 1.2 * num15;
                    if (!(h < 0.0)) h += num13 * 0.25 + num16 * 0.6;
                    h -= 0.1;
                    double num17 = -0.3 - h;
                    if (num17 > 0.0)
                    {
                        if (num17 > 1.0) num17 = 1.0;
                        num17 = (3.0 - num17 - num17) * num17 * num17;
                        h = -0.3 - num17 * (double)3.7f;
                    }
                    double num18 = num14 > (double)0.3f ? num14 : (double)0.3f;
                    num18 = Levelize(num18, 0.7, 0.0);
                    if (!(h > (double)-0.8f)) h = (-num18 - num13) * (double)0.9f;
                    if (!(h > (double)-1.2f)) h = (double)-1.2f;
                    double bio = h * num14 + (num13 * 2.1 + (double)0.8f);
                    if (bio > (double)1.7f && bio < 2.0) bio = 2.0;
                    heights[i] = (ushort)((rad + h + 0.2) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(bio * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 6);
                return false;
            }
            catch { NativeAccel.RecordTerrainFallback(); return true; }
            finally
            {
                ArrayPool<double>.Shared.Return(ax); ArrayPool<double>.Shared.Return(ay); ArrayPool<double>.Shared.Return(az);
                ArrayPool<double>.Shared.Return(lx); ArrayPool<double>.Shared.Return(ly); ArrayPool<double>.Shared.Return(lz);
                ArrayPool<double>.Shared.Return(px); ArrayPool<double>.Shared.Return(py); ArrayPool<double>.Shared.Return(pz);
                ArrayPool<double>.Shared.Return(nA); ArrayPool<double>.Shared.Return(nB); ArrayPool<double>.Shared.Return(nC);
                ArrayPool<double>.Shared.Return(n3); ArrayPool<double>.Shared.Return(n4); ArrayPool<double>.Shared.Return(n5);
            }
        }

        private static bool PrefixAlgo7(PlanetData ___planet)
        {
            if (!Active(___planet, 7) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;
            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            { NativeAccel.RecordTerrainFallback(); return true; }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            double[] n2 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                if (!NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        0.008, 0.01, 0.01, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.5, 2.0, n0) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.0025, 0.0025, 0.0025, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 3, 0.5, 0.5, 2.0, n1) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.008, 0.01, 0.01, 1, 2.5, 8.0, 2.5, applyFreq, freq,
                        NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n2))
                { NativeAccel.RecordTerrainFallback(); return true; }

                double rad = radius;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double num19 = n1[i] * 3.0 * 0.9 + 0.5;
                    double num20 = num19 > 0.0 ? num19 * 0.5 : num19;
                    double num21 = (n0[i] * 3.0 + (-2.4)) + num20;
                    double num22 = num21 > 0.0 ? num21 * 0.5 : num21 * 1.6;
                    double num23 = num22 > 0.0 ? Levelize3(num22, 0.7, 0.0) : Levelize2(num22, 0.5, 0.0);
                    double num24 = n2[i] * 0.6 - 0.3;
                    double num25 = num22 * 2.5 + num24 + 0.3;
                    double bio = num25 < 1.0 ? num25 : (num25 - 1.0) * 0.8 + 1.0;
                    heights[i] = (ushort)((rad + num23) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(bio * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 7);
                return false;
            }
            catch { NativeAccel.RecordTerrainFallback(); return true; }
            finally
            {
                ArrayPool<double>.Shared.Return(n0); ArrayPool<double>.Shared.Return(n1); ArrayPool<double>.Shared.Return(n2);
            }
        }

        private static bool PrefixAlgo9(PlanetData ___planet, double modX, double modY)
        {
            if (!Active(___planet, 9) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;
            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            { NativeAccel.RecordTerrainFallback(); return true; }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            double[] n2 = ArrayPool<double>.Shared.Rent(len);
            double[] n3 = ArrayPool<double>.Shared.Rent(len);
            double[] n5 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                // Call 4 duplicates Call 1 (s1, 0.0025, 3, 0.5, 2.0) — reused directly.
                if (!NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        0.01, 0.012, 0.01, 1, 0.75, 0.5, 0.75, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.5, 2.0, n0) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.0025, 0.0025, 0.0025, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 3, 0.5, 0.5, 2.0, n1) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.01, 0.012, 0.01, 1, 2.5, 8.0, 2.5, applyFreq, freq,
                        NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n2) ||
                    !NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        0.01, 0.012, 0.01, 1, modX, modX, modX, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.5, 2.0, n3) ||
                    !NativeAccel.EvalSimplexVec3Exact(p2, m2, raw.vertices, len, radius,
                        0.01, 0.012, 0.01, 1, 1.5, 2.0, 1.5, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.5, 2.0, n5))
                { NativeAccel.RecordTerrainFallback(); return true; }

                double rad = radius;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double num19 = n1[i] * 3.0 * 0.9 + 0.5;
                    double num20 = num19 > 0.0 ? num19 * 0.5 : num19;
                    double num21 = (n0[i] * 3.0 + (-0.2)) + num20;
                    double num22 = num21 > 0.0 ? num21 * 0.5 : num21 * 1.6;
                    double num23 = num22 > 0.0 ? Levelize3(num22, 0.7, 0.0) : Levelize2(num22, 0.5, 0.0);
                    num23 += 0.618;
                    num23 = num23 > -1.0 ? num23 * 1.5 : num23 * 4.0;
                    double num24 = n2[i] * 0.6 - 0.3;
                    double num25 = num22 * 2.5 + num24 + 0.3;
                    double num18 = Levelize(num22 + 0.7, 1.0, 0.0);
                    double num26 = num19; // Call 4 duplicates Call 1
                    double num27 = num26 > 0.0 ? num26 * 0.5 : num26;
                    double num28 = (((n3[i] * 3.0 + (-0.2)) + num27) + 5.0) * 0.13;
                    num28 = Math.Pow(num28, 6.0) * 24.0 - 24.0;
                    double num29 = num23 >= -modY ? 0.0 : Math.Pow(Math.Min(Math.Abs(num23 + modY) / 5.0, 1.0), 1.0);
                    double num17 = num23 * (1.0 - num29) + num28 * num29;
                    if (num17 > 0.0) num17 *= 0.5;
                    double num30 = Math.Max(n5[i] * 3.0 + (-0.2) + 1.0, -0.99);
                    if (num30 > 0.0) num30 *= 0.25;
                    num18 = Math.Max(num18, 0.0);
                    double num31 = (double)Mathf.Clamp01((float)(num18 - 1.0));
                    if (num18 > 1.0) num18 = num31 * num30 * 1.15 + 1.0;
                    num18 = Math.Min(num18, 2.0);
                    heights[i] = (ushort)((rad + num17 + 0.2) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(num18 * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 9);
                return false;
            }
            catch { NativeAccel.RecordTerrainFallback(); return true; }
            finally
            {
                ArrayPool<double>.Shared.Return(n0); ArrayPool<double>.Shared.Return(n1);
                ArrayPool<double>.Shared.Return(n2); ArrayPool<double>.Shared.Return(n3);
                ArrayPool<double>.Shared.Return(n5);
            }
        }

        private static bool PrefixAlgo10(PlanetAlgorithm10 __instance, PlanetData ___planet)
        {
            if (!Active(___planet, 10) || __instance == null || ___planet?.data?.vertices == null ||
                ___planet.data.heightData == null || ___planet.data.biomoData == null)
                return true;
            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;
            var ellipses = Algo10EllipsesField?.GetValue(__instance) as Vector4[];
            var eccentricities = Algo10EccentricitiesField?.GetValue(__instance) as double[];
            var ellHeights = Algo10HeightsField?.GetValue(__instance) as double[];
            if (ellipses == null || eccentricities == null || ellHeights == null ||
                ellipses.Length < 10 || eccentricities.Length < 10 || ellHeights.Length < 10)
                return true;
            int widen = NativeAccel.WidenBeforeRadiusMul;
            if (widen < 0) return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;

            var rng = new DotNet35Random(___planet.seed);
            int seed0 = rng.Next();
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            int seed3 = rng.Next();
            if (!TryWidenTables(seed0, out int[] p0, out int[] m0) ||
                !TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2) ||
                !TryWidenTables(seed3, out int[] p3, out int[] m3))
            { NativeAccel.RecordTerrainFallback(); return true; }

            double[] ax = ArrayPool<double>.Shared.Rent(len);
            double[] ay = ArrayPool<double>.Shared.Rent(len);
            double[] az = ArrayPool<double>.Shared.Rent(len);
            double[] lx = ArrayPool<double>.Shared.Rent(len);
            double[] ly = ArrayPool<double>.Shared.Rent(len);
            double[] lz = ArrayPool<double>.Shared.Rent(len);
            double[] tx = ArrayPool<double>.Shared.Rent(len);
            double[] ty = ArrayPool<double>.Shared.Rent(len);
            double[] tz = ArrayPool<double>.Shared.Rent(len);
            double[] px = ArrayPool<double>.Shared.Rent(len);
            double[] py = ArrayPool<double>.Shared.Rent(len);
            double[] pz = ArrayPool<double>.Shared.Rent(len);
            double[] nA = ArrayPool<double>.Shared.Rent(len);
            double[] nB = ArrayPool<double>.Shared.Rent(len);
            double[] nC = ArrayPool<double>.Shared.Rent(len);
            double[] n3 = ArrayPool<double>.Shared.Rent(len);
            double[] n4 = ArrayPool<double>.Shared.Rent(len);
            double[] n5 = ArrayPool<double>.Shared.Rent(len);
            double[] n6 = ArrayPool<double>.Shared.Rent(len);
            double[] n7 = ArrayPool<double>.Shared.Rent(len);
            double[] n8 = ArrayPool<double>.Shared.Rent(len);
            double[] n9 = ArrayPool<double>.Shared.Rent(len);
            double[] n10 = ArrayPool<double>.Shared.Rent(len);
            double[] n11 = ArrayPool<double>.Shared.Rent(len);
            double[] hBuf = ArrayPool<double>.Shared.Rent(len);
            double[] bBuf = ArrayPool<double>.Shared.Rent(len);
            int[] condIdx = ArrayPool<int>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                double rad = radius;
                Vector3[] verts = raw.vertices;
                for (int i = 0; i < len; i++)
                {
                    double vx = widen != 0 ? (double)verts[i].x * rad : (double)(verts[i].x * radius);
                    double vy = widen != 0 ? (double)verts[i].y * rad : (double)(verts[i].y * radius);
                    double vz = widen != 0 ? (double)verts[i].z * rad : (double)(verts[i].z * radius);
                    ax[i] = vx; ay[i] = vy; az[i] = vz;
                    double sx = vx * 0.05, sy = vy * 0.05, sz = vz * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nA))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.05, sy = az[i] * 0.05, sz = ax[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nB))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = az[i] * 0.05, sy = ax[i] * 0.05, sz = ay[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nC))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double x0 = Levelize(ax[i] * 0.007, 1.0, 0.0) + nA[i] * 0.04;
                    double y0 = Levelize(ay[i] * 0.007, 1.0, 0.0) + nB[i] * 0.04;
                    double z0 = Levelize(az[i] * 0.007, 1.0, 0.0) + nC[i] * 0.04;
                    lx[i] = x0; ly[i] = y0; lz[i] = z0;
                    px[i] = hasFreq ? x0 * freq : x0; py[i] = hasFreq ? y0 * freq : y0; pz[i] = hasFreq ? z0 * freq : z0;
                }
                if (!NativeAccel.EvalSimplexSoa(p3, m3, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, n3))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.005, sy = az[i] * 0.005, sz = ax[i] * 0.005;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 4, 0.5, 0.5, 2.0, n4))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = lx[i] * 1.5, sy = ly[i] * 1.5, sz = lz[i] * 1.5;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p3, m3, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n5))
                { NativeAccel.RecordTerrainFallback(); return true; }
                // Call 6: s1.Noise3DFBM(vx*0.007*5.0, vy*0.007*5.0, vz*0.007*5.0, 4, 0.5, 2.0)
                for (int i = 0; i < len; i++)
                {
                    double sx = ax[i] * 0.007 * 5.0, sy = ay[i] * 0.007 * 5.0, sz = az[i] * 0.007 * 5.0;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 4, 0.5, 0.5, 2.0, n6))
                { NativeAccel.RecordTerrainFallback(); return true; }
                // Sin-warp coords (note tz uses already-warped tx)
                for (int i = 0; i < len; i++)
                {
                    double wx = ax[i] + Math.Sin(ay[i] * 0.15) * 2.0;
                    double wy = ay[i] + Math.Sin(az[i] * 0.15) * 2.0;
                    double wz = az[i] + Math.Sin(wx * 0.15) * 2.0;
                    wx *= 0.007; wy *= 0.007; wz *= 0.007;
                    tx[i] = wx; ty[i] = wy; tz[i] = wz;
                    double sx = wx * 0.6, sy = wy * 0.6, sz = wz * 0.6;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p0, m0, px, py, pz, len, NativeAccel.OpFbm3, 4, 0.5, 0.5, 1.8, n7))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = tx[i] * 6.0, sy = ty[i] * 6.0, sz = tz[i] * 6.0;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 5, 0.5, 0.5, 2.0, n8))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = tx[i] * 5.0 * 3.0, sy = ty[i] * 5.0, sz = tz[i] * 5.0;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 1, 0.5, 0.5, 2.0, n9))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double w = n9[i] * 0.3;
                    double sx = tx[i] * 5.0 * 3.0 + w, sy = ty[i] * 5.0 + w, sz = tz[i] * 5.0 + w;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 5, 0.5, 0.5, 2.0, n10))
                { NativeAccel.RecordTerrainFallback(); return true; }

                // Populate ellipses only after all unconditional native calls succeed.
                int cseed = rng.Next();
                var locEll = new Vector4[10];
                var locEcc = new double[10];
                var locH = new double[10];
                for (int k = 0; k < 10; k++)
                {
                    VectorLF3 sn = RandomTable.SphericNormal(ref cseed, 1.0);
                    Vector4 v = new Vector4((float)sn.x, (float)sn.y, (float)sn.z);
                    v.Normalize();
                    v *= radius;
                    v.w = (float)(rng.NextDouble() * 10.0 + 40.0);
                    locEll[k] = v;
                    locEcc[k] = rng.NextDouble() > 0.5
                        ? Remap(0.0, 1.0, 3.0, 5.0, rng.NextDouble())
                        : Remap(0.0, 1.0, 0.2, 1.0 / 3.0, rng.NextDouble());
                    locH[k] = Remap(0.0, 1.0, 1.0, 2.0, rng.NextDouble());
                }

                int condCount = 0;
                for (int i = 0; i < len; i++)
                {
                    double vx = ax[i], vy = ay[i], vz = az[i];
                    double num23 = Math.Abs(n3[i]);
                    double num24 = (0.16 - num23) * 10.0;
                    if (num24 <= 0.0) num24 = 0.0; else if (num24 > 1.0) num24 = 1.0;
                    num24 *= num24;
                    double num25 = (n4[i] + 0.22) * 5.0;
                    if (num25 <= 0.0) num25 = 0.0; else if (num25 > 1.0) num25 = 1.0;
                    double num26 = Math.Abs(n5[i]);
                    double num29 = n6[i];
                    double num30 = num29 * 0.2;
                    double remap29 = Remap(-1.0, 1.0, 0.2, 5.0, num29);
                    double num31 = 0.0;
                    for (int k = 0; k < 10; k++)
                    {
                        double dx = (double)locEll[k].x - vx;
                        double dy = (double)locEll[k].y - vy;
                        double dz = (double)locEll[k].z - vz;
                        double d = locEcc[k] * dx * dx + dy * dy + dz * dz;
                        d = remap29 * d;
                        double w2 = (double)(locEll[k].w * locEll[k].w);
                        if (d < w2)
                        {
                            double num44 = (double)(1f - Mathf.Sqrt((float)(d / w2)));
                            double num45 = 1.0 - num44;
                            double num46 = 1.0 - num45 * num45 * num45 * num45 + num30 * 2.0;
                            if (num46 < 0.0) num46 = 0.0;
                            num31 = Algo10Max(num31, locH[k] * num46);
                        }
                    }
                    double num32 = (double)Mathf.Pow((float)((n7[i] + 1.0) * 0.5), 1.3f);
                    double num33 = Remap(-1.0, 1.0, -0.1, 0.15, n8[i]);
                    double num35 = n10[i] * 0.1;
                    num32 = (double)(float)Levelize(Levelize4(num32, 1.0, 0.0), 1.0, 0.0);
                    num32 = Math.Min(1.0, num32);
                    if (num32 <= 0.8) num32 += num32 > 0.4 ? num35 : num33;
                    double num36 = num32 * 2.5 - num32 * num31;
                    double num27 = Algo10Max(num36, num33 * 2.0);
                    double num37 = (2.0 - num27) / 2.0;
                    num27 -= num24 * 1.2 * num25 * num37;
                    if (!(num27 < 0.0)) num27 += (num23 * 0.25 + num26 * 0.6) * num37;
                    num27 -= 0.1;
                    double num28 = Math.Abs(Algo10Max(num27, -1.0));
                    hBuf[i] = num27;
                    bBuf[i] = num28;
                    if (num32 < 0.4)
                    {
                        condIdx[condCount] = i;
                        double sx = tx[i] * 2.0 + 100.0, sy = ty[i] * 2.0 + 100.0, sz = tz[i] * 2.0 + 100.0;
                        px[condCount] = hasFreq ? sx * freq : sx;
                        py[condCount] = hasFreq ? sy * freq : sy;
                        pz[condCount] = hasFreq ? sz * freq : sz;
                        condCount++;
                    }
                }
                if (condCount > 0 &&
                    !NativeAccel.EvalSimplexSoa(p0, m0, px, py, pz, condCount, NativeAccel.OpFbm3, 5, 0.5, 0.5, 2.0, n11))
                { NativeAccel.RecordTerrainFallback(); return true; }

                // Atomic commit
                for (int k = 0; k < 10; k++) { ellipses[k] = locEll[k]; eccentricities[k] = locEcc[k]; ellHeights[k] = locH[k]; }
                for (int c = 0; c < condCount; c++)
                    bBuf[condIdx[c]] += Remap(-1.0, 1.0, -0.2, 0.2, n11[c]);
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    heights[i] = (ushort)((rad + hBuf[i] + 0.1) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(bBuf[i] * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 10);
                return false;
            }
            catch { NativeAccel.RecordTerrainFallback(); return true; }
            finally
            {
                ArrayPool<double>.Shared.Return(ax); ArrayPool<double>.Shared.Return(ay); ArrayPool<double>.Shared.Return(az);
                ArrayPool<double>.Shared.Return(lx); ArrayPool<double>.Shared.Return(ly); ArrayPool<double>.Shared.Return(lz);
                ArrayPool<double>.Shared.Return(tx); ArrayPool<double>.Shared.Return(ty); ArrayPool<double>.Shared.Return(tz);
                ArrayPool<double>.Shared.Return(px); ArrayPool<double>.Shared.Return(py); ArrayPool<double>.Shared.Return(pz);
                ArrayPool<double>.Shared.Return(nA); ArrayPool<double>.Shared.Return(nB); ArrayPool<double>.Shared.Return(nC);
                ArrayPool<double>.Shared.Return(n3); ArrayPool<double>.Shared.Return(n4); ArrayPool<double>.Shared.Return(n5);
                ArrayPool<double>.Shared.Return(n6); ArrayPool<double>.Shared.Return(n7); ArrayPool<double>.Shared.Return(n8);
                ArrayPool<double>.Shared.Return(n9); ArrayPool<double>.Shared.Return(n10); ArrayPool<double>.Shared.Return(n11);
                ArrayPool<double>.Shared.Return(hBuf); ArrayPool<double>.Shared.Return(bBuf); ArrayPool<int>.Shared.Return(condIdx);
            }
        }

        private static bool PrefixAlgo12(PlanetData ___planet, double modX, double modY)
        {
            if (!Active(___planet, 12) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;
            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;

            double scale = 1.1 * modX;
            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2))
            { NativeAccel.RecordTerrainFallback(); return true; }

            double[] ax = ArrayPool<double>.Shared.Rent(len);
            double[] ay = ArrayPool<double>.Shared.Rent(len);
            double[] az = ArrayPool<double>.Shared.Rent(len);
            double[] px = ArrayPool<double>.Shared.Rent(len);
            double[] py = ArrayPool<double>.Shared.Rent(len);
            double[] pz = ArrayPool<double>.Shared.Rent(len);
            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            double[] n2 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                // Note: PlanetAlgorithm12 does NOT multiply vertices by planet.radius!
                Vector3[] verts = raw.vertices;
                for (int i = 0; i < len; i++)
                {
                    double vx = (double)verts[i].x * scale;
                    double vy = ((double)verts[i].y * 2.5 * modY) * scale;
                    double vz = (double)verts[i].z * scale;
                    ax[i] = vx; ay[i] = vy; az[i] = vz;
                    px[i] = hasFreq ? vx * freq : vx;
                    py[i] = hasFreq ? vy * freq : vy;
                    pz[i] = hasFreq ? vz * freq : vz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 3, 0.5, 0.4, 2.0, n0))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double vx = ax[i], vy = ay[i] - n0[i] * 0.2, vz = az[i];
                    px[i] = hasFreq ? vx * freq : vx;
                    py[i] = hasFreq ? vy * freq : vy;
                    pz[i] = hasFreq ? vz * freq : vz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpRidged3, 6, 0.8, 0.7, 2.0, n1) ||
                    !NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3InitAmp, 6, 0.7, 0.6, 2.0, n2))
                { NativeAccel.RecordTerrainFallback(); return true; }

                double rad = ___planet.radius;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double lat = Math.Abs(Math.Asin((double)verts[i].y)) * 2.0 / 3.141592653589793;
                    double r = n1[i];
                    double d = n2[i];
                    d *= r + d;
                    d = 0.2 + 8.0 * d * r;
                    double v = Remap(-8.0, 8.0, 0.0, 1.0, d + 0.5);
                    v = Maths.Clamp01(v) + 0.5;
                    v = Math.Pow(v, 1.5) - Algo12CurveEvaluate((double)(float)(lat * 0.9));
                    double bio = v * 2.0;
                    double h = Maths.Clamp(bio, 0.0, 2.0) * 1.1 - 0.2;
                    heights[i] = (ushort)((rad + h) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(bio * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 12);
                return false;
            }
            catch { NativeAccel.RecordTerrainFallback(); return true; }
            finally
            {
                ArrayPool<double>.Shared.Return(ax); ArrayPool<double>.Shared.Return(ay); ArrayPool<double>.Shared.Return(az);
                ArrayPool<double>.Shared.Return(px); ArrayPool<double>.Shared.Return(py); ArrayPool<double>.Shared.Return(pz);
                ArrayPool<double>.Shared.Return(n0); ArrayPool<double>.Shared.Return(n1); ArrayPool<double>.Shared.Return(n2);
            }
        }

        private static bool PrefixAlgo13(PlanetData ___planet, double modX, double modY)
        {
            if (!Active(___planet, 13) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;
            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            double s = 0.007 * modX;
            var rng = new DotNet35Random(___planet.seed);
            int seed1 = rng.Next();
            if (!TryWidenTables(seed1, out int[] p1, out int[] m1))
            { NativeAccel.RecordTerrainFallback(); return true; }

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                if (!NativeAccel.EvalSimplexVec3Exact(p1, m1, raw.vertices, len, radius,
                        s, s, s, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        NativeAccel.OpFbm3, 6, 0.5, 0.5, 2.0, n0))
                { NativeAccel.RecordTerrainFallback(); return true; }

                double rad = radius;
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    double v = Remap(-1.0, 1.0, 0.0, 1.0, n0[i]);
                    v = Math.Pow(v, modY) * 3.0625;
                    v = Remap(0.0, 2.0, 0.0, 4.0, v);
                    if (v < 1.0) v = Math.Pow(v, 2.0);
                    double bio = Math.Min(v - 0.2, 4.0);
                    if (!(bio <= 2.0))
                    {
                        if (!(bio <= 3.0))
                        {
                            if (!(bio <= 3.5)) bio = 1.0 + 2.0 * (bio - 3.5);
                            else bio = 1.0;
                        }
                        else bio = 2.0 - 1.0 * (bio - 2.0);
                    }
                    heights[i] = (ushort)((rad + bio + 0.1) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(bio * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 13);
                return false;
            }
            catch { NativeAccel.RecordTerrainFallback(); return true; }
            finally { ArrayPool<double>.Shared.Return(n0); }
        }

        private static bool PrefixAlgo14(PlanetData ___planet)
        {
            if (!Active(___planet, 14) || ___planet?.data?.vertices == null || ___planet.data.heightData == null ||
                ___planet.data.biomoData == null)
                return true;
            PlanetRawData raw = ___planet.data;
            int len = raw.dataLength;
            if (len <= 0 || raw.vertices.Length < len || raw.heightData.Length < len || raw.biomoData.Length < len)
                return true;
            int widen = NativeAccel.WidenBeforeRadiusMul;
            if (widen < 0) return true;
            bool hasFreq = ScaledTerrainReliefPatches.TryGet(___planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;

            var rng = new DotNet35Random(___planet.seed);
            int seed0 = rng.Next();
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            int seed3 = rng.Next();
            if (!TryWidenTables(seed0, out int[] p0, out int[] m0) ||
                !TryWidenTables(seed1, out int[] p1, out int[] m1) ||
                !TryWidenTables(seed2, out int[] p2, out int[] m2) ||
                !TryWidenTables(seed3, out int[] p3, out int[] m3))
            { NativeAccel.RecordTerrainFallback(); return true; }

            double[] ax = ArrayPool<double>.Shared.Rent(len);
            double[] ay = ArrayPool<double>.Shared.Rent(len);
            double[] az = ArrayPool<double>.Shared.Rent(len);
            double[] lx = ArrayPool<double>.Shared.Rent(len);
            double[] ly = ArrayPool<double>.Shared.Rent(len);
            double[] lz = ArrayPool<double>.Shared.Rent(len);
            double[] wx = ArrayPool<double>.Shared.Rent(len);
            double[] wy = ArrayPool<double>.Shared.Rent(len);
            double[] wz = ArrayPool<double>.Shared.Rent(len);
            double[] px = ArrayPool<double>.Shared.Rent(len);
            double[] py = ArrayPool<double>.Shared.Rent(len);
            double[] pz = ArrayPool<double>.Shared.Rent(len);
            double[] nA = ArrayPool<double>.Shared.Rent(len);
            double[] nB = ArrayPool<double>.Shared.Rent(len);
            double[] nC = ArrayPool<double>.Shared.Rent(len);
            double[] n3 = ArrayPool<double>.Shared.Rent(len);
            double[] n4 = ArrayPool<double>.Shared.Rent(len);
            double[] n6 = ArrayPool<double>.Shared.Rent(len);
            double[] n7 = ArrayPool<double>.Shared.Rent(len);
            double[] n8 = ArrayPool<double>.Shared.Rent(len);
            double[] n9 = ArrayPool<double>.Shared.Rent(len);
            double[] n10 = ArrayPool<double>.Shared.Rent(len);
            double[] hBuf = ArrayPool<double>.Shared.Rent(len);
            double[] bBuf = ArrayPool<double>.Shared.Rent(len);
            int[] condIdx = ArrayPool<int>.Shared.Rent(len);
            try
            {
                float radius = ___planet.radius;
                double rad = radius;
                Vector3[] verts = raw.vertices;
                for (int i = 0; i < len; i++)
                {
                    double vx = widen != 0 ? (double)verts[i].x * rad : (double)(verts[i].x * radius);
                    double vy = widen != 0 ? (double)verts[i].y * rad : (double)(verts[i].y * radius);
                    double vz = widen != 0 ? (double)verts[i].z * rad : (double)(verts[i].z * radius);
                    ax[i] = vx; ay[i] = vy; az[i] = vz;
                    double sx = vx * 0.05, sy = vy * 0.05, sz = vz * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nA))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.05, sy = az[i] * 0.05, sz = ax[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nB))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = az[i] * 0.05, sy = ax[i] * 0.05, sz = ay[i] * 0.05;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, nC))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double x0 = Levelize(ax[i] * 0.007 / 2.0, 1.0, 0.0) + nA[i] * 0.04;
                    double y0 = Levelize(ay[i] * 0.007 / 2.0, 1.0, 0.0) + nB[i] * 0.04;
                    double z0 = Levelize(az[i] * 0.007 / 2.0, 1.0, 0.0) + nC[i] * 0.04;
                    lx[i] = x0; ly[i] = y0; lz[i] = z0;
                    px[i] = hasFreq ? x0 * freq : x0; py[i] = hasFreq ? y0 * freq : y0; pz[i] = hasFreq ? z0 * freq : z0;
                }
                if (!NativeAccel.EvalSimplexSoa(p3, m3, px, py, pz, len, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, n3))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = ay[i] * 0.005, sy = az[i] * 0.005, sz = ax[i] * 0.005;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p2, m2, px, py, pz, len, NativeAccel.OpFbm3, 4, 0.5, 0.5, 2.0, n4))
                { NativeAccel.RecordTerrainFallback(); return true; }
                // Note: Call 5 (s3.Noise3DFBM(lx*1.5, ly*1.5, lz*1.5, 2, 0.5, 2.0)) result is discarded by DSP (IL_0353: pop)!
                for (int i = 0; i < len; i++)
                {
                    double vx = ax[i] + Math.Sin(ay[i] * 0.15) * 3.0;
                    double vy = ay[i] + Math.Sin(az[i] * 0.15) * 3.0;
                    double vz = az[i] + Math.Sin(vx * 0.15) * 3.0;
                    wx[i] = vx; wy[i] = vy; wz[i] = vz;
                    double sx = vx * 0.007 * 1.0, sy = vy * 0.007 * 1.1, sz = vz * 0.007 * 1.0;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p0, m0, px, py, pz, len, NativeAccel.OpFbm3, 6, 0.5, 0.5, 1.8, n6))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = wx[i] * 0.007 * 1.3 + 0.5, sy = wy[i] * 0.007 * 2.8 + 0.2, sz = wz[i] * 0.007 * 1.3 + 0.7;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 3, 0.5, 0.5, 2.0, n7))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = wx[i] * 0.007 * 6.0, sy = wy[i] * 0.007 * 12.0, sz = wz[i] * 0.007 * 6.0;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n8))
                { NativeAccel.RecordTerrainFallback(); return true; }
                for (int i = 0; i < len; i++)
                {
                    double sx = wx[i] * 0.007 * 0.8, sy = wy[i] * 0.007 * 0.8, sz = wz[i] * 0.007 * 0.8;
                    px[i] = hasFreq ? sx * freq : sx; py[i] = hasFreq ? sy * freq : sy; pz[i] = hasFreq ? sz * freq : sz;
                }
                if (!NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, len, NativeAccel.OpFbm3, 2, 0.5, 0.5, 2.0, n9))
                { NativeAccel.RecordTerrainFallback(); return true; }

                int condCount = 0;
                for (int i = 0; i < len; i++)
                {
                    double num18 = Math.Abs(n3[i]);
                    double num19 = (0.12 - num18) * 10.0;
                    if (num19 <= 0.0) num19 = 0.0; else if (num19 > 1.0) num19 = 1.0;
                    num19 *= num19;
                    double num20 = (n4[i] + 0.22) * 5.0;
                    if (num20 <= 0.0) num20 = 0.0; else if (num20 > 1.0) num20 = 1.0;
                    double num23 = n7[i] * 2.0;
                    double num24 = n8[i] * 2.0;
                    double num25 = n9[i] * 2.0;
                    double num26 = n6[i] * 2.0 + 0.92;
                    double num27 = num23 * (double)Mathf.Abs((float)num25 + 0.5f);
                    num26 += (double)Mathf.Clamp01((float)(num27 - 0.35) * 1f);
                    if (num26 < 0.0) num26 = 0.0;
                    double num28 = Levelize2(num26, 1.0, 0.0);
                    if (num28 > 0.0) num28 = Levelize4(Levelize2(num26, 1.0, 0.0), 1.0, 0.0);
                    double num29;
                    if (num28 <= 0.0) num29 = (double)Mathf.Lerp(-4f, 0f, (float)num28 + 1f);
                    else if (num28 <= 1.0) num29 = (double)Mathf.Lerp(0f, 0.3f, (float)num28) + num24 * 0.1;
                    else if (num28 <= 2.0) num29 = (double)Mathf.Lerp(0.3f, 1.4f, (float)num28 - 1f) + num24 * 0.12;
                    else num29 = (double)Mathf.Lerp(1.4f, 2.7f, (float)num28 - 2f) + num24 * 0.12;
                    if (num26 < 0.0) num26 *= 2.0;
                    if (num26 < 1.0) num26 = Levelize(num26, 1.0, 0.0);
                    double num21 = 0.0 - num19 * 1.2 * num20;
                    if (!(num21 < 0.0)) num21 = num29;
                    num21 -= 0.1;
                    double num22 = (double)Mathf.Abs((float)num26);
                    double num30 = Math.Pow((double)Mathf.Clamp01((float)((-num21 + 2.0) / 2.5)), 10.0);
                    num22 = (1.0 - num30) * num22 + num30 * 2.0;
                    if (num22 <= 0.0) num22 = 0.0; else if (num22 > 2.0) num22 = 2.0;
                    num22 += (num22 <= 1.8 ? num24 * 0.2 : -num24 * 0.8) * (1.0 - num30);
                    hBuf[i] = num21;
                    bBuf[i] = num22;
                    double num31 = -0.3 - num21;
                    if (num31 > 0.0)
                    {
                        condIdx[condCount] = i;
                        double sx = wx[i] * 0.16, sy = wy[i] * 0.16, sz = wz[i] * 0.16;
                        px[condCount] = hasFreq ? sx * freq : sx;
                        py[condCount] = hasFreq ? sy * freq : sy;
                        pz[condCount] = hasFreq ? sz * freq : sz;
                        condCount++;
                    }
                }
                if (condCount > 0 &&
                    !NativeAccel.EvalSimplexSoa(p1, m1, px, py, pz, condCount, NativeAccel.OpNoise3, 1, 0.5, 0.5, 2.0, n10))
                { NativeAccel.RecordTerrainFallback(); return true; }

                for (int c = 0; c < condCount; c++)
                {
                    int i = condIdx[c];
                    double num31 = -0.3 - hBuf[i];
                    double num32 = n10[c] - 1.0;
                    if (num31 > 1.0) num31 = 1.0;
                    num31 = (3.0 - num31 - num31) * num31 * num31;
                    hBuf[i] = -0.3 - num31 * 10.0 + num31 * num31 * num31 * num31 * num32 * 0.5;
                }
                ushort[] heights = raw.heightData;
                byte[] biomes = raw.biomoData;
                for (int i = 0; i < len; i++)
                {
                    heights[i] = (ushort)((rad + hBuf[i] + 0.2) * 100.0);
                    biomes[i] = (byte)Mathf.Clamp((float)(bBuf[i] * 100.0), 0f, 200f);
                }
                RecordHit(___planet, 14);
                return false;
            }
            catch { NativeAccel.RecordTerrainFallback(); return true; }
            finally
            {
                ArrayPool<double>.Shared.Return(ax); ArrayPool<double>.Shared.Return(ay); ArrayPool<double>.Shared.Return(az);
                ArrayPool<double>.Shared.Return(lx); ArrayPool<double>.Shared.Return(ly); ArrayPool<double>.Shared.Return(lz);
                ArrayPool<double>.Shared.Return(wx); ArrayPool<double>.Shared.Return(wy); ArrayPool<double>.Shared.Return(wz);
                ArrayPool<double>.Shared.Return(px); ArrayPool<double>.Shared.Return(py); ArrayPool<double>.Shared.Return(pz);
                ArrayPool<double>.Shared.Return(nA); ArrayPool<double>.Shared.Return(nB); ArrayPool<double>.Shared.Return(nC);
                ArrayPool<double>.Shared.Return(n3); ArrayPool<double>.Shared.Return(n4); ArrayPool<double>.Shared.Return(n6);
                ArrayPool<double>.Shared.Return(n7); ArrayPool<double>.Shared.Return(n8); ArrayPool<double>.Shared.Return(n9);
                ArrayPool<double>.Shared.Return(n10); ArrayPool<double>.Shared.Return(hBuf); ArrayPool<double>.Shared.Return(bBuf);
                ArrayPool<int>.Shared.Return(condIdx);
            }
        }
    }
}
