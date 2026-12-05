using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Keep the native belt dots' shader cutoff at the active build plane.</summary>
    internal static class BeltPreviewGizmoPatches
    {
        private const string RadiusUniform = "_Global_Planet_Radius";
        private static MaterialPropertyBlock _properties;
        private static int _radiusId;

        internal static int Install(Harmony harmony)
        {
            PatchHelpers.Transpiler(harmony, typeof(ConnGizmoRenderer), nameof(ConnGizmoRenderer.Draw),
                typeof(BeltPreviewGizmoPatches), nameof(UseBeltClipPlane));
            return 1;
        }

        private static IEnumerable<CodeInstruction> UseBeltClipPlane(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var renderer = typeof(ConnGizmoRenderer);
            FieldInfo major = PatchHelpers.DeclaredField(renderer, "mat_0");
            FieldInfo minor = PatchHelpers.DeclaredField(renderer, "mat_1");
            MethodInfo draw = PatchHelpers.DeclaredMethod(typeof(Graphics), nameof(Graphics.DrawMeshInstancedIndirect),
                typeof(Mesh), typeof(int), typeof(Material), typeof(Bounds), typeof(ComputeBuffer), typeof(int),
                typeof(MaterialPropertyBlock), typeof(ShadowCastingMode), typeof(bool), typeof(int), typeof(Camera),
                typeof(LightProbeUsage));
            MethodInfo properties = PatchHelpers.DeclaredMethod(typeof(BeltPreviewGizmoPatches), nameof(ClipProperties));

            var sites = new List<int>(2);
            FieldInfo material = null;
            bool matchedMajor = false, matchedMinor = false;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Ldfld && code[i].operand is FieldInfo field &&
                    field.DeclaringType == renderer && field.FieldType == typeof(Material))
                    material = field;

                if (!code[i].Calls(draw)) continue;
                if (Equals(material, major) || Equals(material, minor))
                {
                    // Six trailing arguments begin with the native null property block.
                    // The other ldnull in this call supplies the camera and stays untouched.
                    if (i < 6 || code[i - 6].opcode != OpCodes.Ldnull || code[i - 2].opcode != OpCodes.Ldnull)
                        throw new InvalidOperationException("Unexpected belt dot draw arguments in ConnGizmoRenderer.Draw.");
                    sites.Add(i - 6);
                    matchedMajor |= Equals(material, major);
                    matchedMinor |= Equals(material, minor);
                }
                material = null;
            }

            if (sites.Count != 2 || !matchedMajor || !matchedMinor)
                throw new InvalidOperationException("Expected one major and one minor belt dot draw in ConnGizmoRenderer.Draw.");

            for (int n = sites.Count - 1; n >= 0; n--)
            {
                int i = sites[n];
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.Insert(i + 1, new CodeInstruction(OpCodes.Call, properties));
            }
            return code;
        }

        private static MaterialPropertyBlock ClipProperties(ConnGizmoRenderer renderer)
        {
            if (!TryGetClipRadius(renderer.factory?.planet, out float radius)) return null;
            if (_properties == null)
            {
                _properties = new MaterialPropertyBlock();
                _radiusId = Shader.PropertyToID(RadiusUniform);
            }
            _properties.SetFloat(_radiusId, radius);
            return _properties;
        }

        internal static bool TryGetClipRadius(PlanetData planet, out float radius)
        {
            // Solid Gizmo clips fragments below the supplied radius plus its own
            // 0.2 (or 0.4 for an invalid red preview). Shift only this draw's
            // reference to the same layer origin used when placing the belt.
            float offset = BuildSurfacePlane.Offset(planet);
            radius = offset > 0f ? planet.realRadius + offset : 0f;
            return offset > 0f;
        }
    }
}
