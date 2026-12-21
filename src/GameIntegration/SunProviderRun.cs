using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Api;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Calls the registered sun provider at the end of a generation and checks what it made.</summary>
    internal static class SunProviderRun
    {
        private const string Stage = "Sun provider";
        private const string Path = "sunProvider";

        /// <summary>Makes the suns of the contract's wide hosts; a load compares with the saved mapping, a new game stores it.</summary>
        internal static void Apply(GalaxyData galaxy, P2Contract contract, bool load)
        {
            (int Id, int Members)[] hosts = contract?.WideHosts() ?? new (int, int)[0];
            if (WideSystems.Instance == null && hosts.Length == 0) return;
            SunMapping made = Resolve(WideSystems.Instance, WideSystems.Provider, galaxy, hosts,
                contract?.UsesCombatLayout == true, contract?.Suns, load);
            if (contract != null) contract.Suns = made;
        }

        /// <summary>Run, then on a load compare with the saved mapping; a mismatch discards and throws.</summary>
        internal static SunMapping Resolve(ISunProvider provider, SunProviderId id, GalaxyData galaxy,
            (int Id, int Members)[] hosts, bool combat, SunMapping saved, bool load)
        {
            SunMapping made = Run(provider, id, galaxy, hosts, combat);
            if (load && SunMapping.MismatchReason(saved, made) is string mismatch)
            {
                Discard(provider, galaxy);
                throw Refusal(mismatch);
            }
            return made;
        }

        /// <summary>Creates and validates the suns; returns the made mapping (null without spans) or discards and throws.</summary>
        internal static SunMapping Run(ISunProvider provider, SunProviderId id, GalaxyData galaxy,
            (int Id, int Members)[] hosts, bool combat)
        {
            if (provider == null)
            {
                if (hosts.Length != 0) throw Refusal("No sun provider is installed for the wide multi-star systems.");
                return null;
            }
            int generated = galaxy.starCount;
            try
            {
                IReadOnlyList<SunSpan> spans;
                try { spans = provider.CreateSuns(galaxy, hosts.Select(h => h.Id).ToArray()) ?? new SunSpan[0]; }
                catch (Exception e) { throw Refusal(id.Name + " could not create the suns: " + e.Message + "."); }
                string reason = SunMapping.SpanReason(id.Name, hosts, generated, galaxy.starCount, spans) ??
                    StarReason(id.Name, galaxy, spans, combat);
                if (reason != null) throw Refusal(reason);
                if (spans.Count == 0) return null;
                var made = new SunMapping { Provider = id, Spans = spans.ToArray() };
                TitanWorldsPlugin.SafeLogInfo("TW_SUNS provider=" + id.Guid + " revision=" + id.Revision + " spans=" + made);
                return made;
            }
            catch
            {
                Discard(provider, galaxy);
                throw;
            }
        }

        /// <summary>Asks the provider to drop its suns; never throws.</summary>
        internal static void Discard(GalaxyData galaxy) => Discard(WideSystems.Instance, galaxy);

        private static void Discard(ISunProvider provider, GalaxyData galaxy)
        {
            try { provider?.Discard(galaxy); }
            catch (Exception e) { TitanWorldsPlugin.SafeLogWarning("TW_SUNS_DISCARD_FAILED " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>Whether the live galaxy still holds the contract's suns: its stars are the generated ones plus the mapped spans.</summary>
        internal static bool MatchesGalaxy(GalaxyData galaxy, P2Contract contract)
        {
            (int Id, int Members)[] hosts = contract.WideHosts();
            if (hosts.Length == 0) return true;
            return contract.Suns != null &&
                SunMapping.SpanReason("", hosts, contract.Stars.Length, galaxy.starCount, contract.Suns.Spans) == null;
        }

        /// <summary>Why a made sun star is unusable (G1, G2), or null.</summary>
        internal static string StarReason(string provider, GalaxyData galaxy, IReadOnlyList<SunSpan> spans, bool combat)
        {
            foreach (SunSpan span in spans)
                for (int id = span.FirstSunStarId; id < span.FirstSunStarId + span.SunCount; id++)
                {
                    StarData star = galaxy.stars != null && id - 1 < galaxy.stars.Length ? galaxy.stars[id - 1] : null;
                    if (star == null || star.id != id || star.index != id - 1)
                        return "Star " + id + ", a sun of star " + span.HostStarId + ", is missing or numbered " +
                            (star == null ? 0 : star.id) + ". Update " + provider + " or report this.";
                    if (combat && !HasHiveOrbits(star))
                        return "Sun " + id + " of star " + span.HostStarId + " has no valid Dark Fog hive orbits. Update " +
                            provider + " or report this.";
                }
            return null;
        }

        private static bool HasHiveOrbits(StarData star)
        {
            const int max = StarData.kMaxDFHiveOrbit;
            if (star.hiveAstroOrbits == null || star.hiveAstroOrbits.Length != max) return false;
            if (star.initialHiveCount < 0 || star.initialHiveCount > star.maxHiveCount || star.maxHiveCount > max) return false;
            for (int i = 0; i < star.maxHiveCount; i++)
                if (!(star.hiveAstroOrbits[i].orbitRadius > 0)) return false;
            return true;
        }

        private static TitanWorldsGenerationException Refusal(string reason) => new TitanWorldsGenerationException(Stage, Path, reason);
    }
}
