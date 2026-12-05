using TitanWorlds.Models;

namespace TitanWorlds.Generation
{
    internal static class StellarEvolutionRules
    {
        private const StellarEvolution Known = StellarEvolution.Remnant | StellarEvolution.Exposed |
            StellarEvolution.WhiteDwarfCompanion | StellarEvolution.GiantCompanion;
        private const StellarEvolution Reserves = StellarEvolution.Remnant | StellarEvolution.WhiteDwarfCompanion;

        internal static StellarEvolution ForHost(EStarType primary, CentralMultiStarContract central)
        {
            StellarEvolution flags = Exposure(primary);
            if (central == null) return flags;
            for (int i = 1; i < central.Members.Length; i++)
            {
                EStarType type = central.Members[i].Type;
                flags |= Exposure(type);
                if (type == EStarType.WhiteDwarf)
                    flags |= StellarEvolution.WhiteDwarfCompanion;
                if (type == EStarType.GiantStar)
                    flags |= StellarEvolution.GiantCompanion;
            }
            return flags;
        }

        private static StellarEvolution Exposure(EStarType type) => type switch
        {
            EStarType.BlackHole or EStarType.NeutronStar => StellarEvolution.Remnant,
            EStarType.WhiteDwarf or EStarType.GiantStar => StellarEvolution.Exposed,
            _ => StellarEvolution.None
        };

        internal static bool StripsEnvironment(StellarEvolution flags) =>
            (flags & (StellarEvolution.Remnant | StellarEvolution.Exposed)) != 0;

        internal static bool IsEcologicalWater(int theme) => theme is 8 or 14 or 15 or 16 or 18 or 22;

        internal static bool IsExposedAlternative(int theme) => theme is 9 or 11 or 13 or 19 or 23 or 25;

        internal static double ThemeWeight(StellarEvolution flags, int theme)
        {
            if (!StripsEnvironment(flags)) return 1.0;
            bool remnant = (flags & StellarEvolution.Remnant) != 0;
            if (IsEcologicalWater(theme)) return remnant ? 0.05 : 0.20;
            return theme switch
            {
                9 or 13 => remnant ? 4.0 : 2.5,
                19 or 23 or 25 => remnant ? 3.0 : 1.8,
                11 => remnant ? 5.0 : 2.0,
                _ => 1.0
            };
        }

        internal static void Validate(StarContract star, string path)
        {
            StellarEvolution flags = star.Evolution;
            StellarEvolution unavailable = star.UnavailableReserves;
            P2Contract.Require((flags & ~Known) == 0 && (unavailable & ~(flags & Reserves)) == 0 &&
                ((flags & (StellarEvolution.WhiteDwarfCompanion | StellarEvolution.GiantCompanion)) == 0 ||
                    (flags & StellarEvolution.Exposed) != 0), path + ".evolution",
                "This host has invalid frozen stellar evolution or reserve availability.");

            int magReserves = 0;
            int dwarfReserves = 0;
            foreach (BodyContract body in star.Bodies)
            {
                EvolutionVeinGoal[] goals = body.EvolutionVeins;
                if (goals == null || goals.Length == 0) continue;
                string bodyPath = path + ".bodies[" + body.Index + "].evolutionVeins";
                P2Contract.Require(!body.Gas && !body.Birth, bodyPath, "Only non-birth rocky bodies can host evolved minerals.");
                int dwarfTypes = 0;
                EVeinType previous = EVeinType.None;
                foreach (EvolutionVeinGoal goal in goals)
                {
                    StellarEvolution eligible = goal.Type switch
                    {
                        EVeinType.Mag => StellarEvolution.Remnant,
                        EVeinType.Diamond or EVeinType.Fractal => StellarEvolution.WhiteDwarfCompanion,
                        EVeinType.Grat => StellarEvolution.WhiteDwarfCompanion | StellarEvolution.Remnant,
                        EVeinType.Bamboo or EVeinType.Silicium or EVeinType.Titanium => StellarEvolution.GiantCompanion,
                        _ => StellarEvolution.None
                    };
                    P2Contract.Require(goal.Type > previous && goal.Clusters >= 2 && goal.Clusters <= 5 &&
                        (eligible & flags) != 0, bodyPath, "The frozen ore type or cluster count is out of range.");
                    previous = goal.Type;
                    if (!goal.Guaranteed) continue;
                    if (goal.Type == EVeinType.Mag) magReserves++;
                    else
                    {
                        P2Contract.Require(goal.Type is EVeinType.Diamond or EVeinType.Fractal or EVeinType.Grat &&
                            (flags & StellarEvolution.WhiteDwarfCompanion) != 0,
                            bodyPath, "This ore does not have a system guarantee.");
                        dwarfTypes++;
                    }
                }
                P2Contract.Require(dwarfTypes <= 2, bodyPath, "A white dwarf reserve can use at most two marker ore types.");
                if (dwarfTypes > 0) dwarfReserves++;
            }

            StellarEvolution expected = flags & Reserves & ~unavailable;
            P2Contract.Require(magReserves == ((expected & StellarEvolution.Remnant) != 0 ? 1 : 0) &&
                dwarfReserves == ((expected & StellarEvolution.WhiteDwarfCompanion) != 0 ? 1 : 0), path + ".evolution",
                "Each evolution guarantee must name exactly one rocky body when suitable land exists.");
        }
    }
}
