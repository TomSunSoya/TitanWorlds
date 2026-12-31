using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using UnityEngine;
using Relief = TitanWorlds.GameIntegration.ScaledTerrainReliefPatches;

namespace TitanWorlds.Bench
{
    internal static partial class Hotspots
    {
        private const int Rounds = 7;
        private static bool measure;
        private static int sink;
        private static void Require(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }

        private static int Main(string[] args)
        {
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                Require(Type.GetType("Mono.Runtime") != null && args.Length >= 2 &&
                    args.Length % 2 == 0, "Run with the isolated Mono launcher.");
                measure = args[0] == "measure";
                Require(measure || args[0] == "check", "Expected check or measure.");
                Require(Path.GetFullPath(typeof(P2Contract).Assembly.Location) == Path.GetFullPath(args[1]), "Different plugin loaded.");
                Console.WriteLine("MODE " + args[0] + " WORD_SIZE " + IntPtr.Size + " AVX2 " + tw_has_avx2());
                if (args.Length == 2)
                {
                    ReliefCases();
                    SpacingCases();
                    PlacementCases();
                    CompareCases();
                }
                for (int i = 2; i < args.Length; i += 2)
                    VerificationCases(args[i], args[i + 1], i / 2);
                Console.WriteLine("PASS " + sink);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }

        // Alternate order at each round. Each iteration includes any buffer reset
        // and pinning, lookup construction, native call and completion.
        private static void Test(string name, int repeat, params (string Label, Action Run)[] arms)
        {
            foreach (var arm in arms) { arm.Run(); arm.Run(); }
            if (!measure) return;
            for (int round = 0; round < Rounds; round++)
            for (int j = 0; j < arms.Length; j++)
            {
                var arm = arms[(round + j) % arms.Length];
                long startBytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < repeat; i++) arm.Run();
                long elapsed = Stopwatch.GetTimestamp() - start;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
                Console.WriteLine($"ROW {name} {arm.Label} {round} {repeat} {elapsed * 1000d / Stopwatch.Frequency / repeat:F7} {bytes / (double)repeat:F1}");
            }
        }

