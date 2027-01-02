using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using HarmonyLib;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;
using Relief = TitanWorlds.GameIntegration.ScaledTerrainReliefPatches;

namespace TitanWorlds.Bench
{
    internal static class NativeB
    {
        private const int Rounds = 7;
        private const uint NativeAbi = 4u;
        private const int ModeScalar = 0;
        private const int ModeSse2 = 1;
        private const int ModeAvx2 = 2;
        private const int ModeAvx512 = 3;
        private const int OpNoise3 = 0;
        private const int OpFbm3 = 1;
        private const int OpFbm3InitAmp = 2;
        private const int OpRidged3 = 3;

        private const int CenterCapacity = 512;
        private const float NativeSolidCenterSpacing = 2.1f * 14f;
        private const float BirthClearanceMeters = 24f;
        private const int PlacementAttempts = 96;
        private const int CandidateChoices = 6;

        private static int sink;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private readonly struct Site
        {
            internal readonly Vector3 Point;
            internal readonly float Extent;
            internal Site(Vector3 point, float extent) { Point = point; Extent = extent; }
        }

        [DllImport("TitanWorlds.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern uint tw_native_abi();
        [DllImport("TitanWorlds.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern uint tw_native_caps();
        [DllImport("TitanWorlds.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float tw_vein_min_dist_sq_pre(
            uint abi, float* sx, float* sy, float* sz, float* limitSq, uint count,
            float x, float y, float z, float uniformLimitSq, int mode);
        [DllImport("TitanWorlds.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe int tw_simplex3_eval_soa(
            uint abi, int* perm32, int* permMod12_32, double* px, double* py, double* pz,
            uint count, int op, int octaves, double initialAmp, double deltaAmp, double deltaWlen,
            double* outValues, int mode);
        [DllImport("TitanWorlds.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe int tw_simplex3_eval_vec3_exact(
            uint abi, int* perm32, int* permMod12_32, float* verticesXyz, uint count, float planetRadius, int widenBeforeRadiusMul,
            double mul1X, double mul1Y, double mul1Z, int hasMul2, double mul2X, double mul2Y, double mul2Z,
            int hasFreq, double freq, int op, int octaves, double initialAmp, double deltaAmp, double deltaWlen,
            double* outValues, int mode);
        [DllImport("TitanWorlds.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe int tw_query_height_batch(
            uint abi, float* verticesXyz, ushort* heightData, int* indexMap, int indexMapLen,
            int precision, int indexMapPrecision, int indexMapFaceStride, int indexMapCornerStride,
            float* qx, float* qy, float* qz, uint count, float resultScale, int widenFp, float* outHeights, int mode);

        [DllImport("tw_relief_probe", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe float tw_distance_precomputed(
            Site* sites, uint count, float x, float y, float z, float* limitSq, float defaultLimitSq, int vector);

        private static void Require(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException(msg);
        }

        private static int Main(string[] args)
        {
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                Require(Type.GetType("Mono.Runtime") != null && (args.Length == 2 || args.Length == 4), "Run via run_native_b.py");
                Require(Path.GetFullPath(typeof(P2Contract).Assembly.Location) == Path.GetFullPath(args[1]), "Plugin mismatch");
                string expectedNativePath = args.Length == 4 ? Path.GetFullPath(args[2]) : null;
                string expectedNativeSha = args.Length == 4 ? args[3].ToLowerInvariant() : null;
                if (args[0] == "verify-zip")
                    return RunVerifyZip(expectedNativePath, expectedNativeSha);
                bool measure = args[0] == "measure";
                Require(measure || args[0] == "check", "Expected check, measure, or verify-zip");
                Require(Marshal.SizeOf<Vector3>() == 12, "Vector3 must be 12 contiguous bytes");
                Require(Marshal.SizeOf<Site>() == 16, "Site must be 16 bytes");
                uint abi = tw_native_abi();
                uint caps = tw_native_caps();
                Require(abi == NativeAbi, "Unexpected native ABI " + abi);
                Console.WriteLine($"INFO abi={abi} caps={caps} sse2={(caps & 1) != 0} avx2={(caps & 2) != 0} avx512={(caps & 4) != 0} mode={args[0]}");

                RunP1Vein(measure);
                RunP2TerrainProfile(measure);
                RunP3SimplexAndAlgo1(measure);
                RunP4Algo248(measure);
                RunP5QueryHeight(measure);

                Console.WriteLine("PASS " + sink);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }

        private static void Bench(bool measure, string name, int repeat, params (string Label, Action Run)[] arms)
        {
            foreach (var arm in arms) { arm.Run(); arm.Run(); }
            if (!measure) return;
            for (int round = 0; round < Rounds; round++)
            {
                for (int j = 0; j < arms.Length; j++)
                {
                    var arm = arms[(round + j) % arms.Length];
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < repeat; i++) arm.Run();
                    long elapsed = Stopwatch.GetTimestamp() - start;
                    Console.WriteLine($"ROW {name} {arm.Label} {round} {repeat} {elapsed * 1000d / Stopwatch.Frequency / repeat:F6}");
                }
            }
        }

        // ==================== P1: Vein SoA AVX2/SSE2 vs Round-2 C# & AoS SSE2 ====================
        private static unsafe float EvalVeinSoaNative(float[] sx, float[] sy, float[] sz, float[] limitSq, int count,
            Vector3 d, float uniformLimitSq, int mode)
        {
            fixed (float* px = sx)
            fixed (float* py = sy)
            fixed (float* pz = sz)
            fixed (float* pl = limitSq)
            {
                float r = tw_vein_min_dist_sq_pre(NativeAbi, px, py, pz, pl, (uint)count, d.x, d.y, d.z, uniformLimitSq, mode);
                if (r >= 0f) return r;
            }
            // Exact managed fallback on NaN or invalid signal
            return EvalVeinSoaManaged(sx, sy, sz, limitSq, count, d, uniformLimitSq);
        }

        private static float EvalVeinSoaManaged(float[] sx, float[] sy, float[] sz, float[] limitSq, int count,
            Vector3 d, float uniformLimitSq)
        {
            float min = float.PositiveInfinity;
            float dx0 = d.x, dy0 = d.y, dz0 = d.z;
            if (limitSq == null)
            {
                for (int j = 0; j < count; j++)
                {
                    float x = dx0 - sx[j], y = dy0 - sy[j], z = dz0 - sz[j];
                    float dist = x * x + y * y + z * z;
                    if (dist < uniformLimitSq) return 0f;
                    if (dist < min || float.IsNaN(dist)) min = dist;
                }
                return min;
            }
            for (int j = 0; j < count; j++)
            {
                float x = dx0 - sx[j], y = dy0 - sy[j], z = dz0 - sz[j];
                float dist = x * x + y * y + z * z;
                if (dist < limitSq[j]) return 0f;
                if (dist < min || float.IsNaN(dist)) min = dist;
            }
            return min;
        }

        private static unsafe float EvalVeinAosSse2(Site[] sites, float[] limitSq, int count, Vector3 d, float uniformLimitSq)
        {
            fixed (Site* ps = sites)
            fixed (float* pl = limitSq)
            {
                return tw_distance_precomputed(ps, (uint)count, d.x, d.y, d.z, pl, uniformLimitSq, 1);
            }
        }

        private static float EvalVeinAosManaged(Site[] sites, float[] limitSq, int count, Vector3 d, float uniformLimitSq)
        {
            float min = float.PositiveInfinity;
            if (limitSq == null)
            {
                for (int j = 0; j < count; j++)
                {
                    ref readonly Site s = ref sites[j];
                    float x = d.x - s.Point.x, y = d.y - s.Point.y, z = d.z - s.Point.z;
                    float dist = x * x + y * y + z * z;
                    if (dist < uniformLimitSq) return 0f;
                    if (dist < min || float.IsNaN(dist)) min = dist;
                }
                return min;
            }
            for (int j = 0; j < count; j++)
            {
                ref readonly Site s = ref sites[j];
                float x = d.x - s.Point.x, y = d.y - s.Point.y, z = d.z - s.Point.z;
                float dist = x * x + y * y + z * z;
                if (dist < limitSq[j]) return 0f;
                if (dist < min || float.IsNaN(dist)) min = dist;
            }
            return min;
        }

        private enum VeinMode { ProductManaged, SoaManaged, AosSse2, SoaScalar, SoaSse2, SoaAvx2 }

        private sealed class TemplateMirror
        {
            internal readonly List<int> Slots;
            internal readonly EVeinType Type;
            internal readonly Vector2[] Offsets;
            internal readonly float Extent;
            internal TemplateMirror(List<int> slots, VeinData[] native, Vector3 center, float scale, float radius)
            {
                Slots = slots;
                Type = native[slots[0]].type;
                Offsets = new Vector2[slots.Count];
                Tangents(center, out Vector3 tangent, out Vector3 bitangent);
                for (int i = 0; i < slots.Count; i++)
                {
                    Vector3 dir = native[slots[i]].pos.normalized;
                    float proj = Vector3.Dot(dir, center);
                    Offsets[i] = new Vector2(Vector3.Dot(dir, tangent), Vector3.Dot(dir, bitangent)) / (scale * proj);
                    Extent = Math.Max(Extent, Offsets[i].magnitude * radius);
                }
            }
        }

        private static void Tangents(Vector3 center, out Vector3 tangent, out Vector3 bitangent)
        {
            Vector3 refAxis = Math.Abs(center.y) < 0.9f ? Vector3.up : Vector3.right;
            tangent = Vector3.Cross(refAxis, center).normalized;
            bitangent = Vector3.Cross(center, tangent);
        }

        // Exact mirror of AreaVeinClusters.Build logic allowing backend switching for apples-to-apples P1 timing.
        private static (string Sig, int Calls, int Added, int Nodes) BuildVeinVariant(
            PlanetData planet, VeinData[] native, Vector3[] centers, int groups, Func<Vector3, float> queryHeight, VeinMode mode)
        {
            if (mode == VeinMode.ProductManaged)
            {
                int prodCalls = 0;
                var plan = AreaVeinClusters.Build(planet, native, native, centers, groups, v => { prodCalls++; return queryHeight(v); });
                return (PlanSig(plan), prodCalls, plan.AddedClusters, plan.Deposits.Count);
            }
            int calls = 0;
            float Height(Vector3 v) { calls++; return queryHeight(v); }
            float radius = planet.realRadius;
            var groupMap = new List<int>[CenterCapacity + 1];
            for (int i = 1; i < native.Length; i++)
            {
                var v = native[i];
                if (v.id != i || v.groupIndex < 1 || v.groupIndex > CenterCapacity) continue;
                (groupMap[v.groupIndex] ??= new List<int>()).Add(i);
            }
            int refSolid = groups;
            int targetSolid = (int)Math.Round(refSolid * (double)planet.scale * planet.scale, MidpointRounding.AwayFromZero);
            int requested = Math.Max(0, targetSolid - refSolid);
            int cap = CenterCapacity - groups;
            int goal = Math.Min(requested, cap);
            var templates = new List<TemplateMirror>(groups);
            var sites = new Site[CenterCapacity + 1];
            var sx = new float[CenterCapacity + 1];
            var sy = new float[CenterCapacity + 1];
            var sz = new float[CenterCapacity + 1];
            var sext = new float[CenterCapacity + 1];
            int siteCount = 0;
            float maxSiteExtent = 0f;
            int maxSlots = 0;
            for (int id = 1; id <= groups; id++)
            {
                Vector3 center = centers[id - 1].normalized;
                var slots = groupMap[id];
                float extent = 0f;
                foreach (int slot in slots)
                    extent = Math.Max(extent, (native[slot].pos.normalized - center).magnitude * radius);
                templates.Add(new TemplateMirror(slots, native, center, planet.scale, radius));
                if (slots.Count > maxSlots) maxSlots = slots.Count;
                sites[siteCount] = new Site(center, extent);
                sx[siteCount] = center.x; sy[siteCount] = center.y; sz[siteCount] = center.z; sext[siteCount] = extent;
                siteCount++;
                if (extent > maxSiteExtent) maxSiteExtent = extent;
            }
            int seed = unchecked(planet.seed * 397 ^ planet.id * 7919 ^ 0x27D4EB2D) & int.MaxValue;
            var random = new DotNet35Random(seed);
            for (int i = templates.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (templates[i], templates[j]) = (templates[j], templates[i]);
            }
            float defaultLimit = NativeSolidCenterSpacing / radius;
            float defaultLimitSq = defaultLimit * defaultLimit;
            var limitSq = new float[sites.Length];
            var sample = new Vector3[maxSlots];
            var deposits = new List<VeinData>(goal * maxSlots);
            int added = 0, misses = 0, next = 0;
            while (added < goal && misses < templates.Count)
            {
                TemplateMirror tpl = templates[next++ % templates.Count];
                Vector3 bestCenter = Vector3.zero;
                Vector3[] bestPos = null;
                float bestSpacing = 0f;
                int valid = 0;
                bool uniform = tpl.Extent + maxSiteExtent + 2.1f <= NativeSolidCenterSpacing &&
                    !float.IsNaN(tpl.Extent) && !float.IsNaN(maxSiteExtent);
                if (!uniform)
                {
                    for (int j = 0; j < siteCount; j++)
                    {
                        float span = tpl.Extent + sext[j] + 2.1f;
                        float lim = (span < NativeSolidCenterSpacing ? NativeSolidCenterSpacing : span) / radius;
                        limitSq[j] = lim * lim;
                    }
                }
                float[] activeLimits = uniform ? null : limitSq;
                for (int attempt = 0; attempt < PlacementAttempts && valid < CandidateChoices; attempt++)
                {
                    double z = random.NextDouble() * 2d - 1d;
                    double lon = random.NextDouble() * 2d * Math.PI;
                    double ring = Math.Sqrt(1d - z * z);
                    var dir = new Vector3((float)(ring * Math.Cos(lon)), (float)z, (float)(ring * Math.Sin(lon)));
                    float ch = Height(dir);
                    if (float.IsNaN(ch) || float.IsInfinity(ch) || ch <= 0f || ch < planet.radius) continue;

                    float minSpacing;
                    if (siteCount < 16 && (mode == VeinMode.AosSse2 || mode == VeinMode.SoaSse2 || mode == VeinMode.SoaAvx2))
                        minSpacing = EvalVeinSoaManaged(sx, sy, sz, activeLimits, siteCount, dir, defaultLimitSq);
                    else
                        minSpacing = mode switch
                        {
                            VeinMode.SoaManaged => EvalVeinSoaManaged(sx, sy, sz, activeLimits, siteCount, dir, defaultLimitSq),
                            VeinMode.AosSse2 => EvalVeinAosSse2(sites, activeLimits, siteCount, dir, defaultLimitSq),
                            VeinMode.SoaScalar => EvalVeinSoaNative(sx, sy, sz, activeLimits, siteCount, dir, defaultLimitSq, ModeScalar),
                            VeinMode.SoaSse2 => EvalVeinSoaNative(sx, sy, sz, activeLimits, siteCount, dir, defaultLimitSq, ModeSse2),
                            VeinMode.SoaAvx2 => EvalVeinSoaNative(sx, sy, sz, activeLimits, siteCount, dir, defaultLimitSq, ModeAvx2),
                            _ => throw new InvalidOperationException()
                        };
                    if (minSpacing == 0f) continue;

                    Tangents(dir, out Vector3 tangent, out Vector3 bitangent);
                    double angle = random.NextDouble() * 2 * Math.PI;
                    float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                    Vector3 first = tangent * cos + bitangent * sin;
                    Vector3 second = bitangent * cos - tangent * sin;
                    int slotCount = tpl.Slots.Count;
                    int k = 0;
                    for (; k < slotCount; k++)
                    {
                        Vector2 off = tpl.Offsets[k];
                        Vector3 dep = (dir + first * off.x + second * off.y).normalized;
                        float h = Height(dep);
                        if (float.IsNaN(h) || float.IsInfinity(h) || h <= 0f || h < planet.radius) break;
                        sample[k] = dep * (h * planet.scale);
                    }
                    if (k != slotCount) continue;
                    valid++;
                    if (minSpacing <= bestSpacing) continue;
                    bestSpacing = minSpacing;
                    bestCenter = dir;
                    if (bestPos == null) bestPos = new Vector3[slotCount];
                    Array.Copy(sample, bestPos, slotCount);
                }
                if (bestPos == null) { misses++; continue; }
                misses = 0;
                short groupId = (short)(groups + ++added);
                for (int i = 0; i < bestPos.Length; i++)
                {
                    var v = native[tpl.Slots[i]];
                    v.id = 0; v.groupIndex = groupId; v.pos = bestPos[i];
                    deposits.Add(v);
                }
                sites[siteCount] = new Site(bestCenter, tpl.Extent);
                sx[siteCount] = bestCenter.x; sy[siteCount] = bestCenter.y; sz[siteCount] = bestCenter.z; sext[siteCount] = tpl.Extent;
                siteCount++;
                if (tpl.Extent > maxSiteExtent) maxSiteExtent = tpl.Extent;
            }
            string limit = added < goal ? (goal < requested ? "center-capacity+legal-terrain-or-spacing" : "legal-terrain-or-spacing")
                : (goal < requested ? "center-capacity" : "none");
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(limit); w.Write(targetSolid); w.Write(added);
            foreach (var v in deposits)
            {
                w.Write((int)v.type); w.Write(v.groupIndex); w.Write(v.amount);
                w.Write(v.pos.x); w.Write(v.pos.y); w.Write(v.pos.z);
            }
            w.Flush();
            using var sha = SHA256.Create();
            return (BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", ""), calls, added, deposits.Count);
        }

        private static string PlanSig(AreaVeinClusters.Plan plan)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(plan.Limit); w.Write(plan.TargetSolid); w.Write(plan.AddedClusters);
            foreach (var v in plan.Deposits)
            {
                w.Write((int)v.type); w.Write(v.groupIndex); w.Write(v.amount);
                w.Write(v.pos.x); w.Write(v.pos.y); w.Write(v.pos.z);
            }
            w.Flush();
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", "");
        }

        private static void RunP1Vein(bool measure)
        {
            Console.WriteLine("=== P1: VEIN SPACING & FULL PLANNER ===");
            var rng = new System.Random(4645);
            Vector3 Point() => new Vector3((float)rng.NextDouble() - .5f,
                (float)rng.NextDouble() - .5f, (float)rng.NextDouble() - .5f).normalized;
            var dirs = new Vector3[1024];
            for (int i = 0; i < dirs.Length; i++) dirs[i] = Point();
            foreach (int count in new[] { 3, 28, 127, 256, 512, 525 })
            {
                var sites = new Site[count];
                var sx = new float[count];
                var sy = new float[count];
                var sz = new float[count];
                var lim = new float[count];
                float radius = count < 32 ? 300f : 1000f;
                float defLim = (2.1f * 14f) / radius;
                float defLimSq = defLim * defLim;
                for (int i = 0; i < count; i++)
                {
                    var p = Point();
                    float ext = i % 17 == 0 ? 24 : i % 11;
                    sites[i] = new Site(p, ext);
                    sx[i] = p.x; sy[i] = p.y; sz[i] = p.z;
                    float span = 8.1f + ext + 2.1f;
                    float l = (span < 2.1f * 14f ? 2.1f * 14f : span) / radius;
                    lim[i] = l * l;
                }
                foreach (var d in dirs)
                {
                    int b0 = BitConverter.SingleToInt32Bits(EvalVeinAosManaged(sites, lim, count, d, defLimSq));
                    Require(b0 == BitConverter.SingleToInt32Bits(EvalVeinSoaManaged(sx, sy, sz, lim, count, d, defLimSq)) &&
                            b0 == BitConverter.SingleToInt32Bits(EvalVeinAosSse2(sites, lim, count, d, defLimSq)) &&
                            b0 == BitConverter.SingleToInt32Bits(EvalVeinSoaNative(sx, sy, sz, lim, count, d, defLimSq, ModeScalar)) &&
                            b0 == BitConverter.SingleToInt32Bits(EvalVeinSoaNative(sx, sy, sz, lim, count, d, defLimSq, ModeSse2)) &&
                            b0 == BitConverter.SingleToInt32Bits(EvalVeinSoaNative(sx, sy, sz, lim, count, d, defLimSq, ModeAvx2)),
                        "P1 spacing mismatch count=" + count);
                }
                int repeat = count < 64 ? 12 : 2;
                Bench(measure, "p1-spacing-" + count, repeat,
                    ("aos-cs", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(EvalVeinAosManaged(sites, lim, count, d, defLimSq)); sink ^= h; }),
                    ("soa-cs", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(EvalVeinSoaManaged(sx, sy, sz, lim, count, d, defLimSq)); sink ^= h; }),
                    ("aos-sse2", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(EvalVeinAosSse2(sites, lim, count, d, defLimSq)); sink ^= h; }),
                    ("soa-scalar", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(EvalVeinSoaNative(sx, sy, sz, lim, count, d, defLimSq, ModeScalar)); sink ^= h; }),
                    ("soa-sse2", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(EvalVeinSoaNative(sx, sy, sz, lim, count, d, defLimSq, ModeSse2)); sink ^= h; }),
                    ("soa-avx2", () => { int h = 0; foreach (var d in dirs) h ^= BitConverter.SingleToInt32Bits(EvalVeinSoaNative(sx, sy, sz, lim, count, d, defLimSq, ModeAvx2)); sink ^= h; }));
            }

            // Full build-5 planner comparison (round-2 C# vs AoS SSE2 vs SoA C#/SSE2/AVX2)
            foreach (int seed in new[] { 20, 4645, 12345678 })
            {
                const int groups = 28, slots = 18;
                var p = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                p.id = 206; p.seed = seed; p.type = EPlanetType.Ocean;
                p.radius = 200; p.scale = 5f; p.waterItemId = 1000; p.galaxy = new GalaxyData();
                var centers = new Vector3[CenterCapacity];
                var pool = new VeinData[1 + groups * slots];
                for (int g = 0; g < groups; g++)
                {
                    double angle = g * 2.399963229728653;
                    double y = 2 * (g + .5) / groups - 1, r = Math.Sqrt(1 - y * y);
                    Vector3 center = centers[g] = new Vector3((float)(r * Math.Cos(angle)), (float)y, (float)(r * Math.Sin(angle)));
                    for (int j = 0; j < slots; j++)
                    {
                        int n = g * slots + j + 1;
                        var offset = new Vector3(j % 6 - 3, j / 6 - 1, j % 4 - 2);
                        pool[n] = new VeinData { id = n, groupIndex = (short)(g + 1),
                            type = g % 2 == 0 ? EVeinType.Iron : EVeinType.Copper,
                            amount = 20000 + n, pos = (center + offset * .003f).normalized * (p.realRadius + 2) };
                    }
                }
                float Height(Vector3 v) => v.y < -.27f ? 199f : 200.2f + v.x * .1f;
                var baseline = BuildVeinVariant(p, pool, centers, groups, Height, VeinMode.ProductManaged);
                foreach (VeinMode vm in new[] { VeinMode.SoaManaged, VeinMode.AosSse2, VeinMode.SoaScalar, VeinMode.SoaSse2, VeinMode.SoaAvx2 })
                {
                    var cur = BuildVeinVariant(p, pool, centers, groups, Height, vm);
                    Require(cur.Sig == baseline.Sig && cur.Calls == baseline.Calls,
                        $"P1 full build mismatch seed={seed} mode={vm}");
                }
                Console.WriteLine($"CHECK p1-build-5-{seed} added={baseline.Added} nodes={baseline.Nodes} calls={baseline.Calls} sig={baseline.Sig}");
                Bench(measure, "p1-build-5-" + seed, 1,
                    ("product-cs", () => sink ^= BuildVeinVariant(p, pool, centers, groups, Height, VeinMode.ProductManaged).Nodes),
                    ("soa-cs", () => sink ^= BuildVeinVariant(p, pool, centers, groups, Height, VeinMode.SoaManaged).Nodes),
                    ("aos-sse2", () => sink ^= BuildVeinVariant(p, pool, centers, groups, Height, VeinMode.AosSse2).Nodes),
                    ("soa-scalar", () => sink ^= BuildVeinVariant(p, pool, centers, groups, Height, VeinMode.SoaScalar).Nodes),
                    ("soa-sse2", () => sink ^= BuildVeinVariant(p, pool, centers, groups, Height, VeinMode.SoaSse2).Nodes),
                    ("soa-avx2", () => sink ^= BuildVeinVariant(p, pool, centers, groups, Height, VeinMode.SoaAvx2).Nodes));
            }
        }

        // ==================== P2: Real 161,604-vertex Algo1/2/4/8 Profiling ====================
        private static void FillUnitSphereVertices(Vector3[] vertices)
        {
            // Deterministic unit-sphere points covering all octants without Unity Slerp icall.
            int n = vertices.Length;
            const double goldenAngle = 2.399963229728653;
            for (int i = 0; i < n; i++)
            {
                double y = 1.0 - (2.0 * (i + 0.5)) / n;
                double r = Math.Sqrt(Math.Max(0.0, 1.0 - y * y));
                double theta = goldenAngle * i;
                vertices[i] = new Vector3((float)(r * Math.Cos(theta)), (float)y, (float)(r * Math.Sin(theta)));
            }
            // Include exact axis poles and equator points.
            vertices[0] = new Vector3(0f, 1f, 0f);
            vertices[1] = new Vector3(0f, -1f, 0f);
            vertices[2] = new Vector3(1f, 0f, 0f);
            vertices[3] = new Vector3(-1f, 0f, 0f);
        }

        private static PlanetData CreateRealPlanet(int algoId, int seed, float scale, float freq)
        {
            var galaxy = new GalaxyData();
            var planet = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
            planet.id = 104;
            planet.seed = seed;
            planet.algoId = algoId;
            planet.type = EPlanetType.Ocean;
            planet.radius = 200f;
            planet.scale = scale;
            planet.precision = 200;
            planet.segment = 5;
            planet.waterItemId = 0; // avoids recessed liquid masking during raw undamped tests
            planet.waterHeight = 0f;
            planet.galaxy = galaxy;
            planet.data = new PlanetRawData(200);
            FillUnitSphereVertices(planet.data.vertices);
            Require(planet.data.dataLength == 161604, "Expected 161,604 vertices, got " + planet.data.dataLength);
            if (scale > 1f)
            {
                // TerrainLandRelief=1, TerrainSeabedRelief=1 => AfterTerrain is exact identity so undamped heightData is verified!
                Relief.Register(planet, new AstrophysicalSurface(1f, 1.2f, freq, 1f, 1f));
            }
            return planet;
        }

        private static Harmony terrainHarmony;

        private static void EnsureReliefPatched()
        {
            if (terrainHarmony != null) return;
            terrainHarmony = new Harmony("tw.bench.nativeb.relief");
            MethodInfo install = typeof(Relief).GetMethod("Install", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Require(install != null, "Missing ScaledTerrainReliefPatches.Install");
            int patched = (int)install.Invoke(null, new object[] { terrainHarmony });
            Console.WriteLine("INFO patched terrain algorithms=" + patched);
        }

        private static PlanetAlgorithm CreateAlgo(PlanetData planet)
        {
            PlanetAlgorithm algo = planet.algoId switch
            {
                1 => new PlanetAlgorithm1(),
                2 => new PlanetAlgorithm2(),
                4 => new PlanetAlgorithm4(),
                8 => new PlanetAlgorithm8(),
                _ => throw new ArgumentOutOfRangeException()
            };
            algo.Reset(planet.seed, planet);
            return algo;
        }

        private static void RunP2TerrainProfile(bool measure)
        {
            Console.WriteLine("=== P2: REAL 161,604-VERTEX TERRAIN PROFILE (Algo1,2,4,8) ===");
            RandomTable.Init();
            EnsureReliefPatched();
            foreach (int algoId in new[] { 1, 2, 4, 8 })
            {
                var p1 = CreateRealPlanet(algoId, 20 + algoId * 13, 1f, 1f);
                var p5 = CreateRealPlanet(algoId, 20 + algoId * 13, 5f, 1.375f);
                var a1 = CreateAlgo(p1);
                var a5 = CreateAlgo(p5);
                a1.GenerateTerrain(0.0, 0.0);
                a5.GenerateTerrain(0.0, 0.0);
                Console.WriteLine($"CHECK p2-algo{algoId} len={p1.data.dataLength} h1={HashU16(p1.data.heightData)} b1={HashU8(p1.data.biomoData)} h5={HashU16(p5.data.heightData)} b5={HashU8(p5.data.biomoData)}");
                Bench(measure, $"p2-algo{algoId}-1x", 1, ("native", () => { a1.GenerateTerrain(0.0, 0.0); sink ^= p1.data.heightData[80000]; }));
                Bench(measure, $"p2-algo{algoId}-5x", 1, ("native", () => { a5.GenerateTerrain(0.0, 0.0); sink ^= p5.data.heightData[80000]; }));
            }

            // Decompose Algo1 into pure SimplexNoise (3 calls) vs post-noise shaping & array writes
            var p = CreateRealPlanet(1, 33, 5f, 1.375f);
            var rng = new DotNet35Random(p.seed);
            int s1 = rng.Next(), s2 = rng.Next();
            var simp1 = new SimplexNoise(s1);
            var simp2 = new SimplexNoise(s2);
            var verts = p.data.vertices;
            int len = p.data.dataLength;
            var n0Buf = new double[len];
            var n1Buf = new double[len];
            var n2Buf = new double[len];
            double freq = 1.375f;
            void NoiseOnly()
            {
                float rad = p.radius;
                for (int i = 0; i < len; i++)
                {
                    double x = (double)(verts[i].x * rad);
                    double y = (double)(verts[i].y * rad);
                    double z = (double)(verts[i].z * rad);
                    n0Buf[i] = simp1.Noise3DFBM((x * 0.01) * freq, (y * 0.012) * freq, (z * 0.01) * freq, 6, 0.5, 2.0);
                    n1Buf[i] = simp2.Noise3DFBM((x * 0.0025) * freq, (y * 0.0025) * freq, (z * 0.0025) * freq, 3, 0.5, 2.0);
                    n2Buf[i] = simp2.Noise3DFBM(((x * 0.01) * 2.5) * freq, ((y * 0.012) * 8.0) * freq, ((z * 0.01) * 2.5) * freq, 2, 0.5, 2.0);
                }
                sink ^= (int)BitConverter.DoubleToInt64Bits(n0Buf[80000]);
            }
            void ShapeOnly()
            {
                Algo1Shape(p.data.heightData, p.data.biomoData, n0Buf, n1Buf, n2Buf, len, p.radius);
                sink ^= p.data.heightData[80000] ^ p.data.biomoData[80000];
            }
            Bench(measure, "p2-algo1-decomp", 1, ("noise-only", NoiseOnly), ("shape-only", ShapeOnly));
        }

        // ==================== P3: 0 ULP Simplex3D & Algo1 Batch Prototype ====================
        private static (int[] Perm32, int[] PermMod12_32) WidenTables(SimplexNoise noise)
        {
            var fPerm = typeof(SimplexNoise).GetField("perm", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var fMod = typeof(SimplexNoise).GetField("permMod12", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Require(fPerm != null && fMod != null, "Missing SimplexNoise perm/permMod12 fields");
            var perm = (short[])fPerm.GetValue(noise);
            var mod = (short[])fMod.GetValue(noise);
            Require(perm.Length == 512 && mod.Length == 512, "Unexpected perm length");
            var p32 = new int[512];
            var m32 = new int[512];
            for (int i = 0; i < 512; i++) { p32[i] = perm[i]; m32[i] = mod[i]; }
            return (p32, m32);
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

        private static void Algo1Shape(ushort[] heights, byte[] biomes, double[] n0, double[] n1, double[] n2, int len, float radius)
        {
            double rad = radius;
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
        }

        private static unsafe void RunAlgo1Batch(PlanetData planet, int mode)
        {
            var raw = planet.data;
            int len = raw.dataLength;
            bool hasFreq = Relief.TryGet(planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            var rng = new DotNet35Random(planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            var (p1, m1) = WidenTables(new SimplexNoise(seed1));
            var (p2, m2) = WidenTables(new SimplexNoise(seed2));

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            double[] n2 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                fixed (Vector3* pv = raw.vertices)
                fixed (int* pp1 = p1)
                fixed (int* pm1 = m1)
                fixed (int* pp2 = p2)
                fixed (int* pm2 = m2)
                fixed (double* pn0 = n0)
                fixed (double* pn1 = n1)
                fixed (double* pn2 = n2)
                {
                    float* vf = (float*)pv;
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp1, pm1, vf, (uint)len, planet.radius, 0,
                        0.01, 0.012, 0.01, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        OpFbm3, 6, 0.5, 0.5, 2.0, pn0, mode) == 1, "ch0 failed");
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp2, pm2, vf, (uint)len, planet.radius, 0,
                        0.0025, 0.0025, 0.0025, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        OpFbm3, 3, 0.5, 0.5, 2.0, pn1, mode) == 1, "ch1 failed");
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp2, pm2, vf, (uint)len, planet.radius, 0,
                        0.01, 0.012, 0.01, 1, 2.5, 8.0, 2.5, applyFreq, freq,
                        OpFbm3, 2, 0.5, 0.5, 2.0, pn2, mode) == 1, "ch2 failed");
                }
                Algo1Shape(raw.heightData, raw.biomoData, n0, n1, n2, len, planet.radius);
                if (hasFreq) Relief.AfterTerrain(planet);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
                ArrayPool<double>.Shared.Return(n2);
            }
        }

        private static unsafe void RunP3SimplexAndAlgo1(bool measure)
        {
            Console.WriteLine("=== P3: 0 ULP SIMPLEX3D & ALGO1 BATCH ===");
            // 1A. In-domain edge checks across all 4 ops and 3 modes (0-ULP bit-exact match).
            var noise = new SimplexNoise(4645);
            var (p32, m32) = WidenTables(noise);
            double[] edgeVals = { -1000000.0, -3.0, -2.0001, -2.0, -1.5, -1.0, -1e-12, -0.0, 0.0, 1e-12, 1.0, 1.5, 2.0, 3.0, 1000000.0 };
            int en = edgeVals.Length;
            var px = new double[en]; var py = new double[en]; var pz = new double[en];
            var outBuf = new double[en];
            for (int i = 0; i < en; i++) { px[i] = edgeVals[i]; py[i] = edgeVals[(i * 3) % en] * 0.77; pz[i] = edgeVals[(i * 5) % en] * 1.13; }
            int edgeChecks = 0;
            foreach (int op in new[] { OpNoise3, OpFbm3, OpFbm3InitAmp, OpRidged3 })
            {
                foreach (int mode in new[] { ModeScalar, ModeSse2, ModeAvx2 })
                {
                    fixed (int* pp = p32)
                    fixed (int* pm = m32)
                    fixed (double* ax = px)
                    fixed (double* ay = py)
                    fixed (double* az = pz)
                    fixed (double* ao = outBuf)
                    {
                        Require(tw_simplex3_eval_soa(NativeAbi, pp, pm, ax, ay, az, (uint)en, op, 3, 0.7, 0.4, 2.1, ao, mode) == 1,
                            $"edge eval failed op={op} mode={mode}");
                    }
                    for (int i = 0; i < en; i++)
                    {
                        double expected = op switch
                        {
                            OpNoise3 => noise.Noise(px[i], py[i], pz[i]),
                            OpFbm3 => noise.Noise3DFBM(px[i], py[i], pz[i], 3, 0.4, 2.1),
                            OpFbm3InitAmp => noise.Noise3DFBMInitialAmp(px[i], py[i], pz[i], 3, 0.4, 2.1, 0.7),
                            OpRidged3 => noise.RidgedNoise(px[i], py[i], pz[i], 3, 0.4, 2.1, 0.7),
                            _ => throw new InvalidOperationException()
                        };
                        Require(BitConverter.DoubleToInt64Bits(outBuf[i]) == BitConverter.DoubleToInt64Bits(expected),
                            $"edge bit mismatch op={op} mode={mode} i={i}: {outBuf[i]:R} != {expected:R}");
                        edgeChecks++;
                    }
                }
            }
            // Half-open conversion domain, including exactly INT_MIN. Every
            // lane and the scalar tail must accept the same representable cells.
            foreach (int mode in new[] { ModeScalar, ModeSse2, ModeAvx2 })
            {
                for (int i = 0; i < en; i++)
                {
                    px[i] = (i & 1) == 0 ? -2147483648.0 : 2147483647.5;
                    py[i] = pz[i] = -px[i] / 2;
                }
                fixed (int* pp = p32)
                fixed (int* pm = m32)
                fixed (double* ax = px)
                fixed (double* ay = py)
                fixed (double* az = pz)
                fixed (double* values = outBuf)
                    Require(tw_simplex3_eval_soa(NativeAbi, pp, pm, ax, ay, az, (uint)en, OpNoise3, 1, .5, .5, 2, values, mode) == 1,
                        "representable lattice edge rejected: " + mode);
                for (int i = 0; i < en; i++)
                    Require(BitConverter.DoubleToInt64Bits(outBuf[i]) == BitConverter.DoubleToInt64Bits(noise.Noise(px[i], py[i], pz[i])),
                        "lattice edge bit mismatch: " + i);
            }
            // 1B. Out-of-domain UB-prevention safe rejection checks (must return 0, never execute unsafe C++ cast/overflow).
            var badInputs = new (double X, double Y, double Z, int Op, int Oct)[]
            {
                (-2147483005.0, -2147483005.0 * 0.77, -2147483005.0 * 1.13, OpNoise3, 1),
                (2147483005.0, 2147483005.0 * 0.77, 2147483005.0 * 1.13, OpNoise3, 1),
                (400000000.0, 400000000.0, 400000000.0, OpNoise3, 1),
                (1500000000.0, 1500000000.0, -1500000000.0, OpNoise3, 1),
                (1000000000.0, 1000000000.0, -1100000000.0, OpNoise3, 1),
                (-1000000000.0, -1000000000.0, 1100000000.0, OpNoise3, 1),
                (-2147483648.5, 1073741824.25, 1073741824.25, OpNoise3, 1),
                (double.NaN, 0.5, 0.5, OpNoise3, 1),
                (double.PositiveInfinity, 0.5, 0.5, OpNoise3, 1),
                (double.NegativeInfinity, 0.5, 0.5, OpNoise3, 1),
                (150000000.0, 150000000.0, 150000000.0, OpFbm3, 3)
            };
            int rejectedChecks = 0;
            foreach (int mode in new[] { ModeScalar, ModeSse2, ModeAvx2 })
            {
                foreach (var b in badInputs)
                {
                    double bx = b.X, by = b.Y, bz = b.Z, bo = 0.0;
                    fixed (int* pp = p32)
                    fixed (int* pm = m32)
                    {
                        Require(tw_simplex3_eval_soa(NativeAbi, pp, pm, &bx, &by, &bz, 1u, b.Op, b.Oct, 0.5, 0.5, 2.0, &bo, mode) == 0,
                            $"out-of-domain input was not safely rejected mode={mode} x={b.X}");
                        rejectedChecks++;
                    }
                }
            }
            Console.WriteLine($"CHECK p3-simplex-safe-rejects count={rejectedChecks}");
            // Reject malformed perm table safely
            var badPerm = (int[])p32.Clone();
            badPerm[511] = 256;
            fixed (int* bp = badPerm)
            fixed (int* pm = m32)
            fixed (double* ax = px)
            fixed (double* ay = py)
            fixed (double* az = pz)
            fixed (double* ao = outBuf)
            {
                Require(tw_simplex3_eval_soa(NativeAbi, bp, pm, ax, ay, az, (uint)en, OpNoise3, 1, 0.5, 0.5, 2.0, ao, ModeAvx2) == 0,
                    "Malformed perm table was accepted");
            }
            Console.WriteLine($"CHECK p3-simplex-edges={edgeChecks} bad-table-rejected=true");

            // 2. Full 161,604-vertex Algo1 byte-for-byte equality on BOTH heightData and biomoData (multiple seeds + freqs + real damping)
            EnsureReliefPatched();
            var configs = new (int Seed, float Scale, float Freq, bool RealDamp)[]
            {
                (20, 1f, 1f, false),
                (33, 5f, 1.375f, false),
                (4645, 5f, 1.123f, true),
                (12345678, 5f, 1.891f, true),
                (416022, 3.5f, 1.456f, true),
            };
            foreach (var cfg in configs)
            {
                PlanetData pRef;
                if (cfg.RealDamp)
                {
                    float land = (float)Math.Pow(cfg.Scale, -1.15);
                    float bed = (float)(1.0 / cfg.Scale);
                    pRef = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                    pRef.id = 104; pRef.seed = cfg.Seed; pRef.algoId = 1; pRef.type = EPlanetType.Ocean;
                    pRef.radius = 200f; pRef.scale = cfg.Scale; pRef.precision = 200; pRef.segment = 5;
                    pRef.waterItemId = 1000; pRef.waterHeight = -0.1f; pRef.galaxy = new GalaxyData();
                    pRef.data = new PlanetRawData(200); FillUnitSphereVertices(pRef.data.vertices);
                    Relief.Register(pRef, new AstrophysicalSurface(1f, 1.2f, cfg.Freq, land, bed));
                }
                else
                {
                    pRef = CreateRealPlanet(1, cfg.Seed, cfg.Scale, cfg.Freq);
                }
                var algo = CreateAlgo(pRef);
                algo.GenerateTerrain(0.0, 0.0);
                string refH = HashU16(pRef.data.heightData);
                string refB = HashU8(pRef.data.biomoData);

                foreach (int mode in new[] { ModeScalar, ModeSse2, ModeAvx2 })
                {
                    Array.Clear(pRef.data.heightData, 0, pRef.data.heightData.Length);
                    Array.Clear(pRef.data.biomoData, 0, pRef.data.biomoData.Length);
                    RunAlgo1Batch(pRef, mode);
                    string gotH = HashU16(pRef.data.heightData);
                    string gotB = HashU8(pRef.data.biomoData);
                    Require(gotH == refH && gotB == refB,
                        $"Algo1 mismatch seed={cfg.Seed} scale={cfg.Scale} freq={cfg.Freq} damp={cfg.RealDamp} mode={mode}: H {gotH}!={refH} B {gotB}!={refB}");
                }
                Console.WriteLine($"CHECK p3-algo1-exact seed={cfg.Seed} scale={cfg.Scale} freq={cfg.Freq} damp={cfg.RealDamp} h={refH} b={refB}");
            }

            // 3. Full 161,604-vertex Algo1 benchmark (native vs batch C++ scalar / SSE2 / AVX2)
            foreach (var cfg in new[] { (Label: "1x", Scale: 1f, Freq: 1f), (Label: "5x", Scale: 5f, Freq: 1.375f) })
            {
                var p = CreateRealPlanet(1, 33, cfg.Scale, cfg.Freq);
                var algo = CreateAlgo(p);
                Bench(measure, "p3-algo1-" + cfg.Label, 1,
                    ("native-cs", () => { algo.GenerateTerrain(0.0, 0.0); sink ^= p.data.heightData[80000]; }),
                    ("batch-scalar", () => { RunAlgo1Batch(p, ModeScalar); sink ^= p.data.heightData[80000]; }),
                    ("batch-sse2", () => { RunAlgo1Batch(p, ModeSse2); sink ^= p.data.heightData[80000]; }),
                    ("batch-avx2", () => { RunAlgo1Batch(p, ModeAvx2); sink ^= p.data.heightData[80000]; }));
            }

            // Also verify full 161,604-vertex 0-ULP noise stream for all 4 ops (including RidgedNoise & Noise3DFBMInitialAmp)
            var pt = CreateRealPlanet(1, 77, 5f, 1.375f);
            var nRef = new SimplexNoise(77);
            var (tp, tm) = WidenTables(nRef);
            int tLen = pt.data.dataLength;
            var tOut = new double[tLen];
            foreach (int op in new[] { OpNoise3, OpFbm3, OpFbm3InitAmp, OpRidged3 })
            {
                fixed (Vector3* pv = pt.data.vertices)
                fixed (int* pp = tp)
                fixed (int* pm = tm)
                fixed (double* po = tOut)
                {
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp, pm, (float*)pv, (uint)tLen, pt.radius, 0,
                        0.01, 0.012, 0.01, 0, 1.0, 1.0, 1.0, 1, (double)1.375f,
                        op, 3, 0.7, 0.4, 2.0, po, ModeAvx2) == 1, "full op eval failed");
                }
                for (int i = 0; i < tLen; i++)
                {
                    double x = (double)(pt.data.vertices[i].x * pt.radius) * 0.01 * (double)1.375f;
                    double y = (double)(pt.data.vertices[i].y * pt.radius) * 0.012 * (double)1.375f;
                    double z = (double)(pt.data.vertices[i].z * pt.radius) * 0.01 * (double)1.375f;
                    double exp = op switch
                    {
                        OpNoise3 => nRef.Noise(x, y, z),
                        OpFbm3 => nRef.Noise3DFBM(x, y, z, 3, 0.4, 2.0),
                        OpFbm3InitAmp => nRef.Noise3DFBMInitialAmp(x, y, z, 3, 0.4, 2.0, 0.7),
                        OpRidged3 => nRef.RidgedNoise(x, y, z, 3, 0.4, 2.0, 0.7),
                        _ => 0.0
                    };
                    Require(BitConverter.DoubleToInt64Bits(exp) == BitConverter.DoubleToInt64Bits(tOut[i]),
                        $"Full 161604 0-ULP mismatch op={op} i={i}");
                }
            }
            Console.WriteLine("CHECK p3-all-4-ops-161604-0ulp=true");
        }

        private static readonly FieldInfo Algo4CirclesField =
            typeof(PlanetAlgorithm4).GetField("circles", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo Algo4HeightsField =
            typeof(PlanetAlgorithm4).GetField("heights", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static unsafe void RunAlgo2Batch(PlanetData planet, double modX, double modY, int mode)
        {
            var raw = planet.data;
            int len = raw.dataLength;
            bool hasFreq = Relief.TryGet(planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            modX = (3.0 - modX - modX) * modX * modX;
            double s0 = 0.0035;
            double s1 = 0.025 * modX + 0.0035 * (1.0 - modX);
            double s2 = 0.0035;
            const double c3 = 3.0;
            double m = 1.0 + 1.3 * modY;
            s0 *= m; s1 *= m; s2 *= m;

            var rng = new DotNet35Random(planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            var (p1, m1) = WidenTables(new SimplexNoise(seed1));
            var (p2, m2) = WidenTables(new SimplexNoise(seed2));

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                fixed (Vector3* pv = raw.vertices)
                fixed (int* pp1 = p1)
                fixed (int* pm1 = m1)
                fixed (int* pp2 = p2)
                fixed (int* pm2 = m2)
                fixed (double* pn0 = n0)
                fixed (double* pn1 = n1)
                {
                    float* vf = (float*)pv;
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp1, pm1, vf, (uint)len, planet.radius, 0,
                        s0, s1, s2, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        OpFbm3, 6, 0.5, 0.45, 1.8, pn0, mode) == 1, "algo2 ch0 failed");
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp2, pm2, vf, (uint)len, planet.radius, 0,
                        s0, s1, s2, 1, 2.0, 2.0, 2.0, applyFreq, freq,
                        OpFbm3, 3, 0.5, 0.5, 2.0, pn1, mode) == 1, "algo2 ch1 failed");
                }
                double rad = planet.radius;
                var verts = raw.vertices;
                var heights = raw.heightData;
                var biomes = raw.biomoData;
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
                if (hasFreq) Relief.AfterTerrain(planet);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
            }
        }

