using System;
using System.Collections.Generic;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class LegacyBeltAttachments
    {
        // Called once during import, before the planet's renderer and colliders
        // are created. A negative connection id denotes an unfinished prebuild.
        internal static void Restore(PlanetFactory factory, float offset, HashSet<int> movedBeltObjects,
            Action<int> refreshHash)
        {
            for (int id = 1; id < factory.entityCursor; id++)
            {
                ref EntityData entity = ref factory.entityPool[id];
                if (entity.id != id) continue;
                bool moveOrigin;
                if (entity.inserterId > 0)
                {
                    ref InserterComponent arm = ref factory.factorySystem.inserterPool[entity.inserterId];
                    ref InserterPose end = ref factory.factorySystem.inserterPosePool[entity.inserterId];
                    // DSP stores the pick end on the entity, the delivery end on the inserter.
                    moveOrigin = movedBeltObjects.Contains(arm.pickTarget) ||
                        IsBeltConnection(factory, id, 1, movedBeltObjects);
                    if (movedBeltObjects.Contains(arm.insertTarget) || IsBeltConnection(factory, id, 0, movedBeltObjects))
                        end.pos2 += end.pos2.normalized * offset;
                }
                else
                    moveOrigin = IsBeltAttachment(entity.modelIndex);

                if (!moveOrigin) continue;
                Vector3 shift = entity.pos.normalized * offset;
                entity.pos += shift;
                entity.alt = entity.pos.magnitude;
                ref SignData sign = ref factory.entitySignPool[id];
                if (sign.x != 0 || sign.y != 0 || sign.z != 0)
                {
                    sign.x += shift.x;
                    sign.y += shift.y;
                    sign.z += shift.z;
                }
                if (entity.powerConId > 0)
                {
                    ref PowerConsumerComponent consumer = ref factory.powerSystem.consumerPool[entity.powerConId];
                    consumer.plugPos += consumer.plugPos.normalized * offset;
                    consumer.plugAlt = consumer.plugPos.magnitude;
                }
                if (entity.turretId > 0)
                {
                    ref TurretComponent turret = ref factory.defenseSystem.turrets.buffer[entity.turretId];
                    float muzzleHeight = PlanetFactory.PrefabDescByModelIndex[entity.modelIndex].turretMuzzleY;
                    turret.muzzleWPos = turret.CalculateMuzzleWorldPosition(muzzleHeight, ref entity);
                }
                refreshHash(id);
            }

            for (int id = 1; id < factory.prebuildCursor; id++)
            {
                ref PrebuildData prebuild = ref factory.prebuildPool[id];
                if (prebuild.id != id) continue;
                PrefabDesc desc = Descriptor(prebuild.modelIndex);
                if (desc == null) continue;
                bool moveOrigin;
                bool moveEnd;
                if (desc.isInserter)
                {
                    moveOrigin = IsBeltConnection(factory, -id, 1, movedBeltObjects);
                    moveEnd = IsBeltConnection(factory, -id, 0, movedBeltObjects);
                }
                else
                {
                    // Ghost monitors do not necessarily have a stored connection:
                    // vanilla discovers their belt only when construction finishes.
                    moveOrigin = moveEnd = desc.addonType == EAddonType.Belt;
                }
                if (moveEnd) prebuild.pos2 += prebuild.pos2.normalized * offset;
                if (!moveOrigin) continue;
                prebuild.pos += prebuild.pos.normalized * offset;
                refreshHash(-id);
            }
        }

        private static bool IsBeltConnection(PlanetFactory factory, int objectId, int slot, HashSet<int> moved)
        {
            factory.ReadObjectConn(objectId, slot, out _, out int neighbor, out _);
            return moved.Contains(neighbor);
        }

        private static bool IsBeltAttachment(int model) => Descriptor(model)?.addonType == EAddonType.Belt;

        private static PrefabDesc Descriptor(int model)
        {
            var descriptors = PlanetFactory.PrefabDescByModelIndex;
            return descriptors != null && (uint)model < (uint)descriptors.Length ? descriptors[model] : null;
        }
    }
}
