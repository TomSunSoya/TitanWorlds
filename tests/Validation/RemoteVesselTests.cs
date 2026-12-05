using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TitanWorlds.GameIntegration;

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
            RemoteVesselPatches.LimitMovement(ref ship, start, ref groups);
            Check(ship.uPos != intended && ship.uSpeed == 1_920_000 && ship.warpState == 1f && ship.itemCount == 20 &&
                ship.otherGId == 77, "crossing response preserves warp and cargo state");
            Check(Clear(groups.Source.Kinematics, start, ship.uPos) && Clear(groups.Destination.Kinematics, start, ship.uPos),
                "high-speed worldline clears both endpoints");

            start = groups.Source.Kinematics.Positions[0];
            ship.uPos = start;
            RemoteVesselPatches.LimitMovement(ref ship, start, ref groups);
            Check((ship.uPos - start).magnitude > groups.Source.Kinematics.OccupiedRadii[0],
                "a retained vessel inside an old center slot exits the physical member");

            groups.Source.Kinematics.Positions[0] = new VectorLF3(0, -4000, 0);
            groups.Source.Kinematics.NextPositions[0] = new VectorLF3(0, 4000, 0);
            start = new VectorLF3(0, 0, 0);
            ship.uPos = start;
            RemoteVesselPatches.LimitMovement(ref ship, start, ref groups);
            Check(ship.uPos != start && Clear(groups.Source.Kinematics, start, ship.uPos), "relative sweep catches a moving member crossing a stationary ship");
            VectorLF3 expected = ship.uPos;
            Parallel.For(0, 128, _ =>
            {
                var localGroups = groups;
                var parallelShip = new ShipData { uPos = start };
                RemoteVesselPatches.LimitMovement(ref parallelShip, start, ref localGroups);
                Check(parallelShip.uPos == expected, "parallel station worker observes stable member poses");
            });
            start = new VectorLF3(-2800, 0, 0);
            ship.uPos = new VectorLF3(6800, 4500, 0);
            intended = ship.uPos;
            RemoteVesselPatches.LimitMovement(ref ship, start, ref groups);
            Check(ship.uPos == intended, "transit through a clear portion of the center has no artificial obstacle");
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
                        "FirstDestinationAstro", "SelectMember", "ReadObstacle", "LimitMovement" }), "unexpected native hook coverage");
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
