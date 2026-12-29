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

        /// <summary>Only the birth system (index 0) is reserved: the census of a world without designs.</summary>
        private static bool[] BirthOnly(int length)
        {
            var reserved = new bool[length];
            reserved[0] = true;
            return reserved;
        }

        /// <summary>The spread that fits these draws (index = host id - 1, the birth system first) into the room, or null when none is needed.</summary>
        internal static CensusSpread Plan(int[] draws, int maximum, int room) => Plan(draws, BirthOnly(draws.Length), maximum, room);

        /// <summary>As above for counts where reserved hosts (birth, designed) keep theirs and only the others are lowered.</summary>
        internal static CensusSpread Plan(int[] counts, bool[] reserved, int maximum, int room)
        {
            P2Contract.Require(reserved.Length == counts.Length && reserved[0], "galactic.spread",
                "The census reservation does not match the census.");
            if (Cost(counts, reserved, maximum) <= room) return null;
            for (int ceiling = maximum - 1; ceiling >= 1; ceiling--)
                if (Cost(counts, reserved, ceiling) <= room) return new CensusSpread(ceiling, room);
            int designed = reserved.Count(r => r) - 1;
            throw new TitanWorldsGenerationException("Census", "galactic.systems", designed == 0
                ? "The birth system alone adds " + Appended(counts[0]) + " stars, but only " + room +
                  " fit into the star capacity. Choose fewer systems or a smaller birth system."
                : "The birth system and the " + designed + " designed systems add " + Cost(counts, reserved, 1) +
                  " stars, but only " + room + " fit into the star capacity. Choose fewer systems or fewer designed stars.");
        }

        /// <summary>The member counts after the spread; draws[0] is the birth system, which keeps its design.</summary>
        internal int[] Counts(int galaxySeed, int[] draws) => Counts(galaxySeed, draws, BirthOnly(draws.Length));

        /// <summary>The member counts after the spread; reserved hosts keep theirs.</summary>
        internal int[] Counts(int galaxySeed, int[] counts, bool[] reserved)
        {
            P2Contract.Require(reserved.Length == counts.Length && reserved[0], "galactic.spread",
                "The census reservation does not match the census.");
            var result = new int[counts.Length];
            int used = 0;
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = reserved[i] ? counts[i] : Math.Min(counts[i], Ceiling);
                used += Appended(result[i]);
            }
            P2Contract.Require(Ceiling >= 1 && Room >= 0 && used <= Room, "galactic.spread",
                "The frozen census ceiling does not fit its room.");
            int left = Room - used;
            foreach (int i in Enumerable.Range(1, result.Length - 1).Where(i => !reserved[i] && counts[i] > Ceiling)
                .OrderBy(i => GalacticMultiplicity.SpreadKey(galaxySeed, i + 1)).ThenBy(i => i))
            {
                int step = result[i] == 1 ? 2 : 1;
                if (step > left) continue;
                result[i]++;
                left -= step;
            }
            return result;
        }

        internal JsonValue ToJson() => JsonValue.Object(null)
            .Add("ceiling", JsonValue.Number(Ceiling)).Add("room", JsonValue.Number(Room));

        internal static CensusSpread FromJson(JsonValue doc) => new CensusSpread(doc.Get("ceiling").AsInt(), doc.Get("room").AsInt());

        private static int Cost(int[] counts, bool[] reserved, int ceiling)
        {
            int cost = 0;
            for (int i = 0; i < counts.Length; i++) cost += Appended(reserved[i] ? counts[i] : Math.Min(counts[i], ceiling));
            return cost;
        }
    }
}
