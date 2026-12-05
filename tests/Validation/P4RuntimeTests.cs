using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class P4RuntimeTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("p4 production motion adapter preserves host, astro and graph coordinates in four templates", WithGameTypes(AdaptTemplates));
            run("p4 production motion adapter keeps moon next pose and landing velocity in the moving frame", WithGameTypes(NextFrameAndPrediction));
            run("p4 production motion adapter resumes cold nonzero ticks with the contracted spectrum", WithGameTypes(ResumeAndSpectrum));
            run("p4 production motion adapter rejects cross-host moons and invalid astro IDs", WithGameTypes(InvalidOwnership));
            run("p4 motion registration follows galaxy identity, failure removal, free and reload", WithGameTypes(Registration));
            run("p4 runtime policy permits opted-in peace only and keeps ordinary paths eligible", Policy);
            run("p4 vessel guard applies to both moving host endpoints and high slots", VesselPolicy);
        }

        private static Action WithGameTypes(Action test) => () =>
        {
            string managed = AppContext.GetData("TitanWorlds.Validation.ManagedDirectory") as string;
            if (string.IsNullOrEmpty(managed) || !Directory.Exists(managed))
                throw new InvalidOperationException("Pass -p:GameCopy=<path-to-dsp-copy> when building ValidationTests.");
            Assembly Resolve(AssemblyLoadContext context, AssemblyName name)
            {
                string path = Path.Combine(managed, name.Name + ".dll");
                return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
            }
            AssemblyLoadContext.Default.Resolving += Resolve;
            try { test(); }
            finally { AssemblyLoadContext.Default.Resolving -= Resolve; }
        };

        private static void AdaptTemplates()
        {
            for (int members = 1; members <= 4; members++)
            {
                P2Contract contract = MakeContract(members);
                GalaxyData galaxy = MakeGalaxy(contract);
                MasterGalaxyAdapter.MovingGroup group = MasterGalaxyAdapter.CreateGroup(galaxy, contract);
                Check(galaxy.starCount == 20 && galaxy.stars[0].planetCount == 12 &&
                    galaxy.PlanetById(201).star == galaxy.StarById(2));
                if (members == 1)
                {
                    Check(group == null && contract.LayoutFor(1).BodiesPerSystem == 14);
                    continue;
                }
                Check(group.MemberCount == members && galaxy.stars[1].planetCount == 16);
                VectorLF3 outside = galaxy.stars[members].uPosition;
                group.PublishStars(galaxy, 1550.0);
                StarData a = galaxy.stars[0];
                StarData b = galaxy.stars[1];
                Near((b.uPosition - a.uPosition).magnitude, 960000.0, 1e-6);
                for (int i = 0; i < members; i++)
                {
                    StarData host = galaxy.stars[i];
                    Check(galaxy.astrosData[100 * host.id].id == host.astroId);
                    Near((galaxy.astrosData[host.astroId].uPos - host.uPosition).magnitude, 0, 0);
                    Near((galaxy.graphNodes[i].pos * 2400000.0 - host.uPosition).magnitude, 0, 1e-8);
                    PlanetData moon = galaxy.PlanetById(host.astroId + 2);
                    Check(moon.orbitAroundPlanet == galaxy.PlanetById(host.astroId + 1) &&
                        moon.star == host && galaxy.astrosData[moon.id].parentId == host.astroId);
                }
                Near((outside - galaxy.stars[members].uPosition).magnitude, 0, 0);
            }
        }

        private static void NextFrameAndPrediction()
        {
            P2Contract contract = MakeContract(2);
            GalaxyData galaxy = MakeGalaxy(contract);
            MasterGalaxyAdapter.MovingGroup group = MasterGalaxyAdapter.CreateGroup(galaxy, contract);
            const double time = 70.0;
            const double tick = 1.0 / 60.0;
            group.PublishStars(galaxy, time);
            StarData host = galaxy.stars[0];
            PlanetData moon = galaxy.PlanetById(102);
            // Model the documented stock output: both frames start at the same
            // star center, but the native moon orbit advances between them.
            VectorLF3 currentRelative = new VectorLF3(4200, 1100, 800);
            VectorLF3 nextRelative = new VectorLF3(4200.05, 1100, 800.1);
            moon.uPosition = host.uPosition + currentRelative;
            moon.uPositionNext = host.uPosition + nextRelative;
            galaxy.astrosData[moon.id].uPos = moon.uPosition;
            group.CompletePlanets(galaxy);
            VectorLF3 nextHost = galaxy.astrosData[100].uPosNext;
            Near((moon.uPositionNext - nextHost - nextRelative).magnitude, 0, 1e-8);
            Near((moon.uPosition - host.uPosition - currentRelative).magnitude, 0, 1e-8);
            Near((galaxy.astrosData[moon.id].uPosNext - moon.uPositionNext).magnitude, 0, 0);

            VectorLF3 now = group.TranslatePrediction(host, time, host.uPosition + currentRelative);
            VectorLF3 then = group.TranslatePrediction(host, time + tick, host.uPosition + nextRelative);
            VectorLF3 translation = (then - now) - (nextRelative - currentRelative);
            // Equal weights and 24 AU separation make each stellar orbit a circle
            // of radius 480,000. A one-tick chord has this analytic speed.
            Near(translation.magnitude / tick, 960000.0 * Math.Sin(Math.PI * tick / 120000.0) / tick, 1e-5);
            Near((then - moon.uPositionNext).magnitude, 0, 1e-8);

            VectorLF3 previous = host.uPosition;
            group.PublishStars(galaxy, time + tick);
            Near((group.FrameTranslation(0) - (nextHost - previous)).magnitude, 0, 1e-8);
            group.PublishStars(galaxy, time + tick);
            Near(group.FrameTranslation(0).magnitude, 0, 0);
        }

        private static void ResumeAndSpectrum()
        {
            P2Contract original = MakeContract(4);
            original.Master.Orbits[0].PeriodSeconds = 98000;
            original.Master.Orbits[0].PhaseDegrees = 27;
            original.Master.Orbits[0].InclinationDegrees = 32;
            original.Master.Stars[1].MassWeight = 1.3;
            string encoded = P2ContractJson.ToCanonicalJson(original);
            P2Contract restored = P2ContractJson.FromJson(JsonValue.Parse(encoded));
            GalaxyData running = MakeGalaxy(original);
            GalaxyData reloaded = MakeGalaxy(restored);
            var before = MasterGalaxyAdapter.CreateGroup(running, original);
            var after = MasterGalaxyAdapter.CreateGroup(reloaded, restored);
            const long savedTick = 9738291;
            double time = savedTick / 60.0;
            before.PublishStars(running, time - 1.0 / 60.0);
            before.PublishStars(running, time);
            after.PublishStars(reloaded, 0);
            after.PublishStars(reloaded, time);
            for (int i = 0; i < 4; i++)
                Near((reloaded.stars[i].uPosition - running.stars[i].uPosition).magnitude, 0, 0);
            Check(reloaded.stars[1].uPosition.y != 0 && reloaded.stars[1].planetCount == 16);
            var previous = P2Runtime.LoadedContract;
            try
            {
                P2Runtime.LoadedContract = restored;
                var type = EStarType.GiantStar;
                var spectrum = ESpectrType.X;
                MasterGalaxyAdapter.SelectSpectrum(2, ref type, ref spectrum);
                Check(type == EStarType.MainSeqStar && spectrum == ESpectrType.M);
            }
            finally { P2Runtime.LoadedContract = previous; }
        }

        private static void InvalidOwnership()
        {
            P2Contract contract = MakeContract(2);
            GalaxyData galaxy = MakeGalaxy(contract);
            PlanetData moon = galaxy.PlanetById(102);
            moon.orbitAroundPlanet = galaxy.PlanetById(201);
            Reject(() => MasterGalaxyAdapter.CreateGroup(galaxy, contract), "master.host");
            moon.orbitAroundPlanet = galaxy.PlanetById(101);
            galaxy.astrosData[102].parentId = 200;
            Reject(() => MasterGalaxyAdapter.CreateGroup(galaxy, contract), "master.host");
        }

        private static void Registration()
        {
            P2Contract contract = MakeContract(3);
            GalaxyData active = MakeGalaxy(contract);
            GalaxyData candidate = MakeGalaxy(contract);
            Check(!MasterGalaxyAdapter.TryGetMemberCount(active, out _));
            MasterGalaxyAdapter.Attach(active, MasterGalaxyAdapter.CreateGroup(active, contract));
            MasterGalaxyAdapter.CreateGroup(candidate, contract).PublishStars(candidate, 0);
            Check(!MasterGalaxyAdapter.TryGetMemberCount(candidate, out _));
            Check(MasterGalaxyAdapter.TryGetMemberCount(active, out int count) && count == 3);
            Check(MasterGalaxyAdapter.MatchesContract(active, contract) &&
                !MasterGalaxyAdapter.MatchesContract(active, MakeContract(3)) &&
                !MasterGalaxyAdapter.MatchesContract(candidate, contract));
            Check(MasterGalaxyAdapter.IsMovingHost(active.StarById(3)) && !MasterGalaxyAdapter.IsMovingHost(active.StarById(4)));
            MasterGalaxyAdapter.Detach(candidate);
            Check(MasterGalaxyAdapter.TryGetMemberCount(active, out _));
            MasterGalaxyAdapter.BeforeFree(active);
            Check(!MasterGalaxyAdapter.TryGetMemberCount(active, out _));
            // Generation of a fresh GalaxyData core never reuses the previous scope.
            candidate = MakeGalaxy(contract);
            MasterGalaxyAdapter.Attach(candidate, MasterGalaxyAdapter.CreateGroup(candidate, contract));
            MasterGalaxyAdapter.BeforeUpdatePoses(candidate, 120.0, out var state);
            Check(state != null && MasterGalaxyAdapter.TryGetMemberCount(candidate, out _));
            MasterGalaxyAdapter.Clear();
            Check(!MasterGalaxyAdapter.TryGetMemberCount(candidate, out _));
        }

        private static void Policy()
        {
            Check(MasterRuntimePolicy.StartBlockReason(false, false, false) == null);
            Check(MasterRuntimePolicy.StartBlockReason(true, false, true) == MasterRuntimePolicy.ExperimentDisabled);
            Check(MasterRuntimePolicy.StartBlockReason(true, true, false) == MasterRuntimePolicy.PeaceRequired);
            Check(MasterRuntimePolicy.StartBlockReason(true, true, true) == null);
            Reject(() => MasterRuntimePolicy.RequireAvailable(false, true), "master");
            Reject(() => MasterRuntimePolicy.RequirePeace(new GenerationInput()), "master");
        }

        private static void VesselPolicy()
        {
            Check(MasterRuntimePolicy.HasMovingEndpoint(3, 318, 8018));
            Check(MasterRuntimePolicy.HasMovingEndpoint(3, 8018, 318));
            Check(MasterRuntimePolicy.HasMovingEndpoint(3, 100, 400));
            Check(!MasterRuntimePolicy.HasMovingEndpoint(3, 418, 8018));
        }

        private static P2Contract MakeContract(int members)
        {
            MasterDesign design = MasterDesign.CreateTemplate(members);
            design.Stars[0].Layout.BodiesPerSystem = 12;
            if (members > 1)
            {
                design.Stars[1].Spectrum = MasterSpectrum.M;
                design.Stars[1].Layout.BodiesPerSystem = 16;
                design.Stars[1].Layout.MoonsPerSystem = 7;
            }
            var contract = new P2Contract
            {
                Master = design, Profile = P2Profile.CreateDefault(), BirthStarId = 1,
                EffectiveThemeIds = new[] { 1 },
                Input = new GenerationInput
                {
                    AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm, Seed = 24681357,
                    RequestedStarCount = 20, IsPeaceMode = true
                },
                Stars = new StarContract[20]
            };
            for (int i = 0; i < 20; i++) contract.Stars[i] = ContractFactory.CreateStar(i, 4321 + i, contract.LayoutFor(i));
            contract.BirthPlanetId = ContractFactory.BirthPlanetId(contract.Stars[0]);
            return contract;
        }

        private static GalaxyData MakeGalaxy(P2Contract contract)
        {
            var galaxy = (GalaxyData)RuntimeHelpers.GetUninitializedObject(typeof(GalaxyData));
            galaxy.starCount = contract.Stars.Length;
            galaxy.stars = new StarData[galaxy.starCount];
            galaxy.graphNodes = new StarGraphNode[galaxy.starCount];
            galaxy.astrosData = new AstroData[GalaxyData.MAX_ASTRO_COUNT];
            for (int i = 0; i < galaxy.starCount; i++)
            {
                var host = (StarData)RuntimeHelpers.GetUninitializedObject(typeof(StarData));
                host.galaxy = galaxy;
                host.id = i + 1;
                host.index = i;
                host.radius = 1;
                host.uPosition = new VectorLF3(i * 4800000.0, 0, 0);
                host.position = host.uPosition / GalaxyData.LY;
                host.type = EStarType.MainSeqStar;
                host.spectr = i == 1 ? ESpectrType.M : ESpectrType.G;
                galaxy.stars[i] = host;
                galaxy.graphNodes[i] = new StarGraphNode(host);
                galaxy.astrosData[host.astroId].id = host.astroId;
                galaxy.astrosData[host.astroId].type = EAstroType.Star;
                BodyContract[] bodies = contract.Stars[i].Bodies;
                host.planetCount = bodies.Length;
                host.planets = new PlanetData[bodies.Length];
                for (int j = 0; j < bodies.Length; j++)
                {
                    BodyContract body = bodies[j];
                    var planet = (PlanetData)RuntimeHelpers.GetUninitializedObject(typeof(PlanetData));
                    planet.galaxy = galaxy;
                    planet.star = host;
                    planet.id = host.astroId + j + 1;
                    planet.index = j;
                    planet.orbitAround = body.ParentOrdinal;
                    planet.number = body.IsMoon ? body.MoonSlot : body.PrimaryOrdinal;
                    planet.orbitAroundPlanet = body.IsMoon ? host.planets[body.ParentIndex] : null;
                    planet.orbitRadius = body.IsMoon ? 0.05f : 0.4f + (0.25f * body.PrimaryOrdinal);
                    planet.radius = body.Radius;
                    planet.scale = 1;
                    host.planets[j] = planet;
                    galaxy.astrosData[planet.id].id = planet.id;
                    galaxy.astrosData[planet.id].type = EAstroType.Planet;
                    galaxy.astrosData[planet.id].parentId = host.astroId;
                }
            }
            return galaxy;
        }

        private static void Reject(Action action, string path)
        {
            try { action(); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path) { return; }
            throw new InvalidOperationException("Expected rejection at " + path);
        }

        private static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Moving-star invariant failed.");
        }

        private static void Near(double measured, double expected, double tolerance) =>
            Check(Math.Abs(measured - expected) <= tolerance);
    }
}
