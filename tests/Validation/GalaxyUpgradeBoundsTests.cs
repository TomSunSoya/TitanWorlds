using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using TitanWorlds.Migration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static T EmptyNative<T>() where T : class =>
            (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        private static void InvalidReference(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Incomplete native data passed migration checks.");
        }

        private static void UpgradeCombatBounds()
        {
            var space = EmptyNative<SpaceSector>();
            var index = new GalaxyDependencyIndex(new[] { 1, 1, 1 });
            void Collect() => CombatReferences.Collect(space, index);
            Collect(); // Optional pools can be absent.
            var ruins = space.spaceRuins = new DataPool<SpaceRuinData> { cursor = 1, buffer = null };
            Collect();
            ruins.cursor = -1;
            InvalidReference(Collect);
            ruins.cursor = 2;
            InvalidReference(Collect);
            ruins.buffer = new SpaceRuinData[2];
            ruins.buffer[1] = new SpaceRuinData { id = 1, astroId = 201 };
            ruins.cursor = 3;
            InvalidReference(Collect);
            Require(index.Get(2).Classify() == Eligibility.Full);
            ruins.cursor = 2;
            space.skillSystem = EmptyNative<SkillSystem>();
            var shots = space.skillSystem.generalProjectiles = EmptyNative<DataPoolRenderer<GeneralProjectile>>();
            shots.cursor = 2;
            InvalidReference(Collect);
            shots.buffer = new GeneralProjectile[2];
            shots.buffer[1] = new GeneralProjectile { id = 1, astroId = 301 };
            Collect();
            Require(index.Get(2).Reasons == Protection.Combat && index.Get(3).Reasons == Protection.Combat);
        }

        private static void UpgradeHiveBounds()
        {
            var hive = EmptyNative<EnemyDFHiveSystem>();
            var index = new GalaxyDependencyIndex(new[] { 1, 1 });
            void Read() => SavedGalaxyAnalyzer.ReadHive(index, hive, 2);
            InvalidReference(Read);
            var relays = hive.relays = new ObjectPool<DFRelayComponent> { cursor = 1, buffer = null };
            InvalidReference(Read);
            var seeds = hive.tinders = new DataPool<DFTinderComponent> { cursor = 1, buffer = null };
            InvalidReference(Read);
            var units = hive.units = new DataPool<EnemyUnitComponent> { cursor = 1, buffer = null };
            Read();
            relays.cursor = 2;
            InvalidReference(Read);
            relays.buffer = new DFRelayComponent[1];
            InvalidReference(Read);
            relays.cursor = 1;
            seeds.cursor = 2;
            InvalidReference(Read);
            seeds.buffer = new DFTinderComponent[1];
            InvalidReference(Read);
            seeds.cursor = 1;
            units.cursor = 2;
            InvalidReference(Read);
            units.buffer = new EnemyUnitComponent[1];
            InvalidReference(Read);
            units.cursor = -1;
            InvalidReference(Read);
            units.cursor = 1;
            Read();
        }

        private static GameData UpgradeSnapshot()
        {
            var star = new StarData { id = 1, index = 0, planetCount = 2 };
            star.planets = new[] { new PlanetData { id = 101, star = star }, new PlanetData { id = 102, star = star } };
            var data = new GameData
            {
                galaxy = new GalaxyData { stars = new[] { star }, starCount = 1 },
                gameDesc = new GameDesc { isPeaceMode = true },
                history = EmptyNative<GameHistoryData>(),
                dysonSpheres = new DysonSphere[1],
                galacticTransport = EmptyNative<GalacticTransport>()
            };
            data.history.featureKeys = new HashSet<int>();
            data.history.techStates = new Dictionary<int, TechState>();
            var player = EmptyNative<Player>();
            typeof(GameData).GetProperty(nameof(GameData.mainPlayer)).SetValue(data, player);
            typeof(Player).GetProperty(nameof(Player.package)).SetValue(player, EmptyNative<StorageComponent>());
            return data;
        }

        private static P2Contract UpgradeSnapshotWorld() => new P2Contract
        {
            Stars = new[] { new StarContract { Bodies = new BodyContract[2] } }
        };

        private static void UpgradeGalaxyBounds()
        {
            var data = UpgradeSnapshot();
            var world = UpgradeSnapshotWorld();
            void Capture() => SavedGalaxyAnalyzer.Capture(data, world);
            Capture();
            var star = data.galaxy.stars[0];
            var planets = star.planets;
            data.galaxy.stars[0] = null;
            InvalidReference(Capture);
            data.galaxy.stars[0] = star;
            star.planets = null;
            InvalidReference(Capture);
            star.planets = planets;
            // A false vegetation flag must not hide a missing later planet from the first pass.
            planets[0].vegeCollectionActive = false;
            planets[1] = null;
            InvalidReference(Capture);
            planets[0].vegeCollectionActive = true;
            InvalidReference(Capture);
            data.galaxy.stars = null;
            InvalidReference(Capture);
        }

        private static void UpgradeVeinBounds()
        {
            var data = UpgradeSnapshot();
            var factory = EmptyNative<PlanetFactory>();
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, data.galaxy.stars[0].planets[0]);
            data.factories = new[] { factory };
            data.factoryCount = 1;
            string Digest() => SavedProgress.Digest(data);
            factory.veinCursor = 1;
            string empty = Digest();
            factory.veinCursor = -1;
            InvalidReference(() => Digest());
            factory.veinCursor = 2;
            InvalidReference(() => Digest());
            factory.veinPool = new VeinData[1];
            InvalidReference(() => Digest());
            factory.veinPool = new VeinData[2];
            factory.veinPool[1] = new VeinData { id = 1, type = EVeinType.Iron, amount = 10 };
            string before = Digest();
            factory.veinPool[1].amount++;
            Require(before != Digest());
            factory.veinCursor = 1;
            Require(empty == Digest());
        }

        private static void UpgradeShipBounds()
        {
            var data = UpgradeSnapshot();
            var world = UpgradeSnapshotWorld();
            var station = new StationComponent { gid = 1, planetId = 101 };
            data.galacticTransport.stationPool = new[] { null, station };
            data.galacticTransport.stationCursor = 2;
            GalaxyDependencyIndex Capture() => SavedGalaxyAnalyzer.Capture(data, world);
            string Digest() => SavedProgress.Digest(data);
            void Reject()
            {
                InvalidReference(() => Capture());
                InvalidReference(() => Digest());
            }
            string empty = Digest();
            Require(Capture().Get(1).Links.Count == 0);
            station.workShipCount = -1;
            Reject();
            station.workShipCount = 1;
            Reject();
            station.workShipDatas = Array.Empty<ShipData>();
            Reject();
            station.workShipDatas = new[] { new ShipData { planetA = 101, planetB = 102, itemCount = 4 } };
            Require((Capture().Get(1).Reasons & Protection.Transit) != 0);
            string before = Digest();
            station.workShipDatas[0].itemCount++;
            Require(before != Digest());
            station.workShipCount = 0;
            Require(empty == Digest());
        }
    }
}
