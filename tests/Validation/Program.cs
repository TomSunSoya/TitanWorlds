using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Text.Json;
using TitanWorlds.Diagnostics;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Persistence;
using System.IO;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    /// <summary>
    /// Pure unit tests for the P1 snapshot validator and deterministic serializer.
    /// They run outside Unity and use synthetic vanilla-shaped data plus deliberate
    /// counterexamples, including cases that a validator which merely mirrored the
    /// implementation would incorrectly accept.
    /// </summary>
    internal static partial class Program
    {
        private static int _passed;
        private static int _failed;
        private static readonly List<string> Failures = new List<string>();

        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--save-readback")
            {
                SaveReadbackTests.Register(Run);
                Run("sidecar exact storage and verified transactions", SaveRoundTripIntegrity);
                return Report();
            }
            bool surfaceFeedback = args.Length > 0 && args[0] == "--surface-feedback";
            bool galacticCentral = args.Length > 0 && args[0] == "--galactic-central";
            bool darkFog = args.Length > 0 && args[0] == "--dark-fog";
            bool masterSurface = args.Length > 0 && args[0] == "--master-varied-surface";
            if (args.Length == 1 && args[0] == "--preview-performance")
            {
                RegisterPreviewPerformance();
                return Report();
            }
            if (args.Length == 2 && args[0] == "--verify-upgrade-fixture")
            {
                Run("upgrade fixture reader", P5DysonUiTests.WithReferences(() => DesignerTests.CheckUpgradeCopy(args[1])));
                return Report();
            }
            if (args.Length == 1 && args[0] == "--galaxy-upgrade")
            {
                DesignerTests.RegisterUpgrade(Run);
                DesignerTests.RegisterPlanning(Run);
                return Report();
            }
            if (args.Length == 1 && args[0] == "--galaxy-planning")
            {
                DesignerTests.RegisterPlanning(Run);
                return Report();
            }
            if (args.Length == 1 && args[0] == "--designer")
            {
                DesignerTests.Register(Run);
                return Report();
            }
            if (args.Length == 1 && args[0] == "--ui-redesign")
            {
                UiRedesignTests.Register(Run);
                return Report();
            }
            if (args.Length == 1 && args[0] == "--astrophysical")
            {
                AstrophysicalContractTests.Register(Run);
                AstrophysicalTerrainTests.Register(Run);
                CentralPhotovoltaicTests.Register(Run);
                return Report();
            }
            if (args.Length == 1 && args[0] == "--natural-layout")
            {
                RegisterNaturalLayouts();
                RegisterBirthSizes();
                return Report();
            }
            if (args.Length == 1 && args[0] == "--dispenser-power")
            {
                DispenserPowerTests.Register(Run);
                CourierNavigationTests.Register(Run);
                return Report();
            }
            if (darkFog || galacticCentral || surfaceFeedback || masterSurface || (args.Length > 0 && args[0] == "--central-multi-star"))
            {
                if (args.Length != 2 && !((galacticCentral || masterSurface) && args.Length == 3))
                {
                    Console.Error.WriteLine("Use " + args[0] + " <candidate SHA-256>" +
                        (galacticCentral || masterSurface ? " [archived main save]." : "."));
                    return 2;
                }
                string location = typeof(P2Contract).Assembly.Location;
                using (FileStream stream = File.OpenRead(location))
                {
                    string actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                    Console.WriteLine("TW_LOADED_DLL_SHA256=" + actual + " path=" + location);
                    if (!actual.Equals(args[1], StringComparison.OrdinalIgnoreCase))
                    {
                        Console.Error.WriteLine("The loaded TitanWorlds DLL differs from the requested candidate SHA-256.");
                        return 2;
                    }
                }
                CentralDysonTests.Register(Run);
                CentralMultiStarTests.Register(Run);
                CentralStarPresentationTests.Register(Run);
                CentralStarPhysicsTests.Register(Run);
                RemoteVesselTests.Register(Run);
                if (galacticCentral)
                {
                    GalacticMultiplicityTests.Register(Run);
                    GalacticCentralContractTests.Register(Run);
                    CentralSpecialStarTests.Register(Run);
                    CentralMultiHostPresentationTests.Register(Run);
                    CentralApiTests.Register(Run);
                    if (args.Length == 3)
                        Run("archived v5 main save remains birth-only with native member values",
                            P5DysonUiTests.WithReferences(() => GalacticCentralContractTests.LegacyCenterPair(args[2])));
                }
                P4PersistenceTests.Register(Run);
                P4RuntimeTests.Register(Run);
                P5CoreTests.Register(Run);
                P5DysonUiTests.Register(Run);
                SizeMultiplierTests.Register(Run);
                if (masterSurface)
                {
                    MasterSurfaceContractTests.Register(Run);
                    MasterVariedLayoutTests.Register(Run);
                    AreaVeinClusterTests.Register(Run);
                    if (args.Length == 3)
                        Run("archived gen-5 Expert combat save keeps fixed radii and old parent order",
                            P5DysonUiTests.WithReferences(() => MasterSurfaceContractTests.ArchivedGenFive(args[2])));
                }
                if (darkFog)
                {
                    DarkFogContractTests.Register(Run);
                    Run("gen-1 terrain contract validates original moon dimensions before loading saved samples", GenOneTerrainValidation);
                    CombatHiveOrbitTests.Register(Run);
                    CentralDarkFogObstacleTests.Register(Run);
                    PlayerFleetNavigationTests.Register(Run);
                    ScaledDarkFogTests.Register(Run);
                    Rev2WeaponAndOrbitTests.Register(Run);
                }
                if (surfaceFeedback)
                {
                    SurfaceFeedbackTests.Register(Run);
                    BlueprintCameraTests.Register(Run);
                    CollectorLatitudeTests.Register(Run);
                    RockyBuildGridTests.Register(Run);
                    ScaledVeinClusterTests.Register(Run);
                    ScaledGasGridOverlayTests.Register(Run);
                    P3SettingsTests.Register(Run);
                    P3ProfileTests.Register(Run);
                    RegisterSizeReview();
                    RegisterSizeProductionFix();
                    Run("p2 scaled foundation overlay clears terrain across triangle faces", ScaledFoundationOverlayClearsTerrain);
                }
                return Report();
            }
            if (args.Length == 1 && args[0] == "--size-production-fix")
            {
                LegacyGlobalProfileSelectionTests.Register(Run);
                Run("p2 scaled foundation overlay clears terrain across triangle faces", ScaledFoundationOverlayClearsTerrain);
                RegisterSizeProductionFix();
                return Report();
            }
            if (args.Length == 1 && args[0] == "--size-review")
            {
                RegisterSizeReview();
                return Report();
            }
            if (args.Length == 1 && args[0] == "--review-fixes")
            {
                RegisterReviewFixes();
                return Report();
            }
            if (args.Length == 1 && args[0] == "--compatibility")
            {
                CompatibilityTests.Register(Run);
                return Report();
            }
            if (args.Length > 0 && args[0] == "--p5-review")
            {
                if (args.Length > 2) throw new ArgumentException("Use --p5-review [archived runs directory].");
                P5ReviewAssertionsTests.Register(Run, args.Length == 2 ? args[1] : null);
                P5DysonUiTests.Register(Run);
                P5CoreTests.RegisterReview(Run);
                return Report();
            }
            if (args.Length == 1 && args[0] == "--p5-focused")
            {
                P5CoreTests.Register(Run);
                P5DysonUiTests.Register(Run);
                SaveCompanionTests.Register(Run);
                Run("multi-block main file pairs, corruption and rollback", LargeSaveIntegrity);
                Run("sidecar exact storage and verified transactions", SaveRoundTripIntegrity);
                SaveReadbackTests.Register(Run);
                Run("save transaction rolls back when metadata fails", SaveTransactionRollback);
                Run("vanilla overwrite removes orphan sidecar", VanillaSaveRemovesSidecar);
                Run("autosave rotation retains mismatched metadata",
                    P5DysonUiTests.WithReferences(AutosaveRotationMismatch));
                Run("rollback failure retains backups", RollbackFailureRetainsBackups);
                Run("retry does not overwrite an interrupted backup", RetryPreservesBackup);
                Run("autosave move failure retains source metadata",
                    P5DysonUiTests.WithReferences(AutosaveMoveFailureRetainsSource));
                Run("autosave intermediate failure preserves metadata content",
                    P5DysonUiTests.WithReferences(AutosaveIntermediateFailurePreserves));
                Run("normal full autosave rotation has zero false errors",
                    P5DysonUiTests.WithReferences(AutosaveNormalFullRotation));
                Run("latest autosave reports only its own recoverability",
                    P5DysonUiTests.WithReferences(AutosaveLatestResult));
                Run("missing historical autosave metadata uses each slot's descriptor",
                    P5DysonUiTests.WithReferences(AutosaveHistoricalDescriptor));
                P4PersistenceTests.Register(Run);
                return Report();
            }
            DenseFactoryTests.Register(Run);
            CompatibilityTests.Register(Run);
            Run("valid 20/64/80-shaped galaxy passes", ValidGalaxyPasses);
            Run("255-star CPU/GPU address boundary passes", CapacityBoundaryPasses);
            Run("256/257 stars rejected before unsafe astro indexing", UnsafeStarCountsRejected);
            Run("star limits follow the star capacity", StarLimitsFollowCapacity);
            Run("star astro address beyond GPU buffer rejected", UnsafeStarAstroAddressRejected);
            Run("planet astro record beyond GPU buffer rejected", UnsafePlanetAstroAddressRejected);
            Run("planet id beyond GPU buffer rejected", UnsafePlanetIdRejected);
            Run("star real-object galaxy back-reference rejected", StarGalaxyBackReferenceRejected);
            Run("detached same-id moon parent reference rejected", DetachedMoonParentReferenceRejected);
            Run("actual star count below requested passes", ActualBelowRequestedPasses);
            Run("retrograde negative rotation period passes", RetrogradeRotationPasses);
            Run("null requested theme set uses effective fallback", NullRequestedThemesPasses);
            Run("duplicate star id rejected", DuplicateStarIdRejected);
            Run("skipped planet id rejected", SkippedPlanetIdRejected);
            Run("wrong planet host rejected", WrongHostRejected);
            Run("planet real-object host back-reference rejected", HostBackReferenceRejected);
            Run("planet real-object galaxy back-reference rejected", GalaxyBackReferenceRejected);
            Run("missing moon parent rejected", MissingMoonParentRejected);
            Run("moon listed before its parent rejected", MoonBeforeParentRejected);
            Run("moon around a moon rejected", NestedMoonRejected);
            Run("duplicate moon number for one parent rejected", DuplicateMoonNumberRejected);
            Run("duplicate primary planet number rejected", DuplicatePrimaryNumberRejected);
            Run("birth planet outside galaxy rejected", InvalidBirthPlanetRejected);
            Run("birth planet owned by another star rejected", MisownedBirthPlanetRejected);
            Run("star without planets rejected", StarWithoutPlanetsRejected);
            Run("star array length mismatch rejected", StarArrayMismatchRejected);
            Run("actual star count over request rejected", ActualOverRequestRejected);
            Run("invalid algorithm version rejected", InvalidAlgorithmRejected);
            Run("int.MinValue seed rejected", MinValueSeedRejected);
            Run("zero requested star count rejected", ZeroRequestedStarsRejected);
            Run("NaN orbital period rejected", NanPeriodRejected);
            Run("zero rotation period rejected", ZeroRotationPeriodRejected);
            Run("infinite radius rejected", InfiniteRadiusRejected);
            Run("partial gas arrays rejected", PartialGasArraysRejected);
            Run("negative gas speed rejected", NegativeGasSpeedRejected);
            Run("unresolvable theme rejected", UnresolvableThemeRejected);
            Run("theme outside saved set rejected", ThemeOutsideSavedSetRejected);
            Run("requested theme outside LDB set rejected", RequestedThemeOutsideLdbRejected);
            Run("duplicate effective theme ids rejected", DuplicateEffectiveThemesRejected);
            Run("missing astro record rejected", MissingAstroRecordRejected);
            Run("wrong astro parent rejected", WrongAstroParentRejected);
            Run("missing graph node rejected", MissingGraphNodeRejected);
            Run("planet id overflow block rejected", PlanetIdBlockRejected);
            Run("p2 profile JSON parses and validates", P2ProfileParses);
            P3ProfileTests.Register(Run);
            Run("p2 layout is deterministic for 10/14/18 bodies", P2LayoutDeterministic);
            Run("p2 layout rejects impossible moon capacity", P2LayoutRejectsCapacity);
            Run("p2 contract fingerprints are stable", P2ContractFingerprintStable);
            SaveCompanionTests.Register(Run);
            HostWorldSyncTests.Register(Run);
            LobbyStartTests.Register(Run);
            Run("multi-block main file pairs, corruption and rollback", LargeSaveIntegrity);
            Run("sidecar exact storage and verified transactions", SaveRoundTripIntegrity);
            SaveReadbackTests.Register(Run);
            Run("save transaction rolls back when metadata fails", SaveTransactionRollback);
            Run("vanilla overwrite removes orphan sidecar", VanillaSaveRemovesSidecar);
            Run("autosave rotation retains mismatched metadata",
                P5DysonUiTests.WithReferences(AutosaveRotationMismatch));
            Run("rollback failure retains backups", RollbackFailureRetainsBackups);
            Run("retry does not overwrite an interrupted backup", RetryPreservesBackup);
            Run("autosave move failure retains source metadata",
                P5DysonUiTests.WithReferences(AutosaveMoveFailureRetainsSource));
            Run("autosave intermediate failure preserves metadata content",
                P5DysonUiTests.WithReferences(AutosaveIntermediateFailurePreserves));
            Run("normal full autosave rotation has zero false errors",
                P5DysonUiTests.WithReferences(AutosaveNormalFullRotation));
            Run("latest autosave reports only its own recoverability",
                P5DysonUiTests.WithReferences(AutosaveLatestResult));
            Run("missing historical autosave metadata uses each slot's descriptor",
                P5DysonUiTests.WithReferences(AutosaveHistoricalDescriptor));
            Run("p2 contract rejects more stars than requested", P2ContractRejectsOverCapacityStars);
            Run("p2 contract rejects a gas moon", P2ContractRejectsGasMoon);
            Run("p2 contract rejects non-consecutive primaries", P2ContractRejectsOrdinalGap);
            Run("p2 contract rejects a profile count mismatch", P2ContractRejectsCountMismatch);
            Run("p2 current scaled grids pass for 200, 260, 320 and 400", CurrentScaledGridPasses);
            Run("p2 current validator rejects legacy native-radius and sampling grids", LegacyGridRejected);
            Run("gen-1 terrain contract validates original moon dimensions before loading saved samples", GenOneTerrainValidation);
            Run("p2 scaled foundation overlay clears terrain across triangle faces", ScaledFoundationOverlayClearsTerrain);
            Run("p2 sail landing uses terrain height scaled once", SailLandingHeightUsesScaleOnce);
            Run("serialization deterministic for identical input", SerializationDeterministic);
            Run("serialization independent of system culture", SerializationCultureIndependent);
            Run("serialization escapes control characters and quotes", SerializationEscapes);
            Run("hash changes when seed changes", HashChangesWithSeed);
            Run("hash changes when planet radius changes", HashChangesWithRadius);
            Run("writer rejects NaN and Infinity", WriterRejectsNonFinite);
            Run("diagnostic input explicitly preserves non-finite values", DiagnosticNonFiniteInputPreserved);
            Run("finite diagnostic input matches canonical input", FiniteDiagnosticInputMatchesCanonical);
            Run("failure payload preserves non-finite input and original cause", NonFiniteFailurePayloadPreservesCause);
            Run("failure payload preserves nested combat error", CombatFailurePayloadPreservesCause);
            Run("failure without captured input preserves exception cause", MissingInputFailurePreservesCause);
            Run("canonical input and snapshots still reject non-finite values", StrictSerializationRejectsNonFinite);
            Run("snapshot hash is lowercase SHA-256 hex", HashFormatIsSha256);
            P3SettingsTests.Register(Run);
            P3BoundaryTests.Register(Run);
            P4ModelTests.Register(Run);
            P4PersistenceTests.Register(Run);
            P4PreviewTests.Register(Run);
            UiRedesignTests.Register(Run);
            StarCapacityTests.Register(Run);
            RaisedCapacityTests.Register(Run);
            SunMappingTests.Register(Run);
            SunProviderRunTests.Register(Run);
            RegisterPreviewPerformance();
            P4NavigationTests.Register(Run);
            P4RuntimeTests.Register(Run);
            GameMainTeardownTests.Register(Run);
            P4PairingTests.Register(Run);
            P4LandingWindowTests.Register(Run);
            P4NativeTickAuditTests.Register(Run);
            P5CoreTests.Register(Run);
            P5DysonUiTests.Register(Run);
            P5ReviewAssertionsTests.Register(Run, null);
            SizeMultiplierTests.Register(Run);
            MasterSurfaceContractTests.Register(Run);
            MasterVariedLayoutTests.Register(Run);
            AstrophysicalContractTests.Register(Run);
            RegisterNaturalLayouts();
            RegisterBirthSizes();
            BirthPointTests.Register(Run);
            Run("birth guide, coastal vegetation and relay transforms match vanilla IL and scaled geometry",
                P5DysonUiTests.WithReferences(GuideRuntimeTests.Run));
            SeedHuntTests.Register(Run);
            StarmapFinderTests.Register(Run);
            StarmapFinderIntegrationTests.Register(Run);
            StarmapFinderDataTests.Register(Run);
            DesignerTests.RegisterSurvey(Run);
            AstrophysicalTerrainTests.Register(Run);
            CentralPhotovoltaicTests.Register(Run);
            AreaVeinClusterTests.Register(Run);
            SizeOrbitTests.Register(Run);
            Rev2WeaponAndOrbitTests.Register(Run);
            DispenserPowerTests.Register(Run);
            CourierNavigationTests.Register(Run);
            PlayerFleetNavigationTests.Register(Run);
            RemoteVesselTests.Register(Run);
            RegisterReviewFixes();
            BlueprintCameraTests.Register(Run);
            KeepLeavesTests.Register(Run);
            GalacticMultiplicityTests.Register(Run);
            GalacticCentralContractTests.Register(Run);
            CensusSpreadTests.Register(Run);
            CensusReservationTests.Register(Run);
            SunSpanPreflightTests.Register(Run);
            LobbyBudgetTests.Register(Run);
            DesignCapacityTests.Register(Run);
            RegisterSizeReview();
            RegisterSizeProductionFix();
            PlanetCloudPatchesTests.Register(Run);

            return Report();
        }

        private static void RegisterSizeProductionFix()
        {
            ScaledBlueprintBeltTests.Register(Run);
            BlueprintReformStageTests.Register(Run);
            BeltPreviewGizmoTests.Register(Run);
            LocalDroneDockingTests.Register(Run);
            ScaledInserterClearanceTests.Register(Run);
            ScaledMinerRangeTests.Register(Run);
            ScaledConstructionTests.Register(Run);
        }

        private static void RegisterSizeReview()
        {
            VeinHeightRegressionTests.Register(Run);
            LegacyGlobalProfileSelectionTests.Register(Run);
            SizeCollectorObserverTests.Register(Run);
        }

        private static int Report()
        {
            Console.WriteLine();
            Console.WriteLine("Validation tests: " + _passed + " passed, " + _failed + " failed.");
            if (_failed == 0)
            {
                return 0;
            }
            foreach (string failure in Failures)
            {
                Console.WriteLine("FAILED: " + failure);
            }
            return 1;
        }

        private static void SailLandingHeightUsesScaleOnce()
        {
            foreach (float scale in new[] { 0.5f, 1f, 1.3f, 1.6f, 2f })
            {
                const float rawHeight = 200.2f;
                float scaled = rawHeight * scale;
                Assert(Math.Abs(scaled * GeometryCompatibilityPatches.RemainingHeightScale(scale, scale) - scaled) < 0.0001f,
                    "registered query keeps the effective surface height");
                Assert(Math.Abs(rawHeight * GeometryCompatibilityPatches.RemainingHeightScale(scale, 1f) - scaled) < 0.0001f,
                    "unregistered query retains the original scale");
            }
        }

        private static void ScaledFoundationOverlayClearsTerrain()
        {
            // Minimum face plane radius divided by vertex radius, measured
            // from all 50,000 triangles of the verified GeoSphereT50 asset.
            const double minimumFaceRatio = 0.9998896068544124;
            float vanilla = FoundationSurfacePatches.ReformOverlayRadius(200f, 1f);
            Assert(Math.Abs(vanilla - 200.225f) < 0.0001f, "radius 200 preserves the vanilla overlay");
            foreach (float scale in new[] { 0.5f, 1f, 1.3f, 1.6f, 2f })
            {
                float terrain = 200.2f * scale;
                float overlay = FoundationSurfacePatches.ReformOverlayRadius(200f, scale);
                Assert(overlay * minimumFaceRatio > terrain, "the innermost overlay face clears reformed terrain");
            }
            Assert((400.4 + 0.025) * minimumFaceRatio < 400.4, "a fixed clearance reproduces the radius-400 intersection");
        }

        private const string P2ProfileJson = "{" +
            "\"schema\":\"titanworlds-p2-profile\",\"schemaVersion\":1,\"layoutVersion\":1," +
            "\"generatorVersion\":\"titanworlds-gen-1\",\"name\":\"p2-14-200\"," +
            "\"bodiesPerSystem\":14,\"gasGiantsPerSystem\":1,\"gasGiantScale\":10," +
            "\"moonsPerSystem\":5,\"maxMoonsPerParent\":3,\"terrestrialRadius\":200," +
            "\"moonRadius\":100,\"birthPlanetRadius\":200}";

        private static void P2ProfileParses()
        {
            JsonValue doc = JsonValue.Parse(P2ProfileJson);
            Assert(doc.Type == JsonValue.Kind.Object, "parsed object");
            Assert(doc.Has("schema"), "schema member");
            Assert(doc.Get("schema").AsString() == "titanworlds-p2-profile", "schema value");
            Assert(doc.Get("bodiesPerSystem").AsInt() == 14, "body member");
            P2Profile profile = P2Profile.FromJson(doc);
            Assert(profile.Name == "p2-14-200", "profile name");
            Assert(profile.BodiesPerSystem == 14, "body count");
            Assert(profile.PrimaryPlanetCount == 9, "primary count");
            Assert(profile.TerrestrialRadius == 200, "radius");
            P2Profile.Validate(profile);
            profile.TerrestrialRadius = 510;
            Throws<TitanWorldsGenerationException>(delegate { P2Profile.Validate(profile); });
        }

        private static void P2LayoutDeterministic()
        {
            foreach (int bodies in new[] { 10, 14, 18 })
            {
                var profile = new P2Profile();
                profile.BodiesPerSystem = bodies;
                profile.MoonsPerSystem = bodies - 9;
                profile.MaxMoonsPerParent = 3;
                P2Profile.Validate(profile);
                BodySpec[] first = LayoutPlanner.PlanStar(3, profile);
                BodySpec[] second = LayoutPlanner.PlanStar(3, profile);
                Assert(first.Length == bodies, "layout length");
                Assert(first.Length == second.Length, "layout length stable");
                int primaries = 0, moons = 0, gas = 0;
                for (int i = 0; i < first.Length; i++)
                {
                    Assert(first[i].Index == second[i].Index, "index stable");
                    Assert(first[i].OrbitIndex == second[i].OrbitIndex, "orbit stable");
                    Assert(first[i].ParentOrdinal == second[i].ParentOrdinal, "parent stable");
                    if (first[i].IsMoon) moons++; else primaries++;
                    if (first[i].Gas) gas++;
                    if (first[i].IsMoon)
                    {
                        Assert(first[i].ParentOrdinal < i + 1, "parent precedes moon");
                    }
                }
                Assert(primaries == profile.PrimaryPlanetCount, "primary count");
                Assert(moons == profile.MoonsPerSystem, "moon count");
                Assert(gas == profile.GasGiantsPerSystem, "gas count");
            }
        }

        private static void P2LayoutRejectsCapacity()
        {
            var profile = new P2Profile();
            profile.BodiesPerSystem = 10;
            profile.MoonsPerSystem = 9;
            profile.MaxMoonsPerParent = 1;
            Throws<TitanWorldsGenerationException>(delegate { P2Profile.Validate(profile); });
        }

        private static void P2ContractFingerprintStable()
        {
            var profile = new P2Profile();
            profile.BodiesPerSystem = 14;
            profile.MoonsPerSystem = 5;
            var input = new GenerationInput();
            input.AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm;
            input.Seed = 12345678;
            input.RequestedStarCount = 20;
            input.ResourceMultiplier = 1;
            input.CreationVersion = "0.10.35.29151";
            input.IsPeaceMode = true;
            input.IsSandboxMode = true;
            var contract = new P2Contract();
            contract.Profile = profile;
            contract.Input = input;
            contract.EffectiveThemeIds = new[] { 1 };
            var stars = new StarContract[20];
            for (int i = 0; i < stars.Length; i++) stars[i] = ContractFactory.CreateStar(i, 1000 + i, profile);
            contract.Stars = stars;
            contract.BirthStarId = 1;
            contract.BirthPlanetId = ContractFactory.BirthPlanetId(stars[0]);
            contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
            contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);
            contract.ValidateStructure();
            string first = contract.ContractSha256;
            string roundTrip = P2ContractJson.ComputeContractSha256(P2ContractJson.FromJson(
                JsonValue.Parse(P2ContractJson.ToCanonicalJson(contract))));
            Assert(first == roundTrip, "contract hash round trip");
            stars[3] = ContractFactory.CreateStar(3, 1004, profile);
            string changed = P2ContractJson.ComputeInputFingerprint(contract);
            Assert(changed != contract.InputFingerprint, "fingerprint covers star seeds");
        }

        private static P2Contract P2ValidContract(out StarContract[] stars)
        {
            var profile = new P2Profile();
            profile.BodiesPerSystem = 14;
            profile.MoonsPerSystem = 5;
            var input = new GenerationInput();
            input.AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm;
            input.Seed = 12345678;
            input.RequestedStarCount = 20;
            input.ResourceMultiplier = 1;
            input.CreationVersion = "0.10.35.29151";
            input.IsPeaceMode = true;
            input.IsSandboxMode = true;
            var contract = new P2Contract();
            contract.Profile = profile;
            contract.Input = input;
            contract.EffectiveThemeIds = new[] { 1 };
            stars = new StarContract[20];
            for (int i = 0; i < stars.Length; i++) stars[i] = ContractFactory.CreateStar(i, 1000 + i, profile);
            contract.Stars = stars;
            contract.BirthStarId = 1;
            contract.BirthPlanetId = ContractFactory.BirthPlanetId(stars[0]);
            contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
            contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);
            contract.ValidateStructure();
            return contract;
        }

        private static void P2ContractRejectsOverCapacityStars()
        {
            StarContract[] stars;
            P2Contract contract = P2ValidContract(out stars);
            var extra = new StarContract[stars.Length + 1];
            Array.Copy(stars, extra, stars.Length);
            extra[stars.Length] = ContractFactory.CreateStar(stars.Length, 1000 + stars.Length, contract.Profile);
            contract.Stars = extra;
            Throws<TitanWorldsGenerationException>(delegate { contract.ValidateStructure(); });
        }

        private static void P2ContractRejectsGasMoon()
        {
            StarContract[] stars;
            P2Contract contract = P2ValidContract(out stars);
            for (int i = 0; i < stars[0].Bodies.Length; i++)
            {
                if (stars[0].Bodies[i].IsMoon) { stars[0].Bodies[i].Gas = true; break; }
            }
            Throws<TitanWorldsGenerationException>(delegate { contract.ValidateStructure(); });
        }

        private static void P2ContractRejectsOrdinalGap()
        {
            StarContract[] stars;
            P2Contract contract = P2ValidContract(out stars);
            for (int i = 0; i < stars[0].Bodies.Length; i++)
            {
                if (!stars[0].Bodies[i].IsMoon) { stars[0].Bodies[i].PrimaryOrdinal = 2; break; }
            }
            Throws<TitanWorldsGenerationException>(delegate { contract.ValidateStructure(); });
        }

        private static void P2ContractRejectsCountMismatch()
        {
            StarContract[] stars;
            P2Contract contract = P2ValidContract(out stars);
            contract.Profile = contract.Profile.Clone();
            contract.Profile.MoonsPerSystem = 6;
            P2Profile.Validate(contract.Profile);
            Throws<TitanWorldsGenerationException>(delegate { contract.ValidateStructure(); });
        }

        private static void CurrentScaledGridPasses()
        {
            foreach (int radius in P2Profile.SupportedTerrestrialRadii)
            {
                GalaxySnapshot galaxy = MakeScaledGalaxy(radius, out P2Contract contract);
                GalaxyValidator.Validate(galaxy, contract);
            }
        }

        private static void LegacyGridRejected()
        {
            GalaxySnapshot galaxy = MakeScaledGalaxy(400, out P2Contract contract);
            PlanetSnapshot firstBody = galaxy.Stars[0].Planets[0];
            firstBody.Precision = 400;
            ExpectExpandedGridError(galaxy, contract, "p2.stars[0].bodies[0].precision/segment");
            firstBody.Radius = 400;
            firstBody.Scale = 1;
            ExpectExpandedGridError(galaxy, contract, "p2.stars[0].bodies[0].radius/scale");
        }

        private static void GenOneTerrainValidation()
        {
            GalaxySnapshot galaxy = MakeScaledGalaxy(200, out P2Contract contract);
            contract.GeneratorVersion = P2Profile.LegacyGeneratorVersion;
            contract.Profile.GeneratorVersionStamp = P2Profile.LegacyGeneratorVersion;
            for (int star = 0; star < contract.Stars.Length; star++)
                foreach (BodyContract body in contract.Stars[star].Bodies)
                {
                    if (body.Gas) continue;
                    PlanetSnapshot planet = galaxy.Stars[star].Planets[body.Index];
                    planet.Radius = body.Radius;
                    planet.Scale = 1;
                    planet.Precision = body.Radius;
                }
            GalaxyValidator.Validate(galaxy, contract);
            BodyContract moon = Array.Find(contract.Stars[0].Bodies, body => body.IsMoon && !body.Birth);
            PlanetSnapshot invalid = galaxy.Stars[0].Planets[moon.Index];
            invalid.Radius = 200;
            invalid.Scale = moon.Radius / 200.0;
            invalid.Precision = 200;
            ExpectExpandedGridError(galaxy, contract, "p2.stars[0].bodies[" + moon.Index + "].radius/scale");
        }

        private static void ExpectExpandedGridError(GalaxySnapshot galaxy, P2Contract contract, string path)
        {
            try { GalaxyValidator.Validate(galaxy, contract); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path) { return; }
            throw new InvalidOperationException("Expected validation to reject " + path + ".");
        }

        private static GalaxySnapshot MakeScaledGalaxy(int radius, out P2Contract contract)
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 2);
            galaxy.Input.AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm;
            var profile = new P2Profile { TerrestrialRadius = radius };
            var stars = new StarContract[galaxy.StarCount];
            for (int i = 0; i < galaxy.StarCount; i++)
            {
                StarSnapshot star = galaxy.Stars[i];
                StarContract plan = ContractFactory.CreateStar(i, star.Seed, profile);
                stars[i] = plan;
                PlanetSnapshot template = star.Planets[0];
                star.Planets = new PlanetSnapshot[plan.Bodies.Length];
                star.PlanetCount = star.Planets.Length;
                foreach (BodyContract body in plan.Bodies)
                {
                    PlanetSnapshot planet = ClonePlanet(template);
                    planet.Index = body.Index;
                    planet.Id = star.AstroId + body.Index + 1;
                    planet.AstroRecordId = planet.Id;
                    planet.Seed = body.GenSeed;
                    planet.InfoSeed = body.InfoSeed;
                    planet.Number = body.IsMoon ? body.MoonSlot : body.PrimaryOrdinal;
                    planet.OrbitAround = body.IsMoon ? body.ParentOrdinal : 0;
                    planet.OrbitIndex = body.OrbitIndex;
                    planet.ParentPlanetId = body.IsMoon ? star.AstroId + body.ParentIndex + 1 : 0;
                    planet.ParentPlanetReferenceNull = !body.IsMoon;
                    planet.Type = body.Gas ? "Gas" : body.Birth ? "Ocean" : "Desert";
                    planet.Radius = body.Gas ? 80 : 200;
                    planet.Scale = body.Gas ? body.GasScale : body.Radius / 200.0;
                    planet.RealRadius = planet.Radius * planet.Scale;
                    planet.AstroRadius = planet.RealRadius;
                    planet.Precision = body.Gas ? 64 : 200;
                    planet.Segment = body.Gas ? 2 : 5;
                    star.Planets[body.Index] = planet;
                }
            }

            galaxy.BirthPlanetId = ContractFactory.BirthPlanetId(stars[0]);
            contract = new P2Contract
            {
                Profile = profile,
                Input = galaxy.Input,
                EffectiveThemeIds = galaxy.Input.EffectiveThemeIds,
                Stars = stars,
                BirthStarId = galaxy.BirthStarId,
                BirthPlanetId = galaxy.BirthPlanetId
            };
            return galaxy;
        }

        private static P2Contract MakeSaveContract() => P2ValidContract(out _);

        private static string TempDir()
        {
            string path = Path.Combine(Path.GetTempPath(), "tw-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void LargeSaveIntegrity()
        {
            string dir = TempDir();
            string main = Path.Combine(dir, "large.dsv");
            string side = SaveMetadataStore.SidecarPath(main);
            try
            {
                var payload = new byte[2 * 1024 * 1024 + 17];
                new Random(91).NextBytes(payload);
                string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
                var save = SaveTransaction.Begin(main, true);
                File.WriteAllBytes(main, payload);
                Assert(save.Prepared && save.Commit(MakeSaveContract(), "1.1.1", out _), "large save failed");
                string metadata = File.ReadAllText(side);
                Assert(JsonValue.Parse(metadata).Get("mainSaveSha256").AsString() == digest, "sidecar SHA-256");
                Assert(SaveMetadataStore.HashFile(main) == digest, "large main SHA-256");

                var retry = SaveTransaction.Begin(main, true);
                Assert(retry.Prepared, "large overwrite not backed up");
                payload[1024 * 1024] ^= 1;
                File.WriteAllBytes(main, payload);
                var wrong = SaveMetadataStore.Load(main, SaveMetadataStore.HashFile(main));
                Assert(wrong.Error?.Contains("SHA-256 mismatch") == true, "same-length corruption accepted");
                using (var stream = File.OpenWrite(main)) stream.SetLength(payload.Length - 1);
                Assert(SaveMetadataStore.HashFile(main) != digest, "truncation missed");
                Assert(!retry.CommitMetadata((_, _) => throw new IOException("metadata failure"), out _)
                    && retry.LastRollbackSucceeded, "large overwrite rollback failed");
                Assert(File.ReadAllText(side) == metadata && SaveMetadataStore.HashFile(main) == digest,
                    "rollback did not restore original pair");
            }
            finally
            {
                File.Delete(main);
                File.Delete(side);
                Directory.Delete(dir);
            }
        }

        private static void SaveTransactionRollback()
        {
            string dir = TempDir();
            string main = Path.Combine(dir, "save.dsv");
            string sidecar = main + ".twmeta";
            File.WriteAllText(main, "old-main");
            Directory.CreateDirectory(sidecar); // forces metadata commit to fail
            var transaction = SaveTransaction.Begin(main, true);
            Assert(transaction.Prepared, "transaction prepared");
            File.WriteAllText(main, "new-main");
            string error;
            Assert(!transaction.Commit(MakeSaveContract(), "0.2.0", out error), "metadata failure reports failure");
            Assert(File.ReadAllText(main) == "old-main", "previous main restored");
        }

        private static void VanillaSaveRemovesSidecar()
        {
            string dir = TempDir();
            string main = Path.Combine(dir, "save.dsv");
            string sidecar = main + ".twmeta";
            File.WriteAllText(main, "main");
            File.WriteAllText(sidecar, "old-metadata");
            var transaction = SaveTransaction.Begin(main, false);
            Assert(transaction.Prepared, "vanilla transaction prepared");
            string error;
            Assert(transaction.Commit(null, "0.2.0", out error), "vanilla commit succeeds");
            Assert(!File.Exists(sidecar), "orphan custom metadata removed");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AutosaveRotationMismatch()
        {
            string dir = TempDir();
            string tmp = Path.Combine(dir, "_autosave_tmp.dsv");
            File.WriteAllText(tmp, "tmp");
            File.WriteAllText(tmp + ".twmeta", SaveMetadataStore.Serialize(MakeSaveContract(),
                "0000", 3, "0.2.0"));
            string main = Path.Combine(dir, "_autosave_0.dsv");
            File.WriteAllText(main, "main");
            var errors = SaveMetadataStore.RotateAutosaves(dir);
            Assert(errors.Count > 0, "mismatch reported");
            Assert(File.Exists(main + ".twmeta"), "mismatched metadata retained for recovery");
        }

        private static void RollbackFailureRetainsBackups()
        {
            string dir = TempDir();
            string main = Path.Combine(dir, "save.dsv");
            string sidecar = main + ".twmeta";
            File.WriteAllText(main, "old-main");
            File.WriteAllText(sidecar, "old-meta");
            var transaction = SaveTransaction.Begin(main, true);
            Assert(transaction.Prepared, "transaction prepared");
            File.Delete(main);
            Directory.CreateDirectory(main); // make restore of the main file fail
            File.Delete(sidecar);
            Directory.CreateDirectory(sidecar); // make metadata commit/restore fail
            string error;
            Assert(!transaction.Commit(MakeSaveContract(), "0.2.0", out error), "commit reports failure");
            Assert(!transaction.LastRollbackSucceeded, "rollback failure is reported");
            Assert(File.Exists(transaction.MainBackup), "main backup retained after failed rollback");
            Assert(File.Exists(transaction.SidecarBackup), "metadata backup retained after failed rollback");
        }

        private static void RetryPreservesBackup()
        {
            string dir = TempDir();
            string main = Path.Combine(dir, "save.dsv");
            File.WriteAllText(main, "old-main");
            var first = SaveTransaction.Begin(main, true);
            Assert(first.Prepared && File.Exists(first.MainBackup), "first backup created");
            string firstContent = File.ReadAllText(first.MainBackup);
            File.WriteAllText(main, "partial-new-main");
            var second = SaveTransaction.Begin(main, true);
            Assert(second.Prepared, "second transaction prepared");
            Assert(File.Exists(first.MainBackup), "interrupted backup still exists");
            Assert(File.ReadAllText(first.MainBackup) == firstContent, "interrupted backup not overwritten");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AutosaveMoveFailureRetainsSource()
        {
            string dir = TempDir();
            string tmpMain = Path.Combine(dir, "_autosave_tmp.dsv");
            string tmpMeta = tmpMain + ".twmeta";
            File.WriteAllText(tmpMain, "tmp");
            File.WriteAllText(tmpMeta, SaveMetadataStore.Serialize(MakeSaveContract(), "0000", 3, "0.2.0"));
            string destinationMeta = Path.Combine(dir, "_autosave_0.dsv.twmeta");
            Directory.CreateDirectory(destinationMeta); // force the move to fail
            var errors = SaveMetadataStore.RotateAutosaves(dir);
            Assert(errors.Count > 0, "move failure reported");
            Assert(File.Exists(tmpMeta), "source metadata retained after move failure");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AutosaveIntermediateFailurePreserves()
        {
            string dir = TempDir();
            string main2 = Path.Combine(dir, "_autosave_2.dsv");
            File.WriteAllText(main2, "main2");
            string metaA = SaveMetadataStore.Serialize(MakeSaveContract(),
                SaveMetadataStore.HashFile(main2), new FileInfo(main2).Length, "0.2.0");
            File.WriteAllText(main2 + ".twmeta", metaA);
            string meta3 = Path.Combine(dir, "_autosave_3.dsv.twmeta");
            Directory.CreateDirectory(meta3); // keeps 2->3 failing
            var round1 = SaveMetadataStore.RotateAutosaves(dir);
            Assert(round1.Count > 0, "round1 failure reported");
            Assert(File.ReadAllText(main2 + ".twmeta") == metaA, "round1 source metadata untouched");

            string main1 = Path.Combine(dir, "_autosave_1.dsv");
            File.WriteAllText(main1, "main1");
            string metaB = SaveMetadataStore.Serialize(MakeSaveContract(),
                SaveMetadataStore.HashFile(main1), new FileInfo(main1).Length, "0.2.0");
            File.WriteAllText(main1 + ".twmeta", metaB);
            var round2 = SaveMetadataStore.RotateAutosaves(dir);
            Assert(round2.Count > 0, "round2 failure reported");
            Assert(File.ReadAllText(main2 + ".twmeta") == metaB, "slot2 receives the next metadata");
            bool preserved = false;
            foreach (string file in Directory.GetFiles(dir, "*.retained.*"))
            {
                if (File.ReadAllText(file) == metaA) preserved = true;
            }
            Assert(preserved, "intermediate metadata content preserved in a retained file");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AutosaveNormalFullRotation()
        {
            string[] slots = { "_autosave_0", "_autosave_1", "_autosave_2", "_autosave_3" };
            for (int initial = 0; initial <= 4; initial++)
            {
                string dir = TempDir();
                for (int i = 0; i < initial; i++) WriteAutosavePair(dir, slots[i], "initial-" + i);
                for (int cycle = 0; cycle < 6; cycle++)
                {
                    WriteAutosavePair(dir, "_autosave_tmp", "cycle-" + cycle);
                    RotateVanillaMains(dir);
                    var errors = SaveMetadataStore.RotateAutosaves(dir);
                    Assert(errors.Count == 0, "initial=" + initial + " cycle=" + cycle + " false error: " +
                        (errors.Count == 0 ? "" : errors[0]));
                    for (int i = 0; i < 4; i++)
                    {
                        string main = Path.Combine(dir, slots[i] + ".dsv");
                        if (!File.Exists(main)) continue;
                        string meta = main + ".twmeta";
                        Assert(File.Exists(meta), "main without metadata: " + slots[i]);
                        string expected = JsonValue.Parse(File.ReadAllText(meta)).Get("mainSaveSha256").AsString();
                        Assert(expected == SaveMetadataStore.HashFile(main), "pair mismatch: " + slots[i]);
                    }
                    Assert(Directory.GetFiles(dir, "*.retained.*").Length == 0,
                        "normal rotation created retained files");
                    Assert(!File.Exists(Path.Combine(dir, "_autosave_tmp.dsv")),
                        "temporary main was not rotated");
                }
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AutosaveLatestResult()
        {
            RetryAfterInterruptedMetadataMove(false);
            RetryAfterInterruptedMetadataMove(true);
            string dir = TempDir();
            string tmp = Path.Combine(dir, "_autosave_tmp.dsv");
            string latest = Path.Combine(dir, "_autosave_0.dsv");
            try
            {
                WriteAutosavePair(dir, "_autosave_tmp", "first");
                RotateVanillaMains(dir);
                Directory.CreateDirectory(latest + ".twmeta");
                var errors = SaveMetadataStore.RotateAutosaves(dir, true, out bool ready);
                Assert(!ready && errors.Count > 0, "failed latest custom move must report failure");
                Directory.Delete(latest + ".twmeta");
                File.Move(tmp + ".twmeta", latest + ".twmeta");
                string recovered = File.ReadAllText(latest + ".twmeta");
                Assert(JsonValue.Parse(recovered).Get("mainSaveSha256").AsString() == SaveMetadataStore.HashFile(latest),
                    "retained metadata must recover the exact failed slot");

                WriteAutosavePair(dir, "_autosave_tmp", "second");
                RotateVanillaMains(dir);
                Directory.CreateDirectory(Path.Combine(dir, "_autosave_1.dsv.twmeta"));
                errors = SaveMetadataStore.RotateAutosaves(dir, true, out ready);
                Assert(ready && errors.Count > 0, "a valid latest slot must succeed despite a historical move failure");
                Assert(Array.Exists(Directory.GetFiles(dir, "*.retained.*"), path => File.ReadAllText(path) == recovered),
                    "the old metadata must remain available for recovery");

                File.WriteAllText(tmp, "ordinary");
                RotateVanillaMains(dir);
                errors = SaveMetadataStore.RotateAutosaves(dir, false, out ready);
                Assert(!ready && errors.Count > 0, "a vanilla slot with leftover custom metadata is not loadable");
                Directory.Delete(Path.Combine(dir, "_autosave_1.dsv.twmeta"));
                File.WriteAllText(tmp, "ordinary retry");
                RotateVanillaMains(dir);
                SaveMetadataStore.RotateAutosaves(dir, false, out ready);
                Assert(ready && !File.Exists(latest + ".twmeta"), "a vanilla slot needs no metadata");

                SaveMetadataStore.RotateAutosaves(dir, true, out ready);
                Assert(!ready, "a custom slot missing a sidecar cannot report success");
                WriteAutosavePair(dir, "_autosave_tmp", "before");
                RotateVanillaMains(dir);
                File.WriteAllText(latest, "after!");
                SaveMetadataStore.RotateAutosaves(dir, true, out ready);
                Assert(!ready, "a mismatched latest slot cannot report success");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        private static void RetryAfterInterruptedMetadataMove(bool custom)
        {
            string dir = TempDir();
            string tmp = Path.Combine(dir, "_autosave_tmp.dsv");
            string latest = Path.Combine(dir, "_autosave_0.dsv");
            string old = Path.Combine(dir, "_autosave_1.dsv");
            try
            {
                WriteAutosavePair(dir, "_autosave_tmp", "interrupted");
                string orphan = File.ReadAllText(tmp + ".twmeta");
                RotateVanillaMains(dir);
                Directory.CreateDirectory(latest + ".twmeta");
                SaveMetadataStore.RotateAutosaves(dir, true, out bool ready);
                Assert(!ready && !File.Exists(tmp) && File.Exists(tmp + ".twmeta"), "no interrupted move");
                Directory.Delete(latest + ".twmeta");

                var retry = SaveTransaction.Begin(tmp, custom);
                File.WriteAllText(tmp, "next");
                Assert(retry.Prepared && retry.Commit(custom ? MakeSaveContract() : null, "test", out _),
                    "retry after interrupted rotation");
                RotateVanillaMains(dir);
                SaveMetadataStore.RotateAutosaves(dir, custom, out ready);
                Assert(ready && File.Exists(latest + ".twmeta") == custom, "wrong metadata attached to latest main");
                var retained = Directory.GetFiles(dir, "*.retained.*");
                Assert(retained.Length == 1 && File.ReadAllText(retained[0]) == orphan &&
                    retry.Messages.Exists(m => m.Contains(Path.GetFileName(retained[0]))), "orphan metadata lost");
                Assert(!File.Exists(old + ".twmeta"), "orphan was silently reattached");
                File.Copy(retained[0], old + ".twmeta");
                Assert(SaveMetadataStore.Load(old, SaveMetadataStore.HashFile(old)).Contract != null,
                    "retained metadata cannot recover the old main");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AutosaveHistoricalDescriptor()
        {
            foreach (int algorithm in new[] { P2Contract.CustomGalaxyAlgorithm, VirtualAnchorContract.CustomGalaxyAlgorithm })
            {
                string dir = TempDir();
                try
                {
                    const int vanilla = 20200403;
                    File.WriteAllText(Path.Combine(dir, "_autosave_0.dsv"), algorithm.ToString());
                    File.WriteAllText(Path.Combine(dir, "_autosave_1.dsv"), vanilla.ToString());
                    WriteAutosavePair(dir, "_autosave_tmp", "latest custom world");
                    RotateVanillaMains(dir);
                    var inspected = new List<string>();
                    var errors = SaveMetadataStore.RotateAutosaves(dir, true, out bool ready, name =>
                    {
                        inspected.Add(name);
                        string main = Path.Combine(dir, name + ".dsv");
                        return new GameDesc { galaxyAlgo = int.Parse(File.ReadAllText(main)) };
                    });
                    Assert(ready && errors.Count == 1 && errors[0].Contains("_autosave_1.dsv.twmeta"),
                        "only the historical custom main without its sidecar should warn");
                    Assert(string.Join(",", inspected) == "_autosave_1,_autosave_2",
                        "read only existing historical mains missing their sidecar");

                    // A vanilla latest slot still succeeds if an older main header cannot be read.
                    File.WriteAllText(Path.Combine(dir, "_autosave_tmp.dsv"), "ordinary");
                    RotateVanillaMains(dir);
                    errors = SaveMetadataStore.RotateAutosaves(dir, false, out ready, name =>
                    {
                        if (name == "_autosave_2") throw new IOException("unreadable");
                        return null;
                    });
                    Assert(ready && errors.Count == 2 && errors.TrueForAll(e => e.Contains("descriptor")),
                        "unreadable historical headers warn without being classified as custom");
                }
                finally
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }

        private static void WriteAutosavePair(string dir, string name, string content)
        {
            string main = Path.Combine(dir, name + ".dsv");
            File.WriteAllText(main, content);
            File.WriteAllText(main + ".twmeta", SaveMetadataStore.Serialize(MakeSaveContract(),
                SaveMetadataStore.HashFile(main), new FileInfo(main).Length, "0.2.0"));
        }

        private static void RotateVanillaMains(string dir)
        {
            string tmp = Path.Combine(dir, "_autosave_tmp.dsv");
            string s0 = Path.Combine(dir, "_autosave_0.dsv");
            string s1 = Path.Combine(dir, "_autosave_1.dsv");
            string s2 = Path.Combine(dir, "_autosave_2.dsv");
            string s3 = Path.Combine(dir, "_autosave_3.dsv");
            if (File.Exists(s3)) File.Delete(s3);
            if (File.Exists(s2)) File.Move(s2, s3);
            if (File.Exists(s1)) File.Move(s1, s2);
            if (File.Exists(s0)) File.Move(s0, s1);
            File.Move(tmp, s0);
        }

        private static void Assert(bool condition, string what)
        {
            if (!condition) throw new Exception("assertion failed: " + what);
        }

        private static void Throws<T>(Action action)
        {
            try { action(); }
            catch (Exception e) { if (e is T) return; }
            throw new Exception("expected " + typeof(T).Name);
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("PASS " + name);
            }
            catch (Exception e)
            {
                _failed++;
                Failures.Add(name + " -> " + e.GetType().Name + ": " + e.Message + " | " + e.StackTrace);
                Console.WriteLine("FAIL " + name + " -> " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void ValidGalaxyPasses()
        {
            GalaxyValidator.Validate(MakeGalaxy(80, 80));
            GalaxyValidator.Validate(MakeGalaxy(20, 20));
            GalaxyValidator.Validate(MakeGalaxy(64, 64));
            GalaxyValidator.Validate(MakeGalaxy(80, 80, retrograde: true));
        }

        private static void CapacityBoundaryPasses()
        {
            GalaxySnapshot galaxy = MakeGalaxy(255, 255);
            StarSnapshot last = galaxy.Stars[254];
            PlanetSnapshot template = last.Planets[0];
            last.Planets = new PlanetSnapshot[99];
            last.PlanetCount = last.Planets.Length;
            for (int i = 0; i < last.Planets.Length; i++)
            {
                PlanetSnapshot planet = ClonePlanet(template);
                planet.Id = 25501 + i;
                planet.Index = i;
                planet.Number = i + 1;
                planet.OrbitIndex = i + 1;
                planet.AstroRecordId = planet.Id;
                last.Planets[i] = planet;
            }
            GalaxyValidator.Validate(galaxy);
            Equal(25599, last.Planets[98].Id, "last legal encoded planet address");
            Equal(25600, GalaxyValidator.MaximumAstroIdExclusive, "smallest CPU/GPU buffer length");
            // This is an address-boundary test, not expanded-world gameplay support.
        }

        private static void UnsafeStarCountsRejected()
        {
            foreach (int count in new[] { 256, 257 })
            {
                Reject(MakeGalaxy(count, count), "input.requestedStarCount");
                GalaxySnapshot resultOverflow = MakeGalaxy(count, count);
                resultOverflow.Input.RequestedStarCount = 255;
                Reject(resultOverflow, "starCount");
            }
        }

        private static void StarLimitsFollowCapacity()
        {
            Equal(25600, GalaxyValidator.MaximumAstroIdExclusive, "default astro bound");
            Equal(255, GalaxyValidator.MaximumSupportedStars, "default stars");
            Equal(255 * 99, GalaxyValidator.MaximumPlanets, "default planets");
            StarCapacityTests.With(2048, () =>
            {
                Equal(204900, GalaxyValidator.MaximumAstroIdExclusive, "raised astro bound");
                Equal(2048, GalaxyValidator.MaximumSupportedStars, "raised stars");
                Equal(2048 * 99, GalaxyValidator.MaximumPlanets, "raised planets");
                GalaxyValidator.Validate(MakeGalaxy(300, 300));
                Reject(MakeGalaxy(2049, 2049), "input.requestedStarCount");
                GalaxySnapshot beyond = MakeGalaxy(300, 300);
                beyond.Stars[299].AstroId = 204900;
                Reject(beyond, "stars[299].astro.id");
            });
            Reject(MakeGalaxy(300, 300), "input.requestedStarCount");
        }

        private static void UnsafeStarAstroAddressRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].AstroId = 25600;
            Reject(galaxy, "stars[0].astro.id");
        }

        private static void UnsafePlanetAstroAddressRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[0].AstroRecordId = 25600;
            Reject(galaxy, "stars[0].planets[0].astro.id");
        }

        private static void UnsafePlanetIdRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[0].Id = 25600;
            Reject(galaxy, "stars[0].planets[0].id");
        }

        private static void StarGalaxyBackReferenceRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[2].GalaxyBackReferenceValid = false;
            Reject(galaxy, "stars[2].galaxy");
        }

        private static void DetachedMoonParentReferenceRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            PlanetSnapshot moon = galaxy.Stars[0].Planets[1];
            // The detached parent advertises the right id/number and is non-null.
            // Only the adapter's exact-object identity observation distinguishes it.
            moon.ParentPlanetBackReferenceValid = false;
            Reject(galaxy, "stars[0].planets[1].orbitAroundPlanet");
        }

        private static void ActualBelowRequestedPasses()
        {
            GalaxyValidator.Validate(MakeGalaxy(80, 79));
            GalaxyValidator.Validate(MakeGalaxy(20, 3));
        }

        private static void RetrogradeRotationPasses()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            foreach (StarSnapshot star in galaxy.Stars)
            {
                foreach (PlanetSnapshot planet in star.Planets)
                {
                    planet.RotationPeriod = -1234.5;
                }
            }
            GalaxyValidator.Validate(galaxy);
        }

        private static void NullRequestedThemesPasses()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.RequestedThemeIds = null;
            GalaxyValidator.Validate(galaxy);
        }

        private static void DuplicateStarIdRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[3].Id = galaxy.Stars[2].Id;
            Reject(galaxy, "stars[3].id/index");
        }

        private static void SkippedPlanetIdRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[0].Id += 7;
            Reject(galaxy, "stars[0].planets[0].id");
        }

        private static void WrongHostRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[1].HostStarId = 9;
            Reject(galaxy, "hostStarId");
        }

        private static void HostBackReferenceRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[1].Planets[0].HostStarBackReferenceValid = false;
            Reject(galaxy, ".hostStar");
        }

        private static void GalaxyBackReferenceRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[1].Planets[0].GalaxyBackReferenceValid = false;
            Reject(galaxy, ".galaxy");
        }

        private static void MissingMoonParentRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[1].ParentPlanetId = 9999;
            Reject(galaxy, "parentPlanetId");
        }

        private static void MoonBeforeParentRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            StarSnapshot star = galaxy.Stars[0];
            PlanetSnapshot primary = star.Planets[0];
            PlanetSnapshot moon = star.Planets[1];
            // Put the moon first while keeping the encoded ids contiguous.
            moon.Index = 0;
            moon.Id = star.Id * 100 + 1;
            moon.ParentPlanetId = star.Id * 100 + 2;
            primary.Index = 1;
            primary.Id = star.Id * 100 + 2;
            star.Planets[0] = moon;
            star.Planets[1] = primary;
            galaxy.BirthPlanetId = moon.Id;
            Reject(galaxy, "parentPlanetId");
        }

        private static void NestedMoonRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            StarSnapshot star = galaxy.Stars[0];
            var nested = ClonePlanet(star.Planets[1]);
            star.Planets[1].Index = 1;
            star.Planets[1].Id = star.Id * 100 + 2;
            star.Planets[1].ParentPlanetId = star.Id * 100 + 1;
            star.Planets[1].ParentPlanetReferenceNull = false;
            nested.Index = 2;
            nested.Id = star.Id * 100 + 3;
            nested.ParentPlanetId = star.Id * 100 + 2;
            nested.ParentPlanetReferenceNull = false;
            nested.AstroRecordId = nested.Id;
            nested.AstroParentId = star.Id * 100;
            AddPlanet(star, nested);
            Reject(galaxy, "orbitAround");
        }

        private static void DuplicateMoonNumberRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            StarSnapshot star = galaxy.Stars[0];
            var secondMoon = ClonePlanet(star.Planets[1]);
            secondMoon.Index = 2;
            secondMoon.Id = star.Id * 100 + 3;
            secondMoon.ParentPlanetId = star.Id * 100 + 1;
            secondMoon.AstroRecordId = secondMoon.Id;
            AddPlanet(star, secondMoon);
            Reject(galaxy, ".number");
        }

        private static void DuplicatePrimaryNumberRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            StarSnapshot star = galaxy.Stars[0];
            var extra = ClonePlanet(star.Planets[0]);
            extra.Index = 2;
            extra.Id = star.Id * 100 + 3;
            extra.AstroRecordId = extra.Id;
            AddPlanet(star, extra);
            Reject(galaxy, ".number");
        }

        private static void InvalidBirthPlanetRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.BirthPlanetId = 9999;
            Reject(galaxy, "birthPlanetId");
        }

        private static void MisownedBirthPlanetRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.BirthPlanetId = galaxy.Stars[1].Planets[0].Id;
            Reject(galaxy, "birthPlanetId");
        }

        private static void StarWithoutPlanetsRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[4].PlanetCount = 0;
            galaxy.Stars[4].Planets = new PlanetSnapshot[0];
            Reject(galaxy, "stars[4].planets");
        }

        private static void StarArrayMismatchRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.StarCount = 20;
            galaxy.Stars = new StarSnapshot[19];
            Reject(galaxy, "stars");
        }

        private static void ActualOverRequestRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.RequestedStarCount = 10;
            Reject(galaxy, "starCount");
        }

        private static void InvalidAlgorithmRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.AlgorithmVersion = 20200100;
            Reject(galaxy, "input.algorithmVersion");
        }

        private static void MinValueSeedRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.Seed = int.MinValue;
            Reject(galaxy, "input.seed");
        }

        private static void ZeroRequestedStarsRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.RequestedStarCount = 0;
            Reject(galaxy, "input.requestedStarCount");
        }

        private static void NanPeriodRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[0].OrbitalPeriod = double.NaN;
            Reject(galaxy, "orbitalPeriod");
        }

        private static void ZeroRotationPeriodRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[0].RotationPeriod = 0;
            Reject(galaxy, "rotationPeriod");
        }

        private static void InfiniteRadiusRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[0].Radius = double.PositiveInfinity;
            Reject(galaxy, "radius");
        }

        private static void PartialGasArraysRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            PlanetSnapshot planet = galaxy.Stars[0].Planets[0];
            planet.GasItems = new[] { 1, 2 };
            planet.GasSpeeds = new[] { 1.0 };
            planet.GasHeatValues = new[] { 1.0, 2.0 };
            Reject(galaxy, ".gas");
        }

        private static void NegativeGasSpeedRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            PlanetSnapshot planet = galaxy.Stars[0].Planets[0];
            planet.GasItems = new[] { 1 };
            planet.GasSpeeds = new[] { -1.0 };
            planet.GasHeatValues = new[] { 1.0 };
            Reject(galaxy, ".gas");
        }

        private static void UnresolvableThemeRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[0].Planets[0].ThemeResolvable = false;
            Reject(galaxy, ".theme");
        }

        private static void ThemeOutsideSavedSetRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.RequestedThemeIds = new[] { 1, 2 };
            galaxy.Stars[0].Planets[0].Theme = 3;
            Reject(galaxy, ".theme");
        }

        private static void RequestedThemeOutsideLdbRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.RequestedThemeIds = new[] { 1, 99 };
            Reject(galaxy, "input.requestedThemeIds");
        }

        private static void DuplicateEffectiveThemesRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Input.EffectiveThemeIds = new[] { 1, 2, 2 };
            Reject(galaxy, "input.effectiveThemeIds");
        }

        private static void MissingAstroRecordRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[3].Planets[0].AstroPresent = false;
            Reject(galaxy, "astro");
        }

        private static void WrongAstroParentRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[3].Planets[0].AstroParentId = 42;
            Reject(galaxy, "astro.parentId");
        }

        private static void MissingGraphNodeRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            galaxy.Stars[5].GraphNodePresent = false;
            Reject(galaxy, "graphNode");
        }

        private static void PlanetIdBlockRejected()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            StarSnapshot star = galaxy.Stars[4];
            PlanetSnapshot planet = star.Planets[0];
            planet.Id = 601; // wrong: id must encode this star's hundred block
            planet.AstroRecordId = planet.Id;
            Reject(galaxy, "stars[4].planets[0].id");
        }

        private static void SerializationDeterministic()
        {
            GalaxySnapshot galaxy = MakeGalaxy(20, 20);
            string first = SnapshotJson.WriteSnapshot(galaxy);
            string second = SnapshotJson.WriteSnapshot(MakeGalaxy(20, 20));
            Equal(first, second, "snapshot JSON must be deterministic");
            Equal(SnapshotJson.Hash(first), SnapshotJson.Hash(second), "snapshot hash must be deterministic");
        }

        private static void SerializationCultureIndependent()
        {
            CultureInfo original = Thread.CurrentThread.CurrentCulture;
            try
            {
                GalaxySnapshot galaxy = MakeGalaxy(20, 20);
                galaxy.Stars[0].Planets[0].Radius = 200.125;
                Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");
                string en = SnapshotJson.WriteSnapshot(galaxy);
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                string de = SnapshotJson.WriteSnapshot(galaxy);
                Equal(en, de, "snapshot JSON must not depend on the system culture");
                True(en.Contains("200.125"), "round-trip double representation expected");
                True(!en.Contains("200,125"), "locale comma decimal separator must not appear");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = original;
            }
        }

        private static void SerializationEscapes()
        {
            var galaxy = MakeGalaxy(20, 20);
            galaxy.Input.CreationVersion = "0.10.35.29151 \"quoted\"\nline\tend\\slash";
            string json = SnapshotJson.WriteSnapshot(galaxy);
            True(json.Contains("\\\""), "quotes must be escaped");
            True(json.Contains("\\n"), "newlines must be escaped");
            True(json.Contains("\\t"), "tabs must be escaped");
            True(json.Contains("\\\\"), "backslashes must be escaped");
        }

        private static void HashChangesWithSeed()
        {
            GalaxySnapshot a = MakeGalaxy(20, 20);
            GalaxySnapshot b = MakeGalaxy(20, 20);
            a.Input.Seed = 1;
            b.Input.Seed = 2;
            True(SnapshotJson.Hash(SnapshotJson.WriteSnapshot(a)) != SnapshotJson.Hash(SnapshotJson.WriteSnapshot(b)),
                "different seeds must change the canonical hash");
        }

        private static void HashChangesWithRadius()
        {
            GalaxySnapshot a = MakeGalaxy(20, 20);
            GalaxySnapshot b = MakeGalaxy(20, 20);
            b.Stars[0].Planets[0].Radius += 0.5;
            True(SnapshotJson.Hash(SnapshotJson.WriteSnapshot(a)) != SnapshotJson.Hash(SnapshotJson.WriteSnapshot(b)),
                "different radii must change the canonical hash");
        }

        private static void WriterRejectsNonFinite()
        {
            var finite = new DeterministicJsonWriter();
            finite.BeginObject();
            finite.Property("finite", 0.0);
            finite.EndObject();
            using (JsonDocument document = JsonDocument.Parse(finite.ToJson()))
            {
                Equal(0.0, document.RootElement.GetProperty("finite").GetDouble(),
                    "finite positive-control JSON must be valid and must not throw");
            }
            foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                Throws<InvalidOperationException>(delegate
                {
                    var writer = new DeterministicJsonWriter();
                    writer.BeginObject();
                    writer.Property("invalid", invalid);
                    writer.EndObject();
                    writer.ToJson();
                }, "non-finite numbers must not serialize; every container is otherwise closed");
            }
        }

        private static void DiagnosticNonFiniteInputPreserved()
        {
            GenerationInput input = MakeGalaxy(20, 20).Input;
            input.ResourceMultiplier = double.NaN;
            input.Combat.PowerThreatFactor = double.PositiveInfinity;
            input.Combat.BattleThreatFactor = double.NegativeInfinity;
            string json = SnapshotJson.WriteDiagnosticInputFragment(input);
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                Equal("NaN", root.GetProperty("resourceMultiplier").GetString(), "NaN represented explicitly");
                Equal("Infinity", root.GetProperty("combat").GetProperty("powerThreatFactor").GetString(), "positive infinity represented explicitly");
                Equal("-Infinity", root.GetProperty("combat").GetProperty("battleThreatFactor").GetString(), "negative infinity represented explicitly");
                Equal(input.Seed, root.GetProperty("seed").GetInt32(), "other input fields survive diagnostic serialization");
                Equal(input.RequestedThemeIds.Length, root.GetProperty("requestedThemeIds").GetArrayLength(), "saved themes survive");
                Equal(input.CreationVersion, root.GetProperty("creationVersion").GetString(), "creation version survives");
            }
        }

        private static void FiniteDiagnosticInputMatchesCanonical()
        {
            GenerationInput input = MakeGalaxy(20, 20).Input;
            Equal(SnapshotJson.WriteInputFragment(input), SnapshotJson.WriteDiagnosticInputFragment(input),
                "diagnostic opt-in must not alter finite input encoding");
        }

        private static void NonFiniteFailurePayloadPreservesCause()
        {
            double[] values = { double.NaN, double.PositiveInfinity, double.NegativeInfinity };
            string[] names = { "NaN", "Infinity", "-Infinity" };
            for (int i = 0; i < values.Length; i++)
            {
                var attempt = new GenerationAttempt
                {
                    Context = "NewGame",
                    Input = MakeGalaxy(20, 20).Input,
                    FailureStage = "Input",
                    FailurePath = "input.resourceMultiplier",
                    FailureReason = "resource multiplier must be finite.",
                    DurationMs = double.NaN
                };
                attempt.Input.ResourceMultiplier = values[i];
                var identity = new BuildIdentity
                {
                    AssemblySha256 = "test-build-sha",
                    AssemblyMvid = "test-build-mvid",
                    GameVersion = "0.10.35.29151",
                    GameBuild = 29151,
                    UnityVersion = "2022.3.62f3c1",
                    BepInExVersion = "5.4.23.2",
                    StaticVerified = true,
                    GameVersionVerified = true
                };
                var original = new TitanWorldsGenerationException(attempt.FailureStage,
                    attempt.FailurePath, attempt.FailureReason);
                string warning;
                string json = GenerationDiagnostics.BuildFailureJson(attempt, "0.1.1", identity, original, out warning);
                Equal<string>(null, warning, "non-finite projection is intentional, not a lost-payload warning");
                using (JsonDocument document = JsonDocument.Parse(json))
                {
                    JsonElement payload = document.RootElement;
                    Equal(attempt.AttemptId, payload.GetProperty("attemptId").GetInt64(), "attempt identity survives");
                    Equal("NewGame", payload.GetProperty("context").GetString(), "call context survives");
                    Equal("Input", payload.GetProperty("stage").GetString(), "original stage survives");
                    Equal("input.resourceMultiplier", payload.GetProperty("dataPath").GetString(), "original path survives");
                    Equal(attempt.FailureReason, payload.GetProperty("reason").GetString(), "original reason survives");
                    Equal(original.Message, payload.GetProperty("errorMessage").GetString(), "original exception survives");
                    Equal("test-build-sha", payload.GetProperty("identity").GetProperty("assemblySha256").GetString(), "target fingerprint survives");
                    Equal(attempt.Input.Seed, payload.GetProperty("input").GetProperty("seed").GetInt32(), "seed survives");
                    Equal(names[i], payload.GetProperty("input").GetProperty("resourceMultiplier").GetString(), "invalid input remains explicit");
                    Equal("NaN", payload.GetProperty("durationMs").GetString(), "invalid auxiliary duration cannot erase original cause");
                }
            }
        }

        private static void CombatFailurePayloadPreservesCause()
        {
            var attempt = new GenerationAttempt { Context = "Preview", Input = MakeGalaxy(20, 20).Input };
            attempt.Input.Combat.PowerThreatFactor = double.PositiveInfinity;
            var original = new TitanWorldsGenerationException("Input", "input.combat.powerThreatFactor", "combat setting must be finite.");
            string warning;
            string json = GenerationDiagnostics.BuildFailureJson(attempt, "0.1.1", null, original, out warning);
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement payload = document.RootElement;
                Equal("Input", payload.GetProperty("stage").GetString(), "stage can be recovered from the exception");
                Equal(original.DataPath, payload.GetProperty("dataPath").GetString(), "nested original path survives");
                Equal(original.Reason, payload.GetProperty("reason").GetString(), "nested original reason survives");
                Equal("Infinity", payload.GetProperty("input").GetProperty("combat").GetProperty("powerThreatFactor").GetString(),
                    "nested non-finite input remains explicit");
                Equal("Preview", payload.GetProperty("context").GetString(), "preview context survives");
            }
        }

        private static void MissingInputFailurePreservesCause()
        {
            var original = new TitanWorldsGenerationException("Capture", "gameDesc", "descriptor is missing.");
            string warning;
            string json = GenerationDiagnostics.BuildFailureJson(new GenerationAttempt { Context = "Load" },
                "0.1.1", null, original, out warning);
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement payload = document.RootElement;
                Equal("Capture", payload.GetProperty("stage").GetString(), "missing input must not erase original stage");
                Equal("gameDesc", payload.GetProperty("dataPath").GetString(), "missing input must not erase original path");
                Equal(original.Reason, payload.GetProperty("reason").GetString(), "missing input must not erase original reason");
                Equal(JsonValueKind.Null, payload.GetProperty("input").ValueKind, "missing input is explicit null");
            }
        }

        private static void StrictSerializationRejectsNonFinite()
        {
            foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                GalaxySnapshot galaxy = MakeGalaxy(20, 20);
                galaxy.Input.Combat.GrowthSpeedFactor = invalid;
                Throws<InvalidOperationException>(delegate { SnapshotJson.WriteInputFragment(galaxy.Input); },
                    "canonical input must stay finite-only");
                Throws<InvalidOperationException>(delegate { SnapshotJson.WriteSnapshot(galaxy); },
                    "canonical snapshot must stay finite-only even though diagnostics allow strings");
            }
        }

        private static void HashFormatIsSha256()
        {
            string hash = SnapshotJson.Hash(SnapshotJson.WriteSnapshot(MakeGalaxy(20, 20)));
            Equal(64, hash.Length, "SHA-256 hex length");
            foreach (char c in hash)
            {
                True((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'), "lowercase hexadecimal hash");
            }
        }

        private static GalaxySnapshot MakeGalaxy(int requestedStars, int actualStars, bool retrograde = false)
        {
            var galaxy = new GalaxySnapshot
            {
                SchemaVersion = 1,
                Input = new GenerationInput
                {
                    AlgorithmVersion = UniverseGenAlgo,
                    Seed = 12345678,
                    RequestedStarCount = requestedStars,
                    ResourceMultiplier = 1.0,
                    RequestedThemeIds = new[] { 1, 2, 3 },
                    EffectiveThemeIds = new[] { 1, 2, 3 },
                    CreationVersion = "0.10.35.29151",
                    StarNameLcid = 2052,
                    PlayerProto = 1,
                    IsPeaceMode = true,
                    IsSandboxMode = true,
                    Combat = new CombatSnapshot()
                },
                StarCount = actualStars,
                Stars = new StarSnapshot[actualStars]
            };
            for (int i = 0; i < actualStars; i++)
            {
                galaxy.Stars[i] = MakeStar(i + 1, i, i == 0 ? 2 : 1, retrograde);
            }
            galaxy.BirthStarId = 1;
            galaxy.BirthPlanetId = galaxy.Stars[0].Planets[0].Id;
            return galaxy;
        }

        private const int UniverseGenAlgo = 20200403;

        private static StarSnapshot MakeStar(int id, int index, int planets, bool retrograde)
        {
            var star = new StarSnapshot
            {
                Id = id,
                Index = index,
                Seed = 1000 + index,
                GalaxyBackReferenceValid = true,
                Type = "MainSeqStar",
                SpectralType = "G",
                X = index * 10.0,
                Y = index * 20.0,
                Z = index * 30.0,
                Mass = 1.0,
                Lifetime = 50.0,
                Age = 5.0,
                Temperature = 8500.0,
                Luminosity = 1.0,
                Radius = 1.0,
                HabitableRadius = 1.0,
                LightBalanceRadius = 1.0,
                DysonRadius = 10.0,
                OrbitScaler = 1.0,
                ResourceCoefficient = 1.0,
                SafetyFactor = 1.0,
                InitialHiveCount = 0,
                MaxHiveCount = 0,
                PlanetCount = planets,
                AstroId = id * 100,
                AstroPresent = true,
                AstroRecordId = id * 100,
                AstroType = "Star",
                AstroParentId = 0,
                AstroRadius = 1200.0,
                GraphNodePresent = true,
                GraphNodeIndex = index,
                GraphNodeX = index * 10.0,
                GraphNodeY = index * 20.0,
                GraphNodeZ = index * 30.0,
                Planets = new PlanetSnapshot[planets]
            };
            for (int j = 0; j < planets; j++)
            {
                bool moon = j == 1;
                star.Planets[j] = new PlanetSnapshot
                {
                    Id = id * 100 + j + 1,
                    Index = j,
                    Seed = 2000 + index * 10 + j,
                    InfoSeed = 3000 + index * 10 + j,
                    HostStarId = id,
                    ParentPlanetId = moon ? id * 100 + 1 : 0,
                    Number = moon ? 2 : 1,
                    OrbitAround = moon ? 1 : 0,
                    OrbitIndex = j + 1,
                    Type = moon ? "Ice" : "Ocean",
                    Singularity = "None",
                    Theme = moon ? 2 : 1,
                    ThemeResolvable = true,
                    AlgorithmId = 1,
                    Style = 1,
                    Precision = 64,
                    Segment = 2,
                    Radius = moon ? 80.0 : 200.0,
                    Scale = 1.0,
                    RealRadius = moon ? 80.0 : 200.0,
                    SunDistance = 2.0,
                    OrbitRadius = 1.0 + j,
                    OrbitInclination = 0.0,
                    OrbitLongitude = 0.0,
                    OrbitalPeriod = 3600.0,
                    OrbitPhase = 0.0,
                    Obliquity = 0.0,
                    RotationPeriod = retrograde ? -480.0 : 480.0,
                    RotationPhase = 0.0,
                    ModX = 0.0,
                    ModY = 0.0,
                    WindStrength = 0.0,
                    Luminosity = 1.0,
                    WaterHeight = 0.0,
                    GasTotalHeat = 0.0,
                    WaterItemId = 0,
                    HostStarBackReferenceValid = true,
                    GalaxyBackReferenceValid = true,
                    ParentPlanetReferenceNull = !moon,
                    ParentPlanetBackReferenceValid = true,
                    AstroPresent = true,
                    AstroRecordId = id * 100 + j + 1,
                    AstroType = "Planet",
                    AstroParentId = id * 100,
                    AstroRadius = moon ? 80.0 : 200.0
                };
            }
            return star;
        }

        private static PlanetSnapshot ClonePlanet(PlanetSnapshot source)
        {
            return new PlanetSnapshot
            {
                Id = source.Id,
                Index = source.Index,
                Seed = source.Seed,
                InfoSeed = source.InfoSeed,
                HostStarId = source.HostStarId,
                ParentPlanetId = source.ParentPlanetId,
                Number = source.Number,
                OrbitAround = source.OrbitAround,
                OrbitIndex = source.OrbitIndex,
                Type = source.Type,
                Singularity = source.Singularity,
                Theme = source.Theme,
                ThemeResolvable = source.ThemeResolvable,
                AlgorithmId = source.AlgorithmId,
                Style = source.Style,
                Precision = source.Precision,
                Segment = source.Segment,
                Radius = source.Radius,
                Scale = source.Scale,
                RealRadius = source.RealRadius,
                SunDistance = source.SunDistance,
                OrbitRadius = source.OrbitRadius,
                OrbitInclination = source.OrbitInclination,
                OrbitLongitude = source.OrbitLongitude,
                OrbitalPeriod = source.OrbitalPeriod,
                OrbitPhase = source.OrbitPhase,
                Obliquity = source.Obliquity,
                RotationPeriod = source.RotationPeriod,
                RotationPhase = source.RotationPhase,
                ModX = source.ModX,
                ModY = source.ModY,
                WindStrength = source.WindStrength,
                Luminosity = source.Luminosity,
                WaterHeight = source.WaterHeight,
                GasTotalHeat = source.GasTotalHeat,
                WaterItemId = source.WaterItemId,
                HostStarBackReferenceValid = source.HostStarBackReferenceValid,
                GalaxyBackReferenceValid = source.GalaxyBackReferenceValid,
                ParentPlanetReferenceNull = source.ParentPlanetReferenceNull,
                ParentPlanetBackReferenceValid = source.ParentPlanetBackReferenceValid,
                AstroPresent = source.AstroPresent,
                AstroRecordId = source.AstroRecordId,
                AstroType = source.AstroType,
                AstroParentId = source.AstroParentId,
                AstroRadius = source.AstroRadius
            };
        }

        private static void AddPlanet(StarSnapshot star, PlanetSnapshot planet)
        {
            var list = new List<PlanetSnapshot>(star.Planets) { planet };
            star.Planets = list.ToArray();
            star.PlanetCount = star.Planets.Length;
        }

        private static void Reject(GalaxySnapshot galaxy, string expectedPathFragment)
        {
            try
            {
                GalaxyValidator.Validate(galaxy);
            }
            catch (TitanWorldsGenerationException e)
            {
                True(e.Message.Contains(expectedPathFragment),
                    "expected path fragment '" + expectedPathFragment + "' in: " + e.Message);
                return;
            }
            throw new InvalidOperationException("validator accepted an invalid galaxy (expected " +
                expectedPathFragment + ")");
        }

        private static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new InvalidOperationException(message + " (expected " + expected + ", got " + actual + ")");
            }
        }

        private static void True(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void Throws<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }
    }
}






