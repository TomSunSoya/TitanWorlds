using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace TitanWorlds.Bench
{
    internal static partial class Hotspots
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private readonly struct Site
        {
            internal readonly Vector3 Point;
            internal readonly float Extent;

            internal Site(Vector3 point, float extent) { Point = point; Extent = extent; }
        }

        [DllImport("tw_relief_probe", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float tw_distance(Site* sites, uint count, float x, float y, float z,
            float extent, float radius, int vector);

        [DllImport("tw_relief_probe", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float tw_distance_precomputed(Site* sites, uint count, float x, float y, float z,
            float* limitSq, float defaultLimitSq, int vector);

        // One native call per legal direction. A whole list of directions cannot
        // be speculated: a passing distance test consumes an extra random angle.
        private static unsafe float Distance(Site[] sites, Vector3 dir, float extent, float radius, int vector)
        {
            fixed (Site* p = sites)
                return tw_distance(p, (uint)sites.Length, dir.x, dir.y, dir.z, extent, radius, vector);
        }

        private static unsafe float DistancePrecomputed(Site[] sites, float[] limitSq, float defaultLimitSq, Vector3 dir, int vector)
        {
            fixed (Site* p = sites)
            fixed (float* l = limitSq)
                return tw_distance_precomputed(p, (uint)sites.Length, dir.x, dir.y, dir.z, l, defaultLimitSq, vector);
        }

        private static float Original(List<Site> sites, Vector3 dir, float extent, float radius)
        {
            float min = float.PositiveInfinity;
            foreach (Site site in sites)
            {
                float d = (dir - site.Point).sqrMagnitude;
                float limit = Math.Max(2.1f * 14f, extent + site.Extent + 2.1f) / radius;
                if (d < limit * limit) return 0;
                min = Math.Min(min, d);
            }
            return min;
        }

        private static float Contiguous(Site[] sites, Vector3 dir, float extent, float radius)
        {
            float min = float.PositiveInfinity;
            for (int i = 0; i < sites.Length; i++)
            {
                ref readonly Site site = ref sites[i];
                float x = dir.x - site.Point.x, y = dir.y - site.Point.y, z = dir.z - site.Point.z;
                float d = x * x + y * y + z * z;
                float span = extent + site.Extent + 2.1f;
                float limit = (span < 2.1f * 14f ? 2.1f * 14f : span) / radius;
                if (d < limit * limit) return 0;
                if (d < min) min = d;
            }
            return min;
        }

        private static float PrecomputedAoS(Site[] sites, float[] limitSq, Vector3 dir)
        {
            float min = float.PositiveInfinity;
            for (int i = 0; i < sites.Length; i++)
            {
                ref readonly Site site = ref sites[i];
                float x = dir.x - site.Point.x, y = dir.y - site.Point.y, z = dir.z - site.Point.z;
                float d = x * x + y * y + z * z;
                if (d < limitSq[i]) return 0;
                if (d < min) min = d;
            }
            return min;
        }

        private static float PrecomputedUniformAoS(Site[] sites, float defaultLimitSq, Vector3 dir)
        {
            float min = float.PositiveInfinity;
            for (int i = 0; i < sites.Length; i++)
            {
                ref readonly Site site = ref sites[i];
                float x = dir.x - site.Point.x, y = dir.y - site.Point.y, z = dir.z - site.Point.z;
                float d = x * x + y * y + z * z;
                if (d < defaultLimitSq) return 0;
                if (d < min) min = d;
            }
            return min;
        }

        private static float PrecomputedSoA(float[] xs, float[] ys, float[] zs, float[] limitSq, Vector3 dir)
        {
            float min = float.PositiveInfinity;
            float dx0 = dir.x, dy0 = dir.y, dz0 = dir.z;
            for (int i = 0; i < xs.Length; i++)
            {
                float x = dx0 - xs[i], y = dy0 - ys[i], z = dz0 - zs[i];
                float d = x * x + y * y + z * z;
                if (d < limitSq[i]) return 0;
                if (d < min) min = d;
            }
            return min;
        }

        private static void SpacingCases()
        {
            Require(Marshal.SizeOf<Site>() == 16, "site size");
            var rng = new System.Random(4645);
            Vector3 Point() => new Vector3((float)rng.NextDouble() - .5f,
                (float)rng.NextDouble() - .5f, (float)rng.NextDouble() - .5f).normalized;
            var dirs = new Vector3[1024];
            for (int i = 0; i < dirs.Length; i++) dirs[i] = Point();
            foreach (int count in new[] { 3, 28, 127, 256, 512, 525 })
            {
                var sites = new List<Site>();
                for (int i = 0; i < count; i++) sites.Add(new Site(Point(), i % 17 == 0 ? 24 : i % 11));
                var packed = sites.ToArray();
                float radius = count < 32 ? 300f : 1000f;
                var limitSq = new float[count];
                var xs = new float[count];
                var ys = new float[count];
                var zs = new float[count];
                float defLim = (2.1f * 14f) / radius;
                float defLimSq = defLim * defLim;
                for (int i = 0; i < count; i++)
                {
                    xs[i] = packed[i].Point.x;
                    ys[i] = packed[i].Point.y;
                    zs[i] = packed[i].Point.z;
                    float span = 8.1f + packed[i].Extent + 2.1f;
                    float limit = (span < 2.1f * 14f ? 2.1f * 14f : span) / radius;
                    limitSq[i] = limit * limit;
                }
                float A(Vector3 d) => Original(sites, d, 8.1f, radius);
                float B(Vector3 d) => Contiguous(packed, d, 8.1f, radius);
                float C(Vector3 d) => Distance(packed, d, 8.1f, radius, 0);
                float D(Vector3 d) => Distance(packed, d, 8.1f, radius, 1);
                float E(Vector3 d) => PrecomputedAoS(packed, limitSq, d);
                float F(Vector3 d) => PrecomputedSoA(xs, ys, zs, limitSq, d);
                float G(Vector3 d) => DistancePrecomputed(packed, limitSq, defLimSq, d, 1);
                int zero = 0;
                foreach (var d in dirs)
                {
                    int bits = BitConverter.SingleToInt32Bits(A(d));
                    if (bits == 0) zero++;
                    Require(bits == BitConverter.SingleToInt32Bits(B(d)) &&
                        bits == BitConverter.SingleToInt32Bits(C(d)) &&
                        bits == BitConverter.SingleToInt32Bits(D(d)) &&
                        bits == BitConverter.SingleToInt32Bits(E(d)) &&
                        bits == BitConverter.SingleToInt32Bits(F(d)) &&
                        bits == BitConverter.SingleToInt32Bits(G(d)), "distance divergence " + count);
                }
                Console.WriteLine($"CHECK spacing {count} {zero}");
                void Run(Func<Vector3, float> f)
                {
                    int hash = 0;
                    foreach (var d in dirs) hash ^= BitConverter.SingleToInt32Bits(f(d));
                    sink ^= hash;
                }
                Func<Vector3, float> a = A, b = B, c = C, d1 = D, e = E, f1 = F, g = G;
                Test("spacing-" + count, count < 64 ? 12 : 2,
                    ("list", () => Run(a)), ("packed", () => Run(b)), ("cpp", () => Run(c)), ("simd", () => Run(d1)),
                    ("pre-aos", () => Run(e)), ("pre-soa", () => Run(f1)), ("pre-simd", () => Run(g)));
            }
            // Also verify uniform scalar path matches when extents fit inside NativeSolidCenterSpacing.
            var smallSites = new Site[128];
            for (int i = 0; i < smallSites.Length; i++) smallSites[i] = new Site(Point(), 1.5f);
            float uDef = (2.1f * 14f) / 1000f;
            float uDefSq = uDef * uDef;
            foreach (var d in dirs)
            {
                int bits = BitConverter.SingleToInt32Bits(Contiguous(smallSites, d, 2.0f, 1000f));
                Require(bits == BitConverter.SingleToInt32Bits(PrecomputedUniformAoS(smallSites, uDefSq, d)) &&
                    bits == BitConverter.SingleToInt32Bits(DistancePrecomputed(smallSites, null, uDefSq, d, 1)),
                    "uniform spacing divergence");
            }
            Test("spacing-uniform-128", 2,
                ("packed", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(Contiguous(smallSites, d, 2.0f, 1000f)); sink ^= h; }),
                ("pre-u-aos", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(PrecomputedUniformAoS(smallSites, uDefSq, d)); sink ^= h; }),
                ("pre-u-simd", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(DistancePrecomputed(smallSites, null, uDefSq, d, 1)); sink ^= h; }));
        }
    }
}
