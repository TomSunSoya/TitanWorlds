using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class GuideRuntimeTests
    {
        internal static void Run()
        {
            CheckPatchedInstructions();
            CheckHorizon();
            CheckBlendedCloseup();
            CheckShoreAndRelay();
        }

        private static void CheckPatchedInstructions()
        {
            MethodInfo[] relays = typeof(EnemyDFHiveSystem).GetMethods()
                .Where(m => m.Name == nameof(EnemyDFHiveSystem.CheckRelayCoLandingCondition)).ToArray();
            Check(relays.Length == 2, "two native relay overloads");
            foreach (MethodInfo relay in relays)
                CheckTransform(relay, "ProjectRelay", 200.2, nameof(BirthGuidePatches.RelayRadius));

            CheckTransform(typeof(PlanetAlgorithm1).GetMethod(nameof(PlanetAlgorithm1.GenerateVegetables)),
                "ScaleShoreline", 0.15f, nameof(BirthGuidePatches.ShoreOffset));
            CheckTransform(typeof(GuideMissionStandardMode).GetMethod(nameof(GuideMissionStandardMode.CreateSpaceCapsuleVegetable)),
                "AlignGuide", 0.2f, nameof(BirthPointPatches.SurfaceDatumRadius));
            MethodInfo tick = typeof(GuideMissionStandardMode).GetMethod(nameof(GuideMissionStandardMode.GameTick));
            CheckTransform(tick, "AlignGuide", 0.62f, nameof(BirthGuidePatches.CloseupFraction),
                nameof(BirthGuidePatches.CloseupFraction), nameof(BirthGuidePatches.ClearCloseupSightline),
                nameof(BirthPointPatches.SurfaceDatumRadius),
                nameof(BirthPointPatches.SurfaceDatumRadius), nameof(BirthPointPatches.SurfaceDatumRadius));
        }

        private static void CheckTransform(MethodInfo method, string patch, object literal, params string[] expectedCalls)
        {
            const BindingFlags hooks = BindingFlags.NonPublic | BindingFlags.Static;
            var transform = typeof(BirthGuidePatches).GetMethod(patch, hooks);
            IList Apply(IList source)
            {
                object[] args = patch == "ScaleShoreline"
                    ? new object[] { source, CompatInstructionStream.Generator(source), method }
                    : new object[] { source, method };
                return (IList)transform.Invoke(null, args);
            }
            IList code = CompatInstructionStream.Read(method);
            var operand = code[0].GetType().GetField("operand");
            var changed = Apply(code);
            CompatInstructionStream.VerifyTargets(changed);
            var calls = changed.Cast<object>().Select(operand.GetValue).OfType<MethodInfo>().Where(m =>
                m.DeclaringType == typeof(BirthGuidePatches) || m.DeclaringType == typeof(BirthPointPatches));
            Check(calls.Select(m => m.Name).SequenceEqual(expectedCalls), "exact patch sites in " + method);

            // Lose one anchor at a time to prove each checked consumer rejects drift.
            IList malformed = CompatInstructionStream.Read(method);
            var altered = malformed.Cast<object>().First(i => Equals(operand.GetValue(i), literal));
            operand.SetValue(altered, literal is double ? (object)99.0 : 99f);
            try { Apply(malformed); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException &&
                ex.InnerException.Message.Contains(method.Name)) { return; }
            throw new InvalidOperationException("Missing native anchor accepted: " + method);
        }

        private static void CheckHorizon()
        {
            for (int steps = 2; steps <= 10; steps++)
            {
                var planet = new PlanetData { radius = 200f, scale = steps * 0.5f, type = EPlanetType.Ocean };
                double target = planet.realRadius + 8.0;
                foreach (float altitude in new[] { 1f, 8f, 10f, 50f, 200f, 1000f })
                {
                    float camera = planet.realRadius + altitude;
                    float fraction = BirthGuidePatches.CloseupFraction(planet, camera);
                    if (steps == 2)
                    {
                        Check(fraction == 0.62f, "1× preserves the exact native camera fraction");
                        continue;
                    }
                    Check(fraction >= 0f && fraction <= 0.62f, "closeup fraction within native limits");
                    // The two perpendicular ends of the native Slerps differ only in sign.
                    // Minimize the squared norm along the segment from base (0,target) to camera.
                    foreach (int sign in new[] { -1, 1 })
                    {
                        double angle = fraction * Math.PI / 2;
                        double dx = sign * camera * Math.Sin(angle), dy = camera * Math.Cos(angle) - target;
                        double lengthSq = dx * dx + dy * dy;
                        double t = lengthSq == 0 ? 0 : Math.Clamp(-target * dy / lengthSq, 0, 1);
                        double closest = Math.Sqrt(t * dx * t * dx + (target + t * dy) * (target + t * dy));
                        Check(closest >= Math.Min(camera, target) - 1e-6,
                            $"clear sightline at {planet.scale}× and {altitude} m altitude");
                    }
                }
            }
        }

        private static void CheckBlendedCloseup()
        {
            var guide = new GuideMissionStandardMode { localPlanet = new PlanetData { radius = 200f, type = EPlanetType.Ocean } };
            for (int steps = 2; steps <= 10; steps++)
            {
                guide.localPlanet.scale = steps * 0.5f;
                float radius = guide.localPlanet.realRadius;
                Vector3 target = guide.closeupLPos = Vector3.up * (radius + 8f);
                foreach (float altitude in new[] { 1f, 8f, 50f, 247.5f, 1000f })
                foreach (float side in new[] { -1f, 1f })
                {
                    float cameraRadius = radius + altitude;
                    double finalAngle = BirthGuidePatches.CloseupFraction(guide.localPlanet, cameraRadius) * Math.PI / 2;
                    for (int frame = 0; frame <= 150; frame++)
                    {
                        // Both native Slerps blend in the plane spanned by the camera and target.
                        // Start on the far hemisphere and reach the settled frame on each side.
                        double progress = frame / 150.0;
                        progress *= progress * (3 - 2 * progress);
                        double angle = (1 - progress * progress) * Math.PI + progress * progress * finalAngle;
                        Vector3 camera = frame == 0 ? -Vector3.up * cameraRadius :
                            new Vector3(side * (float)Math.Sin(angle), (float)Math.Cos(angle), 0f) * cameraRadius;
                        Vector3 corrected = BirthGuidePatches.ClearCloseupSightline(camera, guide);
                        if (steps == 2 || SegmentAltitude(camera, target, radius) > 0f)
                            Check(corrected.Equals(camera), "unobstructed or 1x camera is bit-identical");
                        if (steps == 2) continue;
                        Check(Math.Abs(corrected.magnitude - camera.magnitude) < 0.001f &&
                            SegmentAltitude(corrected, target, radius) > 0f,
                            $"closeup clearance at {guide.localPlanet.scale}×, {altitude} m, frame {frame}");
                        if (frame > 0 && Math.Abs(camera.x) > 0.001f)
                            Check(camera.x * corrected.x >= 0f, "corrected approach remains on the native side");
                    }
                }
            }
        }

        private static float SegmentAltitude(Vector3 camera, Vector3 target, float radius)
        {
            Vector3 segment = target - camera;
            if (segment.sqrMagnitude == 0f) return camera.magnitude - radius;
            float t = Math.Clamp(-Vector3.Dot(camera, segment) / segment.sqrMagnitude, 0f, 1f);
            return (camera + t * segment).magnitude - radius;
        }

        private static void CheckShoreAndRelay()
        {
            var galaxy = new GalaxyData { birthPlanetId = 101 };
            var birth = new PlanetData { galaxy = galaxy, id = 101, radius = 200f, type = EPlanetType.Ocean };
            var other = new PlanetData { galaxy = galaxy, id = 102, radius = 200f, scale = 5f, type = EPlanetType.Ocean };
            galaxy.stars = new[] { new StarData { planets = new[] { birth, other } } };
            var hive = new EnemyDFHiveSystem { sector = new SpaceSector { galaxy = galaxy } };
            var contract = new P2Contract { GeneratorVersion = P2Profile.BirthSizeAstrophysicalGeneratorVersion };
            P2Runtime.RegisterWorld(galaxy, contract);
            try
            {
                Check(BirthGuidePatches.ShoreOffset(other) == 0.15f, "unregistered surface preserves the cutoff");
                var surface = new AstrophysicalSurface(1f, 1.2f, 1.2f, 0.2f, 0.2f);
                ScaledTerrainReliefPatches.Register(birth, surface);
                ScaledTerrainReliefPatches.Register(other, surface);
                foreach (float scale in new[] { 1f, 2f, 5f })
                {
                    birth.scale = scale;
                    Check(BirthGuidePatches.ShoreOffset(birth) == (scale == 1f ? 0.15f : 0.15f * surface.TerrainLandRelief),
                        "raw shore cutoff uses the stored birth relief only when enlarged");
                    double projection = BirthGuidePatches.RelayRadius(hive, birth.id);
                    Check(projection == (scale == 1f ? 200.2 : birth.realRadius + 0.2), "relay radius");
                    double x = 3 * projection / 5, y = 4 * projection / 5;
                    Check(Math.Abs(Math.Sqrt(x * x + y * y) - (birth.realRadius + 0.2)) < 1e-10,
                        "scaled relay projects onto a co-located base at arbitrary latitude");
                }
                Check(BirthGuidePatches.RelayRadius(hive, other.id) == 1000.2 &&
                    BirthGuidePatches.ShoreOffset(other) == 0.15f, "enlarged non-birth relay and shore");
                birth.type = EPlanetType.Gas;
                Check(BirthGuidePatches.RelayRadius(hive, birth.id) == 200.2 &&
                    BirthGuidePatches.ShoreOffset(birth) == 0.15f, "gas uses native values");
                birth.type = EPlanetType.Ocean;
                foreach (string legacy in new[] { P2Profile.LegacyGeneratorVersion, P2Profile.ScaledGeneratorVersion,
                    P2Profile.GeneratorVersion, P2Profile.SurfaceGeneratorVersion, P2Profile.AstrophysicalGeneratorVersion,
                    P2Profile.NaturalGeneratorVersion, P2Profile.RandomSizeGeneratorVersion, P2Profile.OrderedSizeGeneratorVersion })
                {
                    contract.GeneratorVersion = legacy;
                    Check(BirthGuidePatches.RelayRadius(hive, other.id) == 200.2 &&
                        BirthGuidePatches.ShoreOffset(birth) == 0.15f, legacy + " preserves native values");
                }
            }
            finally { P2Runtime.UnregisterWorld(galaxy); }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
