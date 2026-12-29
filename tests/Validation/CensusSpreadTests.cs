using System;
using System.Linq;
using System.Reflection;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class CensusSpreadTests
    {
        internal const int Seed = 12345678;
        // A spread the generator can make: wide systems at a capacity a mod can raise to.
        internal const int Systems = 120, Capacity = 256, Room = Capacity - Systems;

        public static void Register(Action<string, Action> run)
        {
            run("system cap is 80 at the game's capacity and half the capacity once raised, at most 999", SystemCap);
            run("census spread leaves a census that fits as drawn", Fits);
            run("census spread lowers all systems to the highest common ceiling and shares the rest in a seeded order", Ceiling);
            run("census spread charges two stars for the step from one star to two and fails a birth system that cannot fit", Steps);
            run("census spread leaves a galaxy that fits, no provider and compact systems unchanged", P5DysonUiTests.WithReferences(Unchanged));
            run("census spread keeps the birth design and gives the last systems suns when the galaxy overflows",
                P5DysonUiTests.WithReferences(Overflow));
            run("census spread round-trips and a load re-derives the counts whatever the capacity", P5DysonUiTests.WithReferences(RoundTrip));
            run("census spread logs one line with the lowered systems", P5DysonUiTests.WithReferences(LogLine));
            run("census spread has its own version and a galaxy that fits keeps the plain one", P5DysonUiTests.WithReferences(Versions));
            run("census spread JSON is strict and old JSON without it still reads", P5DysonUiTests.WithReferences(Strict));
            run("census spread refuses a compact design and a capacity generation cannot have had", P5DysonUiTests.WithReferences(Impossible));
        }

        private static void SystemCap()
        {
            Check(NewGameSettings.MaxStarCount == 80, "default");
            StarCapacityTests.With(2048, () =>
            {
                Check(NewGameSettings.MaxStarCount == 999, "ceiling");
                new NewGameSettings { Expanded = true, StarCount = 999 }.Freeze();
                Reject(() => new NewGameSettings { Expanded = true, StarCount = 1000 }.Freeze(), "1000 systems");
            });
            StarCapacityTests.With(1000, () => Check(NewGameSettings.MaxStarCount == 500, "between"));
            StarCapacityTests.With(256, () => Check(NewGameSettings.MaxStarCount == 128 && NewGameSettings.MinStarCount == 20, "just above the default"));
            Reject(() => new NewGameSettings { Expanded = true, StarCount = 81 }.Freeze(), "81 systems at 255");
        }

        // Birth system first. Costs: 3 for the birth system, then 4, 2 and 0 for a 4, a 2 and a single star.
        private static int[] Draws() =>
            new[] { 3 }.Concat(Enumerable.Repeat(1, 10)).Concat(Enumerable.Repeat(2, 10)).Concat(Enumerable.Repeat(4, 10)).ToArray();

        private static void Fits()
        {
            int[] draws = Draws();
            Check(CensusSpread.Plan(draws, 4, 63) == null && CensusSpread.Plan(draws, 4, 500) == null, "room for every draw");
        }

        private static void Ceiling()
        {
            int[] draws = Draws();
            CensusSpread spread = CensusSpread.Plan(draws, 4, 50);
            Check(spread.Ceiling == 2 && spread.Room == 50, "highest ceiling that fits: " + spread.Ceiling);
            int[] counts = spread.Counts(Seed, draws);
            Check(counts[0] == 3, "birth keeps its design");
            Check(Enumerable.Range(1, 20).All(i => counts[i] == draws[i]), "systems at or below the ceiling keep their draw");
            int[] above = Enumerable.Range(21, 10).ToArray();
            Check(above.All(i => counts[i] >= 2 && counts[i] <= 3), "the last systems still get suns");
            Check(above.Count(i => counts[i] == 3) == 7, "the seven left over stars each pay one step");
            Check(counts.Select(CensusSpread.Appended).Sum() == 50, "the room is used up");
            int[] order = above.OrderBy(i => GalacticMultiplicity.SpreadKey(Seed, i + 1)).ThenBy(i => i).ToArray();
            Check(order.Take(7).All(i => counts[i] == 3), "the steps follow the seeded order");
            Check(spread.Counts(Seed, draws).SequenceEqual(counts), "deterministic");
            Check(Enumerable.Range(1, 40).Any(seed => !spread.Counts(seed, draws).SequenceEqual(counts)), "the galaxy seed changes the order");
        }

        private static void Steps()
        {
            int[] draws = { 2, 3, 3, 3 };
            CensusSpread spread = CensusSpread.Plan(draws, 3, 5);
            int[] counts = spread.Counts(Seed, draws);
            Check(spread.Ceiling == 1 && counts[0] == 2, "only the birth system fits at ceiling 1");
            Check(counts.Skip(1).Count(c => c == 2) == 1 && counts.Skip(1).Count(c => c == 1) == 2, "one system pays 2 stars for its step");
            Reject(() => CensusSpread.Plan(new[] { 4, 4 }, 4, 3), "birth system alone does not fit");
            int[] lone = { 1, 4, 4 };
            CensusSpread free = CensusSpread.Plan(lone, 4, 3);
            int[] steps = free.Counts(Seed, lone);
            Check(free.Ceiling == 1 && steps[0] == 1 && steps.Sum(CensusSpread.Appended) == 2, "a single birth star costs nothing");
        }

        internal sealed class Fixture
        {
            internal GalaxyData Galaxy;
            internal P2Contract World;
            internal GalacticCentralContract Census => World.Galactic;
            internal string Json => World.Galactic.ToJson().ToJson();
        }

        internal static Fixture Generate(bool wide = true, bool provider = true, P2Contract restored = null, int systems = 20, GalaxyEdits edits = null)
        {
            // A design needs the natural generator and the birth-size layout.
            NewGameSettings draft = edits == null ? NewGameSettings.CreateNewGeneration(astrophysicalRules: null)
                : NewGameSettings.CreateNaturalGeneration();
            draft.Mode = GenerationMode.Master;
            draft.Master = MasterDesign.CreateGalacticTemplate(3);
            draft.Master.UsesWideSystems = wide;
            if (edits != null) draft.Master.Stars[0].Layout = P2Profile.CreateNewGeneration(PlanetaryLayout.CreateBirth());
            Fixture result = null;
            WithProvider(provider, () =>
            {
                var made = GalacticCentralContractTests.Generate(Seed, systems, 3, restored: restored, settings: restored == null ? draft : null, edits: edits);
                result = new Fixture { Galaxy = made.Galaxy, World = made.World };
            });
            return result;
        }

        internal static void WithProvider(bool registered, Action action)
        {
            FieldInfo id = typeof(TitanWorlds.Api.WideSystems).GetField("_provider", BindingFlags.NonPublic | BindingFlags.Static);
            object old = id.GetValue(null);
            id.SetValue(null, registered ? new SunProviderId { Guid = "test.provider", Name = "Test", Revision = 1 } : null);
            try { action(); }
            finally { id.SetValue(null, old); }
        }

        private static void Unchanged()
        {
            Fixture baseline = Generate();
            string json = baseline.Json;
            Check(baseline.Census.Spread == null && !json.Contains("spread"), "a census that fits has no spread");
            Check(baseline.Census.Systems.All(row => row.Count == row.Drawn), "every system keeps its draw");
            int appended = baseline.Census.Systems.Sum(row => CensusSpread.Appended(row.Count));
            Check(appended > 20, "the fixture has suns");
            StarCapacityTests.With(20 + appended, () => Check(Generate().Json == json, "an exact fit keeps the contract"));
            StarCapacityTests.With(20 + appended - 3, () =>
            {
                Check(Generate(provider: false).Json == json, "without a provider nothing changes");
                Fixture compact = Generate(wide: false);
                Check(compact.Census.Spread == null && compact.Census.Systems.All(row => row.Count == row.Drawn), "compact systems add no stars");
            });
        }

        internal static Fixture Legal(bool provider = true, GalaxyEdits edits = null) => Generate(provider: provider, systems: Systems, edits: edits);

        private static void Overflow()
        {
            StarCapacityTests.With(Capacity, () =>
            {
                GalacticCentralContract census = Legal().Census;
                int[] drawn = census.Systems.Select(row => row.Drawn).ToArray();
                Check(census.Spread != null && census.Spread.Ceiling == 2 && census.Spread.Room == Room, "ceiling 2 in the room");
                Check(census.Systems[0].Count == 3 && drawn[0] == 3, "birth keeps its design");
                Check(census.Systems.Sum(row => CensusSpread.Appended(row.Count)) == Room, "the room is used up");
                Check(census.Systems.All(row => row.Drawn < 2 || row.Count >= 2), "every system with companions keeps some");
                int steps = Room - drawn.Select((d, i) => CensusSpread.Appended(i == 0 ? d : Math.Min(d, 2))).Sum();
                int[] triples = Enumerable.Range(1, Systems - 1).Where(i => drawn[i] == 3)
                    .OrderBy(i => GalacticMultiplicity.SpreadKey(Seed, i + 1)).ThenBy(i => i).ToArray();
                Check(steps > 0 && steps < triples.Length, "the room steps some triples only");
                Check(Enumerable.Range(1, Systems - 1).Where(i => census.Systems[i].Count == 3).SequenceEqual(triples.Take(steps).OrderBy(i => i)),
                    "the steps go first in the seeded order");
                for (int i = 0; i < Systems; i++)
                    Check(census.Systems[i].Central?.Members.Length == census.Systems[i].Count || (census.Systems[i].Count == 1 && census.Systems[i].Central == null),
                        "the hierarchy has the lowered count");
                Check(Legal().Json == census.ToJson().ToJson(), "deterministic");
                Check(WideHosts(Legal()).All(host => host.Members.Length == census.ForHost(host.Id).Count), "suns follow the lowered count");
            });
        }

        private static (int Id, CentralStarMember[] Members)[] WideHosts(Fixture fixture) => fixture.World.WideHosts();

        private static void RoundTrip()
        {
            StarCapacityTests.With(Capacity, () =>
            {
                Fixture made = Legal();
                string json = made.Json;
                JsonValue doc = P2ContractJson.FromRoundTrip(made.World);
                Check(doc.Get("galactic").Has("spread") && doc.Get("galactic").Get("spread").ToJson() ==
                    "{\"ceiling\":2,\"room\":" + Room + "}", "the spread is written");
                P2Contract parsed = P2ContractJson.FromJson(doc);
                Check(parsed.Galactic.ToJson().ToJson() == json, "the JSON round-trips");
                Fixture restored = null;
                StarCapacityTests.With(2048, () => restored = Generate(restored: parsed, systems: Systems));
                Check(restored.Json == json, "a load at another capacity makes the same census");
                Check(restored.Census.Systems.Select(r => r.Count).SequenceEqual(made.Census.Systems.Select(r => r.Count)), "counts");
            });
        }

        private static void LogLine()
        {
            StarCapacityTests.With(Capacity, () =>
            {
                GalacticCentralContract census = Legal().Census;
                int lowered = census.Systems.Count(row => row.Count < row.Drawn);
                Check(lowered > 0, "the fixture lowers some systems");
                Check(census.SpreadLog == "TW_CENSUS_SPREAD systems=" + Systems + " ceiling=2 room=" + Room + " lowered=" + lowered,
                    "the log line");
            });
        }

        private static void Versions()
        {
            Fixture plain = Generate();
            JsonValue plainDoc = P2ContractJson.FromRoundTrip(plain.World).Get("galactic");
            string plainVersion = GalacticMultiplicity.VersionFor(plain.World.UsesAstrophysicalRules, false);
            Check(plainDoc.Get("version").AsString() == plainVersion && !plainDoc.Has("spread"), "a galaxy that fits keeps the plain version");
            Check(GalacticMultiplicity.Version == "titanworlds-multiplicity-1" && GalacticMultiplicity.CoevalVersion == "titanworlds-multiplicity-2",
                "the 1.1.6 versions are unchanged");
            StarCapacityTests.With(Capacity, () =>
            {
                Fixture spread = Legal();
                string text = P2ContractJson.ToCanonicalJson(spread.World);
                JsonValue doc = P2ContractJson.FromRoundTrip(spread.World).Get("galactic");
                string expected = GalacticMultiplicity.VersionFor(spread.World.UsesAstrophysicalRules, true);
                Check(doc.Get("version").AsString() == expected && doc.Has("spread") && expected != plainVersion &&
                    expected.EndsWith("-spread", StringComparison.Ordinal), "a spread galaxy writes the spread version");
                Check(P2ContractJson.FromJson(JsonValue.Parse(text)).Galactic.Version == expected, "it reads back");
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(text.Replace(expected, plainVersion))), "plain version with a spread");
                string dropped = text.Replace(",\"spread\":{\"ceiling\":2,\"room\":" + Room + "}", "");
                Check(dropped != text, "the fixture writes the spread");
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(dropped)), "spread version without a spread");
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(dropped.Replace(expected, plainVersion))), "spread removed, plain version, counts lowered");
            });
        }

        private static void Strict()
        {
            Fixture baseline = Generate();
            JsonValue plain = P2ContractJson.FromRoundTrip(baseline.World);
            Check(P2ContractJson.FromJson(plain).Galactic.Spread == null, "old JSON reads");
            JsonValue forged = P2ContractJson.FromRoundTrip(baseline.World);
            forged.Get("galactic").Add("spread", JsonValue.Object(null).Add("ceiling", JsonValue.Number(2)).Add("room", JsonValue.Number(Capacity - 20)));
            Reject(() => P2ContractJson.FromJson(forged), "a spread nobody needed");
            StarCapacityTests.With(Capacity, () =>
            {
                string good = P2ContractJson.ToCanonicalJson(Legal().World);
                foreach (string bad in new[] { "\"ceiling\":1", "\"ceiling\":3", "\"ceiling\":0", "\"room\":" + (Room + 1), "\"room\":-1" })
                {
                    Reject(() => P2ContractJson.FromJson(JsonValue.Parse(Edited(good, bad))), bad);
                }
                string dropped = good.Replace(",\"spread\":{\"ceiling\":2,\"room\":" + Room + "}", "");
                Check(dropped != good, "the fixture writes the spread");
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(dropped)), "counts without their spread");
            });
        }

        // The spread member named by bad ("key":value) set to that value.
        private static string Edited(string json, string bad)
        {
            string key = bad.Substring(0, bad.IndexOf(':') + 1);
            int at = json.IndexOf(key, json.IndexOf("\"spread\"", StringComparison.Ordinal), StringComparison.Ordinal);
            int end = json.IndexOfAny(new[] { ',', '}' }, at);
            return json.Substring(0, at) + bad + json.Substring(end);
        }

        private static void Impossible()
        {
            StarCapacityTests.With(Capacity, () =>
            {
                string good = P2ContractJson.ToCanonicalJson(Legal().World);
                // Room 100 is capacity 220, 2000 is 2120 and 135 is 255, which allows 80 systems.
                foreach (int room in new[] { 100, 2000, 135 })
                    Check(Illegal(() => P2ContractJson.FromJson(JsonValue.Parse(Edited(good, "\"room\":" + room)))), "room " + room);
                Fixture compact = Legal();
                compact.World.Master.UsesWideSystems = false;
                Check(Illegal(() => compact.Census.Validate(compact.World)), "a compact design");
            });
        }

        private static bool Illegal(Action action) => RefusedAt(action).StartsWith("galactic.spread: The census spread needs", StringComparison.Ordinal);

        private static string RefusedAt(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException e) { return e.DataPath + ": " + e.Reason; }
            throw new InvalidOperationException("expected a refusal");
        }

        private static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (TitanWorldsGenerationException) { return; }
            throw new InvalidOperationException("expected rejection for " + reason);
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }
    }
}
