using System;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;
using static TitanWorlds.ValidationTests.CensusSpreadTests;

namespace TitanWorlds.ValidationTests
{
    internal static class CensusReservationTests
    {
        public static void Register(Action<string, Action> run)
        {
            run("census reservation keeps reserved counts and spreads only the automatic hosts", Planner);
            run("census reservation without designs gives the counts of the birth-only spread", NoDesigns);
            run("census reservation refuses designs that alone exceed the room and names the totals", Refusal);
            run("census reservation spreads a planet-only host like a plain one and keeps a designed host's count",
                P5DysonUiTests.WithReferences(Designed));
            run("census reservation replays from the JSON and refuses a tampered design count or spread",
                P5DysonUiTests.WithReferences(Tampered));
            run("census reservation names the host in a failure of a lowered, designed or birth host", P5DysonUiTests.WithReferences(Naming));
        }

        private static void Planner()
        {
            int[] counts = { 3, 3, 3, 3, 3 };
            bool[] reserved = { true, false, true, false, false };
            CensusSpread spread = CensusSpread.Plan(counts, reserved, 3, 11);
            Check(spread.Ceiling == 1, "ceiling 1: the reserved stars cost 6");
            int[] after = spread.Counts(Seed, counts, reserved);
            Check(after[0] == 3 && after[2] == 3, "reserved hosts keep their counts");
            Check(after.Select(CensusSpread.Appended).Sum() == 10 && after.Count(c => c == 2) == 2 && after.Count(c => c == 1) == 1,
                "the room left goes to two automatic hosts: " + string.Join(",", after));
            Check(spread.Counts(Seed, counts, reserved).SequenceEqual(after), "deterministic");
            Check(CensusSpread.Plan(counts, reserved, 3, 15) == null, "no spread when everything fits");
            Reject(() => spread.Counts(Seed, counts, new[] { false, false, true, false, false }), "the birth system must be reserved");
        }

        // The pre-reservation algorithm, kept as the oracle for a world without designs.
        private static int[] OldCounts(int seed, int[] draws, int ceiling, int room)
        {
            var counts = draws.Select((d, i) => i == 0 ? d : Math.Min(d, ceiling)).ToArray();
            int left = room - counts.Sum(CensusSpread.Appended);
            foreach (int i in Enumerable.Range(1, counts.Length - 1).Where(i => draws[i] > ceiling)
                .OrderBy(i => GalacticMultiplicity.SpreadKey(seed, i + 1)).ThenBy(i => i))
            {
                int step = counts[i] == 1 ? 2 : 1;
                if (step > left) continue;
                counts[i]++;
                left -= step;
            }
            return counts;
        }

        private static void NoDesigns()
        {
            foreach (int seed in new[] { 1, 7, 12345678, 99999 })
            foreach (int room in new[] { 40, 50, 63, 70 })
            {
                var draws = new[] { 3 }.Concat(Enumerable.Range(0, 30).Select(i => 1 + (i * 7 + seed) % 4)).ToArray();
                CensusSpread old = CensusSpread.Plan(draws, 4, room);
                bool[] birth = new bool[draws.Length];
                birth[0] = true;
                CensusSpread masked = CensusSpread.Plan(draws, birth, 4, room);
                Check((old == null) == (masked == null) && (old == null || old.Ceiling == masked.Ceiling), "same ceiling");
                if (old == null) continue;
                Check(masked.Counts(seed, draws, birth).SequenceEqual(OldCounts(seed, draws, old.Ceiling, room)), "same counts " + seed + "/" + room);
                Check(old.Counts(seed, draws).SequenceEqual(masked.Counts(seed, draws, birth)), "two-argument form");
            }
        }

        private static void Refusal()
        {
            string alone = RefusedWith(() => CensusSpread.Plan(new[] { 4, 4 }, 4, 3));
            Check(alone == "The birth system alone adds 4 stars, but only 3 fit into the star capacity. Choose fewer systems or a smaller birth system.",
                "birth-only wording: " + alone);
            string designs = RefusedWith(() => CensusSpread.Plan(new[] { 3, 3, 3, 1 }, new[] { true, true, true, false }, 3, 8));
            Check(designs.Contains("The birth system and the 2 designed systems add 9 stars, but only 8 fit") &&
                designs.Contains("fewer designed stars"), "designs wording: " + designs);
        }

        private static string RefusedWith(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException e) { return e.Reason; }
            throw new InvalidOperationException("expected a refusal");
        }

        private static HostEdit Stellar(GalaxyData galaxy, int id, params StarChoice[] members) => new HostEdit
            { HostId = id, NativeSeed = galaxy.stars[id - 1].seed, Members = members, Rolls = new int[members.Length] };

        private static HostEdit PlanetsOnly(GalaxyData galaxy, int id)
        {
            var edit = new HostEdit { HostId = id, NativeSeed = galaxy.stars[id - 1].seed, Planets = new PlanetTree() };
            edit.Planets.Add(0, false, 10);
            return edit;
        }

        // A designed host and a planet-only host that the spread lowers, from the hosts that draw the maximum.
        private static (int Designed, int PlanetOnly, Func<bool, GalaxyEdits> Edits) Picks(Fixture plain)
        {
            int[] triples = Enumerable.Range(1, Systems - 1).Where(i => plain.Census.Systems[i].Drawn == 3).Take(2).ToArray();
            Check(triples.Length == 2, "the fixture draws triples");
            int designed = triples[0] + 1, planetOnly = triples[1] + 1;
            return (designed, planetOnly, withPlanets =>
            {
                var edits = new GalaxyEdits(Seed, Systems);
                edits.Hosts.Add(designed, Stellar(plain.Galaxy, designed, StarChoice.K, StarChoice.Auto, StarChoice.M));
                if (withPlanets) edits.Hosts.Add(planetOnly, PlanetsOnly(plain.Galaxy, planetOnly));
                return edits;
            });
        }

