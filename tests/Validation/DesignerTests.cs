using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class DesignerTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("designer map rotation preserves every host and cycles overlapping projections", Map);
            run("designer v14 freezes host identity, rejects invalid targets and preserves v13", Profile);
            run("designer uses all 12 native types in A slots with identity retained", P5DysonUiTests.WithReferences(Primaries));
            run("designer single black hole and isolated outer quadruple round-trip with single-star defaults",
                P5DysonUiTests.WithReferences(Outer));
            run("designer birth F, giant and black hole survive contract replay and override the template count",
                P5DysonUiTests.WithReferences(Birth));
        }

        private static NewGameSettings Draft(int maximum = 1)
        {
            var s = NewGameSettings.CreateNaturalGeneration();
            s.Mode = GenerationMode.Master;
            s.AstrophysicalRules = false;
            s.StarCount = 20;
            s.Seed = 12345678;
            s.Master = MasterDesign.CreateGalacticTemplate(maximum);
            s.Master.Stars[0].Layout = P2Profile.CreateNewGeneration(PlanetaryLayout.CreateBirth());
            return s;
        }

        private static void Map()
        {
            var snapshot = new GalaxySnapshot
            {
                StarCount = 3, BirthStarId = 1, Stars = new[] {
                    new StarSnapshot { Id = 1, Seed = 123 },
                    new StarSnapshot { Id = 2, Y = 3, X = 5, Seed = 234 },
                    new StarSnapshot { Id = 3, Y = -3, X = 5, Seed = 345 } }
            };
            var preview = GalaxyPreview.FromSnapshot(snapshot);
            var map = new DesignerMap(preview.Systems);
            Require(map.Pick(0, 0, 0.01, 0, 0, 1) == 1);
            Require(map.Pick(5 / map.Radius, 0, 0.01, 0, 0, 1) == 2);
            Require(map.Pick(5 / map.Radius, 0, 0.01, 0, 0, 2) == 3);
            Require(map.Pick(-3, 0, 0.02, 0, 0, 3) == 0);
            foreach (var star in preview.Systems)
            {
                var p = map.Project(star, 1.7, 0.42);
                Require(p.X * p.X + p.Y * p.Y <= 1.00001);
                Require(map.Pick(p.X, p.Y, 0.02, 1.7, 0.42, 1) == star.StarId);
            }
            Require(preview.Systems[2].NativeSeed == 345);
        }

        private static void Profile()
        {
            var s = Draft();
            string vanilla = UserProfileJson.Serialize(s);
            Require(JsonValue.Parse(vanilla).Get("schemaVersion").AsInt() == 13);
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var edit = new HostEdit { HostId = 17, NativeSeed = 596 };
            edit.Resize(4);
            edit.Members[0] = StarChoice.K;
            s.Edits.Hosts.Add(17, edit);
            var frozen = s.Freeze();
            string json = UserProfileJson.Serialize(s);
            Require(JsonValue.Parse(json).Get("schemaVersion").AsInt() == 14);
            Require(UserProfileJson.Serialize(UserProfileJson.Parse(json)) == json);
            s.Clone().Edits.For(17).Members[0] = StarChoice.F;
            Require(s.Edits.For(17).Members[0] == StarChoice.K);
            edit.Members[0] = StarChoice.BlackHole;
            Require(frozen.CopyEdits().For(17).Members[0] == StarChoice.K);
            s.Seed++;
            Reject(s.Validate);
            Reject(() => UserProfileJson.Parse(json.Replace("\"host\":17", "\"host\":21")));
            Reject(() => UserProfileJson.Parse(json.Replace("\"choice\":\"K\"", "\"choice\":\"unknown\"")));
            Require(UserProfileJson.Serialize(UserProfileJson.Parse(vanilla)) == vanilla);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Primaries()
        {
            var desc = Desc(Draft());
            GalaxyData galaxy = GalacticCentralContractTests.NativeHosts(desc);
            foreach (var i in new[] { 0, 16 })
            {
                StarData host = galaxy.stars[i];
                int seed = host.seed;
                double x = host.position.x;
                float coefficient = host.resourceCoef;
                int initial = host.initialHiveCount;
                foreach (StarChoice choice in Enum.GetValues(typeof(StarChoice)))
                {
                    if (choice == StarChoice.Auto) continue;
                    var edit = Edit(host, choice);
                    var source = CentralStarFactory.ApplyPrimary(galaxy, host, desc, edit).Value;
                    Require(host.id == i + 1 && host.index == i && host.seed == seed && host.position.x == x &&
                        host.resourceCoef == coefficient && host.initialHiveCount == initial && host.galaxy == galaxy);
                    Require(source.Type == host.type && source.Spectr == host.spectr && source.Mass == host.mass);
                    if (choice <= StarChoice.O) Require(host.type == EStarType.MainSeqStar && host.spectr.ToString() == choice.ToString());
                    if (choice == StarChoice.BlackHole) Require(host.type == EStarType.BlackHole && host.temperature == 0);
                    edit.NativeSeed++;
                    Reject(() => CentralStarFactory.ApplyPrimary(galaxy, host, desc, edit));
                }
            }
        }

        private static GameDesc Desc(NewGameSettings s) => new GameDesc
            { galaxySeed = s.Seed, starCount = s.StarCount, isPeaceMode = true, starNameLCID = 2052 };

        private static HostEdit Edit(StarData host, params StarChoice[] stars) =>
            new HostEdit { HostId = host.id, NativeSeed = host.seed, Members = stars, Rolls = new int[stars.Length] };

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Outer()
        {
            var s = Draft();
            var galaxy = GalacticCentralContractTests.NativeHosts(Desc(s));
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            s.Edits.Hosts.Add(17, Edit(galaxy.stars[16], StarChoice.K, StarChoice.M, StarChoice.WhiteDwarf, StarChoice.M));
            s.Edits.Hosts.Add(5, Edit(galaxy.stars[4], StarChoice.BlackHole));
            var world = RoundTrip(s);
            Require(world.NeedsCentralMultiStar && world.BirthCentral == null);
            Require(world.Galactic.ForHost(5).PrimaryType == EStarType.BlackHole && world.Galactic.ForHost(5).Central == null);
            Require(world.Galactic.ForHost(17).Central.Members[2].Type == EStarType.WhiteDwarf);
            Require(world.Galactic.Systems.All(row => row.Count == (row.HostId == 17 ? 4 : 1)));
            var broken = P2ContractJson.FromRoundTrip(world);
            broken.Get("designer").Get("hosts").Items[0].Get("members").Items.Clear();
            Reject(() => P2ContractJson.FromJson(broken));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Birth()
        {
            foreach (var choice in new[] { StarChoice.F, StarChoice.RedGiant, StarChoice.BlackHole })
            foreach (int count in new[] { 1, 2 })
            {
                var s = Draft(2);
                var host = GalacticCentralContractTests.NativeHosts(Desc(s)).stars[0];
                s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
                s.Edits.Hosts.Add(1, count == 1 ? Edit(host, choice) : Edit(host, choice, StarChoice.M));
                var world = RoundTrip(s);
                Require(world.Galactic.ForHost(1).Count == count && world.BirthPlanetId == 103);
                Require(world.HasCentralMultiStar == (count > 1));
            }
        }

        private static P2Contract RoundTrip(NewGameSettings s)
        {
            var created = Generate(UserProfileJson.Parse(UserProfileJson.Serialize(s)), null);
            string json = P2ContractJson.ToCanonicalJson(created);
            Require(JsonValue.Parse(json).Get("schemaVersion").AsInt() == 10);
            var restored = P2ContractJson.FromJson(JsonValue.Parse(json));
            Require(P2ContractJson.ComputeInputFingerprint(restored) == created.InputFingerprint);
            Require(P2ContractJson.ComputeContractSha256(restored) == created.ContractSha256);
            Generate(Draft(), restored);
            Require(json == P2ContractJson.ToCanonicalJson(restored));
            return restored;
        }

        // Native stellar generation, controlled orbital fixtures. No Player or terrain is simulated here.
        private static P2Contract Generate(NewGameSettings s, P2Contract restored)
        {
            var desc = Desc(s);
            GalaxyData galaxy = GalacticCentralContractTests.NativeHosts(desc);
            var world = restored ?? P2Runtime.PrepareNewSurfaceContract(s.Layout, s.Master, false);
            if (restored == null)
            {
                world.Edits = s.Freeze().CopyEdits();
                world.Input = new GenerationInput { AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm,
                    Seed = s.Seed, RequestedStarCount = s.StarCount, ResourceMultiplier = 1, IsPeaceMode = true };
                world.EffectiveThemeIds = new[] { 1, 2 };
                world.Stars = new StarContract[galaxy.starCount];
                world.BirthStarId = 1;
                world.BirthPlanetId = 103;
            }
            try
            {
                foreach (var host in galaxy.stars)
                {
                    var group = CentralMultiStarRuntime.Prepare(galaxy, host, desc, world, restored != null);
                    int i = host.index;
                    if (restored == null) world.Stars[i] = GalacticCentralContractTests.SettlePlanetFixture(
                        world.LayoutFor(i), host, group?.Contract);
                    CentralMultiStarRuntime.Finish(galaxy, group, world.Stars[i], world, restored != null);
                }
                world.ValidateStructure();
                CentralMultiStarRuntime.ValidateGalaxy(galaxy, world);
                world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
                world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
                return world;
            }
            finally { CentralMultiStarRuntime.Unregister(galaxy); }
        }

        private static void Require(bool value, [CallerLineNumber] int line = 0)
        {
            if (!value) throw new Exception("Designer assertion at " + line);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException) { return; }
            catch (FormatException) { return; }
            throw new Exception("Invalid design accepted");
        }
    }
}
