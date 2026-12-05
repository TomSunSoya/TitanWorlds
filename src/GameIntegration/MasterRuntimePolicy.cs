using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    internal static class MasterRuntimePolicy
    {
        internal const string ExperimentDisabled = "Enable Experimental / EnableMovingStarSystems in the Titan Worlds config.";
        internal const string PeaceRequired = "Moving star systems currently require Peace mode. Turn off Dark Fog before previewing for start.";

        internal static string StartBlockReason(bool needsMotion, bool experimentEnabled, bool peace)
        {
            if (!needsMotion) return null;
            if (!experimentEnabled) return ExperimentDisabled;
            return peace ? null : PeaceRequired;
        }

        internal static void RequireAvailable(bool experimentEnabled, bool peace)
        {
            string issue = StartBlockReason(true, experimentEnabled, peace);
            if (issue != null) throw Invalid(issue);
        }

        internal static void RequirePeace(GenerationInput input)
        {
            if (input?.IsPeaceMode != true) throw Invalid(PeaceRequired);
        }

        internal static bool HasMovingEndpoint(int members, int fromAstroId, int toAstroId)
        {
            int fromStar = fromAstroId / 100;
            int toStar = toAstroId / 100;
            return (fromStar >= 1 && fromStar <= members) || (toStar >= 1 && toStar <= members);
        }

        private static TitanWorldsGenerationException Invalid(string reason) =>
            new TitanWorldsGenerationException("Master runtime", "master", reason);
    }
}
