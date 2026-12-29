using System;
using System.IO;
using System.Linq;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static void UpgradeVegetationDefault()
        {
            var planet = new PlanetData { id = 101 };
            var other = new PlanetData { id = 201 };
            var galaxy = new GalaxyData { starCount = 2, stars = new[] {
                new StarData { planetCount = 1, planets = new[] { planet } },
                new StarData { planetCount = 1, planets = new[] { other } } } };
            galaxy.SetVegetationCollectionActive();
            Require(SavedGalaxyAnalyzer.CollectionActiveEverywhere(galaxy) &&
                !SavedGalaxyAnalyzer.HasSurfaceProgress(planet, true));
            other.vegeCollectionActive = false;
            Require(!SavedGalaxyAnalyzer.CollectionActiveEverywhere(galaxy) &&
                SavedGalaxyAnalyzer.HasSurfaceProgress(planet, false));
            planet.modData = new byte[] { 0, 1, 0 };
            Require(SavedGalaxyAnalyzer.HasSurfaceProgress(planet, true));
            var source = Generate(UpgradeDraft(GenerationMode.Simple, 4, false), null);
            var plan = PlanFor(source);
            var edit = plan.Current(2);
            edit.Planets = new PlanetTree();
            edit.Planets.Add(0, false, 2);
            plan.Select(edit);
            var target = plan.Prepare();
            var table = new ScanSection();
            table.Vegetation.UnionWith(ScanSection.Ids(source));
            var selected = new System.Collections.Generic.HashSet<int> { 2 };
            table.BeginRebuild(source, target, selected);
            Require(table.Vegetation.SetEquals(ScanSection.Ids(target)) && !table.Vegetation.Contains(202));
            table.BeginRebuild(target, source, selected);
            Require(table.Vegetation.SetEquals(ScanSection.Ids(source)) && table.Vegetation.Contains(202));
            table.Vegetation.Remove(101);
            InvalidUpgrade(() => table.BeginRebuild(source, target, selected));
        }

        private static void UpgradeNativeScan()
        {
            var p = new PlanetData
            {
                id = 201, scanned = true, landPercent = .25f, veinBiasVector = new Vector3(1f, 2f, 3f),
                birthPoint = new Vector3(0, 200, 0), birthResourcePoint0 = new Vector3(2, 3, 4),
                birthResourcePoint1 = new Vector3(5, 6, 7),
                veinGroups = new[] { default, new VeinGroup { type = EVeinType.Oil, count = 1, amount = 100,
                    pos = new Vector3(0, 1, 0) } }
            };
            using var raw = new MemoryStream();
            using var writer = new BinaryWriter(raw);
            p.ExportScannedData(writer);
            writer.Flush();
            Require(raw.Length == 92);
            var scans = new ScanSection();
            scans.Scans.Add(p.id, raw.ToArray());
            var ids = new[] { 101, 201, 202 };
            var copy = ScanSection.Parse(scans.Encode(ids), ids);
            using var input = new MemoryStream(copy.Scans[201]);
            var restored = new PlanetData { id = 201 };
            restored.ImportScannedData(new BinaryReader(input));
            Require(input.Position == input.Length && restored.scanned && restored.veinGroups[1].amount == 100 &&
                restored.veinBiasVector.y == 2 && restored.birthResourcePoint1.z == 7 && restored.landPercent == .25f);
            ScanRebuilder.Validate(restored, new BodyContract { IncludeVeins = 1u << (int)EVeinType.Oil });
            InvalidUpgrade(() => ScanRebuilder.Validate(restored, new BodyContract { ExcludeVeins = 1u << (int)EVeinType.Oil }));
            InvalidUpgrade(() => ScanRebuilder.Validate(restored, new BodyContract { IncludeVeins = 1u << (int)EVeinType.Iron }));
            restored.landPercent = float.NaN;
            InvalidUpgrade(() => ScanRebuilder.Validate(restored, new BodyContract()));
        }

        private static void UpgradeNativeFog()
        {
            var index = new GalaxyDependencyIndex(new[] { 3, 3, 2, 2, 4, 5, 6 });
            var hive = (EnemyDFHiveSystem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(EnemyDFHiveSystem));
            hive.hiveAstroId = 1000009;
            hive.relays = new ObjectPool<DFRelayComponent>();
            hive.tinders = new DataPool<DFTinderComponent>();
            hive.units = new DataPool<EnemyUnitComponent>();
            hive.relays.buffer = new DFRelayComponent[4];
            hive.relays.cursor = 4;
            hive.relays.buffer[1] = new DFRelayComponent { id = 1, hiveAstroId = 1000009, stage = -2, searchAstroId = 301 };
            hive.relays.buffer[2] = new DFRelayComponent { id = 2, hiveAstroId = 1000009, targetAstroId = 401, dstMarkerAstroId = 501 };
            hive.relays.buffer[3] = new DFRelayComponent { id = 0, targetAstroId = 101 };
            hive.tinders.buffer = new DFTinderComponent[2];
            hive.tinders.cursor = 2;
            hive.tinders.buffer[1] = new DFTinderComponent { id = 1, originHiveAstroId = 1000009, targetHiveAstroId = 1000041 };
            hive.units.buffer = new EnemyUnitComponent[2];
            hive.units.cursor = 2;
            hive.units.buffer[1] = new EnemyUnitComponent { id = 1, assaults = new TargetQueue { count = 1, targetAstroId = 701 } };
            index.Hive(2, 1000009, 0, 0);
            index.Hive(6, 1000041, 0, 1);
            SavedGalaxyAnalyzer.ReadHive(index, hive, 2);
            index.VerifyArrivals();
            Require(index.Get(1).Reasons == Protection.Birth);
            Require(index.Get(2).Relays == 2 && index.Get(2).Tinders == 1);
            Require(index.Hosts.Skip(1).All(h => h.Classify() == Eligibility.Busy));
            hive.relays.buffer[1].id = 3;
            InvalidUpgrade(() => SavedGalaxyAnalyzer.ReadHive(index, hive, 2));
        }

        private static void UpgradeNativeMixed() => UpgradeNativeMixed(Draft());

        private static void UpgradeNativeSingle()
        {
            UpgradeNativeMixed(UpgradeDraft(GenerationMode.Simple, 4, false));
            UpgradeNativeMixed(UpgradeDraft(GenerationMode.Expert, 1, false));
            UpgradeNativeMixed(UpgradeDraft(GenerationMode.Master, 3, false));
        }

        private static void UpgradeNativeMixed(NewGameSettings settings)
        {
            foreach (bool combat in new[] { false, true })
            {
                var source = Generate(settings, null, combat);
                var plan = PlanFor(source);
                HostEdit structural = plan.Current(2);
                structural.Planets = new PlanetTree();
                var primary = structural.Planets.Add(0, false, 4);
                structural.Planets.Add(primary.Key, false, 2);
                if (plan.AllowStellarEdits)
                {
                    structural.Resize(2);
                    structural.Members[1] = StarChoice.M;
                }
                plan.Select(structural);
                HostEdit local = plan.Current(3);
                local.Planets.Nodes.First(b => !b.Giant).IncludeVeins = 1u << (int)EVeinType.Oil;
                plan.Select(local);
                if (combat) plan.Index.Hive(3, 1000017, 0, 0);
                P2Contract target = plan.Prepare();
                var desc = Desc(settings);
                var galaxy = GalacticCentralContractTests.NativeHosts(desc);
                desc.isPeaceMode = !combat;
                try
                {
                    foreach (var host in galaxy.stars)
                    {
                        bool restoring = !plan.Changes.ContainsKey(host.id);
                        var group = CentralMultiStarRuntime.Prepare(galaxy, host, desc, target, restoring);
                        StarContract star = target.Stars[host.index];
                        if (!restoring)
                        {
                            GalacticCentralContractTests.SettlePlanetFixture(target.LayoutFor(host.index), host,
                                group?.Contract, star, target.UsesDesignerDysonLimitsFor(host.id));
                            if (combat) star.HiveOrbits = CombatHiveOrbitPlanner.Plan(host.id, settings.Seed, host.seed,
                                group?.Contract.TotalMass ?? host.mass, host.orbitScaler,
                                CombatHiveOrbitPlanner.NativeLocalReachAu, Array.Empty<CombatRadialBand>(), StarGen.hiveOrbitRadius);
                        }
                        CentralMultiStarRuntime.Finish(galaxy, group, star, target, restoring);
                    }
                    plan.Verify(target);
                    Stamp(target);
                    var restored = MigrationPlan.Clone(target);
                    plan.Verify(restored);
                    Require(restored.Stars[1].Bodies.Length == 2 && restored.Stars[1].Bodies[1].IsMoon);
                    if (plan.AllowStellarEdits) Require(restored.Galactic.ForHost(2).Count == 2);
                    else
                    {
                        Require(restored.Galactic == null && restored.Master == null);
                        var sphere = (DysonSphere)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
                        sphere.starData = galaxy.stars[1];
                        CentralDysonIntegration.ApplyDesignedSingle(sphere, restored);
                        var limits = CentralDysonIntegration.SingleOrbitLimits(sphere.starData, restored.Stars[1]);
                        Require(sphere.minOrbitRadius == limits.Minimum && sphere.maxOrbitRadius == limits.Maximum &&
                            sphere.defOrbitRadius == limits.Default);
                        sphere.starData = galaxy.stars[2];
                        sphere.defOrbitRadius = 7321;
                        CentralDysonIntegration.ApplyDesignedSingle(sphere, restored);
                        Require(sphere.defOrbitRadius == 7321);
                    }
                    Require(restored.Stars[2].Bodies.Any(b => b.IncludeVeins != 0));
                    Require(restored.Upgrades.Hosts[3].PreserveHives == combat);
                    Require(restored.UsesDesignerDysonLimitsFor(2) && !restored.UsesDesignerDysonLimitsFor(3));
                    Generate(settings, restored, combat);
                }
                finally { CentralMultiStarRuntime.Unregister(galaxy); }
            }
        }
    }
}
