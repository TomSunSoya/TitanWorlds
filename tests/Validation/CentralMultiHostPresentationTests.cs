using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralMultiHostPresentationTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("central map fallback ranks different hosts by screen distance, depth and ID",
                CentralMapHoverOrdering);
            run("central members keep independent pose snapshots and native host centers",
                P5DysonUiTests.WithReferences(IndependentPoses));
            run("central companions take only the native close appearance branch",
                P5DysonUiTests.WithReferences(ExactNearAppearance));
            run("two central hosts produce and expose independent native Dyson outputs",
                P5DysonUiTests.WithReferences(IndependentDysonPower));
            run("a normal sail chord can cross a displaced body despite a clear destination orbit",
                SailClearanceWitness);
            run("central member selection helpers frame single stars and format member labels",
                P5DysonUiTests.WithReferences(SingleMemberHelpers));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SingleMemberHelpers()
        {
            Check(CentralStarmapMembers.ResolveMemberChoice(2, 4, false) == 2, "unmerged member index kept");
            Check(CentralStarmapMembers.ResolveMemberChoice(2, 4, true) == -1, "merged view clears member selection");
            Check(CentralStarmapMembers.ResolveMemberChoice(4, 4, false) == -1, "out-of-range member rejected");
            Check(CentralStarmapMembers.ResolveMemberChoice(-1, 4, false) == -1, "negative member rejected");
            Check(CentralStarmapMembers.ResolveMemberChoice(0, 1, false) == -1, "single star stays non-member");

            var host = new StarData { name = "Capella V", type = EStarType.MainSeqStar, spectr = ESpectrType.G, radius = 1.02f };
            var hole = new StarData { name = "Capella V C", type = EStarType.BlackHole, spectr = ESpectrType.X, radius = 0.05f };
            Check(CentralStarmapMembers.MemberDisplayName(host, -1) == "Capella V", "host fallback name unchanged");
            Check(CentralStarmapMembers.MemberDisplayName(host, 0) == "Capella V A", "member A suffix");
            Check(CentralStarmapMembers.MemberDisplayName(host, 2) == "Capella V C", "member C suffix");
            Check(CentralStarmapMembers.MemberCursorHeader(host, 2) == "<color=\"#FFFFFFB0\">Capella V C</color>\n",
                "member cursor header always names the hovered or focused member");
            Check(CentralStarmapMembers.PromotePendingView(2, 4, false, true) &&
                  !CentralStarmapMembers.PromotePendingView(2, 4, true, true) &&
                  !CentralStarmapMembers.PromotePendingView(2, 4, false, false) &&
                  !CentralStarmapMembers.PromotePendingView(4, 4, false, true) &&
                  !CentralStarmapMembers.PromotePendingView(-1, 4, false, true),
                "direct focus completion promotes a pending member only for the matching star view");

            CentralStarmapMembers.SingleMemberFocusDistances(host, out double hostMin, out double hostMax);
            CentralStarmapMembers.SingleMemberFocusDistances(hole, out double holeMin, out double holeMax);
            double expectedHostMin = host.physicsRadius * 0.9 * 0.00025;
            double expectedHostMax = host.physicsRadius * Mathf.Pow(host.radius * 0.4f, -0.4f) * 3.0 * 0.00025;
            Check(Math.Abs(hostMin - expectedHostMin) < 1e-9 &&
                  Math.Abs(hostMax - Math.Max(expectedHostMax, expectedHostMin * 2.2)) < 1e-9,
                "single-member focus distances match native OnCursorFunction2Click");
            Check(holeMin > 0 && holeMax >= holeMin * 2.2 && holeMin < hostMin,
                "compact member frames closer than giant/main-sequence primary");

            Check(CentralStarmapPresentation.FormatMemberType(hole, -1) == hole.typeString, "unselected type stays native");
            Check(CentralStarmapPresentation.FormatMemberType(hole, 2) == "C · " + hole.typeString, "selected type prefixes member letter");
        }

        private static void CentralMapHoverOrdering()
        {
            (float Distance, float Depth, int Id)[] points = { (37f, 3f, 2), (37f, 2f, 3), (37f, 2f, 4),
                (12f, -10f, 8), (600f, 1f, 7), (300f, 1f, 9) };
            int Winner((float Distance, float Depth, int Id)[] pointsInOrder)
            {
                (float Distance, float Depth, int Id) chosen = (600f, float.PositiveInfinity, int.MaxValue);
                foreach (var point in pointsInOrder)
                    if (CentralStarmapMembers.PreferHover(point.Distance, point.Depth, point.Id, chosen.Distance, chosen.Depth, chosen.Id))
                        chosen = point;
                return chosen.Id;
            }
            Check(Winner(points) == 3 && Winner(points.Reverse().ToArray()) == 3,
                "candidate priority depends on projected geometry and ID regardless of traversal");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void IndependentPoses()
        {
            CentralMultiStarSystem a = Binary(new StarData { id = 2, index = 1, uPosition = new VectorLF3(4.8e6, 0, 0) }, 0.2f);
            CentralMultiStarSystem b = Binary(new StarData { id = 3, index = 2, uPosition = new VectorLF3(0, 0, 4.8e6) }, 0.6f);
            VectorLF3 centerA = a.Host.uPosition, centerB = b.Host.uPosition;
            a.Kinematics.Update(900);
            VectorLF3 visualA = a.VisualMembers[0].uPosition;
            b.Kinematics.Update(900);
            Check(a.Host.uPosition == centerA && b.Host.uPosition == centerB &&
                a.VisualMembers[0].uPosition == visualA && b.VisualMembers[0].uPosition == b.Kinematics.Positions[0] &&
                a.VisualMembers[0].uPosition != a.Host.uPosition && b.VisualMembers[0].uPosition != b.Host.uPosition,
                "each native effect can read its own member position, while both astro centers stay fixed");
            Check(a.Kinematics.IsArrivalClear(b.Kinematics.Positions[0], 500) &&
                !b.Kinematics.IsArrivalClear(b.Kinematics.Positions[0], 500),
                "the selected host envelope governs arrival");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactNearAppearance()
        {
            const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
            MethodInfo target = typeof(StarSimulator).GetMethod(nameof(StarSimulator.UpdateUniversalPosition),
                new[] { typeof(Vector3), typeof(VectorLF3), typeof(Vector3), typeof(Quaternion) });
            MethodInfo injected = typeof(CentralStarPresentation).GetMethod("ReadVisualLocalStar", privateStatic);
            MethodInfo hook = typeof(CentralStarPresentation).GetMethod("UseCompanionNearAppearance", privateStatic);
            IList source = P5DysonUiTests.OriginalInstructions(target);
            Type instructionType = source[0].GetType();
            FieldInfo opcode = instructionType.GetField("opcode"), operand = instructionType.GetField("operand");
            (OpCode, object)[] Read(IEnumerable code) => code.Cast<object>()
                .Select(item => ((OpCode)opcode.GetValue(item), operand.GetValue(item))).ToArray();
            var original = Read(source);
            var transformed = Read((IEnumerable)hook.Invoke(null, new object[] { source }));
            MethodInfo local = typeof(GameMain).GetProperty(nameof(GameMain.localStar)).GetMethod;
            int index = Array.FindIndex(original, code => Equals(code.Item2, local));
            Check(index >= 0 && transformed.Length == original.Length + 1 &&
                transformed.Take(index).SequenceEqual(original.Take(index)) &&
                transformed.Skip(index + 2).SequenceEqual(original.Skip(index + 1)) &&
                transformed[index].Equals((OpCodes.Ldarg_0, null)) &&
                transformed[index + 1].Equals((OpCodes.Call, injected)),
                "the visual near-star check is substituted without changing any nearby control flow");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void IndependentDysonPower()
        {
            var game = new GameData
            {
                dysonSpheres = new DysonSphere[3],
                spaceSector = (SpaceSector)RuntimeHelpers.GetUninitializedObject(typeof(SpaceSector))
            };
            game.spaceSector.dfHives = new EnemyDFHiveSystem[game.dysonSpheres.Length];
            var hostA = new StarData { id = 2, index = 1 };
            var hostB = new StarData { id = 3, index = 2 };
            CentralMultiStarSystem a = Binary(hostA, 0.2f), b = Binary(hostB, 0.6f);
            DysonSphere sphereA = Sphere(game, a, 7, 13, 17), sphereB = Sphere(game, b, 11, 19, 23);
            PlanetFactory receiverA = Receiver(game, hostA), receiverB = Receiver(game, hostB);
            long Expected(double light, int sails, int nodes, int shell) =>
                sails * (long)Math.Floor(600 * light) + nodes * (long)Math.Floor(1600 * light) + shell * (long)Math.Floor(250 * light);
            long expectedA = Expected(a.Contract.DysonLumino, 7, 13, 17);
            long expectedB = Expected(b.Contract.DysonLumino, 11, 19, 23);
            bool profiler = DeepProfiler.watchEnabled;
            // The managed fixture has no initialized Player profiler sample buffers.
            DeepProfiler.watchEnabled = false;
            try
            {
                sphereB.BeforeGameTick(80);
                sphereA.BeforeGameTick(80);
                Check(ReferenceEquals(receiverA.dysonSphere, sphereA) && ReferenceEquals(receiverB.dysonSphere, sphereB) &&
                    receiverA.dysonSphere.energyGenCurrentTick == expectedA && receiverB.dysonSphere.energyGenCurrentTick == expectedB,
                    "native receiver factory lookup follows the planet’s own slot and its own stock tick result");
                sphereA.swarm.sailCursor += 3;
                sphereA.needRecalculatePower = true;
                sphereA.BeforeGameTick(81);
                Check(sphereA.energyGenCurrentTick == Expected(a.Contract.DysonLumino, 10, 13, 17) &&
                    sphereB.energyGenCurrentTick == expectedB && game.dysonSpheres[0] == null,
                    "changing one star's sail pool does not write another star's budget");
            }
            finally
            {
                DeepProfiler.watchEnabled = profiler;
            }
        }

        private static CentralMultiStarSystem Binary(StarData host, float companionLight)
        {
            var visual = new[]
            {
                new StarData { seed = 42, type = EStarType.MainSeqStar, spectr = ESpectrType.G, mass = 1, radius = 1,
                    luminosity = 1, temperature = 5700, lightBalanceRadius = 1, habitableRadius = 1, orbitScaler = 1, dysonRadius = 0.3f },
                new StarData { seed = 43, type = EStarType.MainSeqStar, spectr = ESpectrType.M, mass = 0.5f, radius = 0.65f,
                    luminosity = companionLight, temperature = 3500, lightBalanceRadius = 0.5f, habitableRadius = 0.5f,
                    orbitScaler = 0.6f, dysonRadius = 0.2f }
            };
            host.mass = visual[0].mass;
            host.radius = visual[0].radius;
            CentralMultiStarContract contract = new CentralMultiStarContract(MasterDesign.CreateCentralTemplate(2), 2468,
                visual.Select(star => new CentralStarMember(star)).ToArray());
            contract.SetPlanetLimits(0.8, 0.7);
            return new CentralMultiStarSystem(host, visual, contract);
        }

        private static DysonSphere Sphere(GameData game, CentralMultiStarSystem system, int sails, int structure, int cells)
        {
            var sphere = new DysonSphere
            {
                starData = system.Host, gameData = game, layersSorted = new DysonSphereLayer[10],
                avoidOrbitRadius = 32000, defOrbitRadius = 14000, needRecalculatePower = true
            };
            sphere.swarm = new DysonSwarm(sphere) { sailCursor = sails, orbitCursor = 1 };
            var layer = new DysonSphereLayer(sphere)
            {
                nodePool = new[] { null, new DysonNode { id = 1, sp = structure } }, nodeCursor = 2,
                shellCursor = 2
            };
            layer.shellPool = new[] { null, new DysonShell(layer) { id = 1, nodecps = new[] { 0, cells } } };
            sphere.layersSorted[0] = layer;
            game.dysonSpheres[system.Host.index] = sphere;
            CentralDysonIntegration.ApplySystem(sphere, system.Contract, 600, 1600, 1600, 250);
            Check(sphere.gravity == (float)(86646732.73933044 * system.Contract.TotalMass) * 4f &&
                system.Host.mass == 1f, "native sphere gravity uses system mass while raw host mass remains unchanged");
            return sphere;
        }

        private static PlanetFactory Receiver(GameData game, StarData host)
        {
            var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.gameData)).SetValue(factory, game);
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, new PlanetData { star = host });
            return factory;
        }

        private static void SailClearanceWitness()
        {
            const double launch = 2.5, orbit = 1.8, memberCenter = 1.50, memberRadius = 0.25;
            double pathClearance = launch * orbit / Math.Sqrt(launch * launch + orbit * orbit);
            Check(pathClearance > 0.03 && orbit > memberCenter + memberRadius &&
                Math.Abs(pathClearance - memberCenter) < memberRadius,
                "the perpendicular native launch chord misses the central astro and intersects a suitably phased member");
        }

        private static void Check(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
        }
    }
}
