#if RELEASE_COMPAT_HOST
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using Mono.Cecil;
using MonoMod.Utils;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledPlanetHeightmapTests
    {
        // Harmony compiles the real game bodies. The standalone CLR has no Unity
        // native engine to execute them, so the backend stops before detouring.
        private sealed class EmitOnlyPatcher : MethodPatcher
        {
            internal EmitOnlyPatcher(MethodBase original) : base(original) { }
            public override DynamicMethodDefinition CopyOriginal() => new DynamicMethodDefinition(Original);
            public override DynamicMethodDefinition PrepareOriginal() => CopyOriginal();
            public override MethodBase DetourTo(MethodBase replacement) =>
                replacement ?? throw new InvalidOperationException("Expected an emitted heightmap method.");
        }

        internal static void CheckCaptures()
        {
            CheckGameCallSites();
            PatchManager.ClearAllPatcherResolvers(); // Dedicated process for this check.
            PatchManager.ResolvePatcher += (_, args) => args.MethodPatcher = new EmitOnlyPatcher(args.Original);
            var harmony = new Harmony("TitanWorlds.Validation.Heightmap");
            var warnings = new List<string>();
            ScaledPlanetHeightmap.Install(harmony, warnings);
            Check(warnings.Count == 0, string.Join(Environment.NewLine, warnings));

            var capture = AccessTools.DeclaredMethod(typeof(Camera), nameof(Camera.RenderToCubemap),
                new[] { typeof(RenderTexture), typeof(int) });
            var modeling = AccessTools.DeclaredMethod(typeof(PlanetModelingManager), "ModelingPlanetMain");
            var local = AccessTools.DeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.RenderLocalPlanetHeightmap));
            var wrapper = AccessTools.DeclaredMethod(typeof(ScaledPlanetHeightmap), "RenderHeightmap");
            var localWrapper = AccessTools.DeclaredMethod(typeof(ScaledPlanetHeightmap), "RenderLocalHeightmap");
            Check(new HashSet<MethodBase>(harmony.GetPatchedMethods()).SetEquals(new[] { modeling, local }),
                "Expected both heightmap methods to be registered by Install.");
            foreach (var target in new[] { modeling, local })
            {
                var original = PatchProcessor.GetOriginalInstructions(target);
                Check(original.Count(i => i.Calls(capture)) == 1, "Expected one native capture in " + target.Name);
                var patched = PatchProcessor.GetCurrentInstructions(target);
                var replacement = target == modeling ? wrapper : localWrapper;
                int index = patched.FindIndex(i => i.Calls(replacement));
                Check(index > 0 && patched.Count(i => i.Calls(replacement)) == 1 && !patched.Any(i => i.Calls(capture)),
                    "Expected exactly one wrapped capture in " + target.Name);
                if (target == modeling)
                    Check(patched[index - 1].opcode == OpCodes.Ldarg_0, "Modeling must pass its own planet.");
                var transpiler = Harmony.GetPatchInfo(target).Transpilers.Single().PatchMethod;
                foreach (int matches in new[] { 0, 2 })
                {
                    var changed = original.Where(i => !i.Calls(capture)).ToList();
                    for (int i = 0; i < matches; i++) changed.Add(new CodeInstruction(OpCodes.Callvirt, capture));
                    try { ((IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] { changed, target })).ToList(); }
                    catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { continue; }
                    throw new InvalidOperationException(target.Name + " accepted " + matches + " native capture sites.");
                }
            }
            var forwarding = PatchProcessor.GetOriginalInstructions(localWrapper);
            int call = forwarding.FindIndex(i => i.Calls(wrapper));
            Check(call > 0 && forwarding[call - 1].Calls(AccessTools.PropertyGetter(typeof(GameMain), nameof(GameMain.localPlanet))),
                "The factory capture must use the local planet.");
        }

        private static void CheckGameCallSites()
        {
            using var game = ModuleDefinition.ReadModule(typeof(PlanetFactory).Assembly.Location);
            var callers = new List<string>();
            foreach (var type in game.GetTypes())
                foreach (var method in type.Methods.Where(m => m.HasBody))
                    foreach (var il in method.Body.Instructions)
                        if (il.Operand is MethodReference callee && callee.DeclaringType.FullName == "UnityEngine.Camera" &&
                            callee.Name == "RenderToCubemap")
                        {
                            Check(callee.FullName == "System.Boolean UnityEngine.Camera::RenderToCubemap(UnityEngine.RenderTexture,System.Int32)",
                                "Unexpected cubemap overload in " + method.FullName);
                            callers.Add(type.FullName + "." + method.Name);
                        }
            string[] expected = { "PlanetFactory.RenderLocalPlanetHeightmap", "PlanetModelingManager.ModelingPlanetMain", "TestRenderCubemap.Update" };
            Check(callers.OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(expected),
                "Review cubemap capture paths in this game build: " + string.Join(", ", callers));
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
