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

        // One native call per legal direction. A whole list of directions cannot
        // be speculated: a passing distance test consumes an extra random angle.
        private static unsafe float Distance(Site[] sites, Vector3 dir, float extent, float radius, int vector)
        {
            fixed (Site* p = sites)
                return tw_distance(p, (uint)sites.Length, dir.x, dir.y, dir.z, extent, radius, vector);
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
                float A(Vector3 d) => Original(sites, d, 8.1f, radius);
                float B(Vector3 d) => Contiguous(packed, d, 8.1f, radius);
                float C(Vector3 d) => Distance(packed, d, 8.1f, radius, 0);
                float D(Vector3 d) => Distance(packed, d, 8.1f, radius, 1);
                int zero = 0;
                foreach (var d in dirs)
                {
                    int bits = BitConverter.SingleToInt32Bits(A(d));
                    if (bits == 0) zero++;
                    Require(bits == BitConverter.SingleToInt32Bits(B(d)) &&
                        bits == BitConverter.SingleToInt32Bits(C(d)) &&
                        bits == BitConverter.SingleToInt32Bits(D(d)), "distance divergence " + count);
                }
                Console.WriteLine($"CHECK spacing {count} {zero}");
                void Run(Func<Vector3, float> f)
                {
                    int hash = 0;
                    foreach (var d in dirs) hash ^= BitConverter.SingleToInt32Bits(f(d));
                    sink ^= hash;
                }
                Func<Vector3, float> a = A, b = B, c = C, d1 = D;
                Test("spacing-" + count, count < 64 ? 12 : 2,
                    ("list", () => Run(a)), ("packed", () => Run(b)), ("cpp", () => Run(c)), ("simd", () => Run(d1)));
            }
        }
    }
}
