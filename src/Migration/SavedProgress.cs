using System.IO;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Persistence;
using static TitanWorlds.Migration.GalaxyDependencyIndex;

namespace TitanWorlds.Migration
{
    // Supplemental logical checks after both native imports. Compare stable
    // gameplay values before the first tick and retain only the final digest.
    internal static class SavedProgress
    {
        internal static string Digest(GameData data, bool vanillaOverlay = false)
        {
            using var buffer = new MemoryStream();
            using var w = new BinaryWriter(buffer);
            w.Write(data.gameDesc.isPeaceMode);
            w.Write(data.gameDesc.isDamageEnvMode);
            w.Write(data.gameDesc.isEnvDamageMode);
            data.gameDesc.combatSettings.Export(w);
            data.history.combatSettings.Export(w);
            w.Write(data.history.techStates.Count);
            if (vanillaOverlay)
            {
                // The first read has no sidecar. Bind the verification receipt to
                // the imported research state as well as the original file bytes.
                foreach (var entry in data.history.techStates.OrderBy(e => e.Key))
                {
                    var state = entry.Value;
                    w.Write(entry.Key); w.Write(state.unlocked); w.Write(state.curLevel); w.Write(state.maxLevel);
                    w.Write(state.hashUploaded); w.Write(state.hashNeeded); w.Write(state.uPointPerHash); w.Write(state.unlockTick);
                }
            }
            w.Write(data.mainPlayer.planetId);
            var pack = data.mainPlayer.package;
            w.Write(pack.size);
            for (int i = 0; i < pack.size; i++)
            {
                var stack = pack.grids[i];
                w.Write(stack.itemId); w.Write(stack.count); w.Write(stack.inc);
            }
            w.Write(data.factoryCount);
            for (int i = 0; i < data.factoryCount; i++)
            {
                PlanetFactory f = data.factories[i];
                w.Write(f.planetId); w.Write(f.entityCount); w.Write(f.prebuildCount);
                if (vanillaOverlay) NativeFactory(w, f);
                CheckPool(f.veinPool, f.veinCursor);
                w.Write(f.veinCursor);
                for (int v = 1; v < f.veinCursor; v++)
                {
                    var vein = f.veinPool[v];
                    if (vein.id == v) { w.Write(v); w.Write((int)vein.type); w.Write(vein.amount); }
                }
                w.Write(-1);
                var bases = f.enemySystem?.bases;
                if (bases != null)
                    for (int j = 1; j < bases.cursor; j++)
                    {
                        var b = bases.buffer[j];
                        if (b == null || b.id != j) continue;
                        w.Write(b.id); w.Write(b.hiveAstroId); w.Write(b.relayId); w.Write(b.relayEnemyId);
                        b.evolve.Export(w);
                    }
                w.Write(-1);
            }
            var transport = data.galacticTransport;
            for (int i = 1; i < transport.stationCursor; i++)
            {
                var station = transport.stationPool[i];
                if (station == null || station.gid != i) continue;
                CheckPool(station.workShipDatas, station.workShipCount, first: 0);
                w.Write(i); w.Write(station.planetId); w.Write(station.workShipCount);
                for (int k = 0; k < station.workShipCount; k++)
                {
                    var ship = station.workShipDatas[k];
                    w.Write(ship.planetA); w.Write(ship.planetB); w.Write(ship.otherGId); w.Write(ship.stage);
                    w.Write(ship.itemId); w.Write(ship.itemCount); w.Write(ship.inc);
                }
                w.Write(station.storage?.Length ?? 0);
                if (station.storage == null) continue;
                foreach (var slot in station.storage)
                {
                    w.Write(slot.itemId); w.Write(slot.count); w.Write(slot.inc);
                    w.Write(slot.localOrder); w.Write(slot.remoteOrder);
                }
            }
            w.Write(-1);
            foreach (var sphere in data.dysonSpheres)
            {
                w.Write(sphere != null);
                if (sphere == null) continue;
                w.Write(sphere.starData.id); w.Write(sphere.layerCount); w.Write(sphere.rocketCursor);
                w.Write(sphere.swarm?.sailCursor ?? 0);
                foreach (var layer in sphere.layersIdBased)
                {
                    if (layer == null) continue;
                    w.Write(layer.id); w.Write(layer.orbitRadius); w.Write(layer.nodeCursor);
                    w.Write(layer.frameCursor); w.Write(layer.shellCursor);
                }
                w.Write(-1);
            }
            if (!data.gameDesc.isPeaceMode) Fog(w, data.spaceSector);
            w.Flush();
            return SnapshotJson.ToHex(SaveFileHash.Compute(buffer.ToArray()));
        }

        private static void NativeFactory(BinaryWriter w, PlanetFactory factory)
        {
            var storage = factory.factoryStorage;
            Check(storage != null && factory.powerSystem != null);
            CheckPool(storage.storagePool, storage.storageCursor);
            for (int i = 1; i < storage.storageCursor; i++)
            {
                var box = storage.storagePool[i];
                if (box == null || box.id == 0) continue;
                Check(box.id == i);
                CheckPool(box.grids, box.size, first: 0);
                w.Write(i); w.Write(box.entityId); w.Write(box.size);
                for (int k = 0; k < box.size; k++)
                {
                    var stack = box.grids[k];
                    w.Write(stack.itemId); w.Write(stack.count); w.Write(stack.inc);
                }
            }
            w.Write(-1);
            var power = factory.powerSystem;
            CheckPool(power.netPool, power.netCursor);
            for (int i = 1; i < power.netCursor; i++)
            {
                var net = power.netPool[i];
                if (net == null || net.id == 0) continue;
                Check(net.id == i);
                w.Write(i); w.Write(net.energyStored); w.Write(net.energyCapacity);
            }
            w.Write(-1);
        }

        private static void Fog(BinaryWriter w, SpaceSector space)
        {
            w.Write(space.enemyCursor);
            for (int i = 1; i < space.enemyCursor; i++)
            {
                var enemy = space.enemyPool[i];
                if (enemy.id != i) continue;
                w.Write(i); w.Write(enemy.protoId); w.Write(enemy.originAstroId);
                w.Write(enemy.astroId); w.Write(enemy.owner);
            }
            w.Write(-1);
            // The dependency analysis checks chain cycles and object pool IDs first.
            foreach (var first in space.dfHives)
                for (var hive = first; hive != null; hive = hive.nextSibling)
                {
                    w.Write(hive.hiveAstroId); w.Write(hive.hiveOrbitIndex); w.Write(hive.ticks);
                    w.Write(hive.seed); w.Write(hive.rtseed); w.Write(hive.tindersArrivingInTransit);
                    hive.evolve.Export(w);
                    hive.hatredAstros.Export(w);
                    for (int i = 1; i < hive.relays.cursor; i++)
                    {
                        var relay = hive.relays.buffer[i];
                        if (relay?.id != i) continue;
                        w.Write(i); w.Write(relay.stage); w.Write(relay.direction); w.Write(relay.hiveAstroId);
                        w.Write(relay.baseId); w.Write(relay.searchAstroId); w.Write(relay.targetAstroId);
                        w.Write(relay.dstMarkerAstroId); w.Write(relay.targetLPos.x);
                        w.Write(relay.targetLPos.y); w.Write(relay.targetLPos.z);
                    }
                    w.Write(-1);
                    for (int i = 1; i < hive.tinders.cursor; i++)
                    {
                        var seed = hive.tinders.buffer[i];
                        if (seed.id == i) seed.Export(w);
                    }
                    w.Write(-1);
                }
        }
    }
}
