using System;
using System.IO;
using System.Linq;
using System.Text;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static byte[] VanillaMain(bool peace, byte[] scans, out long start, out long algorithm)
        {
            using var file = new MemoryStream();
            using var w = new BinaryWriter(file, Encoding.UTF8, true);
            void Account() { w.Write(0); w.Write(1); w.Write(0UL); w.Write(new string('星', 90)); }
            w.Write(Encoding.ASCII.GetBytes("VFSAVE")); w.Write(0L); w.Write(8);
            w.Write(false); w.Write(peace); w.Write(false);
            w.Write(0); w.Write(10); w.Write(35); w.Write(29659);
            w.Write(8000L); w.Write(9000L); w.Write(8);
            w.Write(UniverseGen.algoVersion); w.Write(1234); // Decoy marker in the thumbnail.
            Account(); w.Write(0UL); w.Write(13); w.Write(23); Account(); w.Write("native fixture");
            w.Write(11); w.Write(0L); w.Write(0); w.Write(10); w.Write(35); w.Write(29659);
            algorithm = file.Position;
            w.Write(UniverseGen.algoVersion); w.Write(12345678); w.Write(20); w.Write(2052); w.Write(1);
            w.Write(1f); w.Write(1); w.Write(1); w.Write(true); w.Write(peace); w.Write(false);
            w.Write(new byte[60]); w.Write(8000L); w.Write(15);
            start = file.Position;
            w.Write(scans); w.Write(UniverseGen.algoVersion); w.Write(918273L);
            file.Position = 6;
            w.Write(file.Length);
            return file.ToArray();
        }

        private static void VanillaSplice()
        {
            foreach (bool peace in new[] { true, false })
            {
                byte[] scans = { 1, 3, 5, 7 };
                var main = VanillaMain(peace, scans, out long start, out long marker);
                using var input = new MemoryStream(main, false);
                var header = new VanillaHeader(input);
                Require(header.AlgorithmOffset == marker && header.Peace == peace && header.Tick == 8000);
                foreach (var replacement in new[] { scans, new byte[3], new byte[200] })
                {
                    using var output = new MemoryStream();
                    MigrationFiles.Splice(input, output, start, start + scans.Length, replacement, false, header);
                    MigrationFiles.Splice(input, output, start, start + scans.Length, replacement, true, header);
                    var expected = VanillaMain(peace, replacement, out _, out _);
                    BitConverter.GetBytes(P2Contract.CustomGalaxyAlgorithm).CopyTo(expected, marker);
                    Require(output.ToArray().SequenceEqual(expected));
                    InvalidUpgrade(() => new VanillaHeader(new MemoryStream(expected)));
                    output.Position = marker;
                    output.WriteByte(0);
                    InvalidUpgrade(() => MigrationFiles.Splice(input, output, start, start + scans.Length, replacement, true, header));
                }
                foreach (int offset in new[] { 0, 6, 14, 19, 33, 53, (int)marker - 28, (int)marker })
                {
                    byte[] copy = (byte[])main.Clone();
                    copy[offset] ^= 0x80;
                    InvalidUpgrade(() => new VanillaHeader(new MemoryStream(copy)));
                }
            }
        }

        private static P2Contract NativeFixture(bool combat, out GalaxyData galaxy)
        {
            var settings = Draft();
            var desc = Desc(settings);
            desc.isPeaceMode = !combat;
            galaxy = GalacticCentralContractTests.NativeHosts(desc);
            galaxy.birthStarId = 1;
            galaxy.birthPlanetId = 101;
            foreach (var star in galaxy.stars)
            {
                star.planetCount = 2;
                var planet = new PlanetData
                {
                    id = star.id * 100 + 1, index = 0, star = star, number = 1, orbitIndex = 3,
                    type = EPlanetType.Desert, radius = 200, scale = 1, seed = 31, infoSeed = 27,
                    theme = 1, orbitRadius = 1, orbitalPeriod = 372.5, rotationPeriod = 60
                };
                var moon = new PlanetData
                {
                    id = star.id * 100 + 2, index = 1, star = star, number = 1, orbitIndex = 1,
                    orbitAround = 1, orbitAroundPlanet = planet, type = EPlanetType.Desert, radius = 200,
                    scale = 1, seed = 32, infoSeed = 28, theme = 1, orbitRadius = .08f, orbitalPeriod = 30
                };
                star.planets = new[] { planet, moon };
                if (combat)
                    star.hiveAstroOrbits = Enumerable.Range(0, 8).Select(i =>
                        new AstroOrbitData { orbitRadius = 12 - i, orbitalPeriod = 2100 + i, orbitPhase = 35 * i }).ToArray();
            }
            var input = new GenerationInput { AlgorithmVersion = UniverseGen.algoVersion, Seed = settings.Seed,
                RequestedStarCount = settings.StarCount, IsPeaceMode = !combat, ResourceMultiplier = 1,
                Combat = new CombatSnapshot(), EffectiveThemeIds = new[] { 1, 2 }, RequestedThemeIds = new[] { 1, 2 } };
            return VanillaWorld.Capture(galaxy, input, "fixture", "0.10.35.29659");
        }

        private static void VanillaReplay()
        {
            foreach (bool combat in new[] { false, true })
            {
                var source = NativeFixture(combat, out var galaxy);
                var plan = new MigrationPlan(source, new GalaxyDependencyIndex(source.Stars.Select(s => 2).ToArray()), true);
                var copy = plan.Prepare();
                plan.Verify(copy);
                Require(copy.IsVanillaOverlay && copy.Upgrades.Hosts.Count == 0 && copy.Edits.Hosts.Count == 0 &&
                    copy.UsesCombatLayout == combat && copy.ContractSha256 == source.ContractSha256);
                VanillaWorld.Verify(galaxy, copy);
                InvalidUpgrade(() => PlanFor(copy).Prepare());
                var text = P2ContractJson.FromRoundTrip(copy).ToStorageJson();
                Require(text.Contains("\"schemaVersion\":13"));
                InvalidUpgrade(() => P2ContractJson.FromJson(JsonValue.Parse(text.Replace("\"schemaVersion\":13", "\"schemaVersion\":12"))));
                var body = galaxy.stars[1].planets[0];
                body.rotationPeriod++;
                InvalidUpgrade(() => VanillaWorld.Verify(galaxy, copy));
                body.rotationPeriod--;
                if (combat)
                {
                    galaxy.stars[1].hiveAstroOrbits[2].orbitPhase++;
                    InvalidUpgrade(() => VanillaWorld.Verify(galaxy, copy));
                    galaxy.stars[1].hiveAstroOrbits[2].orbitPhase--;
                }
                var wrong = MigrationPlan.Clone(copy);
                wrong.Stars[1].Bodies[1].ParentIndex = 1;
                InvalidUpgrade(wrong.ValidateStructure);
                var receipt = new UpgradeDescription { Original = "Native", Label = "", Changed = Array.Empty<int>(), Tick = 37 };
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
                receipt.Write(writer);
                writer.Flush();
                stream.Position = 0;
                var restored = UpgradeDescription.Read(new BinaryReader(stream));
                restored.Verify(copy, 37);
                InvalidUpgrade(() => restored.Verify(copy, 38));
                InvalidUpgrade(() => restored.Verify(Generate(Draft(), null), 37));
            }
        }

        private static void VanillaSourceSafety()
        {
            var root = Directory.CreateTempSubdirectory("tw-native-").FullName;
            try
            {
                var dir = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
                var vault = Path.Combine(root, "staging");
                var file = Path.Combine(dir, "source.dsv");
                var source = NativeFixture(true, out _);
                var scans = new ScanSection();
                scans.Scans.Add(101, Record(5));
                scans.Vegetation.UnionWith(ScanSection.Ids(source));
                byte[] payload = scans.Encode(ScanSection.Ids(source).ToArray());
                byte[] main = VanillaMain(false, payload, out long start, out long marker);
                File.WriteAllBytes(file, main);
                var original = SaveMetadataStore.HashFile(file);
                var header = new VanillaHeader(new MemoryStream(main));
                var pair = new SourcePair(file, original, start, start + payload.Length, source, true, new string('b', 64), header);
                var plan = new MigrationPlan(source, new GalaxyDependencyIndex(source.Stars.Select(s => 2).ToArray()), true);
                var target = plan.Prepare();
                Require(pair.SideHash == null && pair.Read().Scans.Keys.Single() == 101);
                string Create() => MigrationFiles.Create(pair, plan, target, payload, vault, "Keep");
                foreach (var extra in new[] { file + ".twmeta", Path.ChangeExtension(file, ".moddsv") })
                {
                    File.WriteAllBytes(extra, EmptyCompanion());
                    InvalidUpgrade(pair.RequireOriginal);
                    InvalidUpgrade(() => pair.Read());
                    InvalidUpgrade(() => Create());
                    Require(File.ReadAllBytes(extra).SequenceEqual(EmptyCompanion()));
                    File.Delete(extra);
                }
                var altered = (byte[])main.Clone();
                altered[altered.Length - 1] ^= 1;
                File.WriteAllBytes(file, altered);
                InvalidUpgrade(pair.RequireOriginal);
                InvalidUpgrade(() => Create());
                File.WriteAllBytes(file, main);
                var badScans = new ScanSection();
                badScans.Vegetation.UnionWith(scans.Vegetation);
                InvalidUpgrade(() => MigrationFiles.Create(pair, plan, target,
                    badScans.Encode(ScanSection.Ids(source).ToArray()), vault));
                Require(Directory.GetFiles(vault).Length == 0);
                var name = Create();
                var staged = MigrationFiles.JobPath(vault, name);
                var job = MigrationFiles.Inspect(staged);
                Require(!job.FreshProcess && job.Tick == header.Tick && job.Details.Changed.Length == 0);
                var bytes = File.ReadAllBytes(staged);
                BitConverter.GetBytes(UniverseGen.algoVersion).CopyTo(bytes, marker);
                Require(bytes.SequenceEqual(main) && File.ReadAllBytes(file).SequenceEqual(main) &&
                    Directory.GetFiles(dir).Single() == file);
                var restored = MigrationFiles.LoadPair(staged, job.Main);
                Require(restored.Error == null && restored.Contract.IsVanillaOverlay &&
                    restored.Contract.ContractSha256 == source.ContractSha256);
            }
            finally { Directory.Delete(root, true); }
        }

        private static void VanillaProtected()
        {
            foreach (bool combat in new[] { false, true })
            {
                var source = NativeFixture(combat, out _);
                var index = new GalaxyDependencyIndex(source.Stars.Select(s => 2).ToArray());
                index.Get(3).Reasons |= Protection.Named;
                index.Get(4).Reasons |= Protection.Marked;
                index.Get(5).Reasons |= Protection.Factory;
                index.Get(6).Reasons |= Protection.Logistics;
                index.Get(7).Reasons |= Protection.Visited;
                if (combat) index.Hive(8, 1000057, 0, 0);
                var plan = new MigrationPlan(source, index, true) { ProtectMarks = false };
                foreach (int id in new[] { 1, 3, 4, 5, 6, 7, combat ? 8 : 1 })
                    InvalidUpgrade(() => plan.Select(plan.Current(id)));
                var edit = plan.Current(2);
                edit.Planets.Nodes[0].Steps = 6;
                edit.Resize(2);
                edit.Members[1] = StarChoice.M;
                plan.Select(edit);
                var target = plan.Prepare();
                Require(target.Upgrades.Hosts.Count == 1 && target.Upgrades.Hosts[2].DesignerClearance &&
                    !target.RetainsNativeHost(2) && target.RetainsNativeHost(1) &&
                    target.Stars[1].Bodies[0].Radius == 600 && target.Edits.For(2).Members.Length == 2);
                Require(target.Stars[2].NativeIdentity == source.Stars[2].NativeIdentity);
                InvalidUpgrade(() => plan.Verify(source));
            }
        }
    }
}