        private static void Designed()
        {
            StarCapacityTests.With(Capacity, () =>
            {
                Fixture plain = Legal();
                var pick = Picks(plain);
                Fixture without = Legal(edits: pick.Edits(false)), with = Legal(edits: pick.Edits(true));
                GalacticCentralContract census = with.Census;
                Check(census.Spread != null && census.Systems.Sum(row => CensusSpread.Appended(row.Count)) <= Room, "a spread inside the room");
                GalacticSystemContract designed = census.ForHost(pick.Designed), planets = census.ForHost(pick.PlanetOnly);
                Check(designed.Edit != null && designed.Count == 3 && designed.Central.Members.Length == 3, "the designed host keeps its design count");
                Check(designed.Count > census.Spread.Ceiling, "which is above the ceiling");
                Check(planets.Edit == null && planets.Count >= 2 && planets.Count <= planets.Drawn, "the planet-only host is automatic");
                Check(census.Systems.Select(row => row.Count).SequenceEqual(without.Census.Systems.Select(row => row.Count)),
                    "a planet edit leaves every count as without it");
                Check(with.World.Stars[pick.PlanetOnly - 1].Bodies.Length == 1 && without.World.Stars[pick.PlanetOnly - 1].Bodies.Length > 1,
                    "its planets follow the edit");
                Check(census.SpreadLog.EndsWith("lowered=" + census.Systems.Count(row => row.Edit == null && row.Count < row.Drawn), StringComparison.Ordinal),
                    "the log counts automatic hosts only");
                Check(census.Systems.All(row => row.Edit != null || row.Count <= row.Drawn), "automatic hosts never exceed their draw");
            });
        }

        private static void Tampered()
        {
            StarCapacityTests.With(Capacity, () =>
            {
                Fixture plain = Legal();
                var pick = Picks(plain);
                Fixture made = Legal(edits: pick.Edits(true));
                string json = P2ContractJson.ToCanonicalJson(made.World);
                P2Contract parsed = P2ContractJson.FromJson(JsonValue.Parse(json));
                Check(parsed.Galactic.ToJson().ToJson() == made.Json, "the JSON round-trips");
                Fixture restored = null;
                StarCapacityTests.With(2048, () => restored = Generate(restored: parsed, systems: Systems));
                Check(restored.Json == made.Json, "a load re-derives the counts from the designs");
                restored.Census.Validate(restored.World);
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(TamperRow(json, pick.Designed, "\"initialCount\":3", "\"initialCount\":2"))),
                    "designed count");
                Reject(() => P2ContractJson.FromJson(JsonValue.Parse(TamperRow(json, pick.PlanetOnly, "\"initialCount\":" + made.Census.ForHost(pick.PlanetOnly).Count,
                    "\"initialCount\":" + (made.Census.ForHost(pick.PlanetOnly).Count + 1)))), "automatic count");
                foreach (string bad in new[] { "\"ceiling\":3", "\"ceiling\":1", "\"room\":" + (Room + 1) })
                    Reject(() => P2ContractJson.FromJson(JsonValue.Parse(EditedSpread(json, bad))), bad);
            });
        }

        private static string TamperRow(string json, int host, string from, string to)
        {
            int start = json.IndexOf("\"galactic\"", StringComparison.Ordinal);
            int row = json.IndexOf("\"hostId\":" + host + ",", start, StringComparison.Ordinal);
            int at = json.IndexOf(from, row, StringComparison.Ordinal);
            Check(start >= 0 && row >= 0 && at >= 0, "row found");
            return json.Substring(0, at) + to + json.Substring(at + from.Length);
        }

        private static string EditedSpread(string json, string bad)
        {
            string key = bad.Substring(0, bad.IndexOf(':') + 1);
            int at = json.IndexOf(key, json.IndexOf("\"spread\"", StringComparison.Ordinal), StringComparison.Ordinal);
            int end = json.IndexOfAny(new[] { ',', '}' }, at);
            return json.Substring(0, at) + bad + json.Substring(end);
        }

        private static void Naming()
        {
            StarCapacityTests.With(Capacity, () =>
            {
                Fixture plain = Legal();
                var pick = Picks(plain);
                GalacticCentralContract census = Legal(edits: pick.Edits(false)).Census;
                var failure = new TitanWorldsGenerationException("Contract", "central.innermostOrbitAu", "why");
                GalacticSystemContract lowered = census.Systems.First(row => row.Edit == null && !row.IsBirth && row.Count < row.Drawn);
                string text = Message(plain, lowered, failure);
                Check(text.StartsWith("Host " + lowered.HostId + " (", StringComparison.Ordinal) &&
                    text.Contains("kept " + lowered.Count + " of its " + lowered.Drawn + " drawn stars. why"), "lowered: " + text);
                Check(Message(plain, census.ForHost(pick.Designed), failure).Contains("selected 3 stars. why"), "designed");
                Check(Message(plain, census.Systems[0], failure).Contains("selected " + census.Systems[0].Count + " stars. why"), "birth");
                GalacticSystemContract kept = census.Systems.First(row => row.Edit == null && !row.IsBirth && row.Count == row.Drawn);
                Check(Message(plain, kept, failure).Contains("drew " + kept.Count + " stars. why"), "unlowered");
            });
        }

        private static string Message(Fixture fixture, GalacticSystemContract row, TitanWorldsGenerationException failure) =>
            CentralMultiStarRuntime.HostFailure(fixture.Galaxy.stars[row.HostId - 1], row, failure).Reason;

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }

        private static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (TitanWorldsGenerationException) { return; }
            throw new InvalidOperationException("expected rejection for " + reason);
        }
    }
}
