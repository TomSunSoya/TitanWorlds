using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    internal sealed class CentralMultiStarSystem
    {
        internal StarData Host { get; }
        /// <summary>Host position captured at creation, the one source for poses; central hosts never move.</summary>
        internal VectorLF3 HostPosition { get; }
        internal StarData[] VisualMembers { get; }
        internal CentralMultiStarContract Contract { get; }
        internal CentralStarKinematics Kinematics { get; }
        internal GalacticSystemContract Draw { get; }
        /// <summary>Set by the public API: a mod owns the members, the sphere and the starmap entries.</summary>
        internal volatile bool TakenOver;
        internal IReadOnlyList<StarData> Members { get; }

        /// <summary>False for a wide host: its sphere stays native and belongs to the sun provider.</summary>
        internal bool SharesSphere => !Contract.IsWide;

        internal float VisualLuminosity(bool showMembers) =>
            showMembers ? VisualMembers[0].luminosity : Contract.TotalLuminosity;

        internal CentralMultiStarSystem(StarData host, StarData[] visualMembers, CentralMultiStarContract contract,
            GalacticSystemContract draw = null)
        {
            Host = host;
            HostPosition = host.uPosition;
            VisualMembers = visualMembers;
            Members = Array.AsReadOnly(visualMembers);
            Contract = contract;
            Draw = draw;
            Kinematics = new CentralStarKinematics(this);
        }
    }

    internal static class CentralMultiStarRuntime
    {
        private sealed class SimulationHosts
        {
            internal readonly GalaxyData Galaxy;
            internal readonly CentralMultiStarSystem[] Hosts;

            internal readonly bool UseMemberPhotovoltaics;

            internal SimulationHosts(GalaxyData galaxy, Dictionary<int, CentralMultiStarSystem> systems,
                bool useMemberPhotovoltaics)
            {
                Galaxy = galaxy;
                UseMemberPhotovoltaics = useMemberPhotovoltaics;
                Hosts = new CentralMultiStarSystem[GeneratedStarCount(galaxy)];
                foreach (var pair in systems) Hosts[pair.Key - 1] = pair.Value;
            }
        }

        private const int CompanionSeedStream = unchecked((int)0xBB67AE85);
        private const int MaximumSeedAttempts = 128;
        private static readonly ConditionalWeakTable<GalaxyData, Dictionary<int, CentralMultiStarSystem>> Systems =
            new ConditionalWeakTable<GalaxyData, Dictionary<int, CentralMultiStarSystem>>();
        private static readonly ConditionalWeakTable<GalaxyData, StrongBox<int>> GeneratedCounts =
            new ConditionalWeakTable<GalaxyData, StrongBox<int>>();
        private static SimulationHosts _simulationHosts;
        internal static GalaxyData GenerationGalaxy;

        internal static void PublishSimulationHosts(GalaxyData galaxy, P2Contract world)
        {
            SimulationHosts publication = null;
            if (galaxy != null && Systems.TryGetValue(galaxy, out var hosts) && hosts.Count != 0)
                publication = new SimulationHosts(galaxy, hosts, world?.UsesAstrophysicalRules == true);
            Volatile.Write(ref _simulationHosts, publication);
        }

        // Unity Mono's ConditionalWeakTable.TryGetValue takes a monitor. The
        // factory workers read this published, immutable snapshot instead.
        internal static CentralMultiStarSystem PhotovoltaicSystem(StarData star)
        {
            SimulationHosts publication = Volatile.Read(ref _simulationHosts);
            if (publication?.UseMemberPhotovoltaics != true || star == null ||
                !ReferenceEquals(star.galaxy, publication.Galaxy)) return null;
            int index = star.id - 1;
            if ((uint)index >= (uint)publication.Hosts.Length) return null;
            CentralMultiStarSystem system = publication.Hosts[index];
            return system != null && ReferenceEquals(system.Host, star) ? system : null;
        }

        internal static CentralMultiStarSystem[] SimulationSystems(GalaxyData galaxy)
        {
            SimulationHosts publication = Volatile.Read(ref _simulationHosts);
            return publication != null && ReferenceEquals(galaxy, publication.Galaxy) ? publication.Hosts : null;
        }

        /// <summary>Stars TitanWorlds generated; a mod may append more to the galaxy afterwards.</summary>
        internal static int GeneratedStarCount(GalaxyData galaxy) =>
            galaxy == null ? 0 : GeneratedCounts.TryGetValue(galaxy, out StrongBox<int> count) ? count.Value : galaxy.starCount;

        /// <summary>True once a Dyson sphere of the host exists in the live game for this galaxy.</summary>
        internal static bool HasDysonSphere(GalaxyData galaxy, StarData host)
        {
            DysonSphere[] spheres = ReferenceEquals(GameMain.data?.galaxy, galaxy) ? GameMain.data.dysonSpheres : null;
            return spheres != null && (uint)host.index < (uint)spheres.Length && spheres[host.index] != null;
        }

        internal static bool TryGet(GalaxyData galaxy, int hostId, out CentralMultiStarSystem system)
        {
            system = null;
            if (galaxy == null) return false;
            SimulationHosts publication = Volatile.Read(ref _simulationHosts);
            if (publication != null && ReferenceEquals(galaxy, publication.Galaxy))
            {
                int index = hostId - 1;
                if ((uint)index >= (uint)publication.Hosts.Length) return false;
                system = publication.Hosts[index];
                return system != null;
            }
            return Systems.TryGetValue(galaxy, out var hosts) && hosts.TryGetValue(hostId, out system);
        }

        internal static bool TryGet(StarData star, out CentralMultiStarSystem system)
        {
            if (star != null && TryGet(star.galaxy, star.id, out system) && ReferenceEquals(system.Host, star))
                return true;
            system = null;
            return false;
        }

        internal static IEnumerable<CentralMultiStarSystem> Enumerate(GalaxyData galaxy) =>
            galaxy != null && Systems.TryGetValue(galaxy, out var hosts)
                ? (IEnumerable<CentralMultiStarSystem>)hosts.Values : Array.Empty<CentralMultiStarSystem>();

        /// <summary>Current-tick member poses when the star is a registered central host.</summary>
        internal static bool TryGetMembers(StarData star, out CentralStarKinematics members)
        {
            members = null;
            if (!TryGet(star, out CentralMultiStarSystem system)) return false;
            members = system.Kinematics;
            members.Update(GameMain.gameTick);
            return true;
        }

        private static void Detach(GalaxyData __instance)
        {
            if (__instance == null) return;
            SimulationHosts publication = Volatile.Read(ref _simulationHosts);
            if (publication != null && ReferenceEquals(publication.Galaxy, __instance))
                Interlocked.CompareExchange(ref _simulationHosts, null, publication);
            Systems.Remove(__instance);
        }

        internal static void Unregister(GalaxyData galaxy) => Detach(galaxy);
        internal static void Clear()
        {
            GenerationGalaxy = null;
            Volatile.Write(ref _simulationHosts, null);
            Systems.Clear();
            GeneratedCounts.Clear();
        }

        internal static bool MatchesContract(GalaxyData galaxy, P2Contract world)
        {
            if (galaxy == null) return false;
            Systems.TryGetValue(galaxy, out var hosts);
            int expected = 0;
            if (world.HasGalacticMultiplicity)
            {
                foreach (GalacticSystemContract row in world.Galactic.Systems)
                {
                    if (row.Central == null) continue;
                    expected++;
                    if (!TryGet(galaxy, row.HostId, out CentralMultiStarSystem system) ||
                        !ReferenceEquals(system.Contract, row.Central)) return false;
                }
            }
            else if (world.HasCentralMultiStar)
            {
                expected = 1;
                if (!TryGet(galaxy, 1, out CentralMultiStarSystem system) ||
                    !ReferenceEquals(system.Contract, world.Central)) return false;
            }
            return (hosts?.Count ?? 0) == expected;
        }

        internal static void ValidateGalaxy(GalaxyData galaxy, P2Contract world)
        {
            if (!world.HasGalacticMultiplicity) return;
            int generated = GeneratedStarCount(galaxy);
            P2Contract.Require(generated == world.Input.RequestedStarCount && MatchesContract(galaxy, world),
                "galactic.systems", "The generated logical count or registered groups differ from the world contract.");

            double gapAu = SizeOrbitPlanner.SurfaceGap / SizeOrbitPlanner.UnitsPerAu;
            var occupied = new double[generated];
            for (int i = 0; i < occupied.Length; i++)
            {
                StarData host = galaxy.stars[i];
                GalacticSystemContract row = world.Galactic.Systems[i];
                double reachAu = ExpandedSystemGenerator.EnvelopeAu(
                    row.Central?.StellarEdgeAu ?? host.physicsRadius / SizeOrbitPlanner.UnitsPerAu, world.Stars[i].Bodies);
                occupied[i] = reachAu;
                if (row.Count > 1 && !ExpandedSystemGenerator.FitsEnvelope(reachAu))
                    P2Contract.Require(false, row.Path, FormattableString.Invariant(
                        $"The stellar and planetary envelope needs {reachAu + gapAu:F3} AU; native local flight supports {CombatHiveOrbitPlanner.NativeLocalReachAu:F3} AU. Reduce the orbital separation or planet sizes."));
            }
            for (int i = 0; i < occupied.Length; i++)
                for (int j = i + 1; j < occupied.Length; j++)
                {
                    if (world.Galactic.Systems[i].Count == 1 && world.Galactic.Systems[j].Count == 1) continue;
                    double available = (galaxy.stars[i].uPosition - galaxy.stars[j].uPosition).magnitude /
                        SizeOrbitPlanner.UnitsPerAu;
                    double needed = occupied[i] + occupied[j] + gapAu;
                    if (!(available > needed))
                        P2Contract.Require(false, world.Galactic.Systems[i].Path, FormattableString.Invariant(
                            $"Host {i + 1} and host {j + 1} need {needed:F3} AU including their planets; only {available:F3} AU is available. Reduce the system envelope by at least {needed - available:F3} AU."));
                }
        }

        internal const string LegacyPeaceRequired = "This older central multi-star contract requires Peace mode. Turn off Dark Fog to continue.";
        internal static string StartBlockReason(bool isPeaceMode, bool combatLayout = false) =>
            isPeaceMode || combatLayout ? null : LegacyPeaceRequired;

        internal static void RequireAvailable(bool isPeaceMode, bool combatLayout = false)
        {
            string reason = StartBlockReason(isPeaceMode, combatLayout);
            if (reason != null) throw new TitanWorldsGenerationException("Central multi-star", "master.central", reason);
        }

        internal static CentralMultiStarSystem Prepare(GalaxyData galaxy, StarData host, GameDesc desc, P2Contract world,
            bool restoring = false)
        {
            if (world.HasGalacticMultiplicity) return PrepareGalactic(galaxy, host, desc, world, restoring);
            if (!world.HasCentralMultiStar || host.index != 0) return null;
            MasterDesign design = world.Master;
            var visualMembers = new StarData[design.Stars.Length];
            visualMembers[0] = CopyVisualPrimary(host);
            for (int i = 1; i < visualMembers.Length; i++)
                visualMembers[i] = GenerateMember(galaxy, host, desc, design.Stars[i], world.Input.Seed);
            var contract = new CentralMultiStarContract(design, world.Input.Seed,
                Array.ConvertAll(visualMembers, star => new CentralStarMember(star)));
            // Native ABN_StarValue checks the host as one star. Keep A's own
            // luminosity there and expose the group's sum through the contract.
            host.mass = contract.TotalMass;
            ApplyHostGeometry(host, contract);
            return new CentralMultiStarSystem(host, visualMembers, contract);
        }

        private static CentralMultiStarSystem PrepareGalactic(GalaxyData galaxy, StarData host, GameDesc desc,
            P2Contract world, bool restoring)
        {
            if (!restoring && world.Galactic == null) world.Galactic = GalacticCentralContract.Create(galaxy, world, P2Runtime.CensusBudget);
            CentralStarMember? source = CentralStarFactory.ApplyPrimary(galaxy, host, desc, world.Edits?.For(host.id));
            GalacticSystemContract draw = GalacticSystemContract.Sample(host, world, world.Galactic.PlannedCount(host.id), source);
            if (restoring)
            {
                GalacticSystemContract storedDraw = world.Galactic.ForHost(host.id);
                draw.PairingAttempt = storedDraw.PairingAttempt;
                P2Contract.Require(draw.HasSameDraw(storedDraw), draw.Path,
                    "The regenerated primary or initial draw differs from the frozen system.");
            }
            if (draw.Count == 1)
            {
                if (!restoring) world.Galactic.Add(draw);
                return null;
            }

            int firstAttempt = draw.PairingAttempt;
            int maxAttempts = draw.MayRefitPairing && !restoring ? GalacticSystemContract.MaximumPairingAttempts : firstAttempt + 1;
            TitanWorldsGenerationException failure = null;
            for (int attempt = firstAttempt; attempt < maxAttempts; attempt++)
            {
                draw.PairingAttempt = attempt;
                try
                {
                    MasterDesign design = draw.CreateDesign(world);
                    if (restoring && design.UsesWideSystems && world.Galactic.ForHost(host.id).Central?.IsWide != true)
                    {
                        // A save from before the wide-only rule can hold a host frozen compact: keep loading it.
                        design = design.Clone();
                        design.UsesWideSystems = false;
                    }
                    var stars = new StarData[draw.Count];
                    stars[0] = CentralStarFactory.CopyPrimary(host);
                    for (int i = 1; i < stars.Length; i++)
                        stars[i] = CentralStarFactory.GenerateCompanion(galaxy, host, desc, design.Stars[i], draw.StellarSeed(i));
                    var contract = new CentralMultiStarContract(design, draw.PhaseSeed,
                        Array.ConvertAll(stars, star => new CentralStarMember(star)), draw.AutoFit(world), draw.Path,
                        externalHost: !draw.IsBirth, designedPrimary: draw.CustomPrimary);
                    // The new coeval distribution can draw stars whose luminosity
                    // would overflow a native Dyson frame at its minimum usable
                    // radius. Retry only automatic pairings; keep the member count.
                    ApplyHostGeometry(host, contract);
                    return new CentralMultiStarSystem(host, stars, contract, draw);
                }
                catch (TitanWorldsGenerationException error) { failure = error; }
            }
            throw HostFailure(host, draw, failure);
        }

        /// <summary>The failure with the host, its count and why that count was given.</summary>
        internal static TitanWorldsGenerationException HostFailure(StarData host, GalacticSystemContract draw,
            TitanWorldsGenerationException failure)
        {
            string count = draw.IsBirth || draw.Edit != null ? "selected " + draw.Count :
                draw.Count < draw.Drawn ? "kept " + draw.Count + " of its " + draw.Drawn + " drawn" : "drew " + draw.Count;
            return new TitanWorldsGenerationException(failure.Stage, failure.DataPath,
                $"Host {host.id} ({host.displayName}) {count} stars. {failure.Reason}", failure);
        }

        private static void ApplyHostGeometry(StarData host, CentralMultiStarContract contract)
        {
            host.lightBalanceRadius = contract.LightBalanceRadius;
            host.habitableRadius = contract.HabitableRadius;
            host.orbitScaler = contract.OrbitScaler;
        }

        internal static void Finish(GalaxyData galaxy, CentralMultiStarSystem system, StarContract planets,
            P2Contract world, bool restoring)
        {
            if (system == null) return;
            try { system.Contract.SetPlanetLimits(planets, world.UsesDesignerDysonLimitsFor(system.Host.id)); }
            catch (TitanWorldsGenerationException failure) when (system.Draw != null)
            {
                throw HostFailure(system.Host, system.Draw, failure);
            }
            if (restoring)
            {
                CentralMultiStarContract saved = system.Draw == null ? world.Central :
                    world.Galactic.ForHost(system.Host.id).Central;
                P2Contract.Require(saved != null && saved.ToJson().SameCanonical(system.Contract.ToJson()),
                    system.Draw?.Path ?? "central", "The native members or settled boundaries differ from the frozen central system.");
                // Runtime identity is the restored contract. The new native visual records
                // have already been verified against it.
                system = new CentralMultiStarSystem(system.Host, system.VisualMembers, saved, system.Draw);
            }
            else if (system.Draw == null) world.Central = system.Contract;
            else
            {
                system.Draw.Central = system.Contract;
                world.Galactic.Add(system.Draw);
            }

            system.Host.dysonRadius = system.Contract.DefaultDysonRadius;
            Register(galaxy, system);
        }

        /// <summary>Records the generated count; call right after native generation, before any mod appends.</summary>
        internal static void RecordGeneratedCount(GalaxyData galaxy)
        {
            if (galaxy != null) GeneratedCounts.GetValue(galaxy, g => new StrongBox<int>(g.starCount));
        }

        internal static void Register(GalaxyData galaxy, CentralMultiStarSystem system)
        {
            Systems.GetOrCreateValue(galaxy).Add(system.Host.id, system);
        }

        private static StarData CopyVisualPrimary(StarData star) => new StarData
        {
            seed = star.seed, type = star.type, spectr = star.spectr, mass = star.mass,
            radius = star.radius, luminosity = star.luminosity, temperature = star.temperature,
            color = star.color, age = star.age, level = star.level, classFactor = star.classFactor,
            lifetime = star.lifetime, acdiskRadius = star.acdiskRadius, lightBalanceRadius = star.lightBalanceRadius,
            habitableRadius = star.habitableRadius, orbitScaler = star.orbitScaler, dysonRadius = star.dysonRadius,
            name = star.displayName + " A"
        };

        private static StarData GenerateMember(GalaxyData galaxy, StarData host, GameDesc desc, MasterStar spec, int seed)
        {
            bool dwarf = spec.StellarType == MasterStellarType.WhiteDwarf;
            ESpectrType spectrum = RequestedSpectrum(spec.Spectrum);
            // Native CreateStar explicitly forces M and O only. Choose a deterministic
            // generation level and try native seeds for a requested K, G or F result.
            double level = spectrum == ESpectrType.K ? 0.10 : spectrum == ESpectrType.G ? 0.27 : 0.47;
            int samplingId = 1 + (int)Math.Round((galaxy.starCount - 1) * level);
            for (int attempt = 0; attempt < MaximumSeedAttempts; attempt++)
            {
                int memberSeed = ContractFactory.MixSeed(seed, spec.Id, unchecked(CompanionSeedStream + attempt));
                StarData member = StarGen.CreateStar(galaxy, host.position, desc, samplingId, memberSeed,
                    dwarf ? EStarType.WhiteDwarf : EStarType.MainSeqStar,
                    spectrum == ESpectrType.M ? ESpectrType.M : ESpectrType.X);
                bool matches = dwarf ? member.type == EStarType.WhiteDwarf : member.type == EStarType.MainSeqStar &&
                    member.spectr >= ESpectrType.M && member.spectr <= ESpectrType.F &&
                    (spectrum == ESpectrType.X || member.spectr == spectrum);
                if (!matches) continue;

                member.name = host.displayName + " " + (char)('A' + spec.Id - 1);
                member.galaxy = null;
                member.index = -1;
                member.id = 0;
                return member;
            }
            throw new TitanWorldsGenerationException("Central multi-star", "master.stars[" + (spec.Id - 1) + "]",
                "The native generator could not find the requested companion spectrum. Choose another seed or spectrum.");
        }

        private static ESpectrType RequestedSpectrum(MasterSpectrum value)
        {
            switch (value)
            {
                case MasterSpectrum.M: return ESpectrType.M;
                case MasterSpectrum.K: return ESpectrType.K;
                case MasterSpectrum.G: return ESpectrType.G;
                case MasterSpectrum.F: return ESpectrType.F;
                default: return ESpectrType.X;
            }
        }
    }
}
