using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class PavedVeinPatches
    {
        internal static void Install(Harmony harmony)
        {
            PatchHelpers.Transpiler(harmony, typeof(PlanetFactory), nameof(PlanetFactory.PlanetReformAll),
                typeof(PavedVeinPatches), nameof(AlignWholePlanetVeins));
            PatchHelpers.Postfix(harmony, typeof(PlanetFactory), nameof(PlanetFactory.Import),
                typeof(PavedVeinPatches), nameof(RestoreLegacyWholePlanetVeins));
        }

        // PlanetReformAll writes raw plane zero: (radius + 0.20) * scale.
        // The native local foundation brush places exposed ore 0.13 world units below that surface.
        private static float ExposedRadius(PlanetData planet) => IsScaledRocky(planet)
            ? (planet.radius + 0.2f) * planet.scale - 0.13f : planet.realRadius + 0.07f;

        private static bool IsScaledRocky(PlanetData planet) => planet.scale > 1f &&
            planet.type != EPlanetType.Gas && P2Runtime.CurrentContract != null;

        private static IEnumerable<CodeInstruction> AlignWholePlanetVeins(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var radius = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius));
            var sync = PatchHelpers.DeclaredMethod(typeof(GPUInstancingManager), nameof(GPUInstancingManager.SyncAllGPUBuffer));
            int heights = 0, uploads = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (i + 2 < code.Count && code[i].Calls(radius) && PatchHelpers.IsFloat(code[i + 1], 0.07f) &&
                    code[i + 2].opcode == OpCodes.Add)
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = PatchHelpers.DeclaredMethod(typeof(PavedVeinPatches), nameof(ExposedRadius));
                    code[i + 1].opcode = code[i + 2].opcode = OpCodes.Nop;
                    code[i + 1].operand = code[i + 2].operand = null;
                    heights++;
                }
                else if (code[i].Calls(sync))
                {
                    code[i].opcode = OpCodes.Ldarg_0;
                    code[i].operand = null;
                    code.Insert(++i, new CodeInstruction(OpCodes.Call,
                        PatchHelpers.DeclaredMethod(typeof(PavedVeinPatches), nameof(SyncVeins))));
                    uploads++;
                }
            }
            if (heights != 1 || uploads != 1)
                throw new InvalidOperationException("Expected one exposed vein height and one GPU upload in PlanetReformAll.");
            return code;
        }

        private static void SyncVeins(GPUInstancingManager gpu, PlanetFactory factory)
        {
            if (IsScaledRocky(factory.planet))
            {
                for (int id = 1; id < factory.veinCursor; id++)
                {
                    ref VeinData vein = ref factory.veinPool[id];
                    if (vein.id != id) continue;
                    vein.hashAddress = factory.hashSystemStatic.UpdateObjectHashAddress(vein.hashAddress, id, vein.pos, EObjectType.Vein);
                    var proto = LDB.veins.Select((int)vein.type);
                    if (proto == null) continue;
                    AlignColliders(factory.planet.physics, ref vein, proto.prefabDesc.colliders);
                    if (vein.minerCount == 0) continue;
                    Vector3 up = vein.pos.normalized;
                    if (vein.minerBaseModelId > 0)
                        gpu.AlterModel(proto.MinerBaseModelIndex, vein.minerBaseModelId, vein.minerId0, vein.pos + up * 0.1f, false);
                    if (vein.minerCircleModelId0 > 0)
                        gpu.AlterModel(proto.MinerCircleModelIndex, vein.minerCircleModelId0, vein.minerId0, vein.pos + up * 0.4f, false);
                    if (vein.minerCircleModelId1 > 0)
                        gpu.AlterModel(proto.MinerCircleModelIndex, vein.minerCircleModelId1, vein.minerId1, vein.pos + up * 0.6f, false);
                    if (vein.minerCircleModelId2 > 0)
                        gpu.AlterModel(proto.MinerCircleModelIndex, vein.minerCircleModelId2, vein.minerId2, vein.pos + up * 0.8f, false);
                    if (vein.minerCircleModelId3 > 0)
                        gpu.AlterModel(proto.MinerCircleModelIndex, vein.minerCircleModelId3, vein.minerId3, vein.pos + up, false);
                }
            }
            gpu.SyncAllGPUBuffer();
        }

        private static void AlignColliders(PlanetPhysics physics, ref VeinData vein, ColliderData[] prefabs)
        {
            // LoadingPlanetFactoryMain binds the prefabs in order and prepends each
            // handle. Match that binding instead of the whole-planet brush's +0.4
            // shortcut, which also raises oil well colliders above their saved pose.
            if (prefabs == null || vein.colliderId <= 0) return;
            Quaternion rotation = Quaternion.FromToRotation(Vector3.up, vein.pos.normalized);
            int handle = vein.colliderId;
            for (int i = prefabs.Length - 1; i >= 0 && handle > 0; i--)
            {
                ref ColliderData live = ref physics.GetColliderDataRef(handle);
                Vector3 position = vein.pos + rotation * prefabs[i].pos;
                if (PlanetPhysics.HashPhysBlock(position) != (handle >> 20))
                {
                    physics.RemoveLinkedColliderData(vein.colliderId);
                    vein.colliderId = 0;
                    foreach (var prefab in prefabs)
                        vein.colliderId = physics.AddColliderData(prefab.BindToObject(vein.id, vein.colliderId,
                            EObjectType.Vein, vein.pos, rotation));
                    return;
                }
                live.pos = position;
                handle = live.link;
            }
        }

        private static void RestoreLegacyWholePlanetVeins(PlanetFactory __instance)
        {
            PlanetData planet = __instance.planet;
            if (!IsScaledRocky(planet) || planet.modData == null || planet.modData.Length == 0) return;
            // Match the exact native whole-planet fill, then the old exposed radius.
            // Buried ore, local brush elevations and arbitrary unreformed terrain are preserved.
            foreach (byte sample in planet.modData) if (sample != 0x33) return;
            float oldRadius = planet.realRadius + 0.07f;
            float fixedRadius = ExposedRadius(planet);
            for (int id = 1; id < __instance.veinCursor; id++)
            {
                ref VeinData vein = ref __instance.veinPool[id];
                if (vein.id != id || Mathf.Abs(vein.pos.magnitude - oldRadius) > 0.001f) continue;
                vein.pos = vein.pos.normalized * fixedRadius;
                vein.hashAddress = __instance.hashSystemStatic.UpdateObjectHashAddress(vein.hashAddress, id, vein.pos, EObjectType.Vein);
            }
        }
    }
}
