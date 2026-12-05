using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Mechanics of a static native owner whose visible stellar light is disabled.</summary>
    internal static class VirtualAnchorMechanics
    {
        private static bool _shaderIdsInitialized;
        private static int _globalSunDirId;
        private static int _globalSunsetColor0Id;
        private static int _globalSunsetColor1Id;
        private static int _globalSunsetColor2Id;
        private static int _sunDirId;
        private static int _localSunDirectionId;
        private static int _lightColorScreenId;
        private static int _color4Id;
        private static int _sky4Id;
        private static Lighting _globalLighting;

        // Unity may publish new native values between our postfixes. Keep the
        // latest values we actually replaced and leave other writers' changes intact.
        private struct SavedProperty
        {
            private bool _saved;
            private Vector4 _value;

            internal void Capture(Vector4 current, Vector4 suppressed)
            {
                if (!_saved || !current.Equals(suppressed)) _value = current;
                _saved = true;
            }

            internal bool TryRestore(Vector4 current, Vector4 suppressed, out Vector4 value)
            {
                value = _value;
                bool restore = _saved && current.Equals(suppressed);
                _saved = false;
                return restore;
            }
        }

        internal sealed class Lighting
        {
            private sealed class MaterialLight
            {
                private SavedProperty _sun, _localSun, _screen, _atmosphere, _sky;

                internal void Suppress(Material material)
                {
                    SuppressVector(material, _sunDirId, ref _sun);
                    SuppressVector(material, _localSunDirectionId, ref _localSun);
                    SuppressColor(material, _lightColorScreenId, ref _screen);
                    SuppressColor(material, _color4Id, ref _atmosphere);
                    SuppressColor(material, _sky4Id, ref _sky);
                }

                internal void Restore(Material material)
                {
                    RestoreVector(material, _sunDirId, ref _sun);
                    RestoreVector(material, _localSunDirectionId, ref _localSun);
                    RestoreColor(material, _lightColorScreenId, ref _screen);
                    RestoreColor(material, _color4Id, ref _atmosphere);
                    RestoreColor(material, _sky4Id, ref _sky);
                }

                private static void SuppressVector(Material material, int id, ref SavedProperty saved)
                {
                    if (!material.HasProperty(id)) return;
                    saved.Capture(material.GetVector(id), Vector4.zero);
                    material.SetVector(id, Vector4.zero);
                }

                private static void SuppressColor(Material material, int id, ref SavedProperty saved)
                {
                    if (!material.HasProperty(id)) return;
                    saved.Capture(material.GetColor(id), Color.black);
                    material.SetColor(id, Color.black);
                }

                private static void RestoreVector(Material material, int id, ref SavedProperty saved)
                {
                    if (material.HasProperty(id) && saved.TryRestore(material.GetVector(id), Vector4.zero, out Vector4 value))
                        material.SetVector(id, value);
                }

                private static void RestoreColor(Material material, int id, ref SavedProperty saved)
                {
                    if (material.HasProperty(id) && saved.TryRestore(material.GetColor(id), Color.black, out Vector4 value))
                        material.SetColor(id, value);
                }
            }

            private readonly ConditionalWeakTable<Material, MaterialLight> _materials =
                new ConditionalWeakTable<Material, MaterialLight>();
            private Light _sunLight;
            private bool _sunLightEnabled;
            private SavedProperty _sunDirection, _sunset0, _sunset1, _sunset2;

            internal void SuppressSun(Light light)
            {
                if (light == null) return;
                if (_sunLight != light)
                {
                    RestoreSun();
                    _sunLight = light;
                    _sunLightEnabled = light.enabled;
                }
                else if (light.enabled) _sunLightEnabled = true;
                light.enabled = false;
            }

            internal void SuppressMaterial(Material material)
            {
                if (material == null) return;
                EnsureShaderIds();
                _materials.GetOrCreateValue(material).Suppress(material);
            }

            internal void SuppressGlobals()
            {
                EnsureShaderIds();
                Color black = Color.black;
                _sunDirection.Capture(Shader.GetGlobalVector(_globalSunDirId), Vector4.zero);
                _sunset0.Capture(Shader.GetGlobalColor(_globalSunsetColor0Id), black);
                _sunset1.Capture(Shader.GetGlobalColor(_globalSunsetColor1Id), black);
                _sunset2.Capture(Shader.GetGlobalColor(_globalSunsetColor2Id), black);
                Shader.SetGlobalVector(_globalSunDirId, Vector4.zero);
                Shader.SetGlobalColor(_globalSunsetColor0Id, black);
                Shader.SetGlobalColor(_globalSunsetColor1Id, black);
                Shader.SetGlobalColor(_globalSunsetColor2Id, black);
            }

            private void RestoreGlobals()
            {
                if (_sunDirection.TryRestore(Shader.GetGlobalVector(_globalSunDirId), Vector4.zero, out Vector4 direction))
                    Shader.SetGlobalVector(_globalSunDirId, direction);
                RestoreGlobalColor(_globalSunsetColor0Id, ref _sunset0);
                RestoreGlobalColor(_globalSunsetColor1Id, ref _sunset1);
                RestoreGlobalColor(_globalSunsetColor2Id, ref _sunset2);
            }

            private static void RestoreGlobalColor(int id, ref SavedProperty saved)
            {
                if (saved.TryRestore(Shader.GetGlobalColor(id), Color.black, out Vector4 value)) Shader.SetGlobalColor(id, value);
            }

            private void RestoreSun()
            {
                if (_sunLight != null && !_sunLight.enabled) _sunLight.enabled = _sunLightEnabled;
                _sunLight = null;
            }

            internal void Restore()
            {
                if (ReferenceEquals(_globalLighting, this)) ReleaseGlobalLighting();
                RestoreSun();
                foreach (var entry in _materials)
                    if (entry.Key != null) entry.Value.Restore(entry.Key);
                _materials.Clear();
            }

            internal static void ReleaseGlobalLighting()
            {
                Lighting previous = _globalLighting;
                _globalLighting = null;
                previous?.RestoreGlobals();
            }
        }

        private static void EnsureShaderIds()
        {
            if (_shaderIdsInitialized) return;
            _globalSunDirId = Shader.PropertyToID("_Global_SunDir");
            _globalSunsetColor0Id = Shader.PropertyToID("_Global_SunsetColor0");
            _globalSunsetColor1Id = Shader.PropertyToID("_Global_SunsetColor1");
            _globalSunsetColor2Id = Shader.PropertyToID("_Global_SunsetColor2");
            _sunDirId = Shader.PropertyToID("_SunDir");
            _localSunDirectionId = Shader.PropertyToID("_LocalSunDirection");
            _lightColorScreenId = Shader.PropertyToID("_LightColorScreen");
            _color4Id = Shader.PropertyToID("_Color4");
            _sky4Id = Shader.PropertyToID("_Sky4");
            _shaderIdsInitialized = true;
        }

        internal static int Install(Harmony harmony)
        {
            var patches = typeof(VirtualAnchorMechanics);
            PatchHelpers.Prefix(harmony, typeof(BuildTool_Click), nameof(BuildTool_Click.CreatePrebuilds), patches, nameof(AllowClickBuild));
            PatchHelpers.Prefix(harmony, typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CreatePrebuilds), patches, nameof(AllowBlueprintBuild));
            PatchHelpers.Prefix(harmony, typeof(PlanetFactory), "CheckDysonSphereConditionAfterConstruction", patches, nameof(AllowFactoryDyson));
            PatchHelpers.Prefix(harmony, typeof(GameData), nameof(GameData.CreateDysonSphere), patches, nameof(AllowCreateDyson));
            PatchHelpers.Prefix(harmony, typeof(PowerSystem), nameof(PowerSystem.RequestDysonSpherePower), patches, nameof(AllowDysonPowerRequest));
            PatchHelpers.Prefix(harmony, typeof(PlayerMove_Sail), nameof(PlayerMove_Sail.ThrowSolarSailLogic_Sandbox), patches, nameof(AllowSailThrow));
            PatchHelpers.Prefix(harmony, typeof(UIGame), nameof(UIGame.OpenDysonEditor), patches, nameof(AllowEditor));
            PatchHelpers.Prefix(harmony, typeof(DESelection), nameof(DESelection.SetViewStar), patches, nameof(AllowEditorSelection));
            PatchHelpers.Postfix(harmony, typeof(StarSimulator), "LateUpdate", patches, nameof(RefreshStarLight));
            PatchHelpers.Postfix(harmony, typeof(SunLightHandler), "LateUpdate", patches, nameof(RefreshGlobalLight));
            PatchHelpers.Postfix(harmony, typeof(CutsceneExecutor), "ForceLightDirection", patches, nameof(RefreshCutsceneLight));
            PatchHelpers.Postfix(harmony, typeof(PlanetSimulator), nameof(PlanetSimulator.UpdateUniversalPosition), patches, nameof(RefreshPlanetLight));
            PatchHelpers.Postfix(harmony, typeof(PlanetSimulator), nameof(PlanetSimulator.LateRefresh), patches, nameof(RefreshPlanetLight));
            return 13 + VirtualAnchorDysonUi.Install(harmony);
        }

        private static bool AllowClickBuild(BuildTool_Click __instance)
        {
            if (!VirtualAnchorRuntime.IsAnchor(__instance.planet?.star)) return true;
            foreach (BuildPreview preview in __instance.buildPreviews)
                if (PatchHelpers.RequiresDysonFacility(preview)) return ExplainRestriction();
            return true;
        }

        private static bool AllowBlueprintBuild(BuildTool_BlueprintPaste __instance)
        {
            if (!VirtualAnchorRuntime.IsAnchor(__instance.planet?.star)) return true;
            for (int i = 0; i < __instance.bpCursor; i++)
                if (PatchHelpers.RequiresDysonFacility(__instance.bpPool[i])) return ExplainRestriction();
            return true;
        }

        private static bool AllowFactoryDyson(PlanetFactory __instance) =>
            !VirtualAnchorRuntime.IsAnchor(__instance.planet?.star);

        private static bool AllowCreateDyson(GameData __instance, int starIndex, ref DysonSphere __result)
        {
            StarData[] stars = __instance.galaxy?.stars;
            if (stars == null || (uint)starIndex >= (uint)stars.Length || !VirtualAnchorRuntime.IsAnchor(stars[starIndex])) return true;
            __result = null;
            ExplainRestriction();
            return false;
        }

        private static bool AllowDysonPowerRequest(PowerSystem __instance) =>
            !VirtualAnchorRuntime.IsAnchor(__instance.planet?.star);

        private static bool AllowSailThrow(PlayerMove_Sail __instance)
        {
            if (!VirtualAnchorRuntime.IsAnchor(GameMain.localStar)) return true;
            if (PatchHelpers.IsSandboxSailThrow(__instance)) ExplainRestriction();
            return false;
        }

        private static bool AllowEditor(UIGame __instance)
        {
            GameData data = __instance.gameData;
            StarData target = data?.localStar ?? (data?.galaxy?.starCount > 0
                ? data.galaxy.stars[VirtualAnchorDysonUi.PreferredStarIndex(data)] : null);
            return !VirtualAnchorRuntime.IsAnchor(target) || ExplainRestriction();
        }

        private static bool AllowEditorSelection(StarData starData) =>
            !VirtualAnchorRuntime.IsAnchor(starData) || ExplainRestriction();

        private static bool ExplainRestriction()
        {
            PatchHelpers.ShowGameTip(
                "The virtual-anchor region has no stellar energy. Dyson facilities, ray receivers and solar sails are unavailable here. Wind and fuel power remain available.",
                "虚拟锚点区域没有恒星能源。此处不可用戴森设施、射线接收站和太阳帆，风电与火电可继续使用。");
            return false;
        }

        private static void RefreshStarLight(StarSimulator __instance)
        {
            Lighting lighting = VirtualAnchorRuntime.LightingFor(__instance.starData);
            if (lighting == null) return;
            lighting.SuppressSun(__instance.sunLight);
            RefreshGlobalLight();
        }

        private static void RefreshCutsceneLight()
        {
            RefreshGlobalLight();
            PlanetData planet = GameMain.localPlanet;
            Lighting lighting = VirtualAnchorRuntime.LightingFor(planet?.star);
            if (lighting != null) SuppressPlanetMaterials(planet, lighting);
        }

        private static void RefreshGlobalLight()
        {
            Lighting lighting = VirtualAnchorRuntime.LightingFor(GameMain.localStar);
            if (_globalLighting != null && !ReferenceEquals(_globalLighting, lighting)) Lighting.ReleaseGlobalLighting();
            _globalLighting = lighting;
            lighting?.SuppressGlobals();
        }

        private static void RefreshPlanetLight(PlanetSimulator __instance)
        {
            PlanetData planet = __instance.planetData;
            Lighting lighting = VirtualAnchorRuntime.LightingFor(planet?.star);
            if (lighting == null) return;
            SuppressPlanetMaterials(planet, lighting);
            lighting.SuppressMaterial(__instance.atmoMat);
            lighting.SuppressMaterial(__instance.atmoMatLate);
            RefreshGlobalLight();
        }

        private static void SuppressPlanetMaterials(PlanetData planet, Lighting lighting)
        {
            lighting.SuppressMaterial(planet.terrainMaterial);
            lighting.SuppressMaterial(planet.reformMaterial0);
            lighting.SuppressMaterial(planet.reformMaterial1);
            lighting.SuppressMaterial(planet.oceanMaterial);
            lighting.SuppressMaterial(planet.nephogramMaterial);
            lighting.SuppressMaterial(planet.atmosMaterial);
            lighting.SuppressMaterial(planet.atmosMaterialLate);
        }
    }
}
