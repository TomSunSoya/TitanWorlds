using System;
using System.Linq;
using System.Reflection;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    /// <summary>A lobby client previews the host's census, whatever its own capacity and sun provider.</summary>
    internal static class LobbyBudgetTests
    {
        public static void Register(Action<string, Action> run)
        {
            run("lobby client census equals the host's at another capacity, with or without a provider",
                P5DysonUiTests.WithReferences(SameCensus));
            run("lobby client below the host's capacity refuses the preview with the capacity wording",
                P5DysonUiTests.WithReferences(BelowHost));
            run("census budget is the local capacity with a provider, else none", Local);
        }

        private static void WithBudget(int? budget, Action action)
        {
            FieldInfo field = typeof(P2Runtime).GetField("_generationSettings", BindingFlags.NonPublic | BindingFlags.Static);
            object old = field.GetValue(null);
            FrozenNewGameSettings frozen = NewGameSettings.CreateNaturalGeneration().Freeze();
            frozen.CensusBudget = budget;
            field.SetValue(null, frozen);
            try { action(); }
            finally { field.SetValue(null, old); }
        }

        private static void SameCensus()
        {
            int capacity = CensusSpreadTests.Capacity;
            string host = null;
            StarCapacityTests.With(capacity, () =>
            {
                CensusSpreadTests.WithProvider(true, () => Check(P2Runtime.CensusBudget == capacity, "the host's budget is its capacity"));
                host = CensusSpreadTests.Legal().Json;
                Check(host.Contains("spread"), "the host spread");
            });
            StarCapacityTests.With(2048, () =>
            {
                Check(CensusSpreadTests.Legal().Json != host, "without the budget the client previews another galaxy");
                WithBudget(capacity, () =>
                {
                    Check(CensusSpreadTests.Legal().Json == host, "the client census equals the host's");
                    Check(CensusSpreadTests.Legal(provider: false).Json == host, "a client without the provider gets the same census");
                });
            });
        }

        private static void BelowHost()
        {
            CensusSpreadTests.Fixture baseline = CensusSpreadTests.Generate();
            int total = 20 + baseline.Census.Systems.Sum(row => CensusSpread.Appended(row.Count));
            int client = total - 3;
            StarCapacityTests.With(client, () => WithBudget(2048, () =>
            {
                string reason = null;
                try { CensusSpreadTests.Generate(); }
                catch (TitanWorldsGenerationException e) { reason = e.Reason; }
                Check(reason == SunMapping.CapacityReason(total) && reason != null && reason.Contains("at least " + total), "refused: " + reason);
            }));
        }

        private static void Local()
        {
            StarCapacityTests.With(1024, () =>
            {
                CensusSpreadTests.WithProvider(true, () => Check(P2Runtime.CensusBudget == 1024, "provider"));
                CensusSpreadTests.WithProvider(false, () => Check(P2Runtime.CensusBudget == 0, "no provider"));
            });
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }
    }
}
