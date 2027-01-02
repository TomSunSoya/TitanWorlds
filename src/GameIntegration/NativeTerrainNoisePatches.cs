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
            (4, typeof(PlanetAlgorithm4), nameof(PrefixAlgo4)),
            (8, typeof(PlanetAlgorithm8), nameof(PrefixAlgo8))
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
                TryMethod(typeof(SimplexNoise), "fastfloor", typeof(double)),
                TryMethod(typeof(SimplexNoise), "dot", typeof(SimplexNoise.Grad), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(SimplexNoise), "InitMember", typeof(int)),
                typeof(SimplexNoise).TypeInitializer,
                TryMethod(typeof(Maths), nameof(Maths.Levelize2), typeof(double), typeof(double), typeof(double)),
                TryMethod(typeof(Maths), nameof(Maths.Levelize3), typeof(double), typeof(double), typeof(double))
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
    }
}
