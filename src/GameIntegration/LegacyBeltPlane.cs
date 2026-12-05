using System.Collections.Generic;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class LegacyBeltPlane
    {
        // GameData.Import reads every saved factory before returning to the load menu.
        // Mark the paired save when any populated factory uses the new surface datum.
        internal static bool HasScaledFactory(GameData data)
        {
            for (int i = 0; i < data.factoryCount; i++)
            {
                PlanetFactory factory = data.factories[i];
                if ((factory.entityCount > 0 || factory.prebuildCount > 0) && BuildSurfacePlane.Offset(factory.planet) > 0f)
                    return true;
            }
            return false;
        }

        internal static void AfterImport(PlanetFactory __instance)
        {
            if (!P2Runtime.ImportingLegacyBuildPlane) return;
            float offset = BuildSurfacePlane.Offset(__instance.planet);
            if (offset <= 0f) return;
            Restore(__instance, offset);
        }

        // Called before local render batches, models and colliders are created. Path
        // geometry is serialized independently from the belt pivots. Keep its samples,
        // cargo buffer indices, turns and native layer spacing when shifting the datum.
        internal static void Restore(PlanetFactory factory, float offset)
        {
            var moved = new HashSet<int>();
            for (int id = 1; id < factory.entityCursor; id++)
            {
                ref EntityData entity = ref factory.entityPool[id];
                if (entity.id != id || entity.beltId <= 0) continue;
                Vector3 delta = entity.pos.normalized * offset;
                entity.pos += delta;
                entity.alt = entity.pos.magnitude;
                ref SignData sign = ref factory.entitySignPool[id];
                if (sign.x != 0f || sign.y != 0f || sign.z != 0f)
                {
                    sign.x += delta.x;
                    sign.y += delta.y;
                    sign.z += delta.z;
                }
                moved.Add(id);
                RefreshHash(id);
            }
            for (int id = 1; id < factory.prebuildCursor; id++)
            {
                ref PrebuildData ghost = ref factory.prebuildPool[id];
                if (ghost.id != id || !PlanetFactory.PrefabDescByModelIndex[ghost.modelIndex].isBelt) continue;
                ghost.pos += ghost.pos.normalized * offset;
                ghost.pos2 += ghost.pos2.normalized * offset;
                moved.Add(-id);
                RefreshHash(-id);
            }

            CargoTraffic traffic = factory.cargoTraffic;
            for (int id = 1; id < traffic.pathCursor; id++)
            {
                CargoPath path = traffic.pathPool[id];
                if (path == null || path.id != id) continue;
                for (int i = 0; i < path.pathLength; i++)
                    path.pointPos[i] += path.pointPos[i].normalized * offset;
                // CargoContainer.Import restores item stacks. Their poses come from
                // these samples, including cargo on paused or fully backed-up belts.
                path.PresentCargos();
            }
            LegacyBeltAttachments.Restore(factory, offset, moved, RefreshHash);
            if (moved.Count != 0)
            {
                ScaledLancerFacilityPatches.Invalidate(factory);
                TitanWorldsPlugin.SafeLogInfo($"TW_BELT_PLANE_RESTORED planet={factory.planet.id} belts={moved.Count} offset={offset}");
            }

            void RefreshHash(int objectId)
            {
                if (objectId > 0)
                {
                    ref EntityData item = ref factory.entityPool[objectId];
                    item.simpleHash.InitHashBits(item.pos.x, item.pos.y, item.pos.z);
                    item.hashAddress = factory.hashSystemStatic.UpdateObjectHashAddress(item.hashAddress, objectId, item.pos, EObjectType.None);
                }
                else
                {
                    int id = -objectId;
                    ref PrebuildData item = ref factory.prebuildPool[id];
                    item.hash.InitHashBits(item.pos.x, item.pos.y, item.pos.z);
                    item.hashAddress = factory.hashSystemStatic.UpdateObjectHashAddress(item.hashAddress, id, item.pos, EObjectType.Prebuild);
                }
            }
        }
    }
}
