using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class RemoteVesselTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("remote vessels use the actual departure radius on both legs", P5DysonUiTests.WithReferences(Departure));
            run("both native vessel ETA methods use the departure end for every radius read",
                P5DysonUiTests.WithReferences(EstimateDeparture));
            run("remote vessels steer against members at both endpoints while retaining nearby planets",
                P5DysonUiTests.WithReferences(Steering));
            run("remote vessels limit high-speed and moving stellar crossings across parallel station ticks",
                P5DysonUiTests.WithReferences(SweptStep));
            run("vessel steering uses the same gap at equal planetary radius ratios", P5DysonUiTests.WithReferences(PlanetarySteering));
            run("vessels clear moving high-slot planets and keep their heading on parallel ticks",
                P5DysonUiTests.WithReferences(PlanetarySweep));
            run("deflected vessels reach equatorial, 40-degree and antipodal giant docks",
                P5DysonUiTests.WithReferences(GiantDockApproaches));
            run("close moon transfers leave the launch frame smoothly and reach both rotating docks",
                P5DysonUiTests.WithReferences(CloseMoonTransfers));
            run("remote vessel hooks compose with the two 32-body station scans", P5DysonUiTests.WithReferences(NativeIl));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EstimateDeparture()
        {
            foreach (float homeRadius in new[] { 200f, 1000f, 4000f })
                foreach (float otherRadius in new[] { 200f, 1000f, 4000f })
                    foreach (int direction in new[] { 1, -1 })
                    {
                        var home = new AstroData { uRadius = homeRadius };
                        var other = new AstroData { uRadius = otherRadius };
                        var ship = new ShipData { direction = direction };
                        float radius = RemoteVesselPatches.DepartureRadius(direction, ref home, ref other);
                        Check(radius == (direction == 1 ? homeRadius : otherRadius) &&
                            radius * radius == RemoteVesselPatches.DepartureRadiusSquared(ref ship, ref home, ref other),
                            "ETA must use the same unsquared departure radius as the ship simulation");
                    }

            MethodInfo transform = typeof(RemoteVesselPatches).GetMethod("UseEstimateDepartureRadius",
                BindingFlags.Static | BindingFlags.NonPublic);
            foreach (bool fullTrip in new[] { true, false })
            {
                string name = fullTrip ? nameof(StationComponent.CalcRemoteSingleTripTime) : nameof(StationComponent.CalcArrivalRemainingTime);
                MethodInfo native = typeof(StationComponent).GetMethod(name);
                IList patched = Transform(transform, P5DysonUiTests.OriginalInstructions(native), native);
                FieldInfo operand = patched[0].GetType().GetField("operand");
                FieldInfo opcode = patched[0].GetType().GetField("opcode");
                var code = patched.Cast<object>().Select(item =>
                    (Op: (OpCode)opcode.GetValue(item), Operand: operand.GetValue(item))).ToArray();
                Check(!code.Any(i => i.Operand is FieldInfo field && field.DeclaringType == typeof(AstroData) &&
                    field.Name == nameof(AstroData.uRadius)), name + " still reads the home radius directly");
                int count = 0;
                for (int i = 3; i < code.Length; i++)
                {
                    if (!(code[i].Operand is MethodInfo method) || method.DeclaringType != typeof(RemoteVesselPatches) ||
                        method.Name != nameof(RemoteVesselPatches.DepartureRadius)) continue;
                    int home = fullTrip ? 1 : 3;
                    Check(code[i - 2].Op == OpCodes.Ldloca_S && Convert.ToInt32(code[i - 2].Operand) == home &&
                        code[i - 1].Op == OpCodes.Ldloca_S && Convert.ToInt32(code[i - 1].Operand) == home + 1,
                        name + " must pass the two native astro records in home/other order");
                    if (fullTrip)
                        Check(code[i - 3].Op == OpCodes.Ldarg_S && Convert.ToInt32(code[i - 3].Operand) == 6,
                            "full-trip ETA must use its direction argument");
                    else
                        Check(code[i - 4].Op == OpCodes.Ldloca_S && Convert.ToInt32(code[i - 4].Operand) == 1 &&
                            Equals(code[i - 3].Operand, typeof(ShipData).GetField(nameof(ShipData.direction))),
                            "in-flight ETA must use the direction of the selected working ship");
                    count++;
                }
                Check(count == (fullTrip ? 1 : 4), name + " must route all cruise and warp estimates");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Departure()
        {
            var small = new AstroData { uRadius = 200 };
            var giant = new AstroData { uRadius = 4000 };
            var ship = new ShipData { direction = 1 };
            const double distanceSquared = 4100.0 * 4100.0;
            Check(distanceSquared > RemoteVesselPatches.DepartureRadiusSquared(ref ship, ref small, ref giant) * 2.25,
                "outbound from small station uses 300-unit threshold");
            Check(distanceSquared <= RemoteVesselPatches.DepartureRadiusSquared(ref ship, ref giant, ref small) * 2.25,
                "outbound from large station uses 6000-unit threshold");
            ship.direction = -1;
            Check(distanceSquared <= RemoteVesselPatches.DepartureRadiusSquared(ref ship, ref small, ref giant) * 2.25,
                "collector departure uses the collector planet, a vanilla 300-unit counterexample");
            Check(distanceSquared > RemoteVesselPatches.DepartureRadiusSquared(ref ship, ref giant, ref small) * 2.25,
                "returning from a small station uses 300 units despite the larger home world");
            var equal = new AstroData { uRadius = 199.99997f };
            Check(RemoteVesselPatches.DepartureRadiusSquared(ref ship, ref equal, ref equal) == equal.uRadius * equal.uRadius,
                "equal-radius return exactly preserves the float square in the native gate");
        }

        private static RemoteVesselPatches.VesselGroups Route()
        {
            CentralMultiStarSystem source = CentralStarPhysicsTests.System(2);
            CentralMultiStarSystem destination = CentralStarPhysicsTests.System(2);
            source.Host.id = 5;
            destination.Host.id = 7;
            source.Kinematics.Positions[0] = new VectorLF3(-6000, 0, 0);
            source.Kinematics.Positions[1] = new VectorLF3(-6000, 30000, 0);
            destination.Kinematics.Positions[0] = new VectorLF3(6000, 0, 0);
            destination.Kinematics.Positions[1] = new VectorLF3(6000, 30000, 0);
            foreach (CentralMultiStarSystem group in new[] { source, destination })
                Array.Copy(group.Kinematics.Positions, group.Kinematics.NextPositions, 2);
            return new RemoteVesselPatches.VesselGroups { Source = source, Destination = destination };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Steering()
        {
            var groups = Route();
            var ship = new ShipData { uPos = new VectorLF3(-9000, 25, 0), uVel = new VectorLF3(1, 0, 0) };
            int id = -1;
            double dot = 0, squared = 40_000_000_000;
            RemoteVesselPatches.SelectMember(ref groups, ref ship, 1, 3000, ref id, ref dot, ref squared, out AstroData candidate);
            Check(id == 500 && dot == 3000 && squared == 9_000_625 && candidate.uPos.x == -6000,
                "source slot becomes actual member with its world position, native host ID and dot product");
            ship.uPos = new VectorLF3(9000, 25, 0);
            ship.uVel = new VectorLF3(-1, 0, 0);
            squared = 40_000_000_000;
            RemoteVesselPatches.SelectMember(ref groups, ref ship, 1, 3000, ref id, ref dot, ref squared, out candidate);
            Check(id == 700 && dot == 3000 && candidate.uPos.x == 6000, "destination group's member is considered");
            id = 732;
            dot = 100;
            squared = 8000;
            RemoteVesselPatches.SelectMember(ref groups, ref ship, 1, 3000, ref id, ref dot, ref squared, out candidate);
            Check(id == 732 && dot == 100 && squared == 8000 && candidate.id == 0,
                "a closer planet from the expanded scan remains selected");
            var empty = default(RemoteVesselPatches.VesselGroups);
            RemoteVesselPatches.SelectMember(ref empty, ref ship, 1, 3000, ref id, ref dot, ref squared, out candidate);
            Check(id == 732 && dot == 100 && squared == 8000 && candidate.id == 0, "ordinary systems retain native steering");
            ship.uPos = groups.Destination.Kinematics.Positions[0];
            squared = 40_000_000_000;
            id = -1;
            RemoteVesselPatches.SelectMember(ref groups, ref ship, 1, 3000, ref id, ref dot, ref squared, out candidate);
            Check(id == -1, "exact member center leaves recovery to the sweep instead of steering with zero distance");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SweptStep()
        {
            var groups = Route();
            var start = new VectorLF3(-16000, 0, 0);
            var intended = new VectorLF3(16000, 0, 0);
            var ship = new ShipData { uPos = intended, uSpeed = 1_920_000, warpState = 1f, itemCount = 20, otherGId = 77 };
            RemoteVesselPatches.LimitMovement(ref ship, start, default, null, ref groups);
            Check(ship.uPos != intended && ship.uSpeed == 1_920_000 && ship.warpState == 1f && ship.itemCount == 20 &&
                ship.otherGId == 77, "crossing response preserves warp and cargo state");
            Check(Clear(groups.Source.Kinematics, start, ship.uPos) && Clear(groups.Destination.Kinematics, start, ship.uPos),
                "high-speed worldline clears both endpoints");

            start = groups.Source.Kinematics.Positions[0];
            ship.uPos = start;
            RemoteVesselPatches.LimitMovement(ref ship, start, default, null, ref groups);
            Check((ship.uPos - start).magnitude > groups.Source.Kinematics.OccupiedRadii[0],
                "a retained vessel inside an old center slot exits the physical member");

            groups.Source.Kinematics.Positions[0] = new VectorLF3(0, -4000, 0);
            groups.Source.Kinematics.NextPositions[0] = new VectorLF3(0, 4000, 0);
            start = new VectorLF3(0, 0, 0);
            ship.uPos = start;
            RemoteVesselPatches.LimitMovement(ref ship, start, default, null, ref groups);
            Check(ship.uPos != start && Clear(groups.Source.Kinematics, start, ship.uPos), "relative sweep catches a moving member crossing a stationary ship");
            VectorLF3 expected = ship.uPos;
            Parallel.For(0, 128, _ =>
            {
                var localGroups = groups;
                var parallelShip = new ShipData { uPos = start };
                RemoteVesselPatches.LimitMovement(ref parallelShip, start, default, null, ref localGroups);
                Check(parallelShip.uPos == expected, "parallel station worker observes stable member poses");
            });
            start = new VectorLF3(-2800, 0, 0);
            ship.uPos = new VectorLF3(6800, 4500, 0);
            intended = ship.uPos;
            RemoteVesselPatches.LimitMovement(ref ship, start, default, null, ref groups);
            Check(ship.uPos == intended, "transit through a clear portion of the center has no artificial obstacle");
        }

        private static void PlanetarySteering()
        {
            var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, new PlanetData());
            var resolve = typeof(RemoteVesselPatches).GetMethod("ResolveGroups", BindingFlags.NonPublic | BindingFlags.Static);
            var previous = P2Runtime.CurrentContract;
            try
            {
                foreach (var stamp in new[] { null, P2Profile.NaturalGeneratorVersion, P2Profile.NaturalAstrophysicalGeneratorVersion,
                    P2Profile.RandomSizeGeneratorVersion, P2Profile.RandomSizeAstrophysicalGeneratorVersion,
                    P2Profile.OrderedSizeGeneratorVersion, P2Profile.OrderedSizeAstrophysicalGeneratorVersion,
                    P2Profile.BirthSizeGeneratorVersion, P2Profile.BirthSizeAstrophysicalGeneratorVersion })
                {
                    P2Runtime.CurrentContract = stamp == null ? null : new P2Contract { GeneratorVersion = stamp };
                    var selected = (RemoteVesselPatches.VesselGroups)resolve.Invoke(null,
                        new object[] { factory, new ShipData { planetA = 103, planetB = 413 } });
                    Check(selected.PlanetaryClearance == (stamp == P2Profile.BirthSizeGeneratorVersion ||
                        stamp == P2Profile.BirthSizeAstrophysicalGeneratorVersion), "planetary clearance contract " + stamp);
                }
            }
            finally { P2Runtime.CurrentContract = previous; }

            foreach (bool enabled in new[] { false, true })
            {
                var groups = new RemoteVesselPatches.VesselGroups { PlanetaryClearance = enabled };
                foreach (float radius in new[] { 150f, 200f, 1000f, 4000f })
                foreach (int id in new[] { 100, 102 })
                foreach (double ratio in new[] { 0.0, 0.815, 0.90, 1.0, 1.15, 1.8, 4.0 })
                {
                    double distance = ratio * radius;
                    double actualDistance = RemoteVesselPatches.SteeringDistanceFromCenter(distance * distance, radius, id, ref groups);
                    Check(actualDistance == (distance == 0 && enabled && radius > 200f && id == 102 ? 1 : Math.Sqrt(distance * distance)),
                        "center recovery only applies to the scaled planetary obstacle");
                    double gap = Math.Max(1, RemoteVesselPatches.SteeringGap(distance, radius, id, ref groups));
                    if (enabled && radius > 200 && id == 102)
                        Check(Math.Abs(gap - Math.Max(1, ratio * 200 - 200 * 0.82)) < 1e-12, "scaled native steering gap");
                    else Check(BitConverter.DoubleToInt64Bits(gap) == BitConverter.DoubleToInt64Bits(Math.Max(1, distance - radius * 0.82)),
                        "unscaled obstacle, legacy contract or star must retain native gap bits");
                }
            }
        }

        private static void PlanetarySweep()
        {
            var groups = new RemoteVesselPatches.VesselGroups { PlanetaryClearance = true };
            var poses = new AstroData[414]; // truncated destination window, planet 412 is the unrelated obstacle
            var previous = new VectorLF3(100, -3000, 900);
            var motion = new VectorLF3(4, 500, -3);
            poses[412] = new AstroData { uRadius = 4000, uPos = previous, uPosNext = previous + motion };
            var start = previous + new VectorLF3(-7500, 100, 0);
            var intended = previous + motion + new VectorLF3(7500, 100, 0);
            var ship = new ShipData { planetA = 103, planetB = 413, uPos = intended, uRot = Quaternion.identity, itemCount = 200 };
            var uncorrected = ship;
            var legacy = default(RemoteVesselPatches.VesselGroups);
            RemoteVesselPatches.LimitMovement(ref uncorrected, start, motion, poses, ref legacy);
            Check(uncorrected.uPos == intended, "legacy contracts retain the native planetary step");
            RemoteVesselPatches.LimitMovement(ref ship, start, motion, poses, ref groups);
            Check(ship.uPos != intended && ship.itemCount == 200 && !CentralDarkFogObstacles.IntersectsStep(
                start, ship.uPos, previous, previous + motion, 4080), "high-slot 412 moving-sphere crossing");
            Check(Vector3.Dot(ship.uRot.Forward(), ship.uVel) > 0.99999f &&
                VectorLF3.Dot(ship.uVel, (ship.uPos - start - motion).normalized) > 0.99999, "heading follows the frame-relative step");
            Parallel.For(0, 128, i =>
            {
                var local = uncorrected;
                var localGroups = groups;
                if (i % 2 == 1) (local.planetA, local.planetB) = (local.planetB, local.planetA);
                RemoteVesselPatches.LimitMovement(ref local, start, motion, poses, ref localGroups);
                Check(local.uPos == ship.uPos && local.uVel.Equals(ship.uVel) && local.uRot.Equals(ship.uRot),
                    "planetary sweep is repeatable on both legs across workers");
            });
            poses[412].uRadius = 200;
            ship.uPos = intended;
            RemoteVesselPatches.LimitMovement(ref ship, start, motion, poses, ref groups);
            Check(ship.uPos == intended, "200 m obstacle retains the original step");
            poses[412].uRadius = 1000;
            ship.uPos = poses[412].uPosNext;
            RemoteVesselPatches.LimitMovement(ref ship, previous, motion, poses, ref groups);
            Check((ship.uPos - poses[412].uPosNext).magnitude >= 1025 && Vector3.Dot(ship.uRot.Forward(), ship.uVel) > 0.99999f,
                "old position at exact center escapes rocky world with finite coherent heading");
        }

        private static void GiantDockApproaches()
        {
            foreach (double latitude in new[] { 0.0, 40.0 })
            foreach (bool antipodal in new[] { false, true })
            foreach (int direction in new[] { 1, -1 })
            {
                double radians = latitude * Math.PI / 180;
                VectorLF3 dockAxis = new VectorLF3(Math.Cos(radians), Math.Sin(radians), 0);
                VectorLF3 dock = dockAxis * 4040;
                var groups = new RemoteVesselPatches.VesselGroups { PlanetaryClearance = true };
                var poses = new AstroData[133];
                var motion = new VectorLF3(2, -0.5, 1);
                poses[102] = new AstroData { uRadius = 4000, uRot = Quaternion.identity };
                var turn = new Quaternion(0, (float)Math.Sin(0.0002), 0, (float)Math.Cos(0.0002));
                var ship = new ShipData { planetA = direction > 0 ? 103 : 102, planetB = direction > 0 ? 102 : 103,
                    direction = direction, uRot = Quaternion.identity, uVel = -dockAxis,
                    uPos = dockAxis * (antipodal ? -4500 : 5100) };
                bool corrected = false;
                int tick = 0;
                for (; tick < 4000; tick++)
                {
                    var start = ship.uPos;
                    var target = poses[102].uPos + Maths.QRotateLF(poses[102].uRot, dock);
                    var delta = target - start;
                    if (delta.magnitude < 6) break;
                    poses[102].uPosNext = poses[102].uPos + motion;
                    poses[102].uRotNext = (turn * poses[102].uRot).normalized;
                    // The live stalled trajectory repelled the ship even with clear sight of
                    // a near-side dock. Make the stock integration point away on every tick.
                    ship.uPos = start + motion + (start - poses[102].uPos).normalized * 35;
                    var intended = ship.uPos;
                    RemoteVesselPatches.GuideDockApproach(ref ship, start, motion, target, 35, poses, ref groups);
                    RemoteVesselPatches.LimitMovement(ref ship, start, motion, poses, ref groups);
                    if (ship.uPos != intended)
                    {
                        corrected = true;
                        Check(Vector3.Dot(ship.uRot.Forward(), ship.uVel) > 0.99999f, "coherent tangent heading after deflection");
                    }
                    Check(!CentralDarkFogObstacles.IntersectsStep(start, ship.uPos, poses[102].uPos, poses[102].uPosNext, 4005),
                        "full moving segment cleared the endpoint sphere");
                    poses[102].uPos = poses[102].uPosNext;
                    poses[102].uRot = poses[102].uRotNext;
                }
                Check(corrected && tick < 500, "native capture envelope reached on a rotating, translating endpoint");
            }
        }

        private static void CloseMoonTransfers()
        {
            // Seed 24681357, bodies 102/103. Their center distance is only 1.52 gas radii.
            // Also exercise the minimum legal separation with the dock on the opposite limb.
            foreach (double separation in new[] { 6073.5017, 6000.0 })
            foreach (int direction in new[] { 1, -1 })
            foreach (int side in new[] { 1, -1 })
            {
                var groups = new RemoteVesselPatches.VesselGroups { PlanetaryClearance = true };
                var poses = new AstroData[133];
                poses[102] = new AstroData { uRadius = 4000, uRot = Quaternion.identity };
                poses[103] = new AstroData { uRadius = 1000, uPos = VectorLF3.unit_x * separation, uRot = Quaternion.identity };
                ref AstroData source = ref poses[direction > 0 ? 103 : 102];
                ref AstroData target = ref poses[direction > 0 ? 102 : 103];
                VectorLF3 launch = -VectorLF3.unit_x * direction;
                VectorLF3 dock = VectorLF3.unit_x * (direction * side * (target.uRadius + 55));
                var ship = new ShipData { planetA = 103, planetB = 102, direction = direction, uVel = launch,
                    uPos = source.uPos + launch * (source.uRadius + 56.6), uRot = Quaternion.identity };
                int tick;
                for (tick = 0; tick < 1200; tick++)
                {
                    var start = ship.uPos;
                    var aim = target.uPos + Maths.QRotateLF(target.uRot, dock);
                    if ((aim - start).magnitude < 6) break;
                    var motion = new VectorLF3(0, 0, 1);
                    poses[102].uPosNext = poses[102].uPos + motion;
                    poses[103].uPosNext = poses[103].uPos + motion + new VectorLF3(0, 0, 0.18);
                    poses[102].uRotNext = (Turn(-80.81) * poses[102].uRot).normalized;
                    poses[103].uRotNext = (Turn(743.69) * poses[103].uRot).normalized;
                    VectorLF3 drift = source.uPosNext - source.uPos;
                    double step = tick == 0 ? 0.005 : Math.Min(35, tick * 0.5);
                    ship.uPos = start + drift + launch * step;
                    VectorLF3 native = ship.uPos;
                    RemoteVesselPatches.GuideDockApproach(ref ship, start, drift, aim, step, poses, ref groups);
                    RemoteVesselPatches.LimitMovement(ref ship, start, drift, poses, ref groups);
                    if ((start - source.uPos).magnitude - source.uRadius <= 200)
                        Check(ship.uPos == native, "destination rotation must not drag the ship away from its launch dock");
                    Check((ship.uPos - start - drift).magnitude <= step + 10, "no sudden jump during frame handoff");
                    Check(!CentralDarkFogObstacles.IntersectsStep(start, ship.uPos, source.uPos, source.uPosNext, source.uRadius)
                        && !CentralDarkFogObstacles.IntersectsStep(start, ship.uPos, target.uPos, target.uPosNext, target.uRadius),
                        "close transfer clears both moving surfaces");
                    source.uPos = source.uPosNext;
                    source.uRot = source.uRotNext;
                    target.uPos = target.uPosNext;
                    target.uRot = target.uRotNext;
                }
                Check(tick < 1200, "close transfer reaches the dock capture envelope");
            }

            static Quaternion Turn(double period)
            {
                double halfAngle = -Math.PI / (60 * period);
                return new Quaternion(0, (float)Math.Sin(halfAngle), 0, (float)Math.Cos(halfAngle));
            }
        }

        private static bool Clear(CentralStarKinematics members, VectorLF3 start, VectorLF3 end)
        {
            for (int i = 0; i < members.Count; i++)
                if (CentralDarkFogObstacles.IntersectsStep(start, end, members.Positions[i], members.NextPositions[i],
                    members.OccupiedRadii[i])) return false;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeIl()
        {
            MethodInfo station = typeof(StationComponent).GetMethod(nameof(StationComponent.InternalTickRemote));
            Type widening = typeof(CountConsumerPatches).GetNestedType("WidenTranspiler", BindingFlags.NonPublic);
            MethodInfo widen = widening.GetMethod("Transform", BindingFlags.Public | BindingFlags.Static);
            MethodInfo record = widening.GetMethod("Record", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo clear = widening.GetMethod("Clear", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo remote = typeof(RemoteVesselPatches).GetMethod("Transpile", BindingFlags.NonPublic | BindingFlags.Static);
            try
            {
                foreach (bool widenFirst in new[] { true, false })
                {
                    IList stock = P5DysonUiTests.OriginalInstructions(station);
                    FieldInfo operand = stock[0].GetType().GetField("operand");
                    FieldInfo opcode = stock[0].GetType().GetField("opcode");
                    var emit = new DynamicMethod("RemoteVesselVerifiedTranspile", typeof(void), Type.EmptyTypes).GetILGenerator();
                    foreach (LocalVariableInfo local in station.GetMethodBody().LocalVariables)
                        emit.DeclareLocal(local.LocalType, local.IsPinned);
                    record.Invoke(null, new object[] { station, 2, 10, 33, false });
                    IList first = widenFirst ? Transform(widen, stock, station) : Transform(remote, stock, station, emit);
                    IList both = widenFirst ? Transform(remote, first, station, emit) : Transform(widen, first, station);
                    var instructions = both.Cast<object>().Select(code => ((OpCode)opcode.GetValue(code), operand.GetValue(code))).ToArray();
                    string[] hooks = instructions.Select(code => code.Item2).OfType<MethodInfo>()
                        .Where(method => method.DeclaringType == typeof(RemoteVesselPatches)).Select(method => method.Name).ToArray();
                    Check(hooks.SequenceEqual(new[] { "DepartureRadiusSquared", "ResolveGroups", "FirstSourceAstro",
                        "FirstDestinationAstro", "SelectMember", "ReadObstacle", "SteeringDistanceFromCenter", "SteeringGap",
                        "GuideDockApproach", "LimitMovement" }), "unexpected native hook coverage");
                    int limit = Array.FindIndex(instructions, entry => entry.Item2 is MethodInfo m && m.Name == "LimitMovement");
                    Check(instructions[limit - 2].Item1 == OpCodes.Ldarg_S && Convert.ToInt32(instructions[limit - 2].Item2) == 7,
                        "sweep reads the original astroPoses argument");
                    int scans = 0;
                    for (int i = 0; i < instructions.Length - 2; i++)
                        if (instructions[i].Item2 is sbyte count && count == 33 && instructions[i + 1].Item1 == OpCodes.Add &&
                            instructions[i + 2].Item1 == OpCodes.Blt) scans++;
                    Check(scans == 2, "source and destination scans still include native astro slot 32");
                }
            }
            finally { clear.Invoke(null, null); }
        }

        private static IList Transform(MethodInfo transform, params object[] arguments) =>
            (IList)transform.Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
