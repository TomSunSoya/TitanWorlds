using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class VeinScreeningTests
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

        internal static void Register(Action<string, Action> run)
        {
            run("vein screening inverts every native relief branch across the supported scales",
                P5DysonUiTests.WithReferences(ReliefRoundTrip));
            run("vein candidate and placement queries bind distinct native operands in all four generators",
                P5DysonUiTests.WithReferences(NativeSites));
            run("legacy astrophysical scans and unscaled planets return bit-identical vein screening samples",
                P5DysonUiTests.WithReferences(LegacyQueries));
            run("native terrain and vein generators produce flush natural oil and elevation-gated solids at 5x",
                P5DysonUiTests.WithReferences(GenerateNativeVeins));
        }

        private static AstrophysicalSurface Surface(PlanetData p) =>
            AstrophysicalThemeRules.FreezeSurface(new BodyContract { ActualRadius = p.realRadius }, 1f);

        private static void ReliefRoundTrip()
        {
            foreach (float scale in new[] { 1.5f, 2f, 2.5f, 3f, 3.5f, 4f, 4.5f, 5f })
            foreach (var (liquid, offset) in new[] { (0, -2f), (-2, -0.7f), (1000, 0f), (1000, 0.5f),
                (-1, -2.5f), (1000, -0.7f) })
            {
                var p = new PlanetData { id = 103, radius = 200f, scale = scale, galaxy = new GalaxyData(),
                    waterItemId = liquid, waterHeight = offset, data = new PlanetRawData(32) };
                var surface = Surface(p);
                ScaledTerrainReliefPatches.Register(p, surface, screenVeins: true);
                bool recessed = liquid != 0 && liquid != -2 && offset < 0;
                double anchor = liquid == 0 ? 200.2 : p.radius + offset / (double)scale;
                double shore = recessed ? p.radius + (double)offset : anchor;
                // Compare the actual centimetre encoding, including clamps at fractional shores.
                var heights = p.data.heightData;
                for (int i = 0; i < heights.Length; i++) heights[i] = (ushort)(18000 + i);
                ScaledTerrainReliefPatches.AfterTerrain(p);
                float previous = float.MinValue;
                for (int i = 0; i < heights.Length; i++)
                {
                    double original = (18000 + i) / 100.0;
                    float damped = heights[i] / 100f;
                    float restored = ScaledTerrainReliefPatches.UndampScreeningHeight(damped, p, surface);
                    Check(float.IsFinite(restored) && restored >= previous, "finite monotonic inverse");
                    previous = restored;
                    Check(Math.Abs(restored - original) < 0.0101 / Math.Min(surface.TerrainSeabedRelief, surface.TerrainLandRelief),
                        $"inverse exceeded one encoded centimetre at {scale}x: {original} -> {damped} -> {restored}");
                    if (recessed || anchor == p.radius)
                        Check((damped >= p.radius) == (restored >= p.radius), "buildable datum changed sides");
                    if (Math.Abs(damped - anchor) > 0.00002)
                        Check((damped >= anchor) == (restored >= shore), "liquid or dry relief anchor changed sides");

                    // The continuous piecewise inverse is independent of ushort quantization.
                    double mapped = recessed && original >= p.radius
                        ? p.radius + (original - p.radius) * surface.TerrainLandRelief
                        : recessed && original >= shore ? p.radius + (original - p.radius) / scale
                        : anchor + (original - shore) * (original >= shore ? surface.TerrainLandRelief : surface.TerrainSeabedRelief);
                    float inverse = ScaledTerrainReliefPatches.UndampScreeningHeight((float)mapped, p, surface);
                    Check(Math.Abs(original - inverse) < 0.0001, "continuous relief inverse");
                }
            }
        }

        private static IList PatchQueries(IList source)
        {
            // The shipped HarmonyX AccessTools initializer requires the desktop CLR. The
            // release compatibility host checks this same transpiler without bindings.
            var rewrite = CompatInstructionStream.Compile<Func<IEnumerable, IEnumerable>>(
                typeof(GeometryCompatibilityPatches).GetMethod("UseBaseVeinHeights", Static),
                substitute: call => call.DeclaringType.FullName == "HarmonyLib.AccessTools" && call.Name == "DeclaredMethod"
                    ? typeof(VeinScreeningTests).GetMethod(nameof(DeclaredMethod), Static) : null);
            return (IList)rewrite(source);
        }

        private static MethodInfo DeclaredMethod(Type type, string name, Type[] parameters, Type[] generics)
        {
            Check(generics == null, "unexpected generic method in native vein patch");
            return parameters == null ? PatchHelpers.DeclaredMethod(type, name) : PatchHelpers.DeclaredMethod(type, name, parameters);
        }

        private static void NativeSites()
        {
            foreach (Type type in new[] { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm11), typeof(PlanetAlgorithm12),
                typeof(PlanetAlgorithm13) })
            {
                IList stream = PatchQueries(CompatInstructionStream.Read(type.GetMethod(nameof(PlanetAlgorithm.GenerateVeins))));
                CompatInstructionStream.VerifyTargets(stream);
                FieldInfo operand = stream[0].GetType().GetField("operand"), opcode = stream[0].GetType().GetField("opcode");
                object[] args = stream.Cast<object>().Select(operand.GetValue).ToArray();
                string[] calls = args.OfType<MethodInfo>().Where(m => m.DeclaringType == typeof(GeometryCompatibilityPatches))
                    .Select(m => m.Name).ToArray();
                Check(calls.SequenceEqual(new[] { "QueryScreeningVeinHeight", "QueryBaseVeinHeight", "AddWorldVein" }), type.Name);
                int first = Array.FindIndex(args, o => o is MethodInfo m && m.Name == calls[0]);
                int second = Array.FindIndex(args, o => o is MethodInfo m && m.Name == calls[1]);
                Check(Equals(opcode.GetValue(stream[first - 2]), OpCodes.Ldarg_0) &&
                    args[first - 1] is FieldInfo p && p.DeclaringType == typeof(PlanetAlgorithm) && p.Name == "planet" &&
                    args[second - 1] is FieldInfo pos && pos.DeclaringType == typeof(VeinData) && pos.Name == "pos",
                    type.Name + " uses its planet at the candidate and final vein.pos for placement");
            }
            IList bamboo = CompatInstructionStream.Read(typeof(PlanetAlgorithm7).GetMethod(nameof(PlanetAlgorithm.GenerateVeins)));
            object[] native = bamboo.Cast<object>().Select(bamboo[0].GetType().GetField("operand").GetValue).ToArray();
            int query = Array.FindIndex(native, o => o is MethodInfo m && m.Name == nameof(PlanetRawData.QueryHeight));
            Check(query >= 0 && native.Skip(query + 1).Take(5).OfType<MethodInfo>().Any(m => m.Name == "get_realRadius") &&
                native.Skip(query + 1).Take(6).Contains(4f), "Bamboo has a four-world-metre physical depth gate");
        }

        private static void LegacyQueries()
        {
            foreach (float scale in new[] { 1f, 1.5f, 5f })
            foreach (bool screen in new[] { false, true })
            {
                var p = new PlanetData { id = 103, galaxy = new GalaxyData(), radius = 200f, scale = scale, waterItemId = 1000 };
                var data = new PlanetRawData(16);
                Array.Fill(data.vertices, Vector3.forward);
                Array.Fill(data.heightData, (ushort)20013);
                ScaledTerrainReliefPatches.Register(p, Surface(p), screen);
                var scan = PlanetData.GetUnloadedCopy(p);
                float raw = GeometryCompatibilityPatches.QueryBaseVeinHeight(data, Vector3.forward);
                float screened = GeometryCompatibilityPatches.QueryScreeningVeinHeight(data, Vector3.forward, scan);
                bool old = scale == 1 || !screen;
                Check(old ? BitConverter.SingleToInt32Bits(screened) == BitConverter.SingleToInt32Bits(raw) : screened > raw,
                    $"scan screening={screen} at {scale}x");
            }
        }

        private static void GenerateNativeVeins()
        {
            var fixture = new NativeGeneration();
            fixture.Generate<PlanetAlgorithm1>(1, 1662566295, current: false); // world 24681357, moon 103
            foreach (int seed in new[] { 1662566295, 24681357, 735119 })
                fixture.Generate<PlanetAlgorithm1>(1, seed);
            fixture.Generate<PlanetAlgorithm11>(23, 24681357);
            fixture.Generate<PlanetAlgorithm12>(24, 24681357);
            fixture.Generate<PlanetAlgorithm13>(25, 24681357, current: false);
            fixture.Generate<PlanetAlgorithm13>(25, 24681357);
        }

        private sealed class NativeGeneration
        {
            // These two lookups normally come from Unity's asset database and game singleton.
            // Bind only their inputs in the copied CIL; use DSP's actual RNG, terrain,
            // grid snap, center selection, node offsets, height sampling and pool writes.
            private static readonly ThemeProtoSet Themes = CreateThemes();
            private static readonly GameDesc Descriptor = new GameDesc { resourceMultiplier = 1f };
            private static readonly GameData Data = MakeData();
            private static readonly VeinProto[] Veins = new VeinProto[15];
            private static readonly int[] Models = { 0, 1, 1, 1, 1, 2, 2, 6, 2, 4, 4, 7, 7, 3, 5 };
            private static readonly int[] ModelCounts = Enumerable.Repeat(1, 15).ToArray();
            private static readonly int[] Products = { 0, 1001, 1002, 1003, 1004, 1005, 1006, 1007, 1011, 1012,
                1013, 1117, 1014, 1015, 1016 };

            private readonly Action<PlanetRawData> calcVertices = CompatInstructionStream.Compile<Action<PlanetRawData>>(
                typeof(PlanetRawData).GetMethod(nameof(PlanetRawData.CalcVerts)), substitute: BirthPointTests.BindUnityCall);
            private readonly Action<PlanetData, PlanetRawData, int> birth = CompatInstructionStream.Compile<Action<PlanetData, PlanetRawData, int>>(
                typeof(PlanetData).GetMethod(nameof(PlanetData.GenBirthPoints), new[] { typeof(PlanetRawData), typeof(int) }),
                (code, il, method) => (IList)typeof(BirthPointPatches).GetMethod("ScaleBirthSites", Static)
                    .Invoke(null, new object[] { code }), BirthPointTests.BindUnityCall);

            private static GameData MakeData()
            {
                var data = (GameData)RuntimeHelpers.GetUninitializedObject(typeof(GameData));
                data.gameDesc = Descriptor;
                return data;
            }

            private static ThemeProtoSet CreateThemes()
            {
                // Fields read by GenerateVeins from the shipped ThemeProtoSet assets.
                ThemeProto Theme(int id, int[] spots, float[] counts, float[] opacity, int[] rare, float[] settings) =>
                    new ThemeProto { ID = id, VeinSpot = spots, VeinCount = counts, VeinOpacity = opacity,
                        RareVeins = rare, RareSettings = settings };
                var table = (ThemeProtoSet)RuntimeHelpers.GetUninitializedObject(typeof(ThemeProtoSet));
                table.dataArray = new[]
                {
                    Theme(1, new[] { 7, 5, 0, 0, 8, 11, 18 }, new[] { .7f, .6f, 0, 0, 1, 1, 1 },
                        new[] { .6f, .5f, 0, 0, .7f, 1, 1 }, new[] { 11 }, new[] { 0f, 1, .3f, .3f }),
                    Theme(23, new[] { 13, 2, 0, 2, 0, 2, 0 }, new[] { 1f, .5f, 0, .7f, 0, .6f, 0 },
                        new[] { 1.2f, .8f, 0, 1, 0, .5f, 0 }, new[] { 11, 12 }, new[] { 0f, .7f, .2f, .6f, 0, 1, 1, .84f }),
                    Theme(24, new[] { 9, 2, 2, 6, 2, 1, 0 }, new[] { .8f, .5f, .8f, 1, .7f, .3f, 0 },
                        new[] { .8f, .8f, 1.2f, 1, 1, .3f, 0 }, new[] { 8, 9, 12 },
                        new[] { .3f, 1, .8f, 1, 0, 1, .7f, 1, 0, .4f, .5f, .7f }),
                    Theme(25, new[] { 8, 3, 8, 1, 3, 9, 20 }, new[] { .7f, .6f, 1, 1, .6f, 1, 1 },
                        new[] { .7f, .5f, 1, 1, .7f, 1.2f, 1 }, new[] { 10, 11, 13 },
                        new[] { 0f, .5f, .3f, 1, 0, 1, .3f, 1, 0, .5f, .2f, 1 })
                };
                table.OnAfterDeserialize();
                return table;
            }

            private static IList BindInputs(IList code, ILGenerator il, MethodInfo method)
            {
                code = PatchQueries(code);
                FieldInfo opcode = code[0].GetType().GetField("opcode"), operand = code[0].GetType().GetField("operand");
                foreach (object instruction in code)
                {
                    object arg = operand.GetValue(instruction);
                    string input = arg is MethodInfo m && m.DeclaringType == typeof(LDB) && m.Name == "get_themes" ? nameof(Themes) :
                        arg is FieldInfo f && f.DeclaringType == typeof(PlanetModelingManager) ? f.Name switch
                        {
                            "veinModelIndexs" => nameof(Models), "veinModelCounts" => nameof(ModelCounts),
                            "veinProtos" => nameof(Veins), "veinProducts" => nameof(Products), _ => null
                        } :
                        arg is FieldInfo d && d.DeclaringType == typeof(DSPGame) && d.Name == "GameDesc" ? nameof(Descriptor) :
                        arg is FieldInfo g && g.DeclaringType == typeof(GameMain) && g.Name == "data" ? nameof(Data) : null;
                    if (input == null) continue;
                    opcode.SetValue(instruction, OpCodes.Ldsfld);
                    operand.SetValue(instruction, typeof(NativeGeneration).GetField(input, Static));
                }
                return code;
            }

            // Unity Player implements FromToRotation in native code. Native DSP always
            // asks for the rotation from Vector3.up to the unit-length cluster normal.
            private static Quaternion FromToRotation(Vector3 from, Vector3 to)
            {
                float dot = Vector3.Dot(from, to);
                if (dot < -0.9999999f) return new Quaternion(1, 0, 0, 0);
                Vector3 axis = Vector3.Cross(from, to);
                return Quaternion.Normalize(new Quaternion(axis.x, axis.y, axis.z, 1f + dot));
            }

            internal void Generate<T>(int theme, int seed, bool current = true) where T : PlanetAlgorithm, new()
            {
                var p = new PlanetData { id = 103, galaxy = new GalaxyData { birthPlanetId = theme == 1 ? 103 : 101 },
                    star = new StarData { index = theme == 1 ? 0 : 1, spectr = ESpectrType.G }, radius = 200f, scale = 5f,
                    seed = seed, type = theme == 1 ? EPlanetType.Ocean : EPlanetType.Desert,
                    waterItemId = theme == 1 ? 1000 : 0, waterHeight = theme == 25 ? -2f : 0f,
                    theme = theme, algoId = theme == 1 ? 1 : theme - 12, data = new PlanetRawData(200) };
                p.aux = new PlanetAuxData(p);
                p.aux.mainGrid.segment = 500;
                GeometryCompatibilityPatches.Register(p.data, p.scale);
                ScaledTerrainReliefPatches.Register(p, Surface(p), current);
                calcVertices(p.data);
                var algorithm = new T();
                algorithm.Reset(seed, p);
                var terrain = CompatInstructionStream.Compile<Action<T, double, double>>(typeof(T).GetMethod(nameof(PlanetAlgorithm.GenerateTerrain)),
                    (code, il, method) => (IList)typeof(ScaledTerrainReliefPatches).GetMethod("ScaleSampling", Static)
                        .Invoke(null, new object[] { code, il, method }));
                terrain(algorithm, theme == 1 ? 0 : theme == 23 ? 1.5 : 1, theme == 1 ? 0 : theme == 25 ? 3 : 1);
                ScaledTerrainReliefPatches.AfterTerrain(p);
                var generate = CompatInstructionStream.Compile<Action<T>>(typeof(T).GetMethod(nameof(PlanetAlgorithm.GenerateVeins)),
                    BindInputs, call => call.DeclaringType == typeof(PlanetData) && call.Name == nameof(PlanetData.GenBirthPoints) ? birth.Method :
                        call.DeclaringType == typeof(Quaternion) && call.Name == nameof(Quaternion.FromToRotation) ?
                            typeof(NativeGeneration).GetMethod(nameof(FromToRotation), Static) : null);
                generate(algorithm);
                var nodes = p.data.veinPool.Skip(1).Take(p.data.veinCursor - 1).ToArray();
                var oil = nodes.Where(v => v.type == EVeinType.Oil).ToArray();
                float maximumError = nodes.Max(v => Math.Abs(v.pos.magnitude - p.data.QueryHeight(v.pos) * p.scale));
                Console.WriteLine($"NATIVE_VEINS algorithm={p.algoId} theme={theme} seed={seed} current={current} oil={oil.Length} nodes={nodes.Length} maxSurfaceError={maximumError:F6}");
                Check(maximumError < 0.01f, "all pool entries lie on the measured damped terrain");
                if (theme == 1) Check(current ? oil.Length >= 16 && oil.Length <= 23 : oil.Length == 0, "natural Mediterranean oil count");
                if (theme == 23) Check(nodes.Any(v => v.type == EVeinType.Titanium), "algorithm 11 highland titanium");
                if (theme == 24) Check(nodes.Any(v => v.type == EVeinType.Fireice), "algorithm 12 highland Fire Ice");
                if (theme == 25) Check((current ? oil.Length > 10 : oil.Length == 0) &&
                    nodes.Any(v => v.type == EVeinType.Silicium), "algorithm 13 oil and lowland silicon");
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
