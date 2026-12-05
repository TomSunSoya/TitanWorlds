using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Redirects the three verified GetModPlane consumers to a wide float helper so
    /// a true radius-400 planet can encode a 400.20 m foundation plane. The vanilla
    /// signed short cannot hold 40020; returning a float from the same stack shape
    /// keeps the surrounding 0.01f*scale conversion unchanged for all sizes.
    /// </summary>
    internal static class FoundationPlanePatches
    {
        private static MethodInfo _getPlane;
        private static MethodInfo _helper;
        private static int _replacedCalls;

        internal static int InstalledMethods { get; private set; }
        internal static int ReplacedCalls { get; private set; }

        internal static void Install(Harmony harmony, List<string> warnings)
        {
            MethodInfo getPlane = typeof(PlanetRawData).GetMethod("GetModPlane", new[] { typeof(int) });
            MethodInfo helper = typeof(SizePatches).GetMethod("FoundationPlaneCm", PatchHelpers.DeclaredFlags);
            MethodInfo transpiler = typeof(FoundationPlanePatches).GetMethod(nameof(Replace), PatchHelpers.DeclaredFlags);
            if (getPlane == null || helper == null || transpiler == null)
            {
                warnings.Add("foundation plane redirect could not resolve its methods");
                return;
            }
            _getPlane = getPlane;
            _helper = helper;
            _replacedCalls = 0;

            var hook = new HarmonyMethod(transpiler);
            var targets = new[]
            {
                typeof(PlanetRawData).GetMethod("QueryModifiedHeight", new[] { typeof(UnityEngine.Vector3) }),
                typeof(PlanetData).GetMethod("UpdateDirtyMeshVertices",
                    BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(int) }, null),
                typeof(PlanetModelingManager).GetMethod("ModelingPlanetMain",
                    BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(PlanetData) }, null)
            };
            int installed = 0;
            foreach (MethodInfo target in targets)
            {
                if (target == null)
                {
                    warnings.Add("foundation plane consumer was not found");
                    continue;
                }
                try
                {
                    harmony.Patch(target, transpiler: hook);
                    installed++;
                }
                catch (Exception e)
                {
                    warnings.Add("foundation plane patch skipped " + target.Name + ": " + e.GetType().Name);
                }
            }
            ReplacedCalls = _replacedCalls;
            InstalledMethods = installed;
            if (ReplacedCalls < 3)
            {
                warnings.Add("foundation plane redirect replaced only " + ReplacedCalls + " call(s)");
            }
        }

        private static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo getPlane = _getPlane ?? typeof(PlanetRawData).GetMethod("GetModPlane", new[] { typeof(int) });
            MethodInfo helper = _helper ?? PatchHelpers.DeclaredMethod(typeof(SizePatches), "FoundationPlaneCm");
            var list = new List<CodeInstruction>(instructions);
            int replaced = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (Equals(list[i].operand, getPlane) &&
                    (list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = helper;
                    replaced++;
                }
            }
            _replacedCalls += replaced;
            return list;
        }
    }
}
