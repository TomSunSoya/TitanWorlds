using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Renders the central members separately from DSP's physical star and astro tables.</summary>
    internal static class CentralStarPresentation
    {
        private static readonly Dictionary<UniverseSimulator, SceneMembers> Scenes =
            new Dictionary<UniverseSimulator, SceneMembers>();

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(CentralStarPresentation);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UniverseSimulator), nameof(UniverseSimulator.OnGameEnd)),
                postfix: PatchHelpers.Hook(patch, nameof(RemoveMembers)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UniverseSimulator), nameof(UniverseSimulator.OnGameShut)),
                prefix: PatchHelpers.Hook(patch, nameof(RemoveMembers)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(GameMain), "CreateUniverseSimulator"),
                prefix: PatchHelpers.Hook(patch, nameof(RemovePreviousUniverse)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UniverseSimulator), nameof(UniverseSimulator.GameTick), typeof(double)),
                prefix: PatchHelpers.Hook(patch, nameof(UpdateMemberPositions)),
                postfix: PatchHelpers.Hook(patch, nameof(DrawCompanions)));
            MethodInfo updateUniversal = PatchHelpers.DeclaredMethod(typeof(StarSimulator), nameof(StarSimulator.UpdateUniversalPosition),
                typeof(Vector3), typeof(VectorLF3), typeof(Vector3), typeof(Quaternion));
            harmony.Patch(updateUniversal,
                transpiler: PatchHelpers.Hook(patch, nameof(UseMemberAppearance)),
                postfix: PatchHelpers.Hook(patch, nameof(AlignCenterLight)));
            harmony.Patch(updateUniversal,
                transpiler: PatchHelpers.Hook(patch, nameof(UseCompanionNearAppearance)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarSimulator), "LateUpdate"),
                transpiler: PatchHelpers.Hook(patch, nameof(UseCenterSunDirection)));
            return 7;
        }

        internal static void DisposeAll()
        {
            foreach (SceneMembers scene in Scenes.Values) scene.Dispose();
            Scenes.Clear();
        }

        private static SceneMembers CreateMembers(UniverseSimulator universe, CentralMultiStarSystem system)
        {
            var scene = new SceneMembers(system, universe.starSimulators[system.Host.index]);
            try
            {
                for (int i = 1; i < system.VisualMembers.Length; i++)
                {
                    StarSimulator companion = UnityEngine.Object.Instantiate(universe.starPrefab, universe.transform);
                    scene.Companions[i - 1] = companion;
                    companion.gameObject.SetActive(false);
                    companion.universeSimulator = universe;
                    companion.SetStarData(system.VisualMembers[i]);
                    if (companion.neutronStar != null) companion.neutronStar.galaxyData = universe.galaxyData;
                    companion.sunLight.enabled = false;
                    companion.gameObject.layer = 24;
                }
                scene.ShowCompanions();
                Scenes.Add(universe, scene);
                return scene;
            }
            catch
            {
                scene.Dispose();
                throw;
            }
        }

        private static void RemovePreviousUniverse()
        {
            UniverseSimulator previous = GameMain.universeSimulator;
            if (previous != null) RemoveMembers(previous);
        }

        private static void RemoveMembers(UniverseSimulator __instance)
        {
            if (Scenes.Count == 0 || !Scenes.TryGetValue(__instance, out SceneMembers scene)) return;
            Scenes.Remove(__instance);
            scene.Dispose();
        }

        private static void UpdateMemberPositions(UniverseSimulator __instance, out SceneMembers __state)
        {
            StarData local = GameMain.localStar;
            if (!ReferenceEquals(local?.galaxy, __instance.galaxyData) ||
                UIRoot.instance?.uiGame?.starmap?.active == true ||
                !CentralMultiStarRuntime.TryGet(local, out CentralMultiStarSystem system) || system.TakenOver)
            {
                RemoveMembers(__instance);
                __state = null;
                return;
            }
            // Update the detached member records before any native effect can sample them.
            system.Kinematics.Update(GameMain.gameTick);
            if (!Scenes.TryGetValue(__instance, out SceneMembers scene) || !ReferenceEquals(scene.System, system))
            {
                RemoveMembers(__instance);
                scene = CreateMembers(__instance, system);
            }
            scene.RefreshNames();
            __state = scene;
        }

        private static void DrawCompanions(SceneMembers __state)
        {
            if (__state == null) return;
            Player player = GameMain.mainPlayer;
            Transform camera = GameCamera.main.transform;
            foreach (StarSimulator companion in __state.Companions)
                companion.UpdateUniversalPosition(player.position, player.uPosition, camera.position, camera.rotation);
        }

        private static IEnumerable<CodeInstruction> UseCompanionNearAppearance(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo local = PatchHelpers.DeclaredGetter(typeof(GameMain), nameof(GameMain.localStar));
            MethodInfo reader = PatchHelpers.DeclaredMethod(typeof(CentralStarPresentation), nameof(ReadVisualLocalStar), typeof(StarSimulator));
            int changed = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(local))
                {
                    changed++;
                    yield return SimulatorArgument(instruction);
                    yield return new CodeInstruction(OpCodes.Call, reader);
                }
                else yield return instruction;
            }
            if (changed != 1) throw new InvalidOperationException("Expected one native local-star appearance test.");
        }

        // Only two field reads in the native display method change. The owner record,
        // native star simulator tables and all other callers keep the real center.
        private static IEnumerable<CodeInstruction> UseMemberAppearance(IEnumerable<CodeInstruction> instructions)
        {
            FieldInfo position = PatchHelpers.DeclaredField(typeof(StarData), nameof(StarData.uPosition));
            FieldInfo luminosity = PatchHelpers.DeclaredField(typeof(StarData), nameof(StarData.luminosity));
            MethodInfo positionReader = PatchHelpers.DeclaredMethod(typeof(CentralStarPresentation), nameof(ReadVisualPosition), typeof(StarData), typeof(StarSimulator));
            MethodInfo luminosityReader = PatchHelpers.DeclaredMethod(typeof(CentralStarPresentation), nameof(ReadVisualLuminosity), typeof(StarData), typeof(StarSimulator));
            int positions = 0;
            int luminosities = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.LoadsField(position))
                {
                    positions++;
                    yield return SimulatorArgument(instruction);
                    yield return new CodeInstruction(OpCodes.Call, positionReader);
                }
                else if (instruction.LoadsField(luminosity))
                {
                    luminosities++;
                    yield return SimulatorArgument(instruction);
                    yield return new CodeInstruction(OpCodes.Call, luminosityReader);
                }
                else yield return instruction;
            }
            if (positions != 1 || luminosities != 1)
                throw new InvalidOperationException("Unexpected native star appearance reads.");
        }

        private static IEnumerable<CodeInstruction> UseCenterSunDirection(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo forward = PatchHelpers.DeclaredGetter(typeof(Transform), nameof(Transform.forward));
            MethodInfo centerReader = PatchHelpers.DeclaredMethod(typeof(CentralStarPresentation), nameof(ReadCenterDirection), typeof(Transform), typeof(StarSimulator));
            int count = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                // The second forward read belongs to the native white-mode camera
                // light and must retain that independent studio-light direction.
                if (instruction.Calls(forward) && ++count == 1)
                {
                    yield return SimulatorArgument(instruction);
                    yield return new CodeInstruction(OpCodes.Call, centerReader);
                }
                else yield return instruction;
            }
            if (count != 2) throw new InvalidOperationException("Unexpected natural and studio sunlight reads.");
        }

        private static CodeInstruction SimulatorArgument(CodeInstruction instruction)
        {
            // Keep native branch targets and exception-block markers on the
            // first instruction replacing the original field/getter.
            instruction.opcode = OpCodes.Ldarg_0;
            instruction.operand = null;
            return instruction;
        }

        private static bool TryGetHost(StarSimulator simulator, out SceneMembers scene)
        {
            scene = null;
            return Scenes.Count > 0 && simulator.universeSimulator != null &&
                Scenes.TryGetValue(simulator.universeSimulator, out scene) &&
                ReferenceEquals(scene.Primary, simulator);
        }

        private static VectorLF3 ReadVisualPosition(StarData star, StarSimulator simulator) =>
            TryGetHost(simulator, out SceneMembers scene) ? scene.System.Kinematics.Positions[0] : star.uPosition;

        private static float ReadVisualLuminosity(StarData star, StarSimulator simulator)
        {
            if (TryGetHost(simulator, out SceneMembers scene) && ReferenceEquals(scene.System.Host, star))
                return scene.System.VisualLuminosity(true);
            return CentralMultiStarRuntime.TryGet(star, out CentralMultiStarSystem system) && !system.TakenOver
                ? system.VisualLuminosity(false)
                : star.luminosity;
        }

        private static StarData ReadVisualLocalStar(StarSimulator simulator)
        {
            if (Scenes.Count > 0 && simulator.universeSimulator != null &&
                Scenes.TryGetValue(simulator.universeSimulator, out SceneMembers scene))
                foreach (StarSimulator companion in scene.Companions)
                    if (ReferenceEquals(companion, simulator)) return simulator.starData;
            return GameMain.localStar;
        }

        private static Vector3 ReadCenterDirection(Transform nativeTransform, StarSimulator simulator) =>
            TryGetHost(simulator, out SceneMembers scene) && scene.CenterDirection.sqrMagnitude > 0f
                ? scene.CenterDirection
                : nativeTransform.forward;

        private static void AlignCenterLight(StarSimulator __instance, VectorLF3 playerUPos, Vector3 cameraPos)
        {
            if (!TryGetHost(__instance, out SceneMembers scene)) return;

            PlanetData planet = GameMain.localPlanet;
            VectorLF3 offset = scene.System.Host.uPosition - playerUPos;
            Vector3 direction;
            if (planet != null)
            {
                offset = Maths.QInvRotateLF(planet.runtimeRotation, scene.System.Host.uPosition - planet.uPosition);
                direction = planet.runtimeLocalSunDirection.normalized;
            }
            else direction = (Vector3)offset.normalized;
            scene.CenterDirection = direction;
            if (direction.sqrMagnitude <= 0f) return;

            // The child Light points away from the center towards the surface.
            // Both shadow mode and the post-effect sunshaft use this same child.
            UniverseSimulator.VirtualMapping(offset.x, offset.y, offset.z, cameraPos, out Vector3 position, out _);
            Transform universe = __instance.universeSimulator.transform;
            Transform light = scene.LightTransform;
            light.position = universe.TransformPoint(position - direction);
            light.forward = universe.TransformDirection(-direction);
        }

        private sealed class SceneMembers
        {
            internal readonly CentralMultiStarSystem System;
            internal readonly StarSimulator Primary;
            internal readonly StarSimulator[] Companions;
            internal readonly Transform LightTransform;
            private readonly Material[] _blackDiskMaterials;
            private readonly Vector3 _lightLocalPosition;
            private readonly Quaternion _lightLocalRotation;
            private string _hostName;
            internal Vector3 CenterDirection;

            internal SceneMembers(CentralMultiStarSystem system, StarSimulator primary)
            {
                System = system;
                Primary = primary;
                Companions = new StarSimulator[system.VisualMembers.Length - 1];
                _blackDiskMaterials = new Material[Companions.Length];
                LightTransform = primary.sunLight.transform;
                if (LightTransform.parent != primary.transform)
                    throw new InvalidOperationException("Expected the native Star Proto directional light child.");
                _lightLocalPosition = LightTransform.localPosition;
                _lightLocalRotation = LightTransform.localRotation;
                if (primary.neutronStar != null && !ReferenceEquals(system.VisualMembers[0], system.Host))
                    primary.neutronStar.starData = system.VisualMembers[0];
            }

            internal void RefreshNames()
            {
                string name = System.Host.displayName;
                if (_hostName == name) return;
                _hostName = name;
                Primary.gameObject.name = name + " A";
                for (int i = 0; i < Companions.Length; i++)
                    Companions[i].gameObject.name = name + " " + (char)('B' + i);
            }

            internal void ShowCompanions()
            {
                for (int i = 0; i < Companions.Length; i++)
                {
                    StarSimulator companion = Companions[i];
                    companion.gameObject.SetActive(true);
                    if (companion.blackHole != null && companion.blackHole.blackRenderer != null)
                        _blackDiskMaterials[i] = companion.blackHole.blackRenderer.sharedMaterial;
                }
            }

            private void RestoreLight()
            {
                CenterDirection = default;
                if (LightTransform == null) return;
                LightTransform.localPosition = _lightLocalPosition;
                LightTransform.localRotation = _lightLocalRotation;
            }

            internal void Dispose()
            {
                RestoreLight();
                if (Primary != null)
                {
                    Primary.gameObject.name = System.Host.displayName;
                    if (Primary.neutronStar != null) Primary.neutronStar.starData = System.Host;
                }
                for (int i = 0; i < Companions.Length; i++)
                {
                    StarSimulator companion = Companions[i];
                    if (companion == null) continue;
                    // Native neutron effects destroy and clear their material on disable.
                    // Release this prefab instance instead of reactivating it later.
                    companion.gameObject.SetActive(false);
                    // The native handler omits this one clone from its material teardown.
                    if (_blackDiskMaterials[i] != null) UnityEngine.Object.Destroy(_blackDiskMaterials[i]);
                    UnityEngine.Object.Destroy(companion.gameObject);
                }
            }
        }
    }
}