        [DllImport("tw_relief_probe", CallingConvention = CallingConvention.Cdecl)]
        private static extern uint tw_relief_abi();
        [DllImport("tw_relief_probe", CallingConvention = CallingConvention.Cdecl)]
        private static extern int tw_has_avx2();
        [DllImport("tw_relief_probe", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe int tw_relief(uint abi, ushort* buffer, uint length,
            double anchor, double high, double low, int vector);

        private static unsafe bool Native(ushort[] data, double anchor, double high, double low, int vector, uint abi = 1)
        {
            fixed (ushort* p = data)
                return tw_relief(abi, p, (uint)data.Length, anchor, high, low, vector) == 1;
        }

        private static ushort Single(int raw, double anchor, double high, double low)
        {
            int border = (int)Math.Ceiling(anchor);
            double delta = raw - anchor;
            int rounded = (int)Math.Round(anchor + delta * (delta >= 0 ? high : low), MidpointRounding.AwayFromZero);
            int clamped = delta >= 0 ? Math.Max(rounded, border) : Math.Min(rounded, border - 1);
            return (ushort)Math.Min(ushort.MaxValue, Math.Max(0, clamped));
        }

        private static ushort Recessed(int raw, double offset, double scale, double high, double low)
        {
            const int land = 20000;
            double oldShore = (200 + offset) * 100;
            double shore = (200 + offset / scale) * 100;
            int min = (int)Math.Ceiling(shore);
            int Round(double d) => (int)Math.Round(d, MidpointRounding.AwayFromZero);
            int adjusted = raw >= land ? Math.Max(land, Round(land + (raw - land) * high))
                : raw < oldShore ? Math.Min(min - 1, Round(shore + (raw - oldShore) * low))
                : Math.Min(Math.Max(min, land - 1), Math.Max(min, Round(land + (raw - land) / scale)));
            return (ushort)Math.Min(65535, Math.Max(0, adjusted));
        }

        private static void Table(ushort[] data, double anchor, double high, double low, bool recessed = false)
        {
            if (data.Length == 0) return;
            int min = 65535, max = 0;
            foreach (int v in data)
            {
                if (v < min) min = v;
                if (v > max) max = v;
            }
            ushort[] table = ArrayPool<ushort>.Shared.Rent(max - min + 1);
            try
            {
                for (int raw = min; raw <= max; raw++)
                    table[raw - min] = recessed ? Recessed(raw, -0.7f, 5, high, low) : Single(raw, anchor, high, low);
                for (int i = 0; i < data.Length; i++) data[i] = table[data[i] - min];
            }
            finally { ArrayPool<ushort>.Shared.Return(table); }
        }

        private static void ReliefCases()
        {
            Require(tw_relief_abi() == 1, "Native ABI");
            var guard = new ushort[] { 7, 42, 65000 };
            Require(!Native(guard, 20000, .25, .5, 1, 2) && guard.SequenceEqual(new ushort[] { 7, 42, 65000 }), "ABI refusal modified input");
            foreach (double anchor in new[] { 20000.0, 19985.3, 20020.0, 0.5, 65534.75 })
            foreach (double scale in new[] { 1.0, 1.5, 2.0, 2.5, 3.0, 3.5, 4.0, 4.5, 5.0 })
            {
                double high = (float)Math.Pow(scale, -1.15), low = (float)(1 / scale);
                ushort[] source = Enumerable.Range(0, 65539).Select(i => (ushort)i).ToArray();
                var expected = Array.ConvertAll(source, x => Single(x, anchor, high, low));
                var result = (ushort[])source.Clone();
                Relief.DampHeights(result, anchor, high, low);
                Require(result.SequenceEqual(expected), "Game relief");
                Table(source, anchor, high, low);
                Require(source.SequenceEqual(expected), "Lookup");
                for (int mode = 0; mode <= 1; mode++)
                {
                    for (int i = 0; i < result.Length; i++) result[i] = (ushort)i;
                    Require(Native(result, anchor, high, low, mode) && result.SequenceEqual(expected), "Native relief " + mode);
                }
            }
            Console.WriteLine("CHECK relief 45x65539");
            foreach (double offset in new[] { -0.7f, -2.5f, -0.001f })
            foreach (double scale in new[] { 1.5, 2, 3, 4, 5 })
            {
                double high = (float)Math.Pow(scale, -1.15), low = (float)(1 / scale);
                var source = Enumerable.Range(0, 65536).Select(i => (ushort)i).ToArray();
                Relief.DampRecessedLiquidHeights(source, 200, offset, scale, high, low);
                for (int i = 0; i < source.Length; i++)
                    Require(source[i] == Recessed(i, offset, scale, high, low), "recessed height");
            }
            Console.WriteLine("CHECK recessed 15x65536");
            const double shore = 20019.65;
            double land = (float)Math.Pow(5, -1.15), bed = 1f / 5;
            foreach (int count in new[] { 32, 4096, 161604, 412164 })
            {
                var random = new System.Random(4645);
                var src = new ushort[count];
                for (int i = 0; i < count; i++) src[i] = (ushort)(19300 + random.Next(1301));
                var buf = new ushort[count];
                void Run(Action<ushort[]> action) { Array.Copy(src, buf, count); action(buf); sink ^= buf[count / 2]; }
                Action<ushort[]> managed = x => Relief.DampHeights(x, shore, land, bed);
                Action<ushort[]> table = x => Table(x, shore, land, bed);
                Action<ushort[]> scalar = x => Require(Native(x, shore, land, bed, 0), "native");
                Action<ushort[]> vector = x => Require(Native(x, shore, land, bed, 1), "vector");
                Action<ushort[]> recessed = x => Relief.DampRecessedLiquidHeights(x, 200, -0.7f, 5, land, bed);
                Action<ushort[]> insetTable = x => Table(x, shore, land, bed, true);
                Test("height-" + count, Math.Max(3, 350000 / count),
                    ("product", () => Run(managed)), ("table", () => Run(table)), ("cpp", () => Run(scalar)),
                    ("simd", () => Run(vector)), ("recessed", () => Run(recessed)), ("insetTable", () => Run(insetTable)));
            }
        }

        private static void PlacementCases()
        {
            foreach (float scale in new[] { 1f, 1.5f, 2f, 3f, 5f })
            foreach (int seed in new[] { 20, 4645, 12345678 })
            {
                const int groups = 28, slots = 18;
                var p = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
                p.id = 206; p.seed = seed; p.type = EPlanetType.Ocean;
                p.radius = 200; p.scale = scale; p.waterItemId = 1000; p.galaxy = new GalaxyData();
                var centers = new Vector3[AreaVeinClusters.CenterCapacity];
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
                int calls = 0;
                float Height(Vector3 v) { calls++; return v.y < -.27f ? 199f : 200.2f + v.x * .1f; }
                AreaVeinClusters.Plan Build() => AreaVeinClusters.Build(p, pool, pool, centers, groups, Height);
                var first = Build();
                string signature = Signature(first);
                int expectedCalls = calls;
                calls = 0;
                Require(signature == Signature(Build()) && calls == expectedCalls, "Non-determinism");
                Console.WriteLine($"CHECK veins {scale} {seed} {first.AddedClusters} {first.Deposits.Count} {expectedCalls} {signature}");
                Test($"build-{scale}-{seed}", scale >= 3 ? 1 : 5, ("product", () => sink ^= Build().Deposits.Count));
            }
        }

        private static string Signature(AreaVeinClusters.Plan plan)
        {
            using var data = new MemoryStream();
            using var w = new BinaryWriter(data);
            w.Write(plan.Limit); w.Write(plan.TargetSolid); w.Write(plan.AddedClusters);
            foreach (var v in plan.Deposits)
            {
                w.Write((int)v.type); w.Write(v.groupIndex); w.Write(v.amount);
                w.Write(v.pos.x); w.Write(v.pos.y); w.Write(v.pos.z);
            }
            w.Flush();
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(data.ToArray())).Replace("-", "");
        }

        // Optional private fixtures. Record only the schema, body count and
        // identities. Neither file I/O nor the live game's import is in this timer.
        private static void VerificationCases(string source, string changed, int id)
        {
            P2Contract Load(string path)
            {
                var loaded = SaveMetadataStore.Load(path, SaveMetadataStore.HashFile(path));
                Require(loaded.Error == null && loaded.Contract?.IsVanillaOverlay == true, "Invalid v13 fixture: " + loaded.Error);
                return loaded.Contract;
            }
            P2Contract original = Load(source), custom = Load(changed);
            Require(original.Upgrades.Hosts.Count == 0 && custom.Upgrades.Hosts.Count > 0, "Expected as-is and custom");
            var index = new GalaxyDependencyIndex(original.Stars.Select(s => s.Bodies.Length).ToArray());
            var plan = new MigrationPlan(original, index, true);
            var untouched = MigrationPlan.Clone(original);
            plan.Verify(untouched);
            Test($"verify-{id}-asis", 1, ("product", () => plan.Verify(untouched)));
            foreach (var host in custom.Edits.Hosts.Values) plan.Select(host);
            plan.Verify(custom);
            Console.WriteLine($"CHECK verify {id} {original.TotalBodies} {original.ContractSha256} {custom.ContractSha256}");
            Test($"verify-{id}-edit", 1, ("product", () => plan.Verify(custom)));
        }

        private static void CompareCases()
        {
            foreach (int hosts in new[] { 20, 80 })
            {
                var world = new P2Contract { GeneratorVersion = P2Profile.SurfaceGeneratorVersion };
                StarContract Make(int i) => new StarContract { Index = i, Seed = 1000 + i,
                    Bodies = Enumerable.Range(0, 32).Select(j => new BodyContract
                    {
                        Index = j, ThemeId = 1, SizeCategory = PlanetSizeCategory.Rocky,
                        ActualRadius = 200, Radius = 200, OrbitRadiusAu = .1 + j * .37,
                        OrbitalPeriodSeconds = 1000.35 + j * 18.870061, InfoSeed = 31, GenSeed = 27
                    }).ToArray() };
                var first = Enumerable.Range(0, hosts).Select(Make).ToArray();
                var second = Enumerable.Range(0, hosts).Select(Make).ToArray();
                bool Compare(bool raw)
                {
                    for (int i = 0; i < hosts; i++)
                    {
                        var a = P2ContractJson.StarJson(first[i], world);
                        var b = P2ContractJson.StarJson(second[i], world);
                        if (raw ? !a.SameValue(b) : a.ToStorageJson() != b.ToStorageJson()) return false;
                    }
                    return true;
                }
                Require(Compare(true) && Compare(false), "Contract mismatch");
                var body = second[hosts - 1].Bodies[31];
                var original = body.OrbitalPeriodSeconds;
                body.OrbitalPeriodSeconds = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(original) + 1);
                Require(!Compare(true), "Lost a 1-ULP change");
                body.OrbitalPeriodSeconds = original;
                Console.WriteLine("CHECK compare " + hosts);
                Test("compare-" + hosts, 1, ("storage", () => Require(Compare(false), "text")),
                    ("exact", () => Require(Compare(true), "exact")));
            }
        }
    }
}