        private static unsafe void RunAlgo4Batch(PlanetAlgorithm4 algo, PlanetData planet, int mode)
        {
            var raw = planet.data;
            int len = raw.dataLength;
            bool hasFreq = Relief.TryGet(planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            var rng = new DotNet35Random(planet.seed);
            int seed1 = rng.Next();
            int seed2 = rng.Next();
            var (p1, m1) = WidenTables(new SimplexNoise(seed1));
            var (p2, m2) = WidenTables(new SimplexNoise(seed2));
            int cseed = rng.Next();
            var circles = (Vector4[])Algo4CirclesField.GetValue(algo);
            var craterHeights = (double[])Algo4HeightsField.GetValue(algo);
            float radius = planet.radius;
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

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            double[] n1 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                fixed (Vector3* pv = raw.vertices)
                fixed (int* pp1 = p1)
                fixed (int* pm1 = m1)
                fixed (int* pp2 = p2)
                fixed (int* pm2 = m2)
                fixed (double* pn0 = n0)
                fixed (double* pn1 = n1)
                {
                    float* vf = (float*)pv;
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp1, pm1, vf, (uint)len, radius, 0,
                        0.007, 0.007, 0.007, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        OpFbm3, 4, 0.5, 0.45, 1.8, pn0, mode) == 1, "algo4 ch0 failed");
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp2, pm2, vf, (uint)len, radius, 0,
                        0.007, 0.007, 0.007, 1, 5.0, 5.0, 5.0, applyFreq, freq,
                        OpFbm3, 4, 0.5, 0.5, 2.0, pn1, mode) == 1, "algo4 ch1 failed");
                }
                double rad = radius;
                var verts = raw.vertices;
                var heights = raw.heightData;
                var biomes = raw.biomoData;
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
                if (hasFreq) Relief.AfterTerrain(planet);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
                ArrayPool<double>.Shared.Return(n1);
            }
        }

        private static unsafe void RunAlgo8Batch(PlanetData planet, double modX, double modY, int mode)
        {
            var raw = planet.data;
            int len = raw.dataLength;
            bool hasFreq = Relief.TryGet(planet, out var surface);
            double freq = hasFreq ? (double)surface.TerrainFrequency : 1.0;
            int applyFreq = hasFreq ? 1 : 0;

            double s0 = 0.002 * modX;
            double s1 = 0.002 * modX * modX * 6.66667;
            double s2 = 0.002 * modX;
            var rng = new DotNet35Random(planet.seed);
            int seed1 = rng.Next();
            var (p1, m1) = WidenTables(new SimplexNoise(seed1));

            double[] n0 = ArrayPool<double>.Shared.Rent(len);
            try
            {
                fixed (Vector3* pv = raw.vertices)
                fixed (int* pp1 = p1)
                fixed (int* pm1 = m1)
                fixed (double* pn0 = n0)
                {
                    Require(tw_simplex3_eval_vec3_exact(NativeAbi, pp1, pm1, (float*)pv, (uint)len, planet.radius, 0,
                        s0, s1, s2, 0, 1.0, 1.0, 1.0, applyFreq, freq,
                        OpFbm3, 6, 0.5, 0.45, 1.8, pn0, mode) == 1, "algo8 ch0 failed");
                }
                double rad = planet.radius;
                float modYf = (float)modY * 0.01f;
                var heights = raw.heightData;
                var biomes = raw.biomoData;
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
                if (hasFreq) Relief.AfterTerrain(planet);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(n0);
            }
        }

        private static void RunP4Algo248(bool measure)
        {
            Console.WriteLine("=== P4: ALGO2 / ALGO4 / ALGO8 0-ULP & MONO BENCHMARK ===");
            EnsureReliefPatched();
            var mods = new (double X, double Y)[] { (0.0, 0.0), (0.5, 0.3), (1.0, 0.5), (0.73, -0.41) };
            var cfgs = new (int Seed, float Scale, float Freq, bool RealDamp)[]
            {
                (20, 1f, 1f, false),
                (33, 5f, 1.375f, false),
                (4645, 5f, 1.123f, true),
                (12345678, 3.5f, 1.891f, true),
            };
            foreach (int algoId in new[] { 2, 4, 8 })
            {
                int checkedCount = 0;
                foreach (var cfg in cfgs)
                foreach (var mod in mods)
                {
                    PlanetData pRef;
                    if (cfg.RealDamp)
                    {
                        float land = (float)Math.Pow(cfg.Scale, -1.15);
                        float bed = (float)(1.0 / cfg.Scale);
                        pRef = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                        pRef.id = 104; pRef.seed = cfg.Seed; pRef.algoId = algoId; pRef.type = EPlanetType.Ocean;
                        pRef.radius = 200f; pRef.scale = cfg.Scale; pRef.precision = 200; pRef.segment = 5;
                        pRef.waterItemId = 1000; pRef.waterHeight = -0.1f; pRef.galaxy = new GalaxyData();
                        pRef.data = new PlanetRawData(200); FillUnitSphereVertices(pRef.data.vertices);
                        Relief.Register(pRef, new AstrophysicalSurface(1f, 1.2f, cfg.Freq, land, bed));
                    }
                    else
                    {
                        pRef = CreateRealPlanet(algoId, cfg.Seed, cfg.Scale, cfg.Freq);
                    }
                    var algo = CreateAlgo(pRef);
                    algo.GenerateTerrain(mod.X, mod.Y);
                    string refH = HashU16(pRef.data.heightData);
                    string refB = HashU8(pRef.data.biomoData);
                    foreach (int mode in new[] { ModeScalar, ModeSse2, ModeAvx2 })
                    {
                        Array.Clear(pRef.data.heightData, 0, pRef.data.heightData.Length);
                        Array.Clear(pRef.data.biomoData, 0, pRef.data.biomoData.Length);
                        if (algoId == 2) RunAlgo2Batch(pRef, mod.X, mod.Y, mode);
                        else if (algoId == 4) RunAlgo4Batch((PlanetAlgorithm4)algo, pRef, mode);
                        else RunAlgo8Batch(pRef, mod.X, mod.Y, mode);
                        string gotH = HashU16(pRef.data.heightData);
                        string gotB = HashU8(pRef.data.biomoData);
                        Require(gotH == refH && gotB == refB,
                            $"Algo{algoId} mismatch seed={cfg.Seed} scale={cfg.Scale} freq={cfg.Freq} mod=({mod.X},{mod.Y}) damp={cfg.RealDamp} mode={mode}: H {gotH}!={refH} B {gotB}!={refB}");
                    }
                    checkedCount++;
                }
                Console.WriteLine($"CHECK p4-algo{algoId}-exact configs={checkedCount}x3modes=OK");

                // Benchmark representative 5x case with non-zero (modX, modY) = (0.5, 0.3)
                var pb = CreateRealPlanet(algoId, 33, 5f, 1.375f);
                var ab = CreateAlgo(pb);
                Bench(measure, $"p4-algo{algoId}-5x", 1,
                    ("native-cs", () => { ab.GenerateTerrain(0.5, 0.3); sink ^= pb.data.heightData[80000]; }),
                    ("batch-scalar", () =>
                    {
                        if (algoId == 2) RunAlgo2Batch(pb, 0.5, 0.3, ModeScalar);
                        else if (algoId == 4) RunAlgo4Batch((PlanetAlgorithm4)ab, pb, ModeScalar);
                        else RunAlgo8Batch(pb, 0.5, 0.3, ModeScalar);
                        sink ^= pb.data.heightData[80000];
                    }),
                    ("batch-sse2", () =>
                    {
                        if (algoId == 2) RunAlgo2Batch(pb, 0.5, 0.3, ModeSse2);
                        else if (algoId == 4) RunAlgo4Batch((PlanetAlgorithm4)ab, pb, ModeSse2);
                        else RunAlgo8Batch(pb, 0.5, 0.3, ModeSse2);
                        sink ^= pb.data.heightData[80000];
                    }),
                    ("batch-avx2", () =>
                    {
                        if (algoId == 2) RunAlgo2Batch(pb, 0.5, 0.3, ModeAvx2);
                        else if (algoId == 4) RunAlgo4Batch((PlanetAlgorithm4)ab, pb, ModeAvx2);
                        else RunAlgo8Batch(pb, 0.5, 0.3, ModeAvx2);
                        sink ^= pb.data.heightData[80000];
                    }));
            }
        }

        private static int RunVerifyZip(string expectedNativePath, string expectedNativeSha)
        {
            // 1. Prove LoadLibraryExW + GetProcAddress loads TitanWorlds.Native.dll beside TitanWorlds.dll
            //    AND matches the explicitly requested native DLL path & SHA-256 (R6).
            TitanWorlds.Native.NativeAccel.ResetForTests("auto");
            string loadedPath = TitanWorlds.Native.NativeAccel.LoadedModulePath;
            string loadedSha = TitanWorlds.Native.NativeAccel.LoadedModuleSha256;
            Console.WriteLine($"VERIFY_ZIP_LOADED_MODULE sha256={loadedSha} path={loadedPath}");
            if (expectedNativePath != null)
            {
                Require(!string.IsNullOrEmpty(loadedPath) &&
                    string.Equals(Path.GetFullPath(loadedPath), expectedNativePath, StringComparison.OrdinalIgnoreCase),
                    $"Loaded native module path mismatch: loaded={loadedPath} expected={expectedNativePath}");
                Require(!string.IsNullOrEmpty(loadedSha) &&
                    string.Equals(loadedSha, expectedNativeSha, StringComparison.OrdinalIgnoreCase),
                    $"Loaded native module SHA-256 mismatch: loaded={loadedSha} expected={expectedNativeSha}");
            }
            Require(TitanWorlds.Native.NativeAccel.VeinEnabled &&
                TitanWorlds.Native.NativeAccel.TerrainEnabled &&
                TitanWorlds.Native.NativeAccel.HeightEnabled &&
                TitanWorlds.Native.NativeAccel.FallbackReason == "none",
                "NativeAccel auto-init failed: backend=" + TitanWorlds.Native.NativeAccel.BackendLabel +
                " reason=" + TitanWorlds.Native.NativeAccel.FallbackReason);
            uint caps = TitanWorlds.Native.NativeAccel.ReportedCaps;
            string expectedBackend = (caps & TitanWorlds.Native.NativeAccel.CapAvx512) != 0 ? "AVX512"
                : (caps & TitanWorlds.Native.NativeAccel.CapAvx2) != 0 ? "AVX2"
                : (caps & TitanWorlds.Native.NativeAccel.CapSse2) != 0 ? "SSE2" : "Scalar";
            Require(TitanWorlds.Native.NativeAccel.BackendLabel == expectedBackend,
                "Unexpected backend: " + TitanWorlds.Native.NativeAccel.BackendLabel + " expected=" + expectedBackend);
            Console.WriteLine($"VERIFY_ZIP_NATIVE backend={TitanWorlds.Native.NativeAccel.BackendLabel} caps={caps} vein=on terrain=on height=on");

            // 2. Prove all 11 FeatureId profiles (incl. NativeTerrainNoise, NativeQueryHeight, ModelingAdvance, GalaxySaveLock) ExactVerified on DSP 29659 Mono.
            var game = typeof(GameData).Assembly;
            string sha;
            using (var stream = File.OpenRead(game.Location))
            using (var hash = SHA256.Create())
                sha = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            Require(sha == TitanWorlds.Compatibility.GameBuildIdentity.ExpectedAssemblySha256, "Expected DSP 29659 assembly");
            var identity = new TitanWorlds.Compatibility.BuildIdentity
            {
                StaticVerified = true,
                AssemblySha256 = sha,
                AssemblyMvid = game.ManifestModule.ModuleVersionId.ToString(),
                UnityVersion = TitanWorlds.Compatibility.GameBuildIdentity.ExpectedUnityVersion,
                GameVersion = "0.10.35.29659",
                GameBuild = 29659,
                ExactAssemblyMatched = true,
                ExactGameVersionMatched = true,
                AssemblyBuild = 29659,
                GameVersionVerified = true,
                KnownSha = true,
                KnownMvid = true,
                Classification = TitanWorlds.Compatibility.IdentityClassification.ExactTested
            };
            var source = new TitanWorlds.Compatibility.LoadedAssemblyCompatibilitySource(game);
            var eval = TitanWorlds.Compatibility.FeatureCompatibility.Evaluate(
                identity, true, TitanWorlds.Compatibility.VerifiedFeatureProfiles.Baselines, source);
            var allIds = (TitanWorlds.Compatibility.FeatureId[])Enum.GetValues(typeof(TitanWorlds.Compatibility.FeatureId));
            Require(allIds.Length == 11, "Expected 11 FeatureIds, got " + allIds.Length);
            foreach (var fid in allIds)
            {
                var decision = eval.Get(fid);
                Require(decision.Allowed && decision.State == TitanWorlds.Compatibility.FeatureState.ExactVerified,
                    $"Mono profile check failed for {fid}: state={decision.State} reason={decision.Reason} cp={decision.Checkpoint}");
            }
            Console.WriteLine("VERIFY_ZIP_PROFILES exact=11/11 (incl. NativeTerrainNoise, NativeQueryHeight, ModelingAdvance, GalaxySaveLock)");

            // 3. All-backend bit-exactness on real packaged NativeAccel for AreaVeinClusters (uniform, non-uniform, NaN fallback).
            var zipBackends = (caps & TitanWorlds.Native.NativeAccel.CapAvx512) != 0
                ? new[] { "off", "scalar", "sse2", "avx2", "avx512" }
                : new[] { "off", "scalar", "sse2", "avx2" };
            foreach (bool uniform in new[] { true, false })
            {
                AreaVeinClusters.Plan baseline = null;
                foreach (string backend in zipBackends)
                {
                    TitanWorlds.Native.NativeAccel.ResetForTests(backend);
                    TitanWorlds.Native.NativeAccel.ResetCounters();
                    var p = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                    p.id = 206; p.seed = 432100; p.type = EPlanetType.Ocean;
                    p.radius = 200f; p.scale = 5f; p.waterItemId = 1000; p.galaxy = new GalaxyData();
                    if (!uniform) { p.galaxy.birthPlanetId = p.id; p.birthPoint = Vector3.down * p.realRadius; }
                    var centers = new Vector3[512];
                    var rng = new DotNet35Random(918273);
                    for (int i = 0; i < 20; i++)
                    {
                        double z = rng.NextDouble() * 2.0 - 1.0, lon = rng.NextDouble() * 2.0 * Math.PI, ring = Math.Sqrt(1.0 - z * z);
                        centers[i] = new Vector3((float)(ring * Math.Cos(lon)), (float)z, (float)(ring * Math.Sin(lon))).normalized;
                    }
                    var pool = new VeinData[41];
                    int idx = 1;
                    for (int g = 1; g <= 20; g++)
                    {
                        var type = g % 3 == 0 ? EVeinType.Bamboo : (g % 2 == 0 ? EVeinType.Copper : EVeinType.Iron);
                        for (int n = 0; n < 2; n++)
                        {
                            var off = (n == 0 ? -0.004f : 0.004f) * Vector3.Cross(centers[g - 1], Vector3.up).normalized;
                            if (off.sqrMagnitude < 1e-8f) off = new Vector3(0.004f, 0f, 0f);
                            pool[idx] = new VeinData { id = idx, amount = 20000 + g * 100 + n, modelIndex = (short)(95 + g),
                                productId = 900 + g, groupIndex = (short)g, type = type,
                                pos = (centers[g - 1] + off).normalized * (p.realRadius + 3f) };
                            idx++;
                        }
                    }
                    if (!uniform)
                    {
                        pool[1].pos = (centers[0] + Vector3.right * 0.015f).normalized * (p.realRadius + 3f);
                        pool[2].pos = (centers[0] - Vector3.right * 0.015f).normalized * (p.realRadius + 3f);
                    }
                    var plan = AreaVeinClusters.Build(p, pool, pool, centers, 3, d => p.radius + (3f + d.y) / 5f);
                    if (baseline == null) { baseline = plan; Require(plan.AddedClusters > 0 && TitanWorlds.Native.NativeAccel.VeinNativeCalls == 0, "Managed vein baseline failed"); }
                    else
                    {
                        Require(plan.AddedClusters == baseline.AddedClusters && plan.Limit == baseline.Limit && plan.Deposits.Count == baseline.Deposits.Count,
                            $"Mono vein count mismatch uniform={uniform} backend={backend}");
                        for (int i = 0; i < plan.Deposits.Count; i++)
                            Require(plan.Deposits[i].Equals(baseline.Deposits[i]), $"Mono vein deposit mismatch uniform={uniform} backend={backend} i={i}");
                        Require(TitanWorlds.Native.NativeAccel.VeinNativeCalls > 0 && TitanWorlds.Native.NativeAccel.VeinFallbackCalls == 0,
                            $"Mono expected vein hits uniform={uniform} backend={backend}");
                    }
                    if (backend != "off")
                    {
                        float[] sx = Enumerable.Range(0, 20).Select(i => 2f + i).ToArray();
                        float[] sy = new float[20]; float[] sz = new float[20];
                        float[] lim = Enumerable.Repeat(0.01f, 20).ToArray();
                        sx[0] = float.NaN; lim[19] = 1000f;
                        TitanWorlds.Native.NativeAccel.ResetCounters();
                        Require(TitanWorlds.Native.NativeAccel.VeinMinDistSqPre(sx, sy, sz, lim, 20, 1f, 0f, 0f, 0f) < 0f &&
                            TitanWorlds.Native.NativeAccel.VeinFallbackCalls == 1, "Mono NaN fallback failed for " + backend);
                    }
                }
            }
            Console.WriteLine("VERIFY_ZIP_VEIN 4-backends+NaN=OK");

            // 4. Real HarmonyX ScaledTerrainReliefPatches + NativeTerrainNoise on DSP 29659 Mono (161,604 verts!).
            RandomTable.Init();
            var prevId = TitanWorlds.Plugin.TitanWorldsPlugin.Identity;
            var prevEval = TitanWorlds.Compatibility.FeatureCompatibility.Current;
            OptionalPatchGroups.ResetForTests();
            var reliefHarmony = new Harmony(TitanWorlds.Plugin.TitanWorldsPlugin.Guid);
            try
            {
                TitanWorlds.Native.NativeAccel.ResetForTests("auto");
                TitanWorlds.Plugin.TitanWorldsPlugin.Identity = identity;
                TitanWorlds.Compatibility.FeatureCompatibility.Publish(eval);
                Relief.Install(reliefHarmony);
                var buildMethod = typeof(OptionalPatchGroups).GetMethod("BuildProductionPlanCore", BindingFlags.Static | BindingFlags.NonPublic);
                var plan = (PatchGroupPlan)buildMethod.Invoke(null, new object[] { TitanWorlds.Compatibility.FeatureId.NativeTerrainNoise });
                var installed = OptionalPatchGroups.InstallPlan(plan, retry: true);
                Require(installed.Installed && installed.Available, "Mono NativeTerrainNoise install failed: " + installed.FailureReason);

                foreach (var c in new[]
                {
                    (Algo: 1, ModX: 0.0, ModY: 0.0, Scale: 5f, Damped: true),
                    (Algo: 2, ModX: 0.5, ModY: 0.3, Scale: 5f, Damped: true),
                    (Algo: 4, ModX: 0.73, ModY: -0.41, Scale: 5f, Damped: true),
                    (Algo: 8, ModX: 0.5, ModY: 0.3, Scale: 5f, Damped: true),
                    (Algo: 1, ModX: 0.0, ModY: 0.0, Scale: 1f, Damped: false),
                })
                {
                    string refH = null, refB = null;
                    foreach (string backend in zipBackends)
                    {
                        TitanWorlds.Native.NativeAccel.ResetForTests(backend);
                        TitanWorlds.Native.NativeAccel.ResetCounters();
                        var p = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                        p.id = 100 + c.Algo; p.seed = 4645; p.algoId = c.Algo; p.type = EPlanetType.Ocean;
                        p.radius = 200f; p.scale = c.Scale; p.precision = 200; p.segment = 5;
                        p.waterItemId = 1000; p.waterHeight = 0f; p.galaxy = new GalaxyData();
                        p.data = new PlanetRawData(200); FillUnitSphereVertices(p.data.vertices);
                        if (c.Damped) Relief.Register(p, new AstrophysicalSurface(1f, 1.25f, 1.375f, 0.72f, 0.65f));
                        P2Runtime.RegisterWorld(p.galaxy, new P2Contract());
                        try { CreateAlgo(p).GenerateTerrain(c.ModX, c.ModY); }
                        finally { P2Runtime.UnregisterWorld(p.galaxy); }
                        string h = HashU16(p.data.heightData), b = HashU8(p.data.biomoData);
                        if (backend == "off") { refH = h; refB = b; Require(TitanWorlds.Native.NativeAccel.TerrainNativeHits == 0, "off hit"); }
                        else
                        {
                            Require(h == refH && b == refB, $"Mono terrain mismatch algo={c.Algo} damped={c.Damped} backend={backend}");
                            Require(TitanWorlds.Native.NativeAccel.TerrainNativeHits == 1 &&
                                TitanWorlds.Native.NativeAccel.TerrainAlgoHits[c.Algo] == 1 &&
                                TitanWorlds.Native.NativeAccel.TerrainFallbackHits == 0, $"Mono expected terrain hit algo={c.Algo} backend={backend}");
                        }
                    }
                }
                // Ordinary unregistered galaxy stays native.
                TitanWorlds.Native.NativeAccel.ResetForTests("auto");
                TitanWorlds.Native.NativeAccel.ResetCounters();
                var vp = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                vp.id = 101; vp.seed = 4645; vp.algoId = 1; vp.type = EPlanetType.Ocean;
                vp.radius = 200f; vp.scale = 1f; vp.precision = 200; vp.segment = 5;
                vp.waterItemId = 1000; vp.waterHeight = 0f; vp.galaxy = new GalaxyData();
                vp.data = new PlanetRawData(200); FillUnitSphereVertices(vp.data.vertices);
                CreateAlgo(vp).GenerateTerrain(0.0, 0.0);
                Require(TitanWorlds.Native.NativeAccel.TerrainNativeHits == 0, "Vanilla galaxy hit native terrain on Mono");

                // Published expanded world records the UI diagnostic trigger.
                var pubPlanet = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                pubPlanet.id = 101; pubPlanet.seed = 4645; pubPlanet.algoId = 1; pubPlanet.type = EPlanetType.Ocean;
                pubPlanet.radius = 200f; pubPlanet.scale = 5f; pubPlanet.precision = 200; pubPlanet.segment = 5;
                pubPlanet.waterItemId = 1000; pubPlanet.waterHeight = 0f; pubPlanet.galaxy = new GalaxyData();
                pubPlanet.data = new PlanetRawData(200); FillUnitSphereVertices(pubPlanet.data.vertices);
                Relief.Register(pubPlanet, new AstrophysicalSurface(1f, 1.25f, 1.375f, 0.72f, 0.65f));
                var pubContract = new P2Contract();
                P2Runtime.RegisterWorld(pubPlanet.galaxy, pubContract);
                WorldFeatureState.Publish(pubPlanet.galaxy, pubContract);
                try
                {
                    TitanWorlds.Native.NativeAccel.ResetCounters();
                    CreateAlgo(pubPlanet).GenerateTerrain(0.0, 0.0);
                    Require(TitanWorlds.Native.NativeAccel.TerrainNativeHits == 1 &&
                        WorldFeatureState.Triggered(TitanWorlds.Compatibility.FeatureId.NativeTerrainNoise) &&
                        WorldFeatureState.TriggerDetail(TitanWorlds.Compatibility.FeatureId.NativeTerrainNoise) ==
                            "native SIMD terrain noise accelerated generation",
                        "Mono published world must record NativeTerrainNoise trigger");
                }
                finally
                {
                    WorldFeatureState.Publish(null, null);
                    P2Runtime.UnregisterWorld(pubPlanet.galaxy);
                }

                Require(OptionalPatchGroups.UninstallAll() && !OptionalPatchGroups.ResidualPatchesBlockWorlds, "Mono uninstall residue");
                Console.WriteLine("VERIFY_ZIP_TERRAIN 161604v_allBackends_vanillaGate_uiTrigger=OK");
                RunM3aForeignHookMonoCheck();
            }
            finally
            {
                OptionalPatchGroups.UninstallAll();
                OptionalPatchGroups.ResetForTests();
                reliefHarmony.UnpatchSelf();
                TitanWorlds.Plugin.TitanWorldsPlugin.Identity = prevId;
                TitanWorlds.Compatibility.FeatureCompatibility.Publish(prevEval);
            }
            RunP5QueryHeight(measure: false);
            Console.WriteLine("PASS verify-zip");
            return 0;
        }

        private static unsafe void RunP5QueryHeight(bool measure)
        {
            uint caps = tw_native_caps();
            var modes = (caps & 4u) != 0u
                ? new[] { ModeScalar, ModeSse2, ModeAvx2, ModeAvx512 }
                : new[] { ModeScalar, ModeSse2, ModeAvx2 };
            var raw = new PlanetRawData(200);
            var slerpH = new Harmony("tw.bench.slerp");
            try
            {
                var slerp = typeof(Vector3).GetMethod(nameof(Vector3.Slerp), new[] { typeof(Vector3), typeof(Vector3), typeof(float) });
                slerpH.Patch(slerp, prefix: new HarmonyMethod(typeof(NativeB).GetMethod(nameof(ManagedSlerp), BindingFlags.Static | BindingFlags.NonPublic)));
                raw.CalcVerts();
            }
            finally { slerpH.UnpatchSelf(); }
            for (int i = 0; i < raw.heightData.Length; i++)
                raw.heightData[i] = (ushort)(19850 + (i * 37) % 1000);
            const int N = 4096;
            var dirs = new Vector3[N];
            var qx = new float[N];
            var qy = new float[N];
            var qz = new float[N];
            var rng = new DotNet35Random(4645);
            for (int i = 0; i < N; i++)
            {
                double z = rng.NextDouble() * 2.0 - 1.0, lon = rng.NextDouble() * 2.0 * Math.PI, r = Math.Sqrt(1.0 - z * z);
                var d = new Vector3((float)(r * Math.Cos(lon)), (float)z, (float)(r * Math.Sin(lon))).normalized;
                dirs[i] = d; qx[i] = d.x; qy[i] = d.y; qz[i] = d.z;
            }
            // Pin explicit poles, axes, and shoreline-adjacent queries
            dirs[0] = Vector3.up; dirs[1] = Vector3.down; dirs[2] = Vector3.right; dirs[3] = Vector3.left;
            dirs[4] = Vector3.forward; dirs[5] = Vector3.back;
            for (int i = 0; i < 6; i++) { qx[i] = dirs[i].x; qy[i] = dirs[i].y; qz[i] = dirs[i].z; }
            var refH = new float[N];
            for (int i = 0; i < N; i++) refH[i] = raw.QueryHeight(dirs[i]);
            var outH = new float[N];
            foreach (float scale in new[] { 1f, 5f })
            {
                foreach (int mode in modes)
                {
                    fixed (Vector3* pv = raw.vertices)
                    fixed (ushort* ph = raw.heightData)
                    fixed (int* pi = raw.indexMap)
                    fixed (float* ax = qx)
                    fixed (float* ay = qy)
                    fixed (float* az = qz)
                    fixed (float* po = outH)
                    {
                        Require(tw_query_height_batch(NativeAbi, (float*)pv, ph, pi, raw.indexMap.Length,
                            raw.precision, raw.indexMapPrecision, raw.indexMapFaceStride, raw.indexMapCornerStride,
                            ax, ay, az, (uint)N, scale, 0, po, mode) == 1,
                            $"QueryHeight batch failed mode={mode} scale={scale}");
                    }
                    for (int i = 0; i < N; i++)
                    {
                        float exp = scale == 1f ? refH[i] : refH[i] * scale;
                        Require(BitConverter.SingleToInt32Bits(outH[i]) == BitConverter.SingleToInt32Bits(exp),
                            $"QueryHeight Mono 0-ULP mismatch mode={mode} scale={scale} i={i}: got={outH[i]:R} exp={exp:R}");
                    }
                }
            }
            // Verify nested EnterBaseVeinHeightScope helper logic
            GeometryCompatibilityPatches.Register(raw, 5f);
            float origScale = GeometryCompatibilityPatches.ActiveRawQueryScale(raw);
            var prev = GeometryCompatibilityPatches.EnterBaseVeinHeightScope(raw);
            try { Require(GeometryCompatibilityPatches.ActiveRawQueryScale(raw) == 1f, "Nested base scope must report 1f"); }
            finally { GeometryCompatibilityPatches.ExitBaseVeinHeightScope(prev); }
            Require(GeometryCompatibilityPatches.ActiveRawQueryScale(raw) == origScale, "Restored scope must match prior scale");

            Console.WriteLine($"CHECK p5-query-height-exact n={N} scales=2 modes={modes.Length} nestedScope=OK");
            if (!measure) return;
            var arms = new List<(string, Action)>
            {
                ("managed", () => { float s = 0f; for (int i = 0; i < N; i++) s += raw.QueryHeight(dirs[i]); sink ^= BitConverter.SingleToInt32Bits(s); }),
            };
            foreach (int mode in modes)
            {
                int m = mode;
                string lbl = m == ModeAvx512 ? "native-avx512" : m == ModeAvx2 ? "native-avx2" : m == ModeSse2 ? "native-sse2" : "native-scalar";
                arms.Add((lbl, () =>
                {
                    fixed (Vector3* pv = raw.vertices)
                    fixed (ushort* ph = raw.heightData)
                    fixed (int* pi = raw.indexMap)
                    fixed (float* ax = qx)
                    fixed (float* ay = qy)
                    fixed (float* az = qz)
                    fixed (float* po = outH)
                    {
                        tw_query_height_batch(NativeAbi, (float*)pv, ph, pi, raw.indexMap.Length,
                            raw.precision, raw.indexMapPrecision, raw.indexMapFaceStride, raw.indexMapCornerStride,
                            ax, ay, az, (uint)N, 1f, 0, po, m);
                    }
                    sink ^= BitConverter.SingleToInt32Bits(outH[N - 1]);
                }));
            }
            Bench(true, "p5-query-height-4096", 5, arms.ToArray());
        }

        private static bool ManagedSlerp(Vector3 a, Vector3 b, float t, ref Vector3 __result)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            double dot = Math.Max(-1.0, Math.Min(1.0, a.x * b.x + a.y * b.y + a.z * b.z));
            double theta = Math.Acos(dot);
            double sinT = Math.Sin(theta);
            if (sinT < 1e-6) { __result = Vector3.Lerp(a, b, t); return false; }
            double w1 = Math.Sin((1.0 - t) * theta) / sinT;
            double w2 = Math.Sin(t * theta) / sinT;
            __result = new Vector3((float)(a.x * w1 + b.x * w2), (float)(a.y * w1 + b.y * w2), (float)(a.z * w1 + b.z * w2));
            return false;
        }

        private static int _monoQhCalls;
        private static void CountQhPostfix() { _monoQhCalls++; }

        private static void RunM3aForeignHookMonoCheck()
        {
            var baseRaw = new PlanetRawData(200);
            var slerpH = new Harmony("tw.bench.slerp.m3a");
            try
            {
                var slerp = typeof(Vector3).GetMethod(nameof(Vector3.Slerp), new[] { typeof(Vector3), typeof(Vector3), typeof(float) });
                slerpH.Patch(slerp, prefix: new HarmonyMethod(typeof(NativeB).GetMethod(nameof(ManagedSlerp), BindingFlags.Static | BindingFlags.NonPublic)));
                baseRaw.CalcVerts();
            }
            finally { slerpH.UnpatchSelf(); }
            for (int i = 0; i < baseRaw.heightData.Length; i++) baseRaw.heightData[i] = 20300;

            var centers = new Vector3[AreaVeinClusters.CenterCapacity];
            var rng = new DotNet35Random(918273);
            for (int i = 0; i < 20; i++)
            {
                double z = rng.NextDouble() * 2.0 - 1.0, lon = rng.NextDouble() * 2.0 * Math.PI, r = Math.Sqrt(1.0 - z * z);
                centers[i] = new Vector3((float)(r * Math.Cos(lon)), (float)z, (float)(r * Math.Sin(lon))).normalized;
            }
            var seedPool = new VeinData[41];
            var types = new EVeinType[AreaVeinClusters.CenterCapacity];
            for (int g = 1, idx = 1; g <= 20; g++)
            {
                EVeinType t = g % 3 == 0 ? EVeinType.Bamboo : (g % 2 == 0 ? EVeinType.Copper : EVeinType.Iron);
                types[g - 1] = t;
                for (int n = 0; n < 2; n++, idx++)
                {
                    var off = (n == 0 ? -0.004f : 0.004f) * Vector3.Cross(centers[g - 1], Vector3.up).normalized;
                    if (off.sqrMagnitude < 1e-8f) off = new Vector3(0.004f, 0f, 0f);
                    seedPool[idx] = new VeinData
                    {
                        id = idx, amount = 20000 + g * 100 + n, modelIndex = (short)(95 + g),
                        productId = 900 + g, groupIndex = (short)g, type = t,
                        pos = (centers[g - 1] + off).normalized * (200f * 5f + 3f)
                    };
                }
            }

            PlanetData MakeClone()
            {
                var p = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                p.id = 206; p.seed = 432100; p.algoId = 1; p.type = EPlanetType.Ocean;
                p.radius = 200f; p.scale = 5f; p.waterItemId = 1000; p.galaxy = new GalaxyData();
                var raw = new PlanetRawData(200)
                {
                    vertices = baseRaw.vertices,
                    heightData = baseRaw.heightData,
                    indexMap = baseRaw.indexMap,
                    veinPool = new VeinData[2048],
                    veinCursor = seedPool.Length,
                    vegePool = new VegeData[64],
                    vegeCursor = 1
                };
                Array.Copy(seedPool, raw.veinPool, seedPool.Length);
                p.data = raw;
                ScaledVeinClusters.Register(p, usesAreaVeins: true);
                return p;
            }

            TitanWorlds.Native.NativeAccel.ResetForTests("auto");
            var probePlanet = MakeClone();
            Require(AreaVeinClusters.IsPureNativeQueryHeight(probePlanet.data), "Unpatched Mono QueryHeight must be pure");

            var foreign = new Harmony("foreign.queryheight.observer");
            var qhMethod = typeof(PlanetRawData).GetMethod(nameof(PlanetRawData.QueryHeight), new[] { typeof(Vector3) });
            var post = typeof(NativeB).GetMethod(nameof(CountQhPostfix), BindingFlags.Static | BindingFlags.NonPublic);
            PlanetData planetForeign = MakeClone();
            try
            {
                foreign.Patch(qhMethod, postfix: new HarmonyMethod(post));
                Require(!AreaVeinClusters.IsPureNativeQueryHeight(probePlanet.data), "Foreign QueryHeight postfix must disable purity");

                _monoQhCalls = 0;
                ScaledVeinClusters.CompactNativePool(probePlanet);
                int compactCalls = _monoQhCalls;

                int origBuildCalls = 0, earlyBuildCalls = 0;
                var origPlan = AreaVeinClusters.BuildCore(probePlanet, seedPool, probePlanet.data.veinPool, centers, 20,
                    d => { origBuildCalls++; return probePlanet.data.QueryHeight(d); }, null, true, 0,
                    allowEarlySpacing: false, directRaw: null, nativeQueryScale: 1f);
                var earlyPlan = AreaVeinClusters.BuildCore(probePlanet, seedPool, probePlanet.data.veinPool, centers, 20,
                    d => { earlyBuildCalls++; return probePlanet.data.QueryHeight(d); }, null, true, 0,
                    allowEarlySpacing: true, directRaw: null, nativeQueryScale: 1f);
                Require(earlyBuildCalls < origBuildCalls, $"M3a expected fewer queries: early={earlyBuildCalls} orig={origBuildCalls}");
                Require(earlyPlan.AddedClusters == origPlan.AddedClusters && earlyPlan.Deposits.Count == origPlan.Deposits.Count, "M3a count mismatch");

                _monoQhCalls = 0;
                TitanWorlds.Native.NativeAccel.ResetCounters();
                AreaVeinClusters.AfterNative(planetForeign, centers, types, 20);
                Require(System.Threading.Interlocked.Read(ref TitanWorlds.Native.NativeAccel.HeightNativeCalls) == 0,
                    "Foreign QueryHeight owner must block native height bypass in AfterNative");
                Require(_monoQhCalls == compactCalls + origBuildCalls,
                    $"Foreign QueryHeight owner must restore original call count: got={_monoQhCalls} exp={compactCalls + origBuildCalls}");
            }
            finally { foreign.UnpatchSelf(); }

            Require(AreaVeinClusters.IsPureNativeQueryHeight(probePlanet.data), "Removing foreign QueryHeight postfix must restore purity");
            var planetNative = MakeClone();
            TitanWorlds.Native.NativeAccel.ResetCounters();
            AreaVeinClusters.AfterNative(planetNative, centers, types, 20);
            Require(System.Threading.Interlocked.Read(ref TitanWorlds.Native.NativeAccel.HeightNativeCalls) > 0,
                "Pure Mono AfterNative must use native QueryHeight");
            Require(planetNative.data.veinCursor == planetForeign.data.veinCursor, "Native vs foreign veinCursor mismatch");
            for (int i = 1; i < planetForeign.data.veinCursor; i++)
                Require(planetNative.data.veinPool[i].Equals(planetForeign.data.veinPool[i]), $"Native vs foreign veinPool[{i}] mismatch");
            Console.WriteLine($"VERIFY_ZIP_M3A_FOREIGN_FALLBACK compact={0} orig={1} nativeHits={System.Threading.Interlocked.Read(ref TitanWorlds.Native.NativeAccel.HeightNativeCalls)} cursor={planetNative.data.veinCursor} OK");
        }

        private static string HashU16(ushort[] data)
        {
            var bytes = new byte[data.Length * 2];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").Substring(0, 16);
        }

        private static string HashU8(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").Substring(0, 16);
        }
    }
}
