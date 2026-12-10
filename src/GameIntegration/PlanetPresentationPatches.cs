using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class PlanetPresentationPatches
    {
        private const string AtmosphereRadius = "_PlanetRadius";

        internal static bool PlayFootstepEffect(Player ___player, bool water)
        {
            PlanetData planet = ___player == null ? null : ___player.planetData;
            return planet != null && (water || planet.ambientDesc != null);
        }

        internal static void SetPlanetData(PlanetSimulator __instance, PlanetData planet)
        {
            if (planet == null || planet.type == EPlanetType.Gas || planet.scale == 1f ||
                __instance.atmoMat == null || __instance.atmoMatLate == null) return;

            // Read the authored vector from the theme so rebinding an existing
            // simulator cannot rescale an already modified material.
            Material[] variants = LDB.themes.Select(planet.theme)?.atmosMat;
            if (variants == null || variants.Length == 0) return;
            Material source = variants[planet.style % variants.Length];
            if (source == null) return;
            Vector4 radii = source.GetVector(AtmosphereRadius);
            if (!(radii.x > 0f) || !(planet.realRadius > 0f)) return;
            float factor = planet.realRadius / radii.x;
            radii.x *= factor;
            radii.y *= factor;
            radii.z *= factor;
            __instance.atmoMatRadiusParam = radii;
            __instance.atmoMat.SetVector(AtmosphereRadius, radii);
            __instance.atmoMatLate.SetVector(AtmosphereRadius, radii);
        }

        internal static void UpdateMoonParent(UIPlanetDetail __instance)
        {
            PlanetSizeBadge.UpdateFor(__instance);
            var label = __instance.orbitRadiusValueTextEx;
            if (label == null || label.transform.parent == null) return;
            var row = label.transform.parent.GetComponent<UnityEngine.UI.Text>();
            if (row == null) return;
            var presentation = row.GetComponentInChildren<MoonOrbitRow>(true);
            PlanetData parent = __instance.planet?.orbitAroundPlanet;
            if (parent == null || __instance.orbitRadiusValueText == null || !P2Contract.DescriptorIsCustom(GameMain.data?.gameDesc))
            {
                if (presentation != null) presentation.Restore();
                return;
            }
            if (presentation == null) presentation = MoonOrbitRow.Create(row, __instance.orbitPeriodValueText);
            presentation.Show(row, label, __instance.orbitRadiusValueText, parent);
        }

        internal static void RefreshMoonParent(UIPlanetDetail __instance, int astroId)
        {
            if (__instance.planet?.astroId == astroId) PlanetSizeBadge.UpdateFor(__instance);
            if (__instance.planet?.orbitAroundPlanet?.astroId == astroId) UpdateMoonParent(__instance);
        }
    }
}
