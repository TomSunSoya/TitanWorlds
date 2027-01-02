using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Native;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class NativeAccelTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("native accel validates fallback, wrong ABI, missing library and diagnostic privacy",
                P5DysonUiTests.WithReferences(FallbackAndPrivacy));
            run("native accel matches managed vein placement across all backends including NaN fallback",
                P5DysonUiTests.WithReferences(VeinBackendsAndNanFallback));
            run("native accel validates QueryHeight 0-ULP, ABI v3 mismatch, and M3a foreign-hook fallback",
                P5DysonUiTests.WithReferences(QueryHeightAbiAndM3aFallback));
            run("NativeTerrainNoise production plan covers full profile signature set and static table validation",
                P5DysonUiTests.WithReferences(ProductionPlanShape));
        }

        private static string FindNativeLibrary()
        {
            string besidePlugin = Path.Combine(
                Path.GetDirectoryName(typeof(TitanWorldsPlugin).Assembly.Location) ?? "",
                "TitanWorlds.Native.dll");
            if (File.Exists(besidePlugin)) return besidePlugin;

            DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                string dist = Path.Combine(dir.FullName, "dist", "TitanWorlds", "TitanWorlds.Native.dll");
                if (File.Exists(dist)) return dist;
                string built = Path.Combine(dir.FullName, "native", "TitanWorlds.Native", "out", "TitanWorlds.Native.dll");
                if (File.Exists(built)) return built;
            }
            throw new FileNotFoundException("TitanWorlds.Native.dll was not found beside plugin or under dist/native.");
        }

        private static void FallbackAndPrivacy()
        {
            string nativePath = FindNativeLibrary();
            string tempDir = Path.Combine(Path.GetTempPath(), "tw-native-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // Disabled via option.
                NativeAccel.ResetForTests("off", libraryPathOverride: nativePath);
                Check(!NativeAccel.VeinEnabled && !NativeAccel.TerrainEnabled &&
                    NativeAccel.BackendLabel == "Managed" && NativeAccel.FallbackReason == "disabled-by-env",
                    "off backend must stay Managed");

                // Invalid option.
                NativeAccel.ResetForTests("bogus-isa", libraryPathOverride: nativePath);
                Check(!NativeAccel.VeinEnabled && !NativeAccel.TerrainEnabled &&
                    NativeAccel.FallbackReason == "invalid-backend-option",
                    "invalid backend option must fall back");

                // Missing library with sensitive-looking directory name.
                string missingPath = Path.Combine(tempDir, "Users", "DemoUser", "Missing.dll");
                NativeAccel.ResetForTests("auto", libraryPathOverride: missingPath);
                Check(!NativeAccel.VeinEnabled && !NativeAccel.TerrainEnabled &&
                    NativeAccel.FallbackReason == "missing-library",
                    "missing library must fall back");
                CheckReportPrivacy("missing-library");

                // Invalid PE file must fail load cleanly.
                string bogusPath = Path.Combine(tempDir, "Users", "DemoUser", "TitanWorlds.Native.dll");
                Directory.CreateDirectory(Path.GetDirectoryName(bogusPath));
                File.WriteAllBytes(bogusPath, new byte[] { 1, 2, 3, 4 });
                NativeAccel.ResetForTests("auto", libraryPathOverride: bogusPath);
                Check(!NativeAccel.VeinEnabled && !NativeAccel.TerrainEnabled &&
                    NativeAccel.FallbackReason == "load-failed",
                    "invalid DLL must report load-failed, got " + NativeAccel.FallbackReason);
                CheckReportPrivacy("load-failed");

                // A valid DLL with a foreign machine must be rejected before
                // Windows is asked to create an image mapping.
                byte[] wrongMachine = File.ReadAllBytes(nativePath);
                int pe = BitConverter.ToInt32(wrongMachine, 60);
                wrongMachine[pe + 4] = 0x4c;
                wrongMachine[pe + 5] = 0x01;
                File.WriteAllBytes(bogusPath, wrongMachine);
                NativeAccel.ResetForTests("auto", libraryPathOverride: bogusPath);
                Check(!NativeAccel.VeinEnabled && !NativeAccel.TerrainEnabled &&
                    NativeAccel.FallbackReason == "load-failed", "foreign machine header");
                var one = new[] { 1f };
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
                Check(NativeAccel.VeinMinDistSqPre(one, one, one, null, -1, 0, 0, 0, 0) < 0 &&
                    NativeAccel.VeinMinDistSqPre(one, one, one, one, 2, 0, 0, 0, 0) < 0,
                    "reject invalid buffer lengths before pinning");

                // Per-module disables on valid DLL.
                NativeAccel.ResetForTests("auto", disableVein: true, disableTerrain: false, libraryPathOverride: nativePath);
                Check(!NativeAccel.VeinEnabled && NativeAccel.TerrainEnabled, "disableVein flag must isolate vein");
                NativeAccel.ResetForTests("auto", disableVein: false, disableTerrain: true, libraryPathOverride: nativePath);
                Check(NativeAccel.VeinEnabled && !NativeAccel.TerrainEnabled, "disableTerrain flag must isolate terrain");

                //scalar backend initialization and NaN-then-reject-0 fallback contract.
                NativeAccel.ResetForTests("scalar", libraryPathOverride: nativePath);
                Check(NativeAccel.VeinEnabled && NativeAccel.TerrainEnabled && NativeAccel.BackendLabel == "Scalar",
                    "scalar backend must initialize cleanly");
                CheckNanFallback();
                CheckReportPrivacy("Scalar");
            }
            finally
            {
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void CheckReportPrivacy(string expectedToken)
        {
            foreach (bool zh in new[] { false, true })
            {
                string display = CompatibilityReport.BuildDisplayText(zh);
                string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                Check(display.Contains(zh ? "原生加速" : "Native acceleration") &&
                    summary.Contains(zh ? "原生加速: " : "Native acceleration: "),
                    "report must include native acceleration line");
                Check(summary.Contains(expectedToken) && display.Contains(expectedToken),
                    "report must include sanitized backend token: " + expectedToken);
                Check(summary.Contains("NativeTerrainNoise | state="),
                    "diagnostic summary must include NativeTerrainNoise row");
                foreach (string forbidden in new[] { "DemoUser", "Missing.dll", "TitanWorlds.Native.dll", "AppData", "\\", "/" })
                {
                    if (forbidden == "\\")
                    {
                        string line = summary.Split('\n').First(l => l.Contains(zh ? "原生加速:" : "Native acceleration:"));
                        Check(!line.Contains("\\") && !line.Contains("/"), "native line must never leak path separators: " + line);
                        continue;
                    }
                    if (forbidden == "/") continue;
                    Check(!display.Contains(forbidden) && !summary.Contains(forbidden),
                        "report leaked sensitive token: " + forbidden);
                }
            }
        }

        private static void CheckNanFallback()
        {
            float[] sx = new float[20];
            float[] sy = new float[20];
            float[] sz = new float[20];
            float[] lim = new float[20];
            for (int i = 0; i < 20; i++)
            {
                sx[i] = 2f + i;
                lim[i] = 0.01f;
            }
            sx[0] = float.NaN;
            lim[19] = 1000f;
            NativeAccel.ResetCounters();
            float r = NativeAccel.VeinMinDistSqPre(sx, sy, sz, lim, 20, 1f, 0f, 0f, 0f);
            Check(r < 0f && NativeAccel.VeinFallbackCalls == 1 && NativeAccel.VeinNativeCalls == 0,
                "NaN-then-reject-0 must return < 0 fallback signal and bump VeinFallbackCalls");
        }

        private static void VeinBackendsAndNanFallback()
        {
            string nativePath = FindNativeLibrary();
            string[] backends = { "off", "scalar", "sse2", "avx2", "avx512" };
            try
            {
                foreach (bool uniform in new[] { true, false })
                {
                    AreaVeinClusters.Plan baseline = null;
                    foreach (string backend in backends)
                    {
                        NativeAccel.ResetForTests(backend, libraryPathOverride: nativePath);
                        if (backend == "avx512" && (NativeAccel.ReportedCaps & NativeAccel.CapAvx512) == 0)
                            continue;
                        if (backend == "avx2" && (NativeAccel.ReportedCaps & NativeAccel.CapAvx2) == 0)
                            continue;
                        if (backend == "sse2" && (NativeAccel.ReportedCaps & NativeAccel.CapSse2) == 0)
                            continue;
                        NativeAccel.ResetCounters();
                        PlanetData planet = MakeVeinPlanet(5f);
                        if (!uniform)
                        {
                            planet.galaxy.birthPlanetId = planet.id;
                            planet.birthPoint = Vector3.down * planet.realRadius;
                        }
                        VeinData[] native = MakeVeinFixture(planet.realRadius, out Vector3[] centers);
                        if (!uniform)
                        {
                            native[1].pos = (centers[0] + Vector3.right * 0.015f).normalized * (planet.realRadius + 3f);
                            native[2].pos = (centers[0] - Vector3.right * 0.015f).normalized * (planet.realRadius + 3f);
                        }
                        float Terrain(Vector3 d) => planet.radius + (3f + d.y) / 5f;
                        AreaVeinClusters.Plan plan = AreaVeinClusters.Build(planet, native, native, centers, 3, Terrain);
                        if (baseline == null)
                        {
                            baseline = plan;
                            Check(plan.AddedClusters > 0 && NativeAccel.VeinNativeCalls == 0,
                                "managed baseline must produce clusters without native calls");
                        }
                        else
                        {
                            Check(plan.AddedClusters == baseline.AddedClusters &&
                                plan.Limit == baseline.Limit &&
                                plan.Deposits.Count == baseline.Deposits.Count,
                                $"vein count mismatch uniform={uniform} backend={backend}");
                            for (int i = 0; i < plan.Deposits.Count; i++)
                                Check(plan.Deposits[i].Equals(baseline.Deposits[i]),
                                    $"vein deposit mismatch uniform={uniform} backend={backend} index={i}");
                            Check(NativeAccel.VeinNativeCalls > 0 && NativeAccel.VeinFallbackCalls == 0,
                                $"expected native vein hits for uniform={uniform} backend={backend}");
                        }
                        // Also verify NaN-then-reject-0 fallback on each SIMD backend.
                        if (backend != "off")
                        {
                            float[] sx = Enumerable.Range(0, 20).Select(i => 2f + i).ToArray();
                            float[] sy = new float[20];
                            float[] sz = new float[20];
                            float[] lim = Enumerable.Repeat(0.01f, 20).ToArray();
                            sx[0] = float.NaN;
                            lim[19] = 1000f;
                            NativeAccel.ResetCounters();
                            float res = NativeAccel.VeinMinDistSqPre(sx, sy, sz, lim, 20, 1f, 0f, 0f, 0f);
                            Check(res < 0f && NativeAccel.VeinFallbackCalls == 1,
                                "NaN-then-reject-0 fallback failed for backend=" + backend);
                        }
                    }
                }
            }
            finally
            {
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
            }
        }

        private static void QueryHeightAbiAndM3aFallback()
        {
            string nativePath = FindNativeLibrary();
            BuildIdentity prevId = TitanWorldsPlugin.Identity;
            CompatibilityEvaluation prevEval = FeatureCompatibility.Current;
            try
            {
                // 1. NativeQueryHeight must remain Restricted on SameSeriesUnknown builds.
                var realId = RealIdentity();
                var unknownEval = FeatureCompatibility.Evaluate(realId, true, forceAutoDetect: true);
                FeatureDecision qhUnknown = unknownEval.Get(FeatureId.NativeQueryHeight);
                Check(qhUnknown.State == FeatureState.Restricted && !qhUnknown.Allowed,
                    "NativeQueryHeight must stay Restricted on SameSeriesUnknown builds, got " + qhUnknown.State);

                // 2. ABI v3 DLL negative test (when frozen B1 v3 DLL is available locally).
                string v3Path = @"D:\project\REA_Games\.local\runs\perf131-planc2-20270102\b1\TitanWorlds.Native.dll";
                if (File.Exists(v3Path))
                {
                    NativeAccel.ResetForTests("auto", libraryPathOverride: v3Path);
                    Check(!NativeAccel.VeinEnabled && !NativeAccel.TerrainEnabled && !NativeAccel.HeightEnabled &&
                        NativeAccel.FallbackReason == "abi-mismatch",
                        "ABI v3 DLL must fail cleanly with abi-mismatch, got " + NativeAccel.FallbackReason);
                }

                // 3. QueryHeight 0-ULP parity across all supported backends (pure managed fixture, no Harmony on net10.0).
                var raw = new PlanetRawData(20);
                FillUnitSphere(raw.vertices);
                for (int i = 0; i < raw.heightData.Length; i++)
                    raw.heightData[i] = (ushort)(19900 + (i * 19) % 700);
                for (int i = 0; i < raw.indexMap.Length; i++)
                    raw.indexMap[i] = i % raw.vertices.Length;
                int[] pick = { 10, 120, raw.vertices.Length / 2, raw.vertices.Length - 15 };
                var posHash = typeof(PlanetRawData).GetMethod("PositionHash",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    new[] { typeof(Vector3), typeof(int) }, null);
                foreach (int vIdx in pick)
                {
                    int h = (int)posHash.Invoke(raw, new object[] { raw.vertices[vIdx].normalized, 0 });
                    raw.indexMap[h] = vIdx;
                }
                var dirs = pick.Select(vIdx => raw.vertices[vIdx].normalized).ToArray();
                float[] qx = dirs.Select(d => d.x).ToArray();
                float[] qy = dirs.Select(d => d.y).ToArray();
                float[] qz = dirs.Select(d => d.z).ToArray();
                float[] refH = dirs.Select(d => raw.QueryHeight(d)).ToArray();
                float[] outH = new float[dirs.Length];

                foreach (string backend in new[] { "scalar", "sse2", "avx2", "avx512" })
                {
                    NativeAccel.ResetForTests(backend, libraryPathOverride: nativePath);
                    if (backend == "avx512" && (NativeAccel.ReportedCaps & NativeAccel.CapAvx512) == 0) continue;
                    if (backend == "avx2" && (NativeAccel.ReportedCaps & NativeAccel.CapAvx2) == 0) continue;
                    if (backend == "sse2" && (NativeAccel.ReportedCaps & NativeAccel.CapSse2) == 0) continue;
                    foreach (float scale in new[] { 1f, 5f })
                    {
                        Check(NativeAccel.QueryHeightBatch(raw, qx, qy, qz, dirs.Length, scale, outH),
                            "QueryHeightBatch failed for backend=" + backend);
                        for (int i = 0; i < dirs.Length; i++)
                        {
                            float expected = scale == 1f ? refH[i] : refH[i] * scale;
                            Check(BitConverter.SingleToInt32Bits(outH[i]) == BitConverter.SingleToInt32Bits(expected),
                                $"QueryHeightBatch 0-ULP mismatch backend={backend} scale={scale} i={i}: got={outH[i]} exp={expected}");
                            float one = NativeAccel.QueryHeightOne(raw, dirs[i], scale);
                            Check(BitConverter.SingleToInt32Bits(one) == BitConverter.SingleToInt32Bits(expected),
                                $"QueryHeightOne 0-ULP mismatch backend={backend} scale={scale} i={i}: got={one} exp={expected}");
                        }
                    }
                    Check(NativeAccel.QueryHeightOne(raw, new Vector3(float.NaN, 0f, 1f), 1f) < 0f,
                        "QueryHeightOne NaN must return < 0 sentinel for backend=" + backend);
                }

                // 4. M3a early spacing saves center queries with 0-ULP identical deposits (live foreign-hook test runs in ReleaseCompat).
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
                PlanetData planet = MakeVeinPlanet(5f);
                planet.algoId = 1;
                planet.data = raw;
                VeinData[] seedPool = MakeVeinFixture(planet.realRadius, out Vector3[] centers);
                int callsOrig = 0, callsEarly = 0;
                var planOrig = AreaVeinClusters.BuildCore(planet, seedPool, seedPool, centers, 20,
                    d => { callsOrig++; return planet.radius + (3f + d.y) / 5f; }, null, true, 0,
                    allowEarlySpacing: false, directRaw: null, nativeQueryScale: 1f);
                var planEarly = AreaVeinClusters.BuildCore(planet, seedPool, seedPool, centers, 20,
                    d => { callsEarly++; return planet.radius + (3f + d.y) / 5f; }, null, true, 0,
                    allowEarlySpacing: true, directRaw: null, nativeQueryScale: 1f);
                Check(callsEarly < callsOrig, $"Expected M3a early spacing to save queries: early={callsEarly} orig={callsOrig}");
                Check(planEarly.AddedClusters == planOrig.AddedClusters &&
                    planEarly.Limit == planOrig.Limit &&
                    planEarly.Deposits.Count == planOrig.Deposits.Count,
                    "M3a early spacing altered vein counts/limit");
                for (int i = 0; i < planOrig.Deposits.Count; i++)
                    Check(planEarly.Deposits[i].Equals(planOrig.Deposits[i]),
                        $"M3a early spacing altered vein deposit {i}");
            }
            finally
            {
                TitanWorldsPlugin.Identity = prevId;
                FeatureCompatibility.Publish(prevEval);
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
            }
        }

        private static void FillPureSphereAndIndexMap(PlanetRawData raw)
        {
            FillUnitSphere(raw.vertices);
            // Map every indexMap slot to a valid vertex index that sits within QueryHeight's radius limit.
            // Use the exact indexMap formula (vertices[idx] at hash i matches itself).
            for (int i = 0; i < raw.indexMap.Length; i++)
                raw.indexMap[i] = i % raw.vertices.Length;
            // Override PositionHash slots for our 4 test indices by setting vertex positions on grid slots 0..dataLength-1.
            var posHash = typeof(PlanetRawData).GetMethod("PositionHash",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                new[] { typeof(Vector3), typeof(int) }, null);
            for (int vIdx = 0; vIdx < raw.vertices.Length; vIdx++)
            {
                int h = (int)posHash.Invoke(raw, new object[] { raw.vertices[vIdx], 0 });
                if (h >= 0 && h < raw.indexMap.Length) raw.indexMap[h] = vIdx;
            }
        }

        private static void FillUnitSphere(Vector3[] vertices)
        {
            int n = vertices.Length;
            for (int i = 0; i < n; i++)
            {
                float z = 1f - 2f * (i + 0.5f) / n;
                float r = (float)Math.Sqrt(Math.Max(0.0, 1.0 - z * z));
                float t = i * 2.39996323f;
                vertices[i] = new Vector3(r * (float)Math.Cos(t), z, r * (float)Math.Sin(t)).normalized;
            }
        }

        private static void ProductionPlanShape()
        {
            MethodInfo build = typeof(OptionalPatchGroups).GetMethod("BuildProductionPlanCore",
                BindingFlags.Static | BindingFlags.NonPublic);
            Check(build != null, "BuildProductionPlanCore exists");
            var plan = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.NativeTerrainNoise });
            int expectedTargets = NativeTerrainNoisePatches.AllTargetMethods().Length;
            Check(plan != null && expectedTargets >= 4 && plan.TargetMethods.Length == expectedTargets &&
                plan.ExpectedPatchedMethods == expectedTargets && plan.ExpectedMatches == expectedTargets && plan.ExpectedRewrites == expectedTargets &&
                plan.ExtraValidation != null,
                "NativeTerrainNoise production plan shape mismatch");

            // Full-signature set check against VerifiedFeatureProfiles (prevents any future dep omission).
            FeatureBaselineProfile profile = VerifiedFeatureProfiles.Baselines.Single(
                p => p.Feature == FeatureId.NativeTerrainNoise && p.Build == VerifiedFeatureProfiles.Build29659);
            var profileKeys = new System.Collections.Generic.HashSet<string>(
                profile.Methods.Select(m => m.Key), StringComparer.Ordinal);
            var coveredKeys = new System.Collections.Generic.HashSet<string>(
                NativeTerrainNoisePatches.AllDeclaredConflictMethods().Select(MethodFingerprint.MethodKey),
                StringComparer.Ordinal);
            var missing = profileKeys.Except(coveredKeys).ToArray();
            var extra = coveredKeys.Except(profileKeys).ToArray();
            Check(missing.Length == 0 && extra.Length == 0,
                "NativeTerrainNoise conflict set mismatch; missing=[" + string.Join(",", missing) +
                "] extra=[" + string.Join(",", extra) + "]");
            Check(profileKeys.Contains("SimplexNoise::dot(SimplexNoise+Grad,System.Double,System.Double,System.Double)") &&
                profileKeys.Contains("Maths::Levelize2(System.Double,System.Double,System.Double)") &&
                profileKeys.Contains("Maths::Levelize3(System.Double,System.Double,System.Double)") &&
                profileKeys.Contains("SimplexNoise::.cctor()"),
                "NativeTerrainNoise profile must include dot, Levelize2, Levelize3, and .cctor");

            // Unknown same-series build must restrict NativeTerrainNoise even when bodies match.
            var unknownEval = FeatureCompatibility.Evaluate(RealIdentity(), true, forceAutoDetect: true);
            FeatureDecision unknownDecision = unknownEval.Get(FeatureId.NativeTerrainNoise);
            Check(unknownDecision.State == FeatureState.Restricted && !unknownDecision.Allowed,
                "NativeTerrainNoise must stay Restricted on SameSeriesUnknown builds, got " + unknownDecision.State);

            // Runtime static constant/table tampering must fail ExtraValidation even with valid method IL.
            string nativePath = FindNativeLibrary();
            FieldInfo f3Field = typeof(SimplexNoise).GetField("F3", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Check(f3Field != null, "SimplexNoise.F3 field exists");
            double originalF3 = (double)f3Field.GetValue(null);
            try
            {
                NativeAccel.ResetForTests("off", libraryPathOverride: nativePath);
                Check(plan.ExtraValidation() != null,
                    "ExtraValidation must reject install when native terrain is disabled");
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
                Check(plan.ExtraValidation() == null,
                    "ExtraValidation must pass when native terrain is initialized");
                f3Field.SetValue(null, originalF3 + 1e-12);
                Check(plan.ExtraValidation() != null && plan.ExtraValidation().Contains("F3"),
                    "ExtraValidation must reject mutated SimplexNoise.F3 even when IL is unchanged");
            }
            finally
            {
                f3Field.SetValue(null, originalF3);
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
            }
        }

        private static PlanetData MakeVeinPlanet(float scale)
        {
            var planet = (PlanetData)RuntimeHelpers.GetUninitializedObject(typeof(PlanetData));
            planet.id = 206;
            planet.seed = 432100;
            planet.type = EPlanetType.Ocean;
            planet.radius = 200f;
            planet.scale = scale;
            planet.waterItemId = 1000;
            planet.galaxy = new GalaxyData();
            return planet;
        }

        private static VeinData[] MakeVeinFixture(float radius, out Vector3[] centers)
        {
            centers = new Vector3[AreaVeinClusters.CenterCapacity];
            var rng = new DotNet35Random(918273);
            for (int i = 0; i < 20; i++)
            {
                double z = rng.NextDouble() * 2.0 - 1.0;
                double lon = rng.NextDouble() * 2.0 * Math.PI;
                double ring = Math.Sqrt(1.0 - z * z);
                centers[i] = new Vector3((float)(ring * Math.Cos(lon)), (float)z, (float)(ring * Math.Sin(lon))).normalized;
            }
            // Start with 20 solid clusters (>= 16 occupied sites so NativeAccel path activates immediately).
            var pool = new VeinData[1 + 20 * 2];
            int idx = 1;
            for (int g = 1; g <= 20; g++)
            {
                EVeinType type = g % 3 == 0 ? EVeinType.Bamboo : (g % 2 == 0 ? EVeinType.Copper : EVeinType.Iron);
                for (int n = 0; n < 2; n++)
                {
                    Vector3 offset = (n == 0 ? -0.004f : 0.004f) * Vector3.Cross(centers[g - 1], Vector3.up).normalized;
                    if (offset.sqrMagnitude < 1e-8f) offset = new Vector3(0.004f, 0f, 0f);
                    pool[idx] = new VeinData
                    {
                        id = idx,
                        amount = 20000 + g * 100 + n,
                        modelIndex = (short)(95 + g),
                        productId = 900 + g,
                        groupIndex = (short)g,
                        type = type,
                        pos = (centers[g - 1] + offset).normalized * (radius + 3f)
                    };
                    idx++;
                }
            }
            return pool;
        }

        private static BuildIdentity RealIdentity()
        {
            var game = typeof(GameData).Assembly;
            string sha;
            using (var stream = File.OpenRead(game.Location))
            using (var hash = System.Security.Cryptography.SHA256.Create())
                sha = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            bool baseline = sha == GameBuildIdentity.PreviousAssemblySha256;
            Check(baseline || sha == GameBuildIdentity.ExpectedAssemblySha256,
                "native accel tests require an audited DSP assembly copy");
            int build = baseline ? 29151 : 29659;
            return new BuildIdentity
            {
                StaticVerified = true,
                AssemblySha256 = sha,
                AssemblyMvid = game.ManifestModule.ModuleVersionId.ToString(),
                UnityVersion = GameBuildIdentity.ExpectedUnityVersion,
                GameVersion = "0.10.35." + build,
                GameBuild = build,
                ExactAssemblyMatched = true,
                ExactGameVersionMatched = true,
                AssemblyBuild = build,
                GameVersionVerified = true,
                KnownSha = true,
                KnownMvid = true,
                Classification = IdentityClassification.ExactTested
            };
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
