using System;
using System.IO;
using System.Reflection;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class SizeOrbitTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("5x giant expands moon gaps and neighboring primary envelopes in DSP AU", DenseSystemClearance);
            run("fleet automatic orbit uses the qualifying surface rather than the nearest centre",
                P5DysonUiTests.WithReferences(PlayerFleetNavigationTests.OrbitSelection));
            run("frozen orbits preserve exact native floats and reject overlap with IDs", FrozenOrbits);
            run("16 AU settles to the first float with 1000 units of actual clearance", TightLargeOrbits);
            run("legacy 16 AU boundary restores exact float and rejects the preceding float", LegacyBoundary);
            run("small orbits preserve enough clearance and freeze exactly", SmallOrbits);
            run("legacy gen-5 paired contract restores original moon and orbital floats through the native records",
                P5DysonUiTests.WithReferences(LegacyPairedContract));
            run("orbit planner rejects invalid stellar boundaries and NaN bodies", InvalidOrbitInputs);
            run("5x giant per-host layout can exceed minimum P4 binary separation", MasterHostClearance);
            run("wide design that does not fit is refused with the wide reason, not rebuilt compact", WideRefusedNotCompact);
            run("wide refusal names the host, keeps the reason and tells the player what to change", WideRefusalMessage);
            run("wide planets past the envelope are refused with the host named, not rebuilt compact", WidePlanetsRefused);
            run("wide host keeps the native energy cap for its Dyson interval", WideEnergyCap);
            run("heightmap far clip clears scaled terrain and raised foundations and preserves stock capture",
                P5DysonUiTests.WithReferences(HeightmapCaptureBounds));
            run("both gameplay heightmap captures install and emit exact cubemap replacements on shipped CIL",
                () => CompatInstructionStream.RunReleaseHost());
        }

        private static void DenseSystemClearance()
        {
            var bodies = new[]
            {
                new SizeOrbitBody(101, -1, 1000, 0.1f),
                new SizeOrbitBody(102, -1, 4000, 0.25f),
                new SizeOrbitBody(103, 1, 200, 0.07f),
                new SizeOrbitBody(104, 1, 200, 0.085f),
                new SizeOrbitBody(105, 1, 200, 0.1f),
                new SizeOrbitBody(106, -1, 1000, 0.34f)
            };
            float[] radii = SizeOrbitPlanner.Settle(1, 1200, bodies, false);

            // Moon #103 must clear 4000 + 200 + 1000 = 5200 units.
            // Two successive 200-radius moons add 1400 units each.
            NearUnits(4000, radii[0] * 40000.0);
            NearUnits(5200, radii[2] * 40000.0);
            NearUnits(6600, radii[3] * 40000.0);
            NearUnits(8000, radii[4] * 40000.0);
            // #102 now sweeps 8200 units around its own center. #101's
            // outer edge at 5000 plus this sweep and clearance gives 14200.
            NearUnits(14200, radii[1] * 40000.0);
            // #102's far edge at 22400 requires #106 to clear at 24400.
            NearUnits(24400, radii[5] * 40000.0);

            double firstEdge = radii[0] * 40000.0 + bodies[0].SurfaceRadius;
            double giantEnvelope = radii[4] * 40000.0 + bodies[4].SurfaceRadius;
            double giantEdge = radii[1] * 40000.0 + giantEnvelope;
            Check(Gap(radii[2], bodies[2].SurfaceRadius, 4000) >= 1000 &&
                Gap(radii[3], bodies[3].SurfaceRadius, radii[2] * 40000.0 + 200) >= 1000 &&
                Gap(radii[4], bodies[4].SurfaceRadius, radii[3] * 40000.0 + 200) >= 1000 &&
                Gap(radii[1], giantEnvelope, firstEdge) >= 1000 &&
                Gap(radii[5], bodies[5].SurfaceRadius, giantEdge) >= 1000,
                "Each moon and the entire giant envelope must clear its neighbor by 1000 units.");
            var frozen = new SizeOrbitBody[bodies.Length];
            for (int i = 0; i < bodies.Length; i++)
                frozen[i] = new SizeOrbitBody(bodies[i].Id, bodies[i].ParentIndex, bodies[i].SurfaceRadius, radii[i]);
            Check(radii.AsSpan().SequenceEqual(SizeOrbitPlanner.Settle(1, 1200, frozen, true)),
                "The settled system, including the moon envelopes, must restore its exact floats.");
        }

        private static void FrozenOrbits()
        {
            var inputs = new[]
            {
                new SizeOrbitBody(705, -1, 4000, 0.8f),
                new SizeOrbitBody(706, 0, 200, 0.09f)
            };
            float[] planned = SizeOrbitPlanner.Settle(7, 2000, inputs, false);
            var frozen = new[]
            {
                new SizeOrbitBody(705, -1, 4000, planned[0]),
                new SizeOrbitBody(706, 0, 200, planned[1])
            };
            float[] restored = SizeOrbitPlanner.Settle(7, 2000, frozen, true);
            if (restored[0] != planned[0] || restored[1] != planned[1])
                throw new InvalidOperationException("Frozen orbital radii drifted from their exact native float values.");

            try { SizeOrbitPlanner.Settle(7, 2000, inputs, true); }
            catch (TitanWorldsGenerationException e) when (e.DataPath == "star 7, planet 706" &&
                e.Message.Contains("705") && e.Message.Contains("-600.00")) { return; }
            throw new InvalidOperationException("A frozen moon inside its giant surface was accepted.");
        }

        private static void TightLargeOrbits()
        {
            SizeOrbitBody[] inputs = LargeBoundaryBodies(16f);
            float[] settled = SizeOrbitPlanner.Settle(1, 1200, inputs, false);
            Check(settled[0] == 16f && BitConverter.SingleToInt32Bits(settled[1]) == 0x41813334,
                "Only the second primary should move, to the first sufficient float.");
            Check(Gap(settled[1], 4000, 641000) == 1000.06103515625 &&
                Gap(MathF.BitDecrement(settled[1]), 4000, 641000) < 1000,
                "The stored float must clear 1000 units and the preceding float must fall short.");
            float[] restored = SizeOrbitPlanner.Settle(1, 1200, LargeBoundaryBodies(settled[1]), true);
            Check(settled.AsSpan().SequenceEqual(restored), "Freezing the new floats must allow exact restore.");
        }

        private static void LegacyBoundary()
        {
            float oldRadius = LegacyOutwardRadius(641000, 4000);
            Check(BitConverter.SingleToInt32Bits(oldRadius) == 0x41813333 &&
                Gap(oldRadius, 4000, 641000) == 999.9847412109375,
                "The original outward rounding must reproduce the 86748e6 boundary failure.");
            float[] restored = SizeOrbitPlanner.Settle(1, 1200, LargeBoundaryBodies(oldRadius), true);
            Check(restored[0] == 16f && restored[1] == oldRadius,
                "Restoring an orbit the old planner wrote must keep its exact float.");
            float tooClose = MathF.BitDecrement(oldRadius);
            Check(Gap(tooClose, 4000, 641000) == 999.908447265625, "Check the actual clearance.");
            Rejects(() => SizeOrbitPlanner.Settle(1, 1200, LargeBoundaryBodies(tooClose), true),
                "star 1, planet 102", "astro 101");
        }

        private static SizeOrbitBody[] LargeBoundaryBodies(float outerOrbit) => new[]
        {
            new SizeOrbitBody(101, -1, 1000, 16f),
            new SizeOrbitBody(102, -1, 4000, outerOrbit)
        };

        private static void SmallOrbits()
        {
            var inputs = new[]
            {
                new SizeOrbitBody(101, -1, 200, 0.1f),
                new SizeOrbitBody(102, -1, 200, 0.2f)
            };
            float[] settled = SizeOrbitPlanner.Settle(1, 1200, inputs, false);
            Check(settled[0] == inputs[0].OrbitRadiusAu && settled[1] == inputs[1].OrbitRadiusAu &&
                settled.AsSpan().SequenceEqual(SizeOrbitPlanner.Settle(1, 1200, inputs, true)),
                "Ordinary orbits already clearing their neighbors must keep their native floats.");

            inputs[1] = new SizeOrbitBody(102, -1, 200, 0.1f);
            settled = SizeOrbitPlanner.Settle(1, 1200, inputs, false);
            Check(settled[0] == inputs[0].OrbitRadiusAu &&
                Gap(settled[1], 200, settled[0] * 40000.0 + 200) >= 1000,
                "Settling a small orbit must also clear the real stored float.");
        }

        private static void LegacyPairedContract()
        {
            P2Profile profile = P2Profile.CreateNewGeneration();
            profile.GeneratorVersionStamp = P2Profile.SurfaceGeneratorVersion;
            profile.BodiesPerSystem = 10;
            profile.MoonsPerSystem = profile.MaxMoonsPerParent = 1;
            profile.TerrestrialSizeSteps = profile.GiantSizeSteps = 10;
            P2Contract contract = SizeMultiplierTests.CreateContract(profile, false, true);
            foreach (StarContract star in contract.Stars)
                foreach (BodyContract body in star.Bodies)
                    body.OrbitRadiusAu = body.IsMoon ? 0.13f : body.PrimaryOrdinal + (star.Index == 0 ? 14 : 0);

            BodyContract[] first = contract.Stars[0].Bodies;
            Check(first[0].ActualRadius == 1000 && first[1].ActualRadius == 4000 &&
                first[2].ParentIndex == 1 && first[2].ActualRadius == 200,
                "The fixture needs a rocky primary followed by a giant with one moon.");
            first[0].OrbitRadiusAu = 16f;
            double outerEnvelope = first[2].OrbitRadiusAu * 40000 + first[2].ActualRadius;
            Check(Gap((float)first[2].OrbitRadiusAu, 200, 4000) >= 999.99,
                "The original planner left the moon's input unchanged within its original tolerance.");
            float oldRadius = LegacyOutwardRadius(641000, outerEnvelope);
            first[1].OrbitRadiusAu = oldRadius;
            first[1].OrbitalPeriodSeconds *= Math.Pow((double)oldRadius / 16f, 1.5);
            Check(BitConverter.SingleToInt32Bits(oldRadius) == 0x41817ae1 &&
                Gap(oldRadius, outerEnvelope, 641000) == 999.9788284301758,
                "The frozen giant orbit must reproduce the old rounding failure with a moon envelope.");
            contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
            contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);

            string folder = Path.Combine(Path.GetTempPath(), "tw-frozen-orbit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string main = Path.Combine(folder, "legacy-gen5.dsv");
            try
            {
                // A synthetic main payload is enough to exercise paired metadata validation.
                File.WriteAllText(main, "legacy orbit contract fixture");
                string fingerprint = SaveMetadataStore.HashFile(main);
                string canonical = P2ContractJson.ToCanonicalJson(contract);
                SaveMetadataStore.WriteAtomic(SaveMetadataStore.SidecarPath(main),
                    SaveMetadataStore.Serialize(contract, fingerprint, new FileInfo(main).Length, "0.9.0"));
                SidecarLoadResult read = SaveMetadataStore.Load(main, fingerprint);
                Check(read.Error == null && read.Contract?.ContractSha256 == contract.ContractSha256,
                    read.Error ?? "The frozen gen-5 sidecar must remain paired and retain its hash.");

                MethodInfo restore = typeof(ExpandedSystemGenerator).GetMethod("SettleOrbits",
                    BindingFlags.Static | BindingFlags.NonPublic);
                foreach (StarContract star in read.Contract.Stars)
                {
                    var native = new StarData { id = star.Index + 1, radius = 1, planets = new PlanetData[star.Bodies.Length] };
                    foreach (BodyContract body in star.Bodies)
                        native.planets[body.Index] = new PlanetData
                        {
                            id = native.id * 100 + body.Index + 1,
                            orbitRadius = 0.5f,
                            orbitalPeriod = 10000,
                            rotationPeriod = 500,
                            radius = body.Radius,
                            scale = body.Gas ? body.GasScale : 1f,
                            sunDistance = (float)star.Bodies[body.IsMoon ? body.ParentIndex : body.Index].OrbitRadiusAu
                        };
                    restore.Invoke(null, new object[] { native, (double)native.physicsRadius, star.Bodies, true, double.PositiveInfinity });
                    foreach (BodyContract body in star.Bodies)
                        Check((double)native.planets[body.Index].orbitRadius == body.OrbitRadiusAu &&
                            native.planets[body.Index].orbitalPeriod == body.OrbitalPeriodSeconds,
                            "ExpandedSystemGenerator must apply the stored original float and period.");
                }
                Check(canonical == P2ContractJson.ToCanonicalJson(read.Contract) &&
                    fingerprint == SaveMetadataStore.HashFile(main),
                    "Restoration must preserve the original contract and paired main data.");
            }
            finally
            {
                foreach (string file in Directory.EnumerateFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
        }

        // Same calculation as the pre-fix outward branch, independent of the
        // current planner and using the previous edge reconstructed from stored floats.
        private static float LegacyOutwardRadius(double innerEdge, double outerEnvelope) =>
            (float)((innerEdge + outerEnvelope + 1000.0 + 0.01) / 40000.0);

        private static double Gap(float storedAu, double outerEnvelope, double innerEdge) =>
            storedAu * 40000.0 - outerEnvelope - innerEdge;

        private static void InvalidOrbitInputs()
        {
            foreach (bool restore in new[] { false, true })
            {
                foreach (double starRadius in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity, 0, -1, double.MaxValue })
                    Rejects(() => SizeOrbitPlanner.Settle(1, starRadius, LargeBoundaryBodies(16f), restore),
                        "star 1", "stellar boundary");
                Rejects(() => SizeOrbitPlanner.Settle(1, 1200, LargeBoundaryBodies(float.NaN), restore),
                    "star 1, planet 102", "invalid size, orbit, or moon parent");
                Rejects(() => SizeOrbitPlanner.Settle(1, 1200, new[] { new SizeOrbitBody(101, -1, double.NaN, 1) }, restore),
                    "star 1, planet 101", "invalid size, orbit, or moon parent");
            }
            Rejects(() => SizeOrbitPlanner.Settle(1, 1200,
                new[] { new SizeOrbitBody(101, -1, double.MaxValue, 1) }, false),
                "star 1, planet 101", "No native orbit radius");
        }

        private static void Rejects(Action action, string path, string reason)
        {
            try { action(); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path && error.Reason.Contains(reason))
            { return; }
            throw new InvalidOperationException($"Expected {path} to reject the input: {reason}.");
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        private static void WideRefusedNotCompact()
        {
            // An O star with three B companions, two pairs 16 AU apart: the suns' rooms reach 46.1 AU, past the 45 AU envelope.
            MasterDesign design = MasterDesign.CreateGalacticTemplate(4);
            design.UsesWideSystems = true;
            foreach (MasterOrbit orbit in design.Orbits) orbit.SeparationAu = 16;
            for (int i = 1; i < design.Stars.Length; i++) design.Stars[i].Spectrum = MasterSpectrum.B;
            var desc = new GameDesc { starNameLCID = 2052 };
            var galaxy = new GalaxyData { starCount = 20, stars = new StarData[20] };
            StarData primary = StarGen.CreateStar(galaxy, new VectorLF3(10, 0, 0), desc, 1, 47062, EStarType.MainSeqStar, ESpectrType.O);
            galaxy.stars[0] = primary;
            var members = new CentralStarMember[design.Stars.Length];
            members[0] = new CentralStarMember(CentralStarFactory.CopyPrimary(primary));
            for (int i = 1; i < members.Length; i++)
                members[i] = new CentralStarMember(CentralStarFactory.GenerateCompanion(galaxy, primary, desc, design.Stars[i], 2468 + i));
            try { new CentralMultiStarContract(design, 12345678, members, adaptOrbits: false, "test host", externalHost: true); }
            catch (TitanWorldsGenerationException error)
            {
                Check(error.Stage == "Wide layout" && error.Reason.Contains("The suns' rooms reach") &&
                    error.Reason.Contains("the envelope allows 45.000 AU") && error.Reason.Contains("Change the seed") &&
                    !error.Reason.Contains("native energy"), error.Message);
                return;
            }
            throw new InvalidOperationException("a wide design that does not fit produced a contract");
        }

        // An O primary with two blue giants: the three luminosities sum far past what a native sphere can carry.
        private static CentralMultiStarContract BlueGiantTrio(bool wide)
        {
            MasterDesign design = MasterDesign.CreateGalacticTemplate(3);
            design.UsesWideSystems = wide;
            for (int i = 1; i < 3; i++)
            {
                design.Stars[i].StellarType = MasterStellarType.BlueGiant;
                design.Stars[i].Spectrum = MasterSpectrum.Vanilla;
            }
            var desc = new GameDesc { starNameLCID = 2052 };
            var galaxy = new GalaxyData { starCount = 20, stars = new StarData[20] };
            StarData primary = StarGen.CreateStar(galaxy, new VectorLF3(10, 0, 0), desc, 1, 47062, EStarType.MainSeqStar, ESpectrType.O);
            galaxy.stars[0] = primary;
            var members = new CentralStarMember[design.Stars.Length];
            members[0] = new CentralStarMember(CentralStarFactory.CopyPrimary(primary));
            for (int i = 1; i < members.Length; i++)
                members[i] = new CentralStarMember(CentralStarFactory.GenerateCompanion(galaxy, primary, desc, design.Stars[i], 2468 + i));
            return new CentralMultiStarContract(design, 12345678, members, adaptOrbits: false, "test host", externalHost: true);
        }

        private static void WideEnergyCap()
        {
            CentralMultiStarContract contract = BlueGiantTrio(wide: true);
            Check(contract.IsWide, "the trio is spaced wide");
            double orbit = contract.PlanetaryBoundaryAu + 2;
            contract.SetPlanetLimits(orbit, orbit - 0.1);
            double limit = CentralMultiStarContract.NativeEnergyRadiusLimitAu((int)Math.Round(contract.DysonLumino * 1000));
            Check(contract.NominalDysonRadius * 2 > limit, "without the cap the interval would pass the native limit");
            Check(contract.MaximumDysonAu <= limit, "the wide interval stays inside the native energy limit: " + contract.MaximumDysonAu);
            Check(contract.ToJson().Get("version").AsString() == CentralMultiStarContract.WideVersion, "the frozen version guards the cap");
        }

        private static void WidePlanetsRefused()
        {
            StarContract star = ContractFactory.CreateStar(6, 99, P2Profile.CreateNewGeneration());
            BodyContract outer = star.Bodies[star.Bodies.Length - 1];
            outer.OrbitRadiusAu = 44;
            outer.ActualRadius = 400;
            ExpandedSystemGenerator.RequireWideEnvelope("Aldebaran (host 7)", "stars[6].bodies", 6, star.Bodies);
            outer.OrbitRadiusAu = 46;
            try { ExpandedSystemGenerator.RequireWideEnvelope("Aldebaran (host 7)", "stars[6].bodies", 6, star.Bodies); }
            catch (TitanWorldsGenerationException error)
            {
                Check(error.Stage == "Wide layout" && error.DataPath == "stars[6].bodies" && error.Reason ==
                    "The wide layout of Aldebaran (host 7) does not fit: The planets reach 46.010 AU; the envelope allows 45.000 AU. " +
                    "Change the seed or reduce the layout.", error.Reason);
                return;
            }
            throw new InvalidOperationException("planets past the envelope were accepted");
        }

        private static void WideRefusalMessage()
        {
            var error = CentralMultiStarContract.WideRefusal("Aldebaran (host 7)", "The planets reach 50.000 AU; the envelope allows 45.000 AU.",
                "stars[6].bodies");
            Check(error.Stage == "Wide layout" && error.DataPath == "stars[6].bodies", "stage and path");
            Check(error.Reason == "The wide layout of Aldebaran (host 7) does not fit: The planets reach 50.000 AU; " +
                "the envelope allows 45.000 AU. Change the seed or reduce the layout.", error.Reason);
            Check(!ExpandedSystemGenerator.FitsEnvelope(45.0001) && ExpandedSystemGenerator.FitsEnvelope(44.9), "envelope");
        }

        private static CentralStarMember Member(int seed, ESpectrType spectrum, float radius, float mass, float luminosity) =>
            new CentralStarMember(new StarData
            {
                seed = seed + 73, type = EStarType.MainSeqStar, spectr = spectrum, radius = radius, mass = mass, luminosity = luminosity,
                lightBalanceRadius = 1, habitableRadius = 1, orbitScaler = spectrum == ESpectrType.M ? 0.8f : 1f, dysonRadius = 0.28f
            });

        private static void MasterHostClearance()
        {
            MasterDesign design = MasterDesign.CreateNewTemplate(2);
            design.Orbits[0].SeparationAu = 8;
            design.Stars[0].Layout.GiantSizeSteps = 10;
            design.Stars[1].Layout.GiantSizeSteps = 2;
            var baseline = new SizeOrbitBody(102, -1, 800, 3.45f);
            var max = new SizeOrbitBody(102, -1, 4000, 3.45f);
            var moon = new SizeOrbitBody(103, 0, 200, 0.055f);
            var otherHost = new SizeOrbitBody(201, -1, 200, 4.2f);

            double baselineReach = SizeOrbitPlanner.OuterEdgeAu(moon, baseline.OrbitRadiusAu);
            double otherReach = SizeOrbitPlanner.OuterEdgeAu(otherHost, 0f);
            // 3.510 AU + 4.205 AU + 0.25 AU fits an 8-AU binary.
            design.ValidateClearance(new[] { baselineReach, otherReach });

            float[] maxRadii = SizeOrbitPlanner.Settle(1, 1200, new[] { max, moon }, false);
            var adjustedMoon = new SizeOrbitBody(moon.Id, 0, 200, maxRadii[1]);
            double maxReach = SizeOrbitPlanner.OuterEdgeAu(adjustedMoon, maxRadii[0]);
            NearUnits(3.585 * 40000, maxReach * 40000);
            // 3.585 AU + 4.205 AU + 0.25 AU no longer fits.
            try { design.ValidateClearance(new[] { maxReach, otherReach }); }
            catch (TitanWorldsGenerationException e) when (e.DataPath == "master.orbits[0].separationAu") { return; }
            throw new InvalidOperationException("The enlarged host envelope did not constrain P4 separation.");
        }

        private static void NearUnits(double expected, double actual)
        {
            if (Math.Abs(expected - actual) > 0.1)
                throw new InvalidOperationException($"Expected {expected:F2} units, found {actual:F2}.");
        }

        private static void HeightmapCaptureBounds()
        {
            var rocky = new PlanetData { type = EPlanetType.Ocean, radius = 200, scale = 4.5f };
            NearUnits(955, ScaledPlanetHeightmap.RequiredFarClip(900, rocky)); // no raw data yet
            rocky.scale = 5;
            rocky.data = new PlanetRawData(2) { heightData = new ushort[] { 19800, 20000 } };
            NearUnits(1060, ScaledPlanetHeightmap.RequiredFarClip(900, rocky)); // highest foundation plus margin
            rocky.data.heightData = new ushort[] { 19800, 21500, 20200 };
            NearUnits(1085, ScaledPlanetHeightmap.RequiredFarClip(900, rocky)); // taller terrain wins
            NearUnits(2000, ScaledPlanetHeightmap.RequiredFarClip(2000, rocky));

            rocky.data.heightData = new ushort[] { ushort.MaxValue };
            foreach (float scale in new[] { 1f, 1.5f, 2f })
            {
                rocky.scale = scale;
                NearUnits(900, ScaledPlanetHeightmap.RequiredFarClip(900, rocky));
            }
            NearUnits(900, ScaledPlanetHeightmap.RequiredFarClip(900, null));

            var giant = new PlanetData { type = EPlanetType.Gas, radius = 80, scale = 10 };
            NearUnits(900, ScaledPlanetHeightmap.RequiredFarClip(900, giant));
            giant.scale = 50;
            giant.data = new PlanetRawData(2) { heightData = new ushort[] { 8100, 9500 } };
            NearUnits(4760, ScaledPlanetHeightmap.RequiredFarClip(900, giant));
        }
    }
}
