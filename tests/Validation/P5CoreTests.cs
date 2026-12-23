using System;
using System.IO;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class P5CoreTests
    {
        internal static void Register(Action<string, Action> run)
        {
            RegisterReview(run);
            run("P5 per-world opt-in cannot silently persist into ordinary user profiles", PerWorldOptIn);
            run("P5 native hash normalizes only the descriptor marker", NativeHash);
            run("P5 contract round-trip keeps nullable themes and independent inputs", ContractRoundTrip);
            run("P5 contract strictly rejects unknown versions, fields and tampering", ContractRejection);
            run("P5 immutable input detects generation changes and permits native sandbox conversion", InputIdentity);
            run("P5 preview may explain the Peace gate but cannot persist a combat contract", PeaceGate);
            run("P5 metadata binds exact main hash and byte length and refuses unknown versions", MetadataIdentity);
            run("P5 missing and mismatched sidecars cannot silently become vanilla", MetadataMissing);
            run("P5 uses the shared save transaction and restores the previous pair on failure", SharedTransaction);
        }

        internal static void RegisterReview(Action<string, Action> run)
        {
            run("P5 is off by default and frozen opt-in stays independent of edits", FrozenOptIn);
            run("P5 keeps the Simple mode, seed and star-count limits", ScopeGuards);
            run("P5 freezes only native inputs while preserving dormant drafts and their validation", DormantDrafts);
        }

        private static void FrozenOptIn()
        {
            var draft = new NewGameSettings();
            Assert(!draft.VirtualAnchor && !draft.Freeze().VirtualAnchor, "ordinary default remains vanilla");
            draft.VirtualAnchor = true;
            FrozenNewGameSettings frozen = draft.Freeze();
            NewGameSettings cloned = draft.Clone();
            draft.VirtualAnchor = false;
            draft.Seed++;
            Assert(frozen.VirtualAnchor && frozen.Seed == 0 && cloned.VirtualAnchor, "frozen and cloned opt-in remain unchanged");
        }

        private static void ScopeGuards()
        {
            var draft = new NewGameSettings { VirtualAnchor = true };
            draft.Mode = GenerationMode.Expert;
            Throws<TitanWorldsGenerationException>(() => draft.Freeze());
            draft.Mode = GenerationMode.Master;
            draft.Master = MasterDesign.CreateTemplate(1);
            Throws<TitanWorldsGenerationException>(() => draft.Freeze());
            draft.Mode = GenerationMode.Simple;
            draft.Seed = -1;
            Throws<TitanWorldsGenerationException>(() => draft.Freeze());
            draft.Seed = 0;
            draft.StarCount = 81;
            Throws<TitanWorldsGenerationException>(() => draft.Freeze());
        }

        private static void DormantDrafts()
        {
            var draft = new NewGameSettings { Expanded = true, Master = MasterDesign.CreateTemplate(3) };
            draft.Master.Stars[1].Spectrum = MasterSpectrum.M;
            draft.Master.Stars[1].Layout.TerrestrialRadius = 320;
            draft.Master.Orbits[0].PeriodSeconds = 133713;
            draft.Layout.BodiesPerSystem = 18;
            draft.Layout.MoonsPerSystem = 5;
            Assert(draft.Layout.PrimaryPlanetCount == 13, "expanded fixture exceeds the unchanged nine-slot limit");
            Throws<TitanWorldsGenerationException>(() => draft.Freeze());

            string master = MasterDesignJson.ToJson(draft.Master).ToJson();
            draft.VirtualAnchor = true;
            FrozenNewGameSettings anchor = draft.Freeze();
            Assert(anchor.VirtualAnchor && !anchor.Expanded && anchor.CopyMaster() == null && !anchor.RequiresMovingStars,
                "preview and generation receive only the native backend selection");
            Assert(anchor.CopyLayout().ToJson().ToJson() == P2Profile.CreateDefault().ToJson().ToJson(),
                "frozen P5 state excludes the dormant expanded values");

            draft.VirtualAnchor = false;
            Assert(draft.Expanded && draft.Layout.BodiesPerSystem == 18 && draft.Layout.MoonsPerSystem == 5,
                "switching off P5 restores the invalid expanded configuration");
            Throws<TitanWorldsGenerationException>(() => draft.Freeze());
            draft.Layout.BodiesPerSystem = 14;
            draft.Mode = GenerationMode.Master;
            Assert(MasterDesignJson.ToJson(draft.Freeze().CopyMaster()).ToJson() == master,
                "the complete edited Master design survived the P5 round trip");
        }

        private static void PerWorldOptIn()
        {
            var draft = new NewGameSettings { VirtualAnchor = true };
            Throws<TitanWorldsGenerationException>(() => UserProfileJson.Serialize(draft));
            draft.VirtualAnchor = false;
            string json = UserProfileJson.Serialize(draft);
            JsonValue document = JsonValue.Parse(json);
            Assert(document.Get("schemaVersion").AsInt() == 1 && !document.Has("virtualAnchor") &&
                !UserProfileJson.Parse(json).VirtualAnchor, "ordinary user-profile v1 retains its old schema and default");
        }

        private static void NativeHash()
        {
            GalaxySnapshot snapshot = Snapshot();
            string hash = VirtualAnchorContract.ComputeNativeTopologySha256(snapshot);
            Assert(snapshot.Input.AlgorithmVersion == VirtualAnchorContract.CustomGalaxyAlgorithm, "normalization never mutates the source");
            snapshot.Input.AlgorithmVersion = VirtualAnchorContract.NativeGalaxyAlgorithm;
            Assert(hash == SnapshotJson.Hash(SnapshotJson.WriteSnapshot(snapshot)), "all native snapshot fields are retained exactly");
            snapshot.Stars[0].Planets[0].Theme++;
            Assert(hash != VirtualAnchorContract.ComputeNativeTopologySha256(snapshot), "native theme/resource generation changes affect identity");
            snapshot.Stars[0].Planets[0].Theme--;
            snapshot.Stars[0].Planets[0].HostStarId = 2;
            Assert(hash != VirtualAnchorContract.ComputeNativeTopologySha256(snapshot), "ownership changes affect identity");
            snapshot.Stars[0].Planets[0].HostStarId = 1;
            snapshot.Stars[0].Planets[0].Luminosity = 0;
            Assert(hash != VirtualAnchorContract.ComputeNativeTopologySha256(snapshot), "energy is hashed before the anchor suppression");
        }

        private static void ContractRoundTrip()
        {
            GalaxySnapshot snapshot = Snapshot();
            VirtualAnchorContract contract = Contract(snapshot);
            string json = contract.ToJson().ToJson();
            VirtualAnchorContract restored = VirtualAnchorContract.FromJson(JsonValue.Parse(json));
            Assert(restored.ToJson().ToJson() == json && restored.Input.RequestedThemeIds == null,
                "strict round-trip retains nullable native fallback themes");
            snapshot.Input.EffectiveThemeIds[0] = 99;
            snapshot.Input.Combat.InitialLevel = 4;
            Assert(contract.Input.EffectiveThemeIds[0] == 1 && contract.Input.Combat.InitialLevel == 0,
                "contract owns independent input, theme and combat objects");
        }

        private static void ContractRejection()
        {
            string raw = Contract().ToJson().ToJson();
            RejectContract(raw.Replace("\"schemaVersion\":1", "\"schemaVersion\":2"));
            RejectContract(raw.Replace(VirtualAnchorContract.RuntimeVersion, "unknown-runtime"));
            RejectContract(raw.Replace("\"anchorStarId\":1", "\"anchorStarId\":2"));
            RejectContract(raw.Replace("\"seed\":24681357", "\"seed\":24681358"));
            RejectContract(raw.Replace("\"anchorStarId\":1", "\"anchorStarId\":1,\"extra\":true"));
            RejectContract(raw.Replace("\"seed\":24681357", "\"seed\":24681357,\"futureInput\":true"));
            RejectContract(raw.Replace("\"initialLevel\":0", "\"initialLevel\":0,\"extraCombat\":1"));
        }

        private static void InputIdentity()
        {
            GenerationInput expected = Contract().Input;
            GenerationInput actual = VirtualAnchorContract.CopyInput(expected);
            actual.IsSandboxMode = !actual.IsSandboxMode;
            Assert(VirtualAnchorContract.SameGenerationInput(expected, actual), "native sandbox conversion is not topology mutation");
            Action<GenerationInput>[] mutations =
            {
                value => value.Seed++, value => value.RequestedStarCount++, value => value.ResourceMultiplier = 2,
                value => value.AlgorithmVersion = VirtualAnchorContract.NativeGalaxyAlgorithm,
                value => value.StarNameLcid++, value => value.PlayerProto++, value => value.CreationVersion = "other",
                value => value.EffectiveThemeIds[0] = 2, value => value.RequestedThemeIds = new[] { 1 },
                value => value.Combat.GrowthSpeedFactor = 2, value => value.IsPeaceMode = false
            };
            foreach (Action<GenerationInput> mutation in mutations)
            {
                actual = VirtualAnchorContract.CopyInput(expected);
                mutation(actual);
                Assert(!VirtualAnchorContract.SameGenerationInput(expected, actual), "a generation input change is rejected");
            }
        }

        private static void PeaceGate()
        {
            GalaxySnapshot snapshot = Snapshot();
            snapshot.Input.IsPeaceMode = false;
            Throws<TitanWorldsGenerationException>(() => Contract(snapshot));
            var previewContract = VirtualAnchorContract.Create(snapshot, new string('a', 64), "0.10.35.29151", false);
            Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Serialize(previewContract, new string('b', 64), 4, "test"));
        }

        private static void MetadataIdentity()
        {
            var contract = Contract();
            string mainHash = new string('b', 64);
            string raw = VirtualAnchorMetadataStore.Serialize(contract, mainHash, 123, "test");
            Assert(VirtualAnchorMetadataStore.Parse(raw, mainHash, 123).ContractSha256 == contract.ContractSha256,
                "metadata round-trip retains the exact contract");
            Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Parse(raw, new string('c', 64), 123));
            Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Parse(raw, mainHash, 124));
            Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Parse(
                raw.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 9"), mainHash, 123));
            Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Parse(
                raw.Replace("\"pluginVersion\": \"test\"", "\"pluginVersion\": \"test\", \"future\": true"), mainHash, 123));
        }

        private static void MetadataMissing()
        {
            WithFolder(folder =>
            {
                string main = Path.Combine(folder, "disposable.dsv");
                Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Load(main));
                File.WriteAllText(main, "fixture main bytes");
                Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Load(main));
                string raw = VirtualAnchorMetadataStore.Serialize(Contract(), new string('b', 64), 1, "test");
                File.WriteAllText(SaveMetadataStore.SidecarPath(main), raw);
                Throws<TitanWorldsGenerationException>(() => VirtualAnchorMetadataStore.Load(main));
                Assert(File.ReadAllText(main) == "fixture main bytes", "refusal leaves main bytes untouched");
            });
        }

        private static void SharedTransaction()
        {
            WithFolder(folder =>
            {
                string main = Path.Combine(folder, "disposable.dsv");
                string meta = SaveMetadataStore.SidecarPath(main);
                File.WriteAllText(main, "previous native main");
                File.WriteAllText(meta, "previous metadata");
                SaveTransaction transaction = SaveTransaction.Begin(main, true);
                Assert(transaction.Prepared, "previous main+metadata backed up");
                File.WriteAllText(main, "new native main");
                bool committed = transaction.CommitMetadata((hash, bytes) => throw new IOException("injected metadata failure"), out string error);
                Assert(!committed && transaction.LastRollbackSucceeded && error.Contains("injected metadata failure"), "save reported failed and restored");
                Assert(File.ReadAllText(main) == "previous native main" && File.ReadAllText(meta) == "previous metadata", "both original files preserved");
                transaction = SaveTransaction.Begin(main, true);
                File.WriteAllText(main, "new native main");
                transaction.VirtualAnchorContract = Contract();
                committed = transaction.CommitMetadata((hash, bytes) =>
                    VirtualAnchorMetadataStore.Serialize(transaction.VirtualAnchorContract, hash, bytes, "test"), out error);
                Assert(committed && error == null, "same transaction commits valid P5 metadata");
                Assert(VirtualAnchorMetadataStore.Load(main).AnchorStarId == 1 && Directory.GetFiles(folder, "*.twsavebak.*").Length == 0,
                    "exact pair verified and disposable transaction backups retired");
                string fresh = Path.Combine(folder, "new.dsv");
                transaction = SaveTransaction.Begin(fresh, true);
                File.WriteAllText(fresh, "new file");
                Assert(!transaction.CommitMetadata((hash, bytes) => throw new IOException("injected"), out error) &&
                    !File.Exists(fresh) && !File.Exists(SaveMetadataStore.SidecarPath(fresh)), "failed first save leaves no unpaired file");
            });
        }

        private static VirtualAnchorContract Contract(GalaxySnapshot snapshot = null) =>
            VirtualAnchorContract.Create(snapshot ?? Snapshot(), new string('a', 64), "0.10.35.29151");

        // Synthetic value objects exercise identity and codecs only. They do not
        // claim an actual original-generator, Player or UI acceptance run.
        internal static GalaxySnapshot Snapshot()
        {
            var snapshot = new GalaxySnapshot
            {
                Input = new GenerationInput { AlgorithmVersion = VirtualAnchorContract.CustomGalaxyAlgorithm, Seed = 24681357,
                    RequestedStarCount = 20, ResourceMultiplier = 1, RequestedThemeIds = null, EffectiveThemeIds = new[] { 1, 2, 3 },
                    CreationVersion = "0.10.35.29151", StarNameLcid = 1033, PlayerProto = 1, IsPeaceMode = true,
                    Combat = new CombatSnapshot() }, StarCount = 20, BirthStarId = 1, BirthPlanetId = 101, Stars = new StarSnapshot[20]
            };
            for (int i = 0; i < snapshot.Stars.Length; i++)
                snapshot.Stars[i] = new StarSnapshot { Id = i + 1, Index = i, Seed = 42 + i, PlanetCount = 1,
                    Planets = new[] { new PlanetSnapshot { Id = (i + 1) * 100 + 1, HostStarId = i + 1, Index = 0,
                        Theme = 1, Radius = 200, Scale = 1, RealRadius = 200, Luminosity = 1.25 } } };
            return snapshot;
        }

        private static void RejectContract(string raw) => Throws<TitanWorldsGenerationException>(() => VirtualAnchorContract.FromJson(JsonValue.Parse(raw)));
        private static void WithFolder(Action<string> action)
        {
            string folder = Path.Combine(Path.GetTempPath(), "TitanWorlds-P5-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try { action(folder); } finally { Directory.Delete(folder, true); }
        }
        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static void Throws<T>(Action action) where T : Exception
        { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    }
}
