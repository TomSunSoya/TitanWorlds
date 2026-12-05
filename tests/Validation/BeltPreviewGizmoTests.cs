using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class BeltPreviewGizmoTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("belt preview clips the 5x ground stalk but keeps elevated guides and vanilla",
                P5DysonUiTests.WithReferences(UseScaledLayerOrigin));
            run("belt preview rewrites only the two native point draw property blocks",
                P5DysonUiTests.WithReferences(OriginalDrawSites));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void UseScaledLayerOrigin()
        {
            var previous = P2Runtime.CurrentContract;
            try
            {
                var planet = new PlanetData { radius = 200f, scale = 5f, type = EPlanetType.Desert };
                P2Runtime.CurrentContract = new P2Contract();
                Check(BeltPreviewGizmoPatches.TryGetClipRadius(planet, out float radius), "scaled rocky dot draw");
                float floor = BuildSurfacePlane.Radius(planet);
                Check(MathF.Abs(floor - (radius + 0.2f)) < 0.00012f, "white dot cutoff is the true layer-zero radius");
                Check(floor - 0.4f > planet.realRadius + 0.2f && floor - 0.4f < radius + 0.2f,
                    "the native cutoff exposes a ground stalk fragment that the corrected cutoff clips");
                Check(floor + 1.3333333f - 0.4f > radius + 0.2f,
                    "the same fragment on a genuinely elevated belt still shows");

                planet.scale = 1f;
                Check(!BeltPreviewGizmoPatches.TryGetClipRadius(planet, out _), "vanilla dot uses the original property block");
                planet.scale = 5f;
                planet.type = EPlanetType.Gas;
                Check(!BeltPreviewGizmoPatches.TryGetClipRadius(planet, out _), "gas giant uses the original property block");
                planet.type = EPlanetType.Desert;
                P2Runtime.CurrentContract = null;
                Check(!BeltPreviewGizmoPatches.TryGetClipRadius(planet, out _), "no active expanded contract uses the original property block");
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OriginalDrawSites()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            MethodInfo draw = typeof(ConnGizmoRenderer).GetMethod(nameof(ConnGizmoRenderer.Draw), Type.EmptyTypes);
            var original = P5DysonUiTests.OriginalInstructions(draw);
            Type codeType = original[0].GetType();
            FieldInfo op = codeType.GetField("opcode"), arg = codeType.GetField("operand");
            (OpCode Op, object Arg) Read(object code) => ((OpCode)op.GetValue(code), arg.GetValue(code));
            var before = original.Cast<object>().Select(Read).ToArray();
            var sites = before.Select((code, index) => (code, index))
                .Where(pair => pair.code.Arg is MethodInfo method && method.Name == "DrawMeshInstancedIndirect")
                .Take(2).Select(pair => pair.index - 6).ToArray();
            Check(sites.Length == 2 && sites.All(i => before[i].Op == OpCodes.Ldnull), "native draw property-block slots");

            MethodInfo patch = typeof(BeltPreviewGizmoPatches).GetMethod("UseBeltClipPlane", flags);
            MethodInfo helper = typeof(BeltPreviewGizmoPatches).GetMethod("ClipProperties", flags);
            var rewritten = (IList)patch.Invoke(null, new object[] { original });
            var expected = before.SelectMany((code, index) => sites.Contains(index)
                ? new[] { (OpCodes.Ldarg_0, (object)null), (OpCodes.Call, (object)helper) }
                : new[] { code });
            Check(rewritten.Cast<object>().Select(Read).SequenceEqual(expected), "only major/minor dot properties change");
        }

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
    }
}
