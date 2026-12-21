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
            if (contract == null) return;
            contract.Suns = Resolve(WideSystems.Instance, WideSystems.Provider, galaxy, contract.WideHosts(),
                contract.Stars.Length, contract.UsesCombatLayout, contract.Suns, load);
        }

        /// <summary>
        /// Run, then on a load compare with the saved mapping; a mismatch discards and throws.
        /// Without wide hosts the provider is not called and a saved mapping is refused.
        /// </summary>
        internal static SunMapping Resolve(ISunProvider provider, SunProviderId id, GalaxyData galaxy,
            (int Id, CentralStarMember[] Members)[] hosts, int generated, bool combat, SunMapping saved, bool load)
        {
            if (hosts.Length == 0)
            {
                if (load && saved != null) throw Refusal(SunMapping.MappingMismatch);
                return null;
            }
            SunMapping made = Run(provider, id, galaxy, hosts, generated, combat);
            if (load && SunMapping.MismatchReason(saved, made) is string mismatch)
            {
                Discard(provider, galaxy);
                throw Refusal(mismatch);
            }
            return made;
        }

        /// <summary>Creates and validates the suns of these wide hosts; returns the made mapping or discards and throws.</summary>
        internal static SunMapping Run(ISunProvider provider, SunProviderId id, GalaxyData galaxy,
            (int Id, CentralStarMember[] Members)[] hosts, int generated, bool combat)
        {
            if (provider == null) throw Refusal("No sun provider is installed for the wide multi-star systems.");
            try
            {
                IReadOnlyList<SunSpan> spans;
                try { spans = provider.CreateSuns(galaxy, hosts.Select(h => h.Id).ToArray()) ?? new SunSpan[0]; }
                catch (Exception e) { throw Refusal(id.Name + " could not create the suns: " + e.Message.TrimEnd('.') + "."); }
                string reason = LiveReason(id.Name, galaxy, hosts, generated, spans, combat);
                if (reason != null) throw Refusal(reason);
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

        /// <summary>Why the live galaxy does not hold the contract's suns (checked before a save), or null.</summary>
        internal static string LiveReason(GalaxyData galaxy, P2Contract contract)
        {
            var hosts = contract.WideHosts();
            if (hosts.Length == 0) return null;
            if (contract.Suns == null) return SunMapping.MappingMismatch;
            return LiveReason(contract.Suns.Provider.Name, galaxy, hosts, contract.Stars.Length, contract.Suns.Spans,
                contract.UsesCombatLayout);
        }

        /// <summary>
        /// Why the galaxy is not the generated stars plus these spans, or null: the spans fit the hosts, the generated
        /// slots keep their ids, and sun k of a host is in this galaxy with id and index first+k and member k's frozen record.
        /// </summary>
        internal static string LiveReason(string provider, GalaxyData galaxy,
            (int Id, CentralStarMember[] Members)[] hosts, int generated, IReadOnlyList<SunSpan> spans, bool combat)
        {
            string reason = SunMapping.SpanReason(provider, hosts.Select(h => (h.Id, h.Members.Length)).ToArray(),
                generated, galaxy.starCount, spans);
            if (reason != null) return reason;
            string update = " Update " + provider + " or report this.";
            for (int id = 1; id <= generated; id++)
                if (!IsSlot(galaxy, id, out StarData star))
                    return "Star " + id + " is missing or numbered " + (star == null ? 0 : star.id) + "." + update;
            for (int h = 0; h < hosts.Length; h++)
                for (int k = 0; k < spans[h].SunCount; k++)
                {
                    int id = spans[h].FirstSunStarId + k;
                    string sun = "Star " + id + ", a sun of star " + spans[h].HostStarId;
                    if (!IsSlot(galaxy, id, out StarData star))
                        return sun + ", is missing or numbered " + (star == null ? 0 : star.id) + "." + update;
                    if (!ReferenceEquals(star.galaxy, galaxy)) return sun + ", belongs to another galaxy." + update;
                    if (!new CentralStarMember(star).SameAs(hosts[h].Members[k]))
                        return sun + ", differs from member " + (k + 1) + " of its system." + update;
                    if (combat && !HasHiveOrbits(star))
                        return "Sun " + id + " of star " + spans[h].HostStarId + " has no valid Dark Fog hive orbits." + update;
                }
            return null;
        }

        private static bool IsSlot(GalaxyData galaxy, int id, out StarData star)
        {
            star = galaxy.stars != null && id - 1 < galaxy.stars.Length ? galaxy.stars[id - 1] : null;
            return star != null && star.id == id && star.index == id - 1;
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
