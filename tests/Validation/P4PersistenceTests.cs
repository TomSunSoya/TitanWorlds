using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class P4PersistenceTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("profiles retain Simple, Expert and single-star schemas and round-trip central Master v6", ProfileVersions);
            run("profiles reject malformed central designs and explicitly retire wide templates", ProfileRejectsInvalidDesigns);
            run("P4 contract uses per-host layouts and fingerprints the hierarchy", ContractHierarchy);
            run("P4 sidecar preserves existing single-star and P2 contract formats", SidecarRoundTrip);
            run("P4 moving sidecars restore 2–4 stars at the saved tick", MovingSidecarRoundTrip);
            run("P4 sidecar refuses unsupported hierarchy, versions, and tampering", SidecarRefusesInvalidContract);
            run("P2 and P4 sidecar header errors name the field and allow the next paired load", SidecarRefusesMalformedHeaderAndRecovers);
            run("P4 moving sidecar requires peace mode and an unmodified contract", MovingSidecarRequiresPeace);
            run("expanded save verification rejects mid-game descriptor mutations and allows sandbox mode",
                P5DysonUiTests.WithReferences(SaveDescriptorVerification));
        }

        private static void ProfileVersions()
        {
            foreach (GenerationMode mode in new[] { GenerationMode.Simple, GenerationMode.Expert })
            {
                var settings = Settings();
                settings.Mode = mode;
                string json = UserProfileJson.Serialize(settings);
                JsonValue document = JsonValue.Parse(json);
                Assert(document.Get("schemaVersion").AsInt() == 1 && !document.Has("master"),
                    "Simple/Expert retains the v1 profile shape");
                Assert(UserProfileJson.Serialize(UserProfileJson.Parse(json)) == json, "stable v1 profile encoding");
            }

            string single = UserProfileJson.Serialize(Settings(1));
            Assert(JsonValue.Parse(single).Get("schemaVersion").AsInt() == 2 &&
                UserProfileJson.Serialize(UserProfileJson.Parse(single)) == single,
                "single-star Master keeps its v2 profile shape");

            for (int stars = 2; stars <= MasterDesign.MaxStars; stars++)
            {
                var settings = CentralSettings(stars);
                string json = UserProfileJson.Serialize(settings);
                NewGameSettings loaded = UserProfileJson.Parse(json);
                Assert(JsonValue.Parse(json).Get("schemaVersion").AsInt() == UserProfileJson.CentralMasterSchemaVersion &&
                    loaded.Mode == GenerationMode.Master && loaded.Master.IsCentral, "central Master uses its own profile schema");
                Assert(loaded.Master.Stars.Length == stars && loaded.Master.Orbits.Length == stars - 1 &&
                    loaded.Master.Orbits[0].PeriodMultiplier == 2, "round trip retained hierarchy and period multiplier");
                Assert(UserProfileJson.Serialize(loaded) == json, "round trip retained seed, layouts and orbital inputs");
            }
        }

        private static void ProfileRejectsInvalidDesigns()
        {
            string document = UserProfileJson.Serialize(CentralSettings(4));
            Throws<UserProfileFormatException>(() => UserProfileJson.Parse(document.Replace("\"master\": {", "\"broken\": {")));
            Throws<UserProfileFormatException>(() => UserProfileJson.Parse(document.Replace("\"schemaVersion\": 6", "\"schemaVersion\": 3")));
            Throws<UserProfileFormatException>(() => UserProfileJson.Parse(document.Replace("\"mode\": \"master\"", "\"mode\": \"simple\"")));
            Throws<UserProfileFormatException>(() => UserProfileJson.Parse(document.Replace("\"spectrum\": \"M\"", "\"spectrum\": \"1\"")));
            Throws<UserProfileFormatException>(() => UserProfileJson.Parse(document.Replace("\"periodMultiplier\": 2,",
                "\"periodMultiplier\": 2, \"unsupported\": true,")));
            Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(document.Replace("\"leftId\": 5", "\"leftId\": 7")));
            Throws<TitanWorldsGenerationException>(() => UserProfileJson.Parse(document.Replace("\"periodMultiplier\": 2", "\"periodMultiplier\": 0")));

            foreach (int version in new[] { UserProfileJson.MasterSchemaVersion, UserProfileJson.MultiplierMasterSchemaVersion })
            {
                bool multipliers = version == UserProfileJson.MultiplierMasterSchemaVersion;
                var legacy = JsonValue.Object(null).Add("schema", JsonValue.String(UserProfileJson.Schema))
                    .Add("schemaVersion", JsonValue.Number(version)).Add("mode", JsonValue.String("master"))
                    .Add("expanded", JsonValue.Bool(true)).Add("seed", JsonValue.Number(12345678))
                    .Add("starCount", JsonValue.Number(20))
                    .Add("layout", (multipliers ? P2Profile.CreateNewGeneration() : P2Profile.CreateDefault()).ToJson())
                    .Add("master", MasterDesignJson.ToJson(multipliers ? MasterDesign.CreateNewTemplate(4) : MasterDesign.CreateTemplate(4)));
                ExpectRetiredWideProfile(() => UserProfileJson.Parse(legacy.ToJson()));
            }
            ExpectRetiredWideProfile(() => UserProfileJson.Serialize(Settings(4)));
            ExpectRetiredWideProfile(() => UserProfileJson.Parse(document.Replace("\"schemaVersion\": 6", "\"schemaVersion\": 5")));
        }

        private static NewGameSettings CentralSettings(int count)
        {
            NewGameSettings settings = NewGameSettings.CreateNewGeneration(astrophysicalRules: null);
            settings.Mode = GenerationMode.Master;
            settings.Master = MasterDesign.CreateCentralTemplate(count);
            settings.Master.Stars[1].Spectrum = MasterSpectrum.M;
            settings.Master.Orbits[0].PeriodMultiplier = 2;
            return settings;
        }

        private static void ExpectRetiredWideProfile(Action read)
        {
            try { read(); }
            catch (UserProfileFormatException error) when (error.Error == UserProfileFormatError.WideMasterRetired) { return; }
            throw new InvalidOperationException("A wide new-game profile must report retirement.");
        }

        private static void ContractHierarchy()
        {
            P2Contract contract = Contract(Settings(4));
            Assert(contract.Stars[0].Bodies.Length == 10 && contract.Stars[1].Bodies.Length == 12 &&
                contract.Stars[4].Bodies.Length == 14 && contract.TotalBodies == 274, "host-specific body counts and fallback default");
            string canonical = P2ContractJson.ToCanonicalJson(contract);
            Assert(JsonValue.Parse(canonical).Get("schema").AsString() == P2Contract.MasterSchemaName, "P4 nested schema is explicit");
            P2Contract restored = P2ContractJson.FromJson(JsonValue.Parse(canonical));
            restored.ValidateStructure();
            Assert(P2ContractJson.ToCanonicalJson(restored) == canonical, "canonical hierarchy round trip");
            const long savedTick = 12506791;
            double savedTime = savedTick / 60.0;
            MasterVector[] originalPoses = contract.Master.Evaluate(contract.Input.Seed, savedTime);
            MasterVector[] restoredPoses = restored.Master.Evaluate(restored.Input.Seed, savedTime);
            for (int i = 0; i < originalPoses.Length; i++)
                Assert((originalPoses[i] - restoredPoses[i]).Length == 0, "restored seed and tick reproduce the same poses");
            restored.Master.Orbits[0].PhaseDegrees += 1;
            Assert(P2ContractJson.ComputeInputFingerprint(restored) != contract.InputFingerprint,
                "input fingerprint covers orbit phase");
            Assert(P2ContractJson.ComputeContractSha256(restored) != contract.ContractSha256,
                "contract fingerprint covers orbit phase");
            BodyContract gas = restored.Stars[0].Bodies.First(b => b.Gas);
            gas.GasScale++;
            Throws<TitanWorldsGenerationException>(restored.ValidateStructure);
            gas.GasScale--;
            BodyContract moon = restored.Stars[0].Bodies.First(b => b.IsMoon);
            moon.MoonSlot = restored.LayoutFor(0).MaxMoonsPerParent + 1;
            moon.OrbitIndex = moon.MoonSlot;
            Throws<TitanWorldsGenerationException>(restored.ValidateStructure);
            restored.Stars[0] = ContractFactory.CreateStar(0, 1000, contract.Profile);
            Throws<TitanWorldsGenerationException>(restored.ValidateStructure);
        }

        private static void SidecarRoundTrip()
        {
            WithSave((path, hash, length) =>
            {
                foreach (NewGameSettings settings in new[] { Settings(), Settings(1) })
                {
                    P2Contract contract = Contract(settings);
                    SaveMetadataStore.WriteAtomic(SaveMetadataStore.SidecarPath(path),
                        SaveMetadataStore.Serialize(contract, hash, length, "0.4.0"));
                    SidecarLoadResult result = SaveMetadataStore.Load(path, hash);
                    Assert(result.Error == null && result.Contract.ContractSha256 == contract.ContractSha256, "sidecar restores contract");
                    Assert(P2ContractJson.ToCanonicalJson(result.Contract) == P2ContractJson.ToCanonicalJson(contract),
                        "sidecar preserves full contract");
                    JsonValue document = P2ContractJson.FromRoundTrip(result.Contract);
                    if (settings.Mode != GenerationMode.Master)
                    {
                        Assert(document.Get("schema").AsString() == P2Contract.SchemaName && !document.Has("master"),
                            "P2 sidecar retains protocol and omits Master layout");
                        Assert(contract.InputFingerprint == PreviousInputFingerprint && contract.ContractSha256 == PreviousContractHash,
                            "representative P2 gen-3 canonical hashes remain compatible with previous build");
                    }
                    else
                    {
                        Assert(document.Get("schemaVersion").AsInt() == 1 && !document.Has("motionVersion"),
                            "existing single-star Master contract remains v1");
                        Assert(contract.InputFingerprint == PreviousSingleInputFingerprint &&
                            contract.ContractSha256 == PreviousSingleContractHash,
                            "representative Master v1 hashes remain compatible with the preview build");
                    }
                }
            });
        }

        private static void MovingSidecarRoundTrip()
        {
            WithSave((path, hash, length) =>
            {
                for (int stars = 2; stars <= MasterDesign.MaxStars; stars++)
                {
                    P2Contract contract = Contract(Settings(stars));
                    SaveTransaction transaction = SaveTransaction.Begin(path, true);
                    Assert(transaction.Prepared && transaction.Commit(contract, "0.4.1", out _),
                        "existing transaction commits moving sidecar");
                    string mainMetadata = File.ReadAllText(SaveMetadataStore.SidecarPath(path));
                    SidecarLoadResult result = SaveMetadataStore.Load(path, hash);
                    Assert(result.Error == null && result.Contract.Master.Stars.Length == stars,
                        "moving Master sidecar round-trips all supported group sizes");
                    Assert(result.Contract.ContractSha256 == contract.ContractSha256 && SaveMetadataStore.HashFile(path) == hash,
                        "sidecar retrieval preserves contract and main-save hash");
                    JsonValue payload = JsonValue.Parse(mainMetadata).Get("contract");
                    Assert(payload.Get("schemaVersion").AsInt() == 2 && payload.Get("motionVersion").AsString().Length > 0,
                        "moving Master saves declare the motion contract version");
                    const long savedTick = 12506791;
                    double savedTime = savedTick * (1.0 / 60.0);
                    MasterVector[] expected = contract.Master.Evaluate(contract.Input.Seed, savedTime);
                    MasterVector[] restored = result.Contract.Master.Evaluate(result.Contract.Input.Seed, savedTime);
                    for (int i = 0; i < stars; i++)
                        Assert((restored[i] - expected[i]).Length == 0, "reloaded settings reproduce identical saved-time poses");
                }
            });
        }

        private static void SidecarRefusesInvalidContract()
        {
            WithSave((path, hash, length) =>
            {
                P2Contract contract = Contract(Settings(1));
                string sidecar = SaveMetadataStore.SidecarPath(path);
                string json = SaveMetadataStore.Serialize(contract, hash, length, "0.4.0");
                Assert(SaveMetadataStore.Load(path, hash).Error != null, "missing metadata is refused");
                File.WriteAllText(sidecar, json);
                Assert(SaveMetadataStore.Load(path, "different main save").Error != null, "mismatched main save is refused");

                File.WriteAllText(sidecar, json.Replace("\"massWeight\": 1", "\"massWeight\": 1.25"));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("fingerprint"), "changed hierarchy fails integrity verification");

                File.WriteAllText(sidecar, json.Replace("\"schema\": \"titanworlds-p4-contract\",",
                    "\"schema\": \"titanworlds-p4-contract\", \"wrongField\": 0,"));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("unknown field"), "unknown nested payload is refused");

                File.WriteAllText(sidecar, json.Replace("\"schema\": \"titanworlds-p4-contract\",\n    \"schemaVersion\": 1",
                    "\"schema\": \"titanworlds-p4-contract\",\n    \"schemaVersion\": 99"));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("unsupported contract schema version"),
                    "unsupported P4 contract version is refused");

                P2Contract multi = Contract(Settings(2));
                string movingJson = SaveMetadataStore.Serialize(multi, hash, length, "0.4.1");
                File.WriteAllText(sidecar, movingJson.Replace("\"schemaVersion\": 2,", "\"schemaVersion\": 1,"));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("moving Master contract schema"),
                    "v1 preview hierarchy cannot load as a moving world");

                string motion = JsonValue.Parse(movingJson).Get("contract").Get("motionVersion").AsString();
                File.WriteAllText(sidecar, movingJson.Replace(motion, "unsupported-motion"));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("motion version"), "unknown motion revision is refused");
                File.WriteAllText(sidecar, movingJson.Replace("\"motionVersion\"", "\"wrongField\""));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("unknown field"), "misnamed motion revision is refused");
                File.WriteAllText(sidecar, movingJson.Replace("\"motionVersion\": \"" + motion + "\",", ""));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("motion version"), "missing motion revision is refused");

                File.WriteAllText(sidecar, movingJson.Replace("\"phaseDegrees\": 0", "\"phaseDegrees\": 1"));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("fingerprint"), "changed moving orbit is refused");

                int outerFingerprint = movingJson.IndexOf("\"inputFingerprint\"", StringComparison.Ordinal);
                int valueStart = movingJson.IndexOf(multi.InputFingerprint, outerFingerprint, StringComparison.Ordinal);
                File.WriteAllText(sidecar, movingJson.Remove(valueStart, multi.InputFingerprint.Length).Insert(valueStart, "wrong"));
                Assert(SaveMetadataStore.Load(path, hash).Error.Contains("fingerprint"), "changed outer fingerprint is refused");
            });
        }

        private static void SidecarRefusesMalformedHeaderAndRecovers()
        {
            WithSave((path, hash, length) =>
            {
                foreach (int stars in new[] { 0, 1 })
                {
                    P2Contract contract = Contract(Settings(stars));
                    string goodSidecar = SaveMetadataStore.SidecarPath(path);
                    string goodJson = SaveMetadataStore.Serialize(contract, hash, length, "0.4.0");
                    File.WriteAllText(goodSidecar, goodJson);
                    string badPath = path + ".bad";
                    File.Copy(path, badPath, overwrite: true);
                    string badSidecar = SaveMetadataStore.SidecarPath(badPath);
                    JsonValue outer = JsonValue.Parse(goodJson);

                    Refuse("{}", "required field 'schema' is missing");
                    Refuse("[]", "a JSON object is required");
                    foreach (var field in new[]
                    {
                        (Name: "schema", WrongType: JsonValue.Number(1)),
                        (Name: "schemaVersion", WrongType: JsonValue.String("1")),
                        (Name: "mainSaveSha256", WrongType: JsonValue.Bool(false))
                    })
                    {
                        Refuse(JsonValue.Object(outer.Members.Where(member => member.Key != field.Name).ToList()).ToJson(),
                            "required field '" + field.Name + "' is missing");
                        Refuse(Replace(field.Name, field.WrongType), "field '" + field.Name + "' has the wrong format");
                    }
                    Refuse(Replace("schemaVersion", JsonValue.Number(1.5)), "JSON integer expected");
                    Refuse(Replace("schemaVersion", JsonValue.Number(3)), "unsupported save metadata schema version 3");
                    File.WriteAllText(badSidecar, SaveMetadataStore.SerializeScaledFactory(contract, hash, length, "0.11.1"));
                    SidecarLoadResult updated = SaveMetadataStore.Load(badPath, hash);
                    Assert(updated.Error == null && !updated.LegacyBuildPlane, "scaled factory coordinates would migrate twice");
                    Assert(SaveMetadataStore.Load(path, hash).LegacyBuildPlane, "original factory coordinates would skip migration");
                    Refuse(Replace("mainSaveSha256", JsonValue.String(new string('0', 64))), "SHA-256 mismatch");
                    Refuse(Replace("mainSaveBytes", JsonValue.Number(length + 1)), "length mismatch");

                    SidecarLoadResult recovered = SaveMetadataStore.Load(path, hash);
                    Assert(recovered.Error == null && recovered.Contract?.ContractSha256 == contract.ContractSha256,
                        "a valid paired sidecar loads after malformed metadata was rejected");
                    Assert(File.ReadAllText(goodSidecar) == goodJson && SaveMetadataStore.HashFile(path) == hash,
                        "the good pair remains unchanged");

                    string Replace(string name, JsonValue value)
                    {
                        var replacement = JsonValue.Object(null);
                        foreach (var member in outer.Members)
                            replacement.Add(member.Key, member.Key == name ? value : member.Value);
                        return replacement.ToJson();
                    }

                    void Refuse(string json, string detail)
                    {
                        File.WriteAllText(badSidecar, json);
                        SidecarLoadResult rejected = SaveMetadataStore.Load(badPath, hash);
                        Assert(rejected.Contract == null && rejected.Error?.Contains(detail) == true,
                            "metadata is refused with " + detail + " (got " + rejected.Error + ")");
                    }
                }
            });
        }

        private static void MovingSidecarRequiresPeace()
        {
            WithSave((path, hash, length) =>
            {
                P2Contract contract = Contract(Settings(2));
                string sidecar = SaveMetadataStore.SidecarPath(path);
                JsonValue outer = SaveMetadataStore.ToJson(contract, hash, length, "0.4.1");
                contract.Master.Orbits[0].PhaseDegrees += 1;
                Throws<TitanWorldsGenerationException>(() => SaveMetadataStore.Serialize(contract, hash, length, "0.4.1"));

                contract.Input.IsPeaceMode = false;
                contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
                contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);
                Throws<TitanWorldsGenerationException>(() => SaveMetadataStore.Serialize(contract, hash, length, "0.4.1"));

                for (int i = 0; i < outer.Members.Count; i++)
                {
                    var member = outer.Members[i];
                    JsonValue replacement = member.Key switch
                    {
                        "contract" => P2ContractJson.FromRoundTrip(contract),
                        "contractSha256" => JsonValue.String(contract.ContractSha256),
                        "inputFingerprint" => JsonValue.String(contract.InputFingerprint),
                        _ => member.Value
                    };
                    outer.Members[i] = new System.Collections.Generic.KeyValuePair<string, JsonValue>(member.Key, replacement);
                }
                File.WriteAllText(sidecar, outer.ToJson(true));
                SidecarLoadResult load = SaveMetadataStore.Load(path, hash);
                Assert(load.Contract == null && load.Error != null, "read refuses a hash-valid combat contract");
            });
        }

        // Captured from 1525a36 before the P4 codec changed.
        private const string PreviousInputFingerprint = "edfd55cf1fde8129b45ce6d08bbc00a9a55ec26354c08bc244fcfff151357411";
        private const string PreviousContractHash = "662409c5bbd50cab58fb8e6426c711119fed94d5660238fd5c1e0a049d71707e";
        // Captured from the 0.4.0 artifact built at fe014ae.
        private const string PreviousSingleInputFingerprint = "7e478d82d583cf53999b2713c118e0e1d23c87626264f11ae3cc83004b68be47";
        private const string PreviousSingleContractHash = "e5f5a7dc2f57459c20936c62a335b5e3ac0f0f162e045a2e538523eccb5e3334";

        internal static NewGameSettings Settings(int stars = 0)
        {
            var settings = new NewGameSettings { Mode = GenerationMode.Expert, Seed = 12345678, StarCount = 20, Expanded = true };
            if (stars == 0) return settings;
            settings.Mode = GenerationMode.Master;
            settings.Master = MasterDesign.CreateTemplate(stars);
            settings.Master.Stars[0].Layout.BodiesPerSystem = 10;
            if (stars > 1)
            {
                settings.Master.Stars[1].Layout.BodiesPerSystem = 12;
                settings.Master.Stars[1].Layout.TerrestrialRadius = 260;
                settings.Master.Stars[1].MassWeight = 1.25;
                settings.Master.Stars[1].Spectrum = MasterSpectrum.M;
            }
            return settings;
        }

        internal static P2Contract Contract(NewGameSettings settings)
        {
            var contract = new P2Contract
            {
                Profile = settings.Layout,
                Master = settings.Mode == GenerationMode.Master ? settings.Master : null,
                Input = new GenerationInput
                {
                    AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm,
                    Seed = settings.Seed,
                    RequestedStarCount = settings.StarCount,
                    ResourceMultiplier = 1,
                    CreationVersion = "0.10.35.29151",
                    IsPeaceMode = true,
                    IsSandboxMode = true
                },
                EffectiveThemeIds = new[] { 1 },
                BirthStarId = 1,
                Stars = new StarContract[settings.StarCount]
            };
            for (int i = 0; i < contract.Stars.Length; i++)
                contract.Stars[i] = ContractFactory.CreateStar(i, 1000 + i, contract.LayoutFor(i));
            contract.BirthPlanetId = ContractFactory.BirthPlanetId(contract.Stars[0]);
            contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
            contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);
            contract.ValidateStructure();
            return contract;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SaveDescriptorVerification()
        {
            int[] previousThemes = ThemeProto.themeIds;
            try
            {
                var themes = new[] { 1, 2, 7 };
                ThemeProto.themeIds = (int[])themes.Clone();
                GameDesc MakeDesc()
                {
                    var desc = new GameDesc
                    {
                        galaxyAlgo = P2Contract.CustomGalaxyAlgorithm,
                        galaxySeed = 12345678,
                        starCount = 20,
                        starNameLCID = 2052,
                        playerProto = 1,
                        resourceMultiplier = 1f,
                        savedThemeIds = (int[])themes.Clone(),
                        isPeaceMode = false,
                        isSandboxMode = false,
                        creationVersion = new Version(0, 10, 35) { Build = 29151 }
                    };
                    desc.combatSettings.SetDefault();
                    return desc;
                }

                GameDesc baseline = MakeDesc();
                P2Contract contract = Contract(Settings());
                contract.Input = VanillaSnapshotAdapter.CaptureInput(baseline);
                contract.Input.EffectiveThemeIds = (int[])themes.Clone();
                contract.EffectiveThemeIds = (int[])themes.Clone();

                P2Runtime.VerifySaveDescriptor(baseline, contract);

                GameDesc sandbox = MakeDesc();
                sandbox.isSandboxMode = true;
                P2Runtime.VerifySaveDescriptor(sandbox, contract);

                void ExpectMismatch(Action<GameDesc> mutate, string expectedPath)
                {
                    ThemeProto.themeIds = (int[])themes.Clone();
                    GameDesc mutated = MakeDesc();
                    mutate(mutated);
                    try
                    {
                        P2Runtime.VerifySaveDescriptor(mutated, contract);
                    }
                    catch (TitanWorldsGenerationException error) when (error.DataPath == expectedPath)
                    {
                        return;
                    }
                    throw new Exception("expected descriptor mismatch at " + expectedPath);
                }

                ExpectMismatch(d => d.resourceMultiplier = 2f, "input.resourceMultiplier");
                ExpectMismatch(d => d.isPeaceMode = true, "input.isPeaceMode");
                ExpectMismatch(d => d.combatSettings.maxDensity = 2f, "input.combat");
                ExpectMismatch(d => d.savedThemeIds = new[] { 1, 7, 2 }, "input.requestedThemeIds");
                ExpectMismatch(_ => ThemeProto.themeIds = new[] { 1, 7, 2 }, "input.effectiveThemeIds");
                ExpectMismatch(d => d.starNameLCID = 1033, "input.starNameLcid");
                ExpectMismatch(d => d.playerProto = 2, "input.playerProto");
            }
            finally
            {
                ThemeProto.themeIds = previousThemes;
            }
        }

        internal static void WithSave(Action<string, string, long> action)
        {
            string folder = Path.Combine(Path.GetTempPath(), "tw-p4-contract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, "fixture.dsv");
                File.WriteAllText(path, "synthetic main save");
                action(path, SaveMetadataStore.HashFile(path), new FileInfo(path).Length);
            }
            finally
            {
                foreach (string path in Directory.EnumerateFiles(folder)) File.Delete(path);
                Directory.Delete(folder);
            }
        }

        private static void Assert(bool condition, string what)
        {
            if (!condition) throw new Exception("assertion failed: " + what);
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("expected " + typeof(T).Name);
        }
    }
}
