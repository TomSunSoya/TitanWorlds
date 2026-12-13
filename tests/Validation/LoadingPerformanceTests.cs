#if RELEASE_COMPAT_HOST
using System;
using System.Linq;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Mono.Cecil;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;
using TitanWorlds.Plugin;

namespace TitanWorlds.ValidationTests
{
    internal static class LoadingPerformanceTests
    {
        internal static void CheckInstallation()
        {
            var harmony = new Harmony("TitanWorlds.Validation.LoadingPerformance");
            var previous = TitanWorldsPlugin.Identity;
            try
            {
                TitanWorldsPlugin.Identity = new BuildIdentity { StaticVerified = true };
                if (LoadingPerformance.Install(harmony) != 0 || harmony.GetPatchedMethods().Any())
                    throw new InvalidOperationException("An unverified game assembly acquired loading patches.");

                var game = typeof(PlanetModelingManager).Assembly;
                if (game.ManifestModule.ModuleVersionId != Guid.Parse(GameBuildIdentity.ExpectedAssemblyMvid) &&
                    game.ManifestModule.ModuleVersionId != Guid.Parse(GameBuildIdentity.PreviousAssemblyMvid))
                    throw new InvalidOperationException("Unaudited loading hooks.");

                // The desktop CLR cannot import the netstandard2.1 Queue<T> local in
                // ModelingPlanetCoroutine. Read the shipped CIL without resolving it.
                using var module = ModuleDefinition.ReadModule(game.Location);
                var manager = module.GetType("PlanetModelingManager");
                var step = manager.Methods.Single(m => m.Name == "ModelingPlanetCoroutine");
                if (!step.IsStatic || step.HasParameters || step.ReturnType.MetadataType != MetadataType.Void ||
                    Calls(step, "ModelingPlanetMain") != 1 ||
                    !manager.Fields.Any(f => f.IsStatic && f.Name == "currentModelingPlanet" && f.FieldType.Name == "PlanetData") ||
                    !manager.Fields.Any(f => f.IsStatic && f.Name == "currentModelingStage" && f.FieldType.MetadataType == MetadataType.Int32))
                    throw new InvalidOperationException("Unexpected native mesh step or modeling state.");

                var model = module.GetType("FactoryModel");
                var main = model.Methods.Single(m => m.Name == "DrawInstancedBatches");
                var minimap = model.Methods.Single(m => m.Name == "DrawMinimapBatches");
                var update = model.Methods.Single(m => m.Name == "LateUpdate");
                if (Calls(update, main.Name) != 1 || Calls(update, minimap.Name) != 1 ||
                    main.IsStatic || minimap.IsStatic || main.Parameters.Count != 2 ||
                    main.Parameters[1].Name != "forceRender" || main.Parameters[1].ParameterType.MetadataType != MetadataType.Boolean ||
                    minimap.Parameters.Count != 1 || Calls(minimap, "Draw") != 1)
                    throw new InvalidOperationException("Unexpected factory or minimap render path.");

                Transforms();

                // Explicit camera captures must pass through even without a live game.
                var draw = AccessTools.DeclaredMethod(typeof(LoadingPerformance), "DrawFactory");
                if (!(bool)draw.Invoke(null, new object[] { null, true }))
                    throw new InvalidOperationException("Forced factory draw suppressed.");
            }
            finally { TitanWorldsPlugin.Identity = previous; }
        }

        private static void Transforms()
        {
            void Require(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            CodeInstruction[] Apply(Type game, string original, Type patch, string name)
            {
                var body = PatchProcessor.GetOriginalInstructions(game.GetMethod(original, flags));
                var thunk = patch.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
                var generator = new DynamicMethod("test", typeof(void), Type.EmptyTypes).GetILGenerator();
                object[] args = thunk.GetParameters().Length == 1 ? new object[] { body } : new object[] { body, generator };
                try { return ((IEnumerable<CodeInstruction>)thunk.Invoke(null, args)).ToArray(); }
                catch (TargetInvocationException e) { throw new InvalidOperationException(name + ": " + e.InnerException); }
            }
            int Calls(CodeInstruction[] code, string name) =>
                code.Count(i => i.operand is MethodInfo method && method.Name == name);
            foreach (var target in new[] { (typeof(GameLogic), "_assembler_parallel"), (typeof(FactorySystem), "GameTick") })
            {
                var code = Apply(target.Item1, target.Item2, typeof(ProductionSteps), "Combine");
                Require(code.Count(i => i.operand is MethodInfo m && m.DeclaringType == typeof(ProductionSteps)
                    && m.Name == "Tick") == 2, "both simulation branches " + target.Item2);
                Require(Calls(code, "SetPCState") >= 1, "power updates preserved");
            }
            var goal = Apply(typeof(GD_ProliferatorIncEffect), "Determine", typeof(ProductionSteps), "ReadInPlace");
            Require(goal.Any(i => Equals(i.operand, typeof(AssemblerComponent)) &&
                i.opcode == OpCodes.Ldelema), "goal reads by reference");
            var map = Apply(typeof(MiniBlockContainer), "Draw", typeof(FactoryUploads), "Map");
            Require(Calls(map, "UploadMap") == 1 && Calls(map, "SetData") == 1, "only the map payload is cached");
            var display = Apply(typeof(PlanetFactory), "CreateEntityDisplayComponents", typeof(DenseFactoryPerformance), "BatchDisplay");
            Require(Calls(display, "UploadImmediately") == 1 && Calls(display, "AddModel") == 1, "model creation preserved");
        }

        private static int Calls(MethodDefinition method, string name) =>
            method.Body.Instructions.Count(i => i.Operand is MethodReference call && call.Name == name);
    }
}
#endif
