using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Checks the real generation input against the vanilla contract before the
    /// original UniverseGen method is allowed to run. Failures here cannot leave a
    /// partially generated galaxy behind because the original method never starts.
    /// </summary>
    public static class InputValidation
    {
        public static void Validate(GenerationInput input)
        {
            if (input == null)
            {
                throw new TitanWorldsGenerationException("Input", "gameDesc", "generation descriptor is missing.");
            }
            if (input.AlgorithmVersion < GalaxyValidator.MinimumAlgorithmVersion ||
                input.AlgorithmVersion > GalaxyValidator.MaximumAlgorithmVersion)
            {
                throw new TitanWorldsGenerationException("Input", "input.algorithmVersion",
                    "algorithm version " + input.AlgorithmVersion + " is outside the vanilla accepted range.");
            }
            if (input.Seed == int.MinValue)
            {
                throw new TitanWorldsGenerationException("Input", "input.seed",
                    "int.MinValue cannot be negated by the vanilla random generator.");
            }
            if (input.RequestedStarCount <= 0 || input.RequestedStarCount > GalaxyValidator.MaximumSupportedStars)
            {
                throw new TitanWorldsGenerationException("Input", "input.requestedStarCount",
                    NewGameSettings.TooManySystemsReason(input.RequestedStarCount) ?? "star count is outside the vanilla astro-id capacity.");
            }
            if (double.IsNaN(input.ResourceMultiplier) || double.IsInfinity(input.ResourceMultiplier) ||
                input.ResourceMultiplier <= 0)
            {
                throw new TitanWorldsGenerationException("Input", "input.resourceMultiplier",
                    "resource multiplier must be a finite positive number.");
            }
            if (input.CreationVersion == null)
            {
                throw new TitanWorldsGenerationException("Input", "input.creationVersion",
                    "creation version is missing.");
            }

            // Vanilla dereferences every saved theme id while building the planet
            // theme candidate list. A stale id would throw an NRE deep inside
            // generation, so reject it before the original method is entered.
            if (LDB.themes == null || LDB.themes.Length == 0)
            {
                throw new TitanWorldsGenerationException("Precondition", "themes",
                    "the vanilla theme database is not ready.");
            }
            int[] effective = ThemeProto.themeIds;
            if (effective == null || effective.Length == 0 || effective.Length != LDB.themes.Length)
            {
                throw new TitanWorldsGenerationException("Precondition", "themes",
                    "the vanilla theme order is not initialized consistently with the database.");
            }
            var effectiveSet = new HashSet<int>();
            foreach (int id in effective)
            {
                if (id <= 0 || !effectiveSet.Add(id))
                {
                    throw new TitanWorldsGenerationException("Precondition", "themes",
                        "the vanilla theme order contains an invalid or duplicate id.");
                }
            }
            input.EffectiveThemeIds = (int[])effective.Clone();
            if (input.RequestedThemeIds != null)
            {
                if (input.RequestedThemeIds.Length == 0)
                {
                    throw new TitanWorldsGenerationException("Input", "input.requestedThemeIds",
                        "a saved theme set cannot be empty; vanilla would generate no theme candidates.");
                }
                foreach (int id in input.RequestedThemeIds)
                {
                    if (id <= 0 || LDB.themes.Select(id) == null)
                    {
                        throw new TitanWorldsGenerationException("Input", "input.requestedThemeIds",
                            "saved theme id " + id + " is not present in the current theme database.");
                    }
                    if (!effectiveSet.Contains(id))
                    {
                        throw new TitanWorldsGenerationException("Input", "input.requestedThemeIds",
                            "saved theme id " + id + " is outside the current theme order.");
                    }
                }
            }
            GalaxyValidator.ValidateCombat(input.Combat, "Input", "combat setting must be finite.");
        }
    }
}
