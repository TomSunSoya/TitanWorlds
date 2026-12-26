using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    internal static class AstrophysicalThemePatches
    {
        [ThreadStatic] private static BodyContract _body;
        [ThreadStatic] private static bool _restoring;
        [ThreadStatic] private static StellarEvolution _evolution;
        [ThreadStatic] private static bool _naturalLayout;
        [ThreadStatic] private static bool _astrophysicalRules;

        internal static PlanetData CreatePlanet(GalaxyData galaxy, StarData star, GameDesc desc, int[] themeIds,
            BodyContract body, bool restoring, StellarEvolution evolution, bool naturalLayout = false,
            bool astrophysicalRules = true)
        {
            BodyContract previous = _body;
            bool previousRestoring = _restoring;
            StellarEvolution previousEvolution = _evolution;
            bool previousNaturalLayout = _naturalLayout;
            bool previousAstrophysicalRules = _astrophysicalRules;
            _body = body;
            _restoring = restoring;
            _evolution = evolution;
            _naturalLayout = naturalLayout;
            _astrophysicalRules = astrophysicalRules;
            try
            {
                return PlanetGen.CreatePlanet(galaxy, star, desc, themeIds, body.Index,
                    body.IsMoon ? body.ParentOrdinal : 0, body.OrbitIndex,
                    body.IsMoon ? body.MoonSlot : body.PrimaryOrdinal, body.Gas, body.InfoSeed, body.GenSeed);
            }
            finally
            {
                _body = previous;
                _restoring = previousRestoring;
                _evolution = previousEvolution;
                _naturalLayout = previousNaturalLayout;
                _astrophysicalRules = previousAstrophysicalRules;
            }
        }

        internal static int Install(Harmony harmony)
        {
            PatchHelpers.Transpiler(harmony, typeof(PlanetGen), nameof(PlanetGen.SetPlanetTheme),
                typeof(AstrophysicalThemePatches), nameof(Transpile));
            return 1;
        }

        internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> codes)
        {
            var select = PatchHelpers.DeclaredGetter(typeof(List<int>), "Item");
            var replacement = PatchHelpers.DeclaredMethod(typeof(AstrophysicalThemePatches), nameof(SelectTheme));
            int sites = 0;
            foreach (CodeInstruction code in codes)
            {
                if (code.opcode == OpCodes.Callvirt && Equals(code.operand, select))
                {
                    yield return new CodeInstruction(code) { opcode = OpCodes.Ldarg_0, operand = null };
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Call, replacement);
                    sites++;
                }
                else yield return code;
            }
            if (sites != 1) throw new InvalidOperationException("PlanetGen.SetPlanetTheme must contain one theme draw.");
        }

        internal static int SelectTheme(List<int> candidates, int nativeIndex, PlanetData planet, int[] themeIds, double draw)
        {
            BodyContract body = _body;
            if (body == null) return candidates[nativeIndex];
            if (_restoring) return body.ThemeId;
            if (body.ThemeOverride > 0)
                return ThemeCatalog.ValidateOverride(body.ThemeOverride, body.Gas, body.Birth, themeIds,
                    $"star {planet.star.id}, planet {planet.id}");
            if (body.Gas)
            {
                int selected = candidates[nativeIndex];
                return _naturalLayout && LDB.themes.Select(selected).PlanetType != EPlanetType.Gas
                    ? SelectRepeatedGiantTheme(planet, themeIds, draw)
                    : selected;
            }
            if (body.Birth || !_astrophysicalRules) return candidates[nativeIndex];

            double size = body.ActualRadius / SizeChoices.RockyBaselineRadius;
            bool tidal = body.IsMoon && body.MoonSlot <= 2 && planet.orbitAroundPlanet?.type == EPlanetType.Gas;
            if ((planet.type == EPlanetType.Desert || planet.type == EPlanetType.Ice) &&
                planet.sunDistance >= 0.833333f * planet.star.habitableRadius &&
                AstrophysicalThemeRules.SelectVolcanism(body.GenSeed, planet.id, size, tidal))
            {
                var volcanoes = new List<int>(2);
                foreach (int id in themeIds)
                    if ((id == 9 || id == 13) && !AlreadyUsed(planet, id)) volcanoes.Add(id);
                if (volcanoes.Count != 0) return WeightedTheme(volcanoes, size, draw);
            }
            // Only the designated birth moon takes the birth theme. Native classifies
            // every other slot-one moon in its host as ocean, even on a rocky parent.
            if (candidates.Contains(1))
            {
                var oceans = new List<int>();
                foreach (int id in themeIds)
                {
                    ThemeProto theme = LDB.themes.Select(id);
                    if (theme.PlanetType == EPlanetType.Ocean && theme.Distribute != EThemeDistribute.Birth &&
                        theme.Temperature * planet.temperatureBias >= -0.1f && !AlreadyUsed(planet, id))
                        oceans.Add(id);
                }
                if (oceans.Count == 0)
                    foreach (int id in themeIds)
                        if (LDB.themes.Select(id).PlanetType == EPlanetType.Desert && !AlreadyUsed(planet, id))
                            oceans.Add(id);
                if (oceans.Count != 0) candidates = oceans;
            }
            return WeightedTheme(ExposedCandidates(candidates, planet, themeIds), size, draw);
        }

        private static int SelectRepeatedGiantTheme(PlanetData planet, int[] themeIds, double draw)
        {
            // Native giant candidates must be unique and temperature-compatible.
            // Once that list is exhausted native falls back to a rocky desert.
            // Use its existing draw on the saved giant themes, keeping their
            // host distribution and preferring a climate-compatible duplicate.
            var eligible = new List<int>();
            var climate = new List<int>();
            foreach (int id in themeIds)
            {
                ThemeProto theme = LDB.themes.Select(id);
                if (theme.PlanetType != EPlanetType.Gas ||
                    (theme.Distribute != EThemeDistribute.Default &&
                    (planet.star.index == 0 || theme.Distribute != EThemeDistribute.Interstellar))) continue;
                eligible.Add(id);
                if (theme.Temperature * planet.temperatureBias >= -0.1f) climate.Add(id);
            }
            List<int> pool = climate.Count != 0 ? climate : eligible;
            if (pool.Count == 0)
                throw new TitanWorldsGenerationException("Theme", $"star {planet.star.id}, planet {planet.id}",
                    "The selected theme set does not contain a gas or ice giant allowed in this system.");
            return pool[(int)(draw * pool.Count) % pool.Count];
        }

        private static List<int> ExposedCandidates(List<int> candidates, PlanetData planet, int[] themeIds)
        {
            if (!StellarEvolutionRules.StripsEnvironment(_evolution)) return candidates;
            // The native temperature/type filter can return a list consisting
            // entirely of ecological water worlds. Give stripping genuinely dry
            // and volcanic alternatives while honoring the player's saved set
            // and the host's already selected themes.
            List<int> expanded = null;
            foreach (int id in themeIds)
            {
                if (!StellarEvolutionRules.IsExposedAlternative(id) ||
                    candidates.Contains(id) || AlreadyUsed(planet, id)) continue;
                (expanded ??= new List<int>(candidates)).Add(id);
            }
            return expanded ?? candidates;
        }

        private static bool AlreadyUsed(PlanetData planet, int themeId)
        {
            for (int i = 0; i < planet.index; i++)
                if (planet.star.planets[i].theme == themeId) return true;
            return false;
        }

        private static int WeightedTheme(List<int> candidates, double size, double draw)
        {
            if (candidates.Count == 1) return candidates[0];
            Span<double> weights = stackalloc double[candidates.Count];
            double total = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                int id = candidates[i];
                total += weights[i] = AstrophysicalThemeRules.ThemeWeight(id, LDB.themes.Select(id).Wind, size) *
                    StellarEvolutionRules.ThemeWeight(_evolution, id);
            }
            if (total == 0) return candidates[(int)(draw * candidates.Count)];
            double remaining = draw * total;
            for (int i = 0; i < weights.Length; i++)
            {
                remaining -= weights[i];
                if (remaining < 0) return candidates[i];
            }
            throw new InvalidOperationException("The weighted theme draw must select a candidate.");
        }
    }
}
