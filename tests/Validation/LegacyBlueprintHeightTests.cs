using System;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class LegacyBlueprintHeightTests
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void CopyMixedFactory()
        {
            var oldContract = P2Runtime.CurrentContract;
            var oldDescriptors = PlanetFactory.PrefabDescByModelIndex;
            try
            {
                P2Runtime.CurrentContract = new P2Contract();
                var normal = NewDescriptor();
                normal.multiLevel = true;
                normal.lapJoint = new Vector3(0, 4, 0);
                var belt = NewDescriptor();
                belt.isBelt = true;
                var arm = NewDescriptor();
                arm.isInserter = true;
                var well = NewDescriptor();
                well.minerType = EMinerType.Oil;
                PlanetFactory.PrefabDescByModelIndex = new[] { null, normal, belt, arm, well };

                var planet = new PlanetData { radius = 200, scale = 5, type = EPlanetType.Desert };
                var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
                planet.factory = factory;
                factory.entityPool = new EntityData[9];
                factory.entityCursor = 9;
                factory.entityConnPool = new int[9 * 16];
                factory.prebuildCursor = 2;
                factory.prebuildPool = new PrebuildData[2];
                factory.prebuildConnPool = new int[2 * 16];
                int[] models = { 1, 2, 3, 1, 1, 4, 1, 1 };
                float[] heights = { 1000.2f, 1001, 1001, 1001, 1000.5f, 1000.2f, 1004.2f, 1004.5f };
                int[] ids = { 1, 2, 3, 4, 5, 6, 7, 8, -1 };
                var blue = new BlueprintData { buildings = new BlueprintBuilding[ids.Length] };
                for (int i = 0; i < models.Length; i++)
                {
                    factory.entityPool[i + 1] = new EntityData { id = i + 1, modelIndex = (short)models[i],
                        pos = new Vector3(0, heights[i], 0), rot = Quaternion.identity };
                    blue.buildings[i] = Created(i, models[i], heights[i], heights[i]);
                }
                factory.prebuildPool[1] = new PrebuildData { id = 1, modelIndex = 3, pos = new Vector3(0, 1001, 0) };
                factory.WriteObjectConn(3, 0, true, 1, 4);
                factory.WriteObjectConn(3, 1, false, 2, 5);
                factory.WriteObjectConn(-1, 1, false, 1, 6);
                factory.WriteObjectConn(-1, 0, true, 2, 7);
                factory.WriteObjectConn(7, 14, false, 1, 15);
                factory.WriteObjectConn(8, 14, false, 5, 15);
                blue.buildings[2] = Created(2, 3, 1001, 1001.2f);
                blue.buildings[8] = Created(8, 3, 1001.2f, 1001);

                LegacyFactoryBlueprintHeights.AfterCopy(blue, planet, ids, ids.Length);
                foreach (float scale in new[] {1f, 3f, 5f})
                {
                    float target = 200.2f * scale;
                    void CheckHeight(float z, float above)
                    {
                        float placed = target + z * 1.3333333f;
                        if (Math.Abs(placed - (target + above)) > 0.001f)
                            throw new InvalidOperationException($"Unexpected copied height at {scale}x: {placed}.");
                    }
                    CheckHeight(blue.buildings[0].localOffset_z, 0f);  // old ground machine
                    CheckHeight(blue.buildings[1].localOffset_z, 0f);  // migrated belt
                    CheckHeight(blue.buildings[2].localOffset_z, 0f);
                    CheckHeight(blue.buildings[2].localOffset_z2, 1f); // delivery machine socket
                    CheckHeight(blue.buildings[3].localOffset_z, 0f);  // new machine
                    CheckHeight(blue.buildings[4].localOffset_z, -0.5f);
                    CheckHeight(blue.buildings[5].localOffset_z, -0.8f); // oil well
                    CheckHeight(blue.buildings[6].localOffset_z, 4f); // verified old stack
                    CheckHeight(blue.buildings[7].localOffset_z, 3.5f);
                    CheckHeight(blue.buildings[8].localOffset_z, 1f); // unfinished pick from machine
                    CheckHeight(blue.buildings[8].localOffset_z2, 0f);
                }
                if (factory.entityPool[1].pos.y != 1000.2f) throw new InvalidOperationException("Copy moved the source.");
            }
            finally
            {
                PlanetFactory.PrefabDescByModelIndex = oldDescriptors;
                P2Runtime.CurrentContract = oldContract;
            }
        }

        private static PrefabDesc NewDescriptor() => (PrefabDesc)RuntimeHelpers.GetUninitializedObject(typeof(PrefabDesc));
        private static BlueprintBuilding Created(int index, int model, float start, float end) => new BlueprintBuilding
        {
            index = index, areaIndex = 0, modelIndex = (short)model,
            localOffset_z = (start - 1001f) / 1.3333333f, localOffset_z2 = (end - 1001f) / 1.3333333f
        };
    }
}
