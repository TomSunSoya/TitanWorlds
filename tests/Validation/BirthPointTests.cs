using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class BirthPointTests
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

        internal static void Register(Action<string, Action> run)
        {
            run("birth generation patches all thirteen radius and angular sites and the jittered copper vector",
                P5DysonUiTests.WithReferences(NativeSites));
            run("Mediterranean birth sites replay at 1x and stay dry and reachable across 128 seeds per scale and relief mode",
                P5DysonUiTests.WithReferences(SeedMatrix));
        }

        private static MethodInfo NativeBirth => typeof(PlanetData).GetMethod(nameof(PlanetData.GenBirthPoints),
            new[] { typeof(PlanetRawData), typeof(int) });

        private static IList PatchBirth(IList code) => (IList)typeof(BirthPointPatches)
            .GetMethod("ScaleBirthSites", Static).Invoke(null, new object[] { code });

        private static void NativeSites()
        {
            IList before = CompatInstructionStream.Read(NativeBirth);
            FieldInfo operand = before[0].GetType().GetField("operand");
            IList after = PatchBirth(before);
            CompatInstructionStream.VerifyTargets(after);
            var calls = after.Cast<object>().Select(i => operand.GetValue(i)).OfType<MethodInfo>()
                .Where(m => m.DeclaringType == typeof(BirthPointPatches)).Select(m => m.Name).ToArray();
            Check(calls.Count(n => n == nameof(BirthPointPatches.AngularOffset)) == 11 &&
                calls.Count(n => n == nameof(BirthPointPatches.BirthDatumRadius)) == 1 &&
                calls.Count(n => n == nameof(BirthPointPatches.DryThreshold)) == 1 &&
                calls.Count(n => n == nameof(BirthPointPatches.BoundCopperOffset)) == 1, "exact birth CIL site counts");

            before = CompatInstructionStream.Read(NativeBirth);
            operand.SetValue(before.Cast<object>().First(i => Equals(operand.GetValue(i), 0.03f)), 0.04f);
            try { PatchBirth(before); }
            catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { return; }
            throw new InvalidOperationException("missing native neighbor probe was accepted");
        }

        private static void SeedMatrix()
        {
            P2Contract previous = P2Runtime.CurrentContract;
            try
            {
                P2Runtime.CurrentContract = new P2Contract();
                CheckSeedMatrix();
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        private static void CheckSeedMatrix()
        {
            var generateTerrain = Compile<Action<PlanetAlgorithm1, double, double>>(
                typeof(PlanetAlgorithm1).GetMethod(nameof(PlanetAlgorithm.GenerateTerrain)),
                (code, il, method) => (IList)typeof(ScaledTerrainReliefPatches).GetMethod("ScaleSampling", Static)
                    .Invoke(null, new object[] { code, il, method }));
            var calcVerts = Compile<Action<PlanetRawData>>(typeof(PlanetRawData).GetMethod(nameof(PlanetRawData.CalcVerts)));
            var vanilla = Compile<Action<PlanetData, PlanetRawData, int>>(NativeBirth);
            var patched = Compile<Action<PlanetData, PlanetRawData, int>>(NativeBirth, (code, il, method) => PatchBirth(code));
            var mesh = new MediterraneanMesh(generateTerrain);
            calcVerts(mesh);
            foreach (float scale in new[] { 1f, 1.5f, 2f, 2.5f, 3f, 4f, 5f })
            foreach (bool astro in new[] { false, true })
            {
                float minimum = float.MaxValue, maximum = 0f, lowestDry = float.MaxValue;
                int fallbacks = 0;
                var seeds = new DotNet35Random(24681357);
                for (int i = 0; i < 128; i++)
                {
                    var galaxy = new GalaxyData { birthPlanetId = 101 };
                    var planet = new PlanetData { id = 101, galaxy = galaxy, star = new StarData(),
                        seed = seeds.Next(), radius = 200f, scale = scale, type = EPlanetType.Ocean,
                        theme = 1, algoId = 1, waterItemId = 1000 };
                    var surface = AstrophysicalThemeRules.FreezeSurface(new BodyContract { ActualRadius = planet.realRadius }, 1f);
                    if (astro) ScaledTerrainReliefPatches.Register(planet, surface);
                    PlanetData scan = PlanetData.GetUnloadedCopy(planet);
                    Check(ScaledTerrainReliefPatches.TryGet(scan, out var frozen) == (astro && scale > 1f) &&
                        (frozen == null || ReferenceEquals(frozen, surface)), "scan resolves its own frozen surface");
                    mesh.Start(scan);
                    var rng = new DotNet35Random(planet.seed);
                    for (int draw = 0; draw < 4; draw++) rng.Next();
                    int birthSeed = rng.Next();
                    patched(scan, mesh, birthSeed);
                    string key = $"seed={planet.seed} scale={scale} astro={astro}";
                    if (scale == 1f)
                    {
                        vanilla(planet, mesh, birthSeed);
                        Check(scan.birthPoint.Equals(planet.birthPoint) && scan.birthResourcePoint0.Equals(planet.birthResourcePoint0) &&
                            scan.birthResourcePoint1.Equals(planet.birthResourcePoint1), "native 1x coordinates differ " + key);
                    }
                    if (scan.birthPoint.Equals(new Vector3(0f, scan.realRadius + 5f, 0f)))
                    {
                        fallbacks++;
                        continue;
                    }
                    Check(Math.Abs(scan.birthPoint.magnitude - (BuildSurfacePlane.Radius(scan) + 1.45f)) < 0.001f,
                        "landing pad datum " + key);
                    foreach (Vector3 direction in new[] { scan.birthPoint.normalized, scan.birthResourcePoint0, scan.birthResourcePoint1 })
                    {
                        float height = mesh.Sample(direction);
                        lowestDry = Math.Min(lowestDry, height - scan.realRadius);
                        // The game normalizes the stored resource directions once more
                        // after sampling. A fresh query can round at a different float.
                        Check(height >= BirthPointPatches.DryThreshold(scan) - 0.001f && height > scan.realRadius,
                            $"wet birth site height={height} threshold={BirthPointPatches.DryThreshold(scan)} " + key);
                    }
                    foreach (Vector3 direction in new[] { scan.birthResourcePoint0, scan.birthResourcePoint1 })
                    {
                        float distance = (direction - scan.birthPoint.normalized).magnitude * scan.realRadius;
                        minimum = Math.Min(minimum, distance);
                        maximum = Math.Max(maximum, distance);
                        if (scale > 1f) Check(distance >= 10f && distance <= 35f, $"starter distance {distance} m " + key);
                    }
                }
                Console.WriteLine(FormattableString.Invariant($"BIRTH_MATRIX seeds=128 scale={scale} astro={astro} fallbacks={fallbacks} starterMeters={minimum:F3}..{maximum:F3} minimumDryMeters={lowestDry:F3}"));
                Check(scale == 1f || fallbacks == 0, $"enlarged birth fell back to the north pole at {scale}x astro={astro}");
            }

            // The scan thread also executes this method on enlarged non-birth planets.
            var other = new PlanetData { id = 102, galaxy = new GalaxyData { birthPlanetId = 101 },
                star = new StarData(), seed = 24681357, radius = 200f, scale = 5f, type = EPlanetType.Ocean };
            var original = PlanetData.GetUnloadedCopy(other);
            mesh.Start(other);
            vanilla(original, mesh, 1001);
            patched(other, mesh, 1001);
            Check(original.birthPoint.Equals(other.birthPoint) && original.birthResourcePoint0.Equals(other.birthResourcePoint0) &&
                original.birthResourcePoint1.Equals(other.birthResourcePoint1), "legacy non-birth coordinates changed");
        }

        // Generate only the 5x5 vertex neighborhoods read by the native QueryHeight.
        // Algorithm 1 is pointwise: its noise tables depend on the planet seed and
        // its height/biome depend only on that vertex. The 200-precision sphere and
        // index map stay at full resolution, including across quadrant seams.
        private sealed class MediterraneanMesh : PlanetRawData
        {
            private readonly Action<PlanetAlgorithm1, double, double> generate;
            private readonly PlanetAlgorithm1 algorithm = new PlanetAlgorithm1();
            private readonly PlanetRawData batch = new PlanetRawData(2); // 36 sample slots
            private readonly int[] indices = new int[25];
            private readonly int[] seen;
            private PlanetData sampling;
            private int run;

            internal MediterraneanMesh(Action<PlanetAlgorithm1, double, double> generate) : base(200)
            {
                this.generate = generate;
                seen = new int[dataLength];
            }

            internal void Start(PlanetData planet)
            {
                run++;
                sampling = PlanetData.GetUnloadedCopy(planet);
                sampling.data = batch;
                GeometryCompatibilityPatches.Register(this, planet.scale);
                algorithm.Reset(planet.seed, sampling);
            }

            internal float Sample(Vector3 position)
            {
                int center = indexMap[PositionHash(position.normalized)];
                int count = 0;
                for (int y = -1; y <= 3; y++)
                for (int x = -1; x <= 3; x++)
                {
                    int index = center + x + y * stride;
                    if ((uint)index >= dataLength || seen[index] == run) continue;
                    seen[index] = run;
                    indices[count] = index;
                    batch.vertices[count++] = vertices[index];
                }
                if (count > 0)
                {
                    generate(algorithm, 0, 0);
                    ScaledTerrainReliefPatches.AfterTerrain(sampling);
                    for (int i = 0; i < count; i++) heightData[indices[i]] = batch.heightData[i];
                }
                return QueryHeight(position) * GeometryCompatibilityPatches.ScaleOf(this);
            }
        }

        // These bindings run outside Unity Player. Use a seeded orbital pose and
        // managed unit-vector Slerp for the mesh; retain DSP's control flow,
        // terrain, dry tests, interpolation and random draws from the shipped IL.
        private static Pose PoseAt(PlanetData planet, double time)
        {
            double orbit = planet.seed * (2.0 * Math.PI / int.MaxValue);
            return new Pose(new Vector3((float)Math.Cos(orbit), 0f, (float)Math.Sin(orbit)), Quaternion.identity);
        }

        private static float WorldHeight(PlanetRawData data, Vector3 position) => ((MediterraneanMesh)data).Sample(position);

        private static Vector3 Slerp(Vector3 from, Vector3 to, float t)
        {
            float dot = Mathf.Clamp(Vector3.Dot(from, to), -1f, 1f);
            if (dot > 0.999999f) return Vector3.Lerp(from, to, t).normalized;
            double angle = Math.Acos(dot), sine = Math.Sin(angle);
            return from * (float)(Math.Sin(angle * (1f - t)) / sine) + to * (float)(Math.Sin(angle * t) / sine);
        }

        private static T Compile<T>(MethodInfo method, Func<IList, ILGenerator, MethodInfo, IList> transform = null)
            where T : Delegate
        {
            var copy = new DynamicMethod(method.Name + "BirthValidation", method.ReturnType,
                typeof(T).GetMethod("Invoke").GetParameters().Select(p => p.ParameterType).ToArray(), typeof(BirthPointTests), true);
            ILGenerator il = copy.GetILGenerator();
            foreach (var local in method.GetMethodBody().LocalVariables) il.DeclareLocal(local.LocalType, local.IsPinned);
            IList code = CompatInstructionStream.Read(method);
            if (transform != null) code = transform(code, il, method);
            var labels = code.Cast<object>().SelectMany(i => CompatInstructionStream.Labels(i).Cast<Label>())
                .ToDictionary(l => l, l => il.DefineLabel());
            FieldInfo opField = code[0].GetType().GetField("opcode"), argField = code[0].GetType().GetField("operand");
            foreach (object instruction in code)
            {
                foreach (Label label in CompatInstructionStream.Labels(instruction)) il.MarkLabel(labels[label]);
                OpCode op = (OpCode)opField.GetValue(instruction);
                object arg = argField.GetValue(instruction);
                if (arg is MethodInfo call)
                {
                    string shim = call.DeclaringType == typeof(Vector3) && call.Name == nameof(Vector3.Slerp) ? nameof(Slerp) :
                        call.DeclaringType == typeof(PlanetData) && call.Name == nameof(PlanetData.PredictPose) ? nameof(PoseAt) :
                        call.DeclaringType == typeof(PlanetRawData) && call.Name == nameof(PlanetRawData.QueryHeight) ? nameof(WorldHeight) : null;
                    il.Emit(shim == null ? op : OpCodes.Call, shim == null ? call : typeof(BirthPointTests).GetMethod(shim, Static));
                }
                else if (arg is Label label) il.Emit(op, labels[label]);
                else if (arg is Label[] targets) il.Emit(op, targets.Select(l => labels[l]).ToArray());
                else if (arg == null) il.Emit(op);
                else il.Emit(op, (dynamic)arg);
            }
            return (T)copy.CreateDelegate(typeof(T));
        }

        private static void Check(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
        }
    }
}
