using System;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>
    /// Lowers the census when the suns of every drawn system would not fit the star capacity: one ceiling for all
    /// systems, then the room left over goes to systems above it, one step each, in a seeded order.
    /// </summary>
    internal sealed class CensusSpread
    {
        internal CensusSpread(int ceiling, int room)
        {
            Ceiling = ceiling;
            Room = room;
        }

        internal int Ceiling { get; }
        internal int Room { get; }

        /// <summary>Stars a system of this size appends: one per member, none for a single star.</summary>
        internal static int Appended(int count) => count > 1 ? count : 0;

        /// <summary>The spread that fits these draws (index = host id - 1, the birth system first) into the room, or null when none is needed.</summary>
        internal static CensusSpread Plan(int[] draws, int maximum, int room)
        {
            if (Cost(draws, maximum) <= room) return null;
            for (int ceiling = maximum - 1; ceiling >= 1; ceiling--)
                if (Cost(draws, ceiling) <= room) return new CensusSpread(ceiling, room);
            throw new TitanWorldsGenerationException("Census", "galactic.systems",
                "The birth system alone adds " + Appended(draws[0]) + " stars, but only " + room +
                " fit into the star capacity. Choose fewer systems or a smaller birth system.");
        }

        /// <summary>The member counts after the spread; draws[0] is the birth system, which keeps its design.</summary>
        internal int[] Counts(int galaxySeed, int[] draws)
        {
            var counts = new int[draws.Length];
            int used = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                counts[i] = i == 0 ? draws[0] : Math.Min(draws[i], Ceiling);
                used += Appended(counts[i]);
            }
            P2Contract.Require(Ceiling >= 1 && Room >= 0 && used <= Room, "galactic.spread",
                "The frozen census ceiling does not fit its room.");
            int left = Room - used;
            foreach (int i in Enumerable.Range(1, counts.Length - 1).Where(i => draws[i] > Ceiling)
                .OrderBy(i => GalacticMultiplicity.SpreadKey(galaxySeed, i + 1)).ThenBy(i => i))
            {
                int step = counts[i] == 1 ? 2 : 1;
                if (step > left) continue;
                counts[i]++;
                left -= step;
            }
            return counts;
        }

        internal JsonValue ToJson() => JsonValue.Object(null)
            .Add("ceiling", JsonValue.Number(Ceiling)).Add("room", JsonValue.Number(Room));

        internal static CensusSpread FromJson(JsonValue doc) => new CensusSpread(doc.Get("ceiling").AsInt(), doc.Get("room").AsInt());

        private static int Cost(int[] draws, int ceiling)
        {
            int cost = Appended(draws[0]);
            for (int i = 1; i < draws.Length; i++) cost += Appended(Math.Min(draws[i], ceiling));
            return cost;
        }
    }
}
