using System;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class LegacyFactoryBlueprintHeights
    {
        private const float LayerHeight = 1.3333333f;

        // Upgrading an old save lifts its belts, but leaves its existing machines
        // where they were built. Export those machines relative to their own datum
        // so that a copied factory sits on the destination planet's build plane.
        internal static void AfterCopy(BlueprintData _blueprintData, PlanetData _planet, int[] _objIds, int _objCount)
        {
            float offset = BuildSurfacePlane.Offset(_planet);
            var buildings = _blueprintData?.buildings;
            if (offset <= 0 || buildings == null || buildings.Length != _objCount || _objCount == 0) return;
            var factory = _planet.factory;
            float oldPlane = _planet.realRadius + 0.2f;
            float correction = offset / LayerHeight;
            for (int i = 0; i < buildings.Length; i++)
            {
                BlueprintBuilding building = buildings[i];
                if (building == null || building.index != i || building.areaIndex < 0) continue;
                int source = _objIds[i];
                var desc = PlanetFactory.PrefabDescByModelIndex[building.modelIndex];
                if (desc.isInserter)
                {
                    factory.ReadObjectConn(source, 1, out _, out int pick, out _);
                    factory.ReadObjectConn(source, 0, out _, out int delivery, out _);
                    if (OnOldMachineBase(factory, pick, oldPlane)) building.localOffset_z += correction;
                    if (OnOldMachineBase(factory, delivery, oldPlane)) building.localOffset_z2 += correction;
                }
                else if (OnOldMachineBase(factory, source, oldPlane))
                {
                    building.localOffset_z += correction;
                    building.localOffset_z2 += correction;
                }
            }
        }

        private static bool OnOldMachineBase(PlanetFactory factory, int id, float oldPlane)
        {
            // Typical machines need one lookup. For a stacked storage, splitter
            // or lab, verify the native lap joint at each floor down to its base.
            // DSP itself bounds traversal of these object connections at 256.
            for (int depth = 0; depth < 256 && TryPose(factory, id, out var desc, out var pos, out _); depth++)
            {
                if (desc.isBelt || desc.isInserter || desc.addonType != EAddonType.None ||
                    desc.oilMiner || desc.minerType != EMinerType.None || desc.geothermal) return false;
                if (Math.Abs(pos.magnitude - oldPlane) < 0.001f) return true;
                if (!desc.multiLevel) return false;
                factory.ReadObjectConn(id, 14, out bool output, out int lower, out int lowerSlot);
                if (output || lowerSlot != 15 || !TryPose(factory, lower, out var baseDesc, out var basePos, out var rotation) ||
                    !baseDesc.multiLevel || (pos - (basePos + rotation * baseDesc.lapJoint)).sqrMagnitude > 0.000001f)
                    return false;
                id = lower;
            }
            return false;
        }

        private static bool TryPose(PlanetFactory factory, int id, out PrefabDesc desc, out Vector3 pos, out Quaternion rot)
        {
            desc = null;
            pos = default;
            rot = default;
            int model;
            if (id > 0 && id < factory.entityCursor && factory.entityPool[id].id == id)
            {
                ref EntityData entity = ref factory.entityPool[id];
                pos = entity.pos;
                rot = entity.rot;
                model = entity.modelIndex;
            }
            else if (id < 0 && id > -factory.prebuildCursor && factory.prebuildPool[-id].id == -id)
            {
                ref PrebuildData ghost = ref factory.prebuildPool[-id];
                pos = ghost.pos;
                rot = ghost.rot;
                model = ghost.modelIndex;
            }
            else return false;
            var descriptors = PlanetFactory.PrefabDescByModelIndex;
            if (descriptors == null || (uint)model >= (uint)descriptors.Length) return false;
            desc = descriptors[model];
            return desc != null;
        }
    }
}
