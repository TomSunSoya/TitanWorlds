using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    // Installed only by LoadingPerformance on the verified game assembly.
    internal static class DenseFactoryPerformance
    {
        internal static System.Collections.IList Labels(CodeInstruction instruction) =>
            (System.Collections.IList)PatchHelpers.DeclaredField(typeof(CodeInstruction), "labels").GetValue(instruction);

        internal static int Install(Harmony harmony)
        {
            var type = typeof(DenseFactoryPerformance);
            PatchHelpers.Prefix(harmony, typeof(PlanetFactory), nameof(PlanetFactory.LocalizeEntities),
                type, nameof(Localization));
            PatchHelpers.Transpiler(harmony, typeof(PlanetFactory), nameof(PlanetFactory.CreateEntityDisplayComponents),
                type, nameof(BatchDisplay));
            return 2 + FactoryUploads.Install(harmony) + ProductionSteps.Install(harmony);
        }

        internal static bool Foreign(MethodBase method) =>
            Harmony.GetPatchInfo(method)?.Owners.Any(owner => owner != TitanWorldsPlugin.Guid) == true;

        // The native stage 8 sync follows creation of all models in stage 4.
        // Ordinary building, previews and late additions still upload immediately.
        private static bool UploadImmediately(PlanetFactory factory)
        {
            var p = factory.planet;
            return p == null || !p.factoryLoading || p.factoryLoaded || p.factingCompletedStage != 3 ||
                p.factory != factory || p != GameMain.localPlanet || !LoadingPerformance.Owns(p) ||
                GameMain.gpuiManager?.activeFactory != factory;
        }

        private static IEnumerable<CodeInstruction> BatchDisplay(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var add = PatchHelpers.DeclaredMethod(typeof(GPUInstancingManager), "AddModel", typeof(int),
                typeof(int), typeof(UnityEngine.Vector3), typeof(UnityEngine.Quaternion), typeof(bool));
            int i = code.FindIndex(c => c.Calls(add));
            if (i > 0 && code.Count(c => c.Calls(add)) == 1 && code[i - 1].opcode == OpCodes.Ldc_I4_1)
            {
                code[i - 1].opcode = OpCodes.Ldarg_0;
                code[i - 1].operand = null;
                code.Insert(i, new CodeInstruction(OpCodes.Call,
                    PatchHelpers.DeclaredMethod(typeof(DenseFactoryPerformance), nameof(UploadImmediately))));
            }
            return code;
        }

        internal static bool InertSurface(PlanetFactory factory)
        {
            var p = factory.planet;
            var mods = p?.modData;
            if (p == null || p.data == null || p.type == EPlanetType.Gas || mods == null ||
                mods.Length == 0 || mods.Length * 2 != p.data.dataLength || mods != p.data.modData ||
                factory.vegePool == null || factory.veinPool == null ||
                factory.vegeCursor < 1 || factory.vegeCursor > factory.vegePool.Length ||
                factory.veinCursor < 1 || factory.veinCursor > factory.veinPool.Length) return false;
            // Both packed vertices must already have level 3 on plane 0. A single
            // exposed vein can move its collider or consume randomness, so fall back.
            foreach (byte value in mods) if (value != 0x33) return false;
            for (int i = 1; i < factory.vegeCursor; i++)
                if (factory.vegePool[i].id != 0) return false;
            float radius = p.realRadius;
            for (int i = 1; i < factory.veinCursor; i++)
            {
                ref var v = ref factory.veinPool[i];
                if (v.id != 0 && !(v.pos.magnitude <= radius)) return false;
            }
            return true;
        }

        private static bool CanOmitFlatten(PlanetFactory factory)
        {
            var p = factory.planet;
            return p != null && p.factoryLoading && !p.factoryLoaded && p.factingCompletedStage == 8 &&
                p.factory == factory && p == GameMain.localPlanet && LoadingPerformance.Owns(p) &&
                !Foreign(PatchHelpers.DeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.FlattenTerrain))) &&
                InertSurface(factory);
        }

        private static bool Localization(PlanetFactory __instance)
        {
            var f = __instance;
            if (!CanOmitFlatten(f)) return true;
            bool begun = false;
            for (int i = 1; i < f.entityCursor; i++)
            {
                ref var entity = ref f.entityPool[i];
                if (entity.id != i || entity.localized) continue;
                if (!begun)
                {
                    f.BeginFlattenTerrain();
                    begun = true;
                }
                entity.localized = true;
            }
            if (begun) f.EndFlattenTerrain();
            return false;
        }
    }
}
