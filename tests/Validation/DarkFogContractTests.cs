using System;
using System.IO;
using System.Runtime.CompilerServices;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class DarkFogContractTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("new expanded combat v3 freezes and authenticates each ordered hive slot", ExpandedCombat);
            run("new Master combat v7 supports single stars and refuses moving hierarchies", MasterCombat);
            run("new Master combat v7 preserves galactic groups and hashes the hive tables",
                P5DysonUiTests.WithReferences(GalacticCombat));
            run("original expanded combat keeps its legacy schema and paired file length is enforced", LegacyCombat);
            run("archived gen-1 moon keeps the native terrain lattice and all existing reform bytes",
                P5DysonUiTests.WithReferences(GenOneMoon));
            run("new-game combat setup matches committed difficulty and ignores hidden peace difficulty",
                P5DysonUiTests.WithReferences(CommittedDifficulty));
            run("P5 combat v2 freezes native slots and original mode independently from live history", AnchorCombat);
        }

        private static void ExpandedCombat()
        {
            P2Contract contract = CombatWorld();
            JsonValue json = P2ContractJson.FromRoundTrip(contract);
            P2Contract loaded = P2ContractJson.FromJson(json);
            Assert(json.Get("schemaVersion").AsInt() == 3 && loaded.UsesCombatLayout, "new expanded combat schema");
            Assert(P2ContractJson.ComputeInputFingerprint(loaded) == contract.InputFingerprint &&
                P2ContractJson.ComputeContractSha256(loaded) == contract.ContractSha256, "all slot fields are fingerprinted");
            var star = json.Get("stars").Items[17];
            var slots = star.Get("hiveOrbits").Items;
            (slots[0], slots[1]) = (slots[1], slots[0]);
            Reject(() => P2ContractJson.FromJson(json), "swapped native slots");
            json = P2ContractJson.FromRoundTrip(contract);
            json.Get("stars").Items[0].Get("hiveOrbits").Items.RemoveAt(7);
            Reject(() => P2ContractJson.FromJson(json), "omitted empty slot");
            string text = P2ContractJson.ToCanonicalJson(contract);
            Reject(() => P2ContractJson.FromJson(JsonValue.Parse(text.Replace(CombatHiveOrbitPlanner.Version, "unsupported"))),
                "unknown revision");
            Reject(() => P2ContractJson.FromJson(JsonValue.Parse(text.Replace("\"isPeaceMode\":false", "\"isPeaceMode\":true"))),
                "tampered combat mode");
        }

        private static void MasterCombat()
        {
            P2Contract contract = CombatWorld();
            contract.Master = MasterDesign.CreateCentralTemplate(1);
            Seal(contract);
            JsonValue json = P2ContractJson.FromRoundTrip(contract);
            P2Contract loaded = P2ContractJson.FromJson(json);
            Assert(json.Get("schemaVersion").AsInt() == 7 && loaded.UsesCombatLayout && loaded.Master.Stars.Length == 1,
                "new single Master schema still supports combat");
            contract.Master = MasterDesign.CreateNewTemplate(2);
            Reject(contract.ValidateStructure, "fake moving combat");
        }

        private static void LegacyCombat()
        {
            var world = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            world.Input.IsPeaceMode = false;
            world.Input.Combat = new CombatSnapshot { Aggressiveness = 1 };
            Seal(world);
            var restored = P2ContractJson.FromJson(P2ContractJson.FromRoundTrip(world));
            Assert(!restored.UsesCombatLayout && !restored.Input.IsPeaceMode && restored.Stars[0].HiveOrbits == null,
                "legacy combat keeps its legacy generator");
            string name = Path.Combine(Path.GetTempPath(), "tw-combat-validation-" + Guid.NewGuid().ToString("N") + ".dsv");
            try
            {
                File.WriteAllText(name, "test");
                string sha = SaveMetadataStore.HashFile(name);
                File.WriteAllText(SaveMetadataStore.SidecarPath(name), SaveMetadataStore.Serialize(world, sha, 3, "0.9.0"));
                Assert(SaveMetadataStore.Load(name, sha).Error.Contains("length mismatch"), "reject wrong length even with matching SHA");
                File.WriteAllText(SaveMetadataStore.SidecarPath(name), SaveMetadataStore.Serialize(world, sha, 4, "0.9.0"));
                Assert(SaveMetadataStore.Load(name, sha).Contract != null, "same hash and length");
            }
            finally
            {
                File.Delete(SaveMetadataStore.SidecarPath(name));
                File.Delete(name);
            }
        }

        private static void GalacticCombat()
        {
            var fixture = GalacticCentralContractTests.Generate(12345678, 20, 3);
            try
            {
                EnableCombatFixture(fixture.World);
                JsonValue json = P2ContractJson.FromRoundTrip(fixture.World);
                P2Contract loaded = P2ContractJson.FromJson(json);
                Assert(json.Get("schemaVersion").AsInt() == 7 && loaded.UsesCombatLayout &&
                    loaded.Galactic.ForHost(2).Count == 3 && loaded.Stars[19].HiveOrbits.Length == 8,
                    "v7 covers the galactic census and all its combat slots");
                Assert(P2ContractJson.ComputeContractSha256(loaded) == fixture.World.ContractSha256, "v7 canonical hash");
            }
            finally { TitanWorlds.GameIntegration.CentralMultiStarRuntime.Unregister(fixture.Galaxy); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GenOneMoon()
        {
            var moon = new PlanetData { type = EPlanetType.Desert };
            var body = new BodyContract { IsMoon = true, Radius = 100 };
            SizePatches.ApplyExpandedPlanetSize(moon, body, useSizeMultipliers: false, preserveGenOneTerrain: true);
            Assert(moon.radius == 100 && moon.realRadius == 100 && moon.precision == 100 && moon.segment == 5,
                "archived gen-1 raw moon triple");
            var raw = new PlanetRawData(moon.precision);
            var archived = new byte[20402];
            archived[archived.Length - 1] = 0x30;
            Assert(ReferenceEquals(archived, raw.InitModData(archived)) && raw.dataLength / 2 == archived.Length &&
                raw.GetModLevel(raw.dataLength - 1) == 3, "reuse the old bytes through the final native sample");
            SizePatches.ApplyExpandedPlanetSize(moon, body, useSizeMultipliers: false);
            Assert(moon.precision == 200 && moon.realRadius == 100, "later legacy-radius worlds keep their sample lattice");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CommittedDifficulty()
        {
            var frozen = new GameDesc { isPeaceMode = false };
            frozen.combatSettings.SetDefault();
            var edited = new GameDesc { isPeaceMode = false, combatSettings = frozen.combatSettings };
            Assert(NewGameDescriptor.SameCombatSetup(frozen, edited), "same battle setup");
            edited.combatSettings.aggressiveness = 2;
            Assert(!NewGameDescriptor.SameCombatSetup(frozen, edited), "combat changes must refresh the preview");
            edited.isPeaceMode = true;
            Assert(!NewGameDescriptor.SameCombatSetup(frozen, edited), "changing mode must refresh the preview");
            frozen.isPeaceMode = true;
            Assert(NewGameDescriptor.SameCombatSetup(frozen, edited), "hidden combat fields must not block a peace start");
        }

        private static void AnchorCombat()
        {
            GalaxySnapshot snapshot = P5CoreTests.Snapshot();
            snapshot.Input.IsPeaceMode = false;
            snapshot.Input.Combat = new CombatSnapshot { Aggressiveness = 1, InitialColonize = 0.5 };
            var contract = VirtualAnchorContract.CreateCombat(snapshot, new string('a', 64), "0.10.35.29151", new string('b', 64));
            string meta = VirtualAnchorMetadataStore.Serialize(contract, new string('c', 64), 20, "0.9.0");
            var loaded = VirtualAnchorMetadataStore.Parse(meta, new string('c', 64), 20);
            Assert(loaded.Version == 2 && loaded.NativeHiveLayoutSha256 == new string('b', 64) &&
                loaded.Input.Combat.Aggressiveness == 1, "v2 native slot hash and descriptor");
            Reject(() => VirtualAnchorMetadataStore.Parse(meta.Replace(new string('b', 64), new string('d', 64)),
                new string('c', 64), 20), "changed native slots");
            Reject(() => VirtualAnchorContract.Create(snapshot, new string('a', 64), "0.10.35.29151"), "v1 battle remains refused");
        }

        private static P2Contract CombatWorld()
        {
            var contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            EnableCombatFixture(contract);
            return contract;
        }

        private static void EnableCombatFixture(P2Contract contract)
        {
            contract.Input.IsPeaceMode = false;
            contract.Input.Combat = new CombatSnapshot { Aggressiveness = 1 };
            contract.UsesCombatLayout = true;
            foreach (StarContract star in contract.Stars)
            {
                star.HiveOrbits = new CombatHiveOrbit[8];
                for (int i = 0; i < star.HiveOrbits.Length; i++)
                    star.HiveOrbits[i] = new CombatHiveOrbit(2 + i, 6, 25, 33, 1000 + i);
            }
            Seal(contract);
        }

        private static void Seal(P2Contract contract)
        {
            contract.ValidateStructure();
            contract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(contract);
            contract.ContractSha256 = P2ContractJson.ComputeContractSha256(contract);
        }

        private static void Reject(Action block, string message)
        {
            try { block(); }
            catch (TitanWorldsGenerationException) { return; }
            catch (FormatException) { return; }
            throw new InvalidOperationException("Expected rejection for " + message);
        }

        private static void Assert(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
        }
    }
}
