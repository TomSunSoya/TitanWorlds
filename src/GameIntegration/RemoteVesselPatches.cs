using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class RemoteVesselPatches
    {
        private const int HomeAstro = 11;
        private const int Ship = 25;
        private const int OtherAstro = 28;
        private const int DepartureDistanceSquared = 41;
        private const int NearDeparture = 42;
        private const int Arriving = 43;
        private const int SteeringCadence = 44;
        private const int ReferenceFrameMotion = 46;
        private const int StepDistance = 47;
        private const int SteeringSpeed = 56;
        private const int ObstacleId = 57;
        private const int ObstacleDot = 58;
        private const int ObstacleDistanceSquared = 59;
        private const int SourceHost = 62;
        private const int DestinationHost = 63;
        private const int SourceIndex = 66;
        private const int DestinationIndex = 72;
        private const int SteeringObstacle = 94;

        internal static int Install(Harmony harmony)
        {
            var remoteTick = PatchHelpers.DeclaredMethod(typeof(StationComponent), nameof(StationComponent.InternalTickRemote),
                typeof(PlanetFactory), typeof(int), typeof(float), typeof(float), typeof(int), typeof(StationComponent[]),
                typeof(AstroData[]), typeof(VectorLF3).MakeByRefType(), typeof(Quaternion).MakeByRefType(), typeof(bool), typeof(int[]));
            var galaxyTick = PatchHelpers.DeclaredMethod(typeof(GalaxyData), nameof(GalaxyData.GameTick),
                typeof(GameData), typeof(long), typeof(long));
            var transform = PatchHelpers.Hook(typeof(RemoteVesselPatches), nameof(Transpile));
            transform.priority = Priority.Last; // Run after the two CountConsumerPatches scan bounds have widened.
            harmony.Patch(remoteTick, transpiler: transform);
            harmony.Patch(galaxyTick, postfix: PatchHelpers.Hook(typeof(RemoteVesselPatches), nameof(PrepareMemberPoses)));
            var estimate = PatchHelpers.Hook(typeof(RemoteVesselPatches), nameof(UseEstimateDepartureRadius));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StationComponent), nameof(StationComponent.CalcRemoteSingleTripTime),
                typeof(AstroData[]), typeof(StationComponent), typeof(float), typeof(float), typeof(bool), typeof(int), typeof(int)),
                transpiler: estimate);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StationComponent), nameof(StationComponent.CalcArrivalRemainingTime),
                typeof(AstroData[]), typeof(StationComponent), typeof(float), typeof(float), typeof(int)), transpiler: estimate);
            TitanWorldsPlugin.SafeLogInfo("TW_REMOTE_VESSEL_PATCHES departure=1 endpointScans=2 steeringSelection=1 sweptStep=1 etaMethods=2");
            return 4;
        }

        private static IEnumerable<CodeInstruction> UseEstimateDepartureRadius(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            bool fullTrip = __originalMethod.Name == nameof(StationComponent.CalcRemoteSingleTripTime);
            int home = fullTrip ? 1 : 3;
            int other = home + 1;
            var locals = __originalMethod.GetMethodBody().LocalVariables;
            ExpectLocal(locals, home, typeof(AstroData));
            ExpectLocal(locals, other, typeof(AstroData));
            if (!fullTrip) ExpectLocal(locals, 1, typeof(ShipData));
            FieldInfo radius = PatchHelpers.DeclaredField(typeof(AstroData), nameof(AstroData.uRadius));
            FieldInfo direction = PatchHelpers.DeclaredField(typeof(ShipData), nameof(ShipData.direction));
            var code = new List<CodeInstruction>(instructions);
            int changed = 0;
            for (int i = code.Count - 2; i >= 0; i--)
            {
                if (!code[i + 1].LoadsField(radius)) continue;
                if (!PatchHelpers.LoadsLocal(code[i], home))
                    throw new InvalidOperationException("Unexpected source of ETA radius in " + __originalMethod);
                // Only the departure-speed estimate reads uRadius. Both dock poses and the
                // direction-dependent distance and acceleration factors remain native.
                if (fullTrip)
                    Replace(code, i, 2, new CodeInstruction(OpCodes.Ldarg_S, (byte)6),
                        Address(home), Address(other), Call(nameof(DepartureRadius)));
                else
                    Replace(code, i, 2, Address(1), new CodeInstruction(OpCodes.Ldfld, direction),
                        Address(home), Address(other), Call(nameof(DepartureRadius)));
                changed++;
            }
            if (changed != (fullTrip ? 1 : 4))
                throw new InvalidOperationException("Unexpected number of ETA radius reads in " + __originalMethod + ": " + changed);
            return code;
        }

        internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod,
            ILGenerator generator)
        {
            var locals = __originalMethod.GetMethodBody().LocalVariables;
            ExpectLocal(locals, Ship, typeof(ShipData).MakeByRefType());
            foreach (int slot in new[] { HomeAstro, OtherAstro, SteeringObstacle })
                ExpectLocal(locals, slot, typeof(AstroData).MakeByRefType());
            foreach (int slot in new[] { SteeringCadence, ObstacleId, SourceHost, DestinationHost, SourceIndex, DestinationIndex })
                ExpectLocal(locals, slot, typeof(int));
            foreach (int slot in new[] { DepartureDistanceSquared, StepDistance, ObstacleDot, ObstacleDistanceSquared })
                ExpectLocal(locals, slot, typeof(double));
            ExpectLocal(locals, ReferenceFrameMotion, typeof(VectorLF3));
            ExpectLocal(locals, SteeringSpeed, typeof(float));

            var code = new List<CodeInstruction>(instructions);
            FieldInfo radius = PatchHelpers.DeclaredField(typeof(AstroData), nameof(AstroData.uRadius));
            int departure = Find(code, 1, "departure radius squared", i =>
                PatchHelpers.LoadsLocal(code[i - 1], DepartureDistanceSquared) && PatchHelpers.LoadsLocal(code[i], HomeAstro) &&
                code[i + 1].LoadsField(radius) && PatchHelpers.LoadsLocal(code[i + 2], HomeAstro) && code[i + 3].LoadsField(radius) &&
                code[i + 4].opcode == OpCodes.Mul && code[i + 5].opcode == OpCodes.Conv_R8 &&
                PatchHelpers.IsDouble(code[i + 6], 2.25) && PatchHelpers.StoresLocal(code[i + 11], NearDeparture), tail: 12);
            int sourceScan = ScanStart(code, SourceHost, SourceIndex);
            int destinationScan = ScanStart(code, DestinationHost, DestinationIndex);
            int selectedRead = Find(code, destinationScan, "selected obstacle read", i =>
                PatchHelpers.LoadsLocal(code[i - 1], ObstacleId) && code[i].opcode == OpCodes.Ldelema &&
                Equals(code[i].operand, typeof(AstroData)) && PatchHelpers.StoresLocal(code[i + 1], SteeringObstacle), tail: 2);
            int selectionStart = Find(code, destinationScan, "steering decision join", i =>
                PatchHelpers.LoadsLocal(code[i - 5], DestinationIndex) && PatchHelpers.LoadsLocal(code[i - 4], DestinationHost) &&
                (PatchHelpers.IsInt(code[i - 3], 10) || PatchHelpers.IsInt(code[i - 3], 33)) &&
                code[i - 2].opcode == OpCodes.Add && code[i - 1].opcode == OpCodes.Blt && PatchHelpers.IsFloat(code[i], 0));
            FieldInfo position = PatchHelpers.DeclaredField(typeof(ShipData), nameof(ShipData.uPos));
            FieldInfo speed = PatchHelpers.DeclaredField(typeof(ShipData), nameof(ShipData.uSpeed));
            FieldInfo x = PatchHelpers.DeclaredField(typeof(VectorLF3), nameof(VectorLF3.x));
            FieldInfo y = PatchHelpers.DeclaredField(typeof(VectorLF3), nameof(VectorLF3.y));
            FieldInfo z = PatchHelpers.DeclaredField(typeof(VectorLF3), nameof(VectorLF3.z));
            int movement = Find(code, selectedRead, "free-flight position advance", i =>
                PatchHelpers.LoadsLocal(code[i - 6], Ship) && code[i - 5].LoadsField(speed) &&
                PatchHelpers.IsDouble(code[i - 3], 1.0 / 60.0) && PatchHelpers.StoresLocal(code[i - 1], StepDistance) &&
                PatchHelpers.LoadsLocal(code[i], Ship) && code[i + 1].LoadsField(position, true) &&
                PatchHelpers.LoadsLocal(code[i + 12], ReferenceFrameMotion) &&
                code[i + 15].StoresField(x) && code[i + 31].StoresField(y) && code[i + 47].StoresField(z) &&
                PatchHelpers.LoadsLocal(code[i + 48], Arriving), tail: 49);

            LocalBuilder groups = generator.DeclareLocal(typeof(VesselGroups));
            LocalBuilder member = generator.DeclareLocal(typeof(AstroData));
            LocalBuilder start = generator.DeclareLocal(typeof(VectorLF3));

            // Preserve the three native position stores and dock transition.
            // Capture the previous point and constrain the resulting free-flight step.
            Insert(code, movement + 48, Load(Ship), new CodeInstruction(OpCodes.Ldloc, start),
                new CodeInstruction(OpCodes.Ldloca, groups), Call(nameof(LimitMovement)));
            Insert(code, movement, Load(Ship), new CodeInstruction(OpCodes.Ldfld, position), new CodeInstruction(OpCodes.Stloc, start));
            Replace(code, selectedRead, 1, new CodeInstruction(OpCodes.Ldloca, member), Call(nameof(ReadObstacle)));
            Insert(code, selectionStart, new CodeInstruction(OpCodes.Ldloca, groups), Load(Ship), Load(SteeringCadence),
                Load(SteeringSpeed), Address(ObstacleId), Address(ObstacleDot), Address(ObstacleDistanceSquared),
                new CodeInstruction(OpCodes.Ldloca, member), Call(nameof(SelectMember)));
            Insert(code, destinationScan, new CodeInstruction(OpCodes.Ldloca, groups), Call(nameof(FirstDestinationAstro)));
            Insert(code, sourceScan, new CodeInstruction(OpCodes.Ldloca, groups), Call(nameof(FirstSourceAstro)));
            Insert(code, departure + 12, new CodeInstruction(OpCodes.Ldarg_1), Load(Ship), Call(nameof(ResolveGroups)),
                new CodeInstruction(OpCodes.Stloc, groups));
            Replace(code, departure, 5, Load(Ship), Load(HomeAstro), Load(OtherAstro), Call(nameof(DepartureRadiusSquared)));
            return code;
        }

        private static int ScanStart(List<CodeInstruction> code, int hostSlot, int counterSlot)
        {
            int load = Find(code, 1, "endpoint scan initial index", i =>
                PatchHelpers.LoadsLocal(code[i], hostSlot) && PatchHelpers.StoresLocal(code[i + 1], counterSlot) &&
                code[i + 2].opcode == OpCodes.Br && code[i + 5].opcode == OpCodes.Ldelema, tail: 6);
            return load + 1;
        }

        private static int Find(List<CodeInstruction> code, int start, string anchor, Func<int, bool> match, int tail = 0)
        {
            int result = -1;
            for (int i = start; i < code.Count - tail; i++)
            {
                if (!match(i)) continue;
                if (result >= 0) throw new InvalidOperationException("Duplicate " + anchor + " in StationComponent.InternalTickRemote.");
                result = i;
            }
            return result >= 0 ? result : throw new InvalidOperationException("Missing " + anchor + " in StationComponent.InternalTickRemote.");
        }

        private static void ExpectLocal(IList<LocalVariableInfo> locals, int slot, Type type)
        {
            if (slot >= locals.Count || locals[slot].LocalType != type)
                throw new InvalidOperationException("Expected remote vessel local " + slot + " to have type " + type + ".");
        }

        private static CodeInstruction Load(int slot) => new CodeInstruction(OpCodes.Ldloc_S, (byte)slot);
        private static CodeInstruction Address(int slot) => new CodeInstruction(OpCodes.Ldloca_S, (byte)slot);
        private static CodeInstruction Call(string name) => new CodeInstruction(OpCodes.Call,
            PatchHelpers.DeclaredMethod(typeof(RemoteVesselPatches), name));

        private static void Insert(List<CodeInstruction> code, int index, params CodeInstruction[] inserted)
        {
            var anchor = code[index];
            code[index] = new CodeInstruction(anchor.opcode, anchor.operand);
            anchor.opcode = inserted[0].opcode;
            anchor.operand = inserted[0].operand;
            inserted[0] = anchor;
            code.InsertRange(index, inserted);
        }

        private static void Replace(List<CodeInstruction> code, int index, int count, params CodeInstruction[] inserted)
        {
            Insert(code, index, inserted);
            code.RemoveRange(index + inserted.Length, count);
        }

        internal static float DepartureRadiusSquared(ref ShipData ship, ref AstroData home, ref AstroData other)
        {
            float radius = DepartureRadius(ship.direction, ref home, ref other);
            return radius * radius;
        }

        internal static float DepartureRadius(int direction, ref AstroData home, ref AstroData other) =>
            direction > 0 ? home.uRadius : other.uRadius;

        // OnGameLogicFrame stage 151 calls GalaxyData.GameTick on the main thread
        // before the staged factory transport work. No station worker updates poses.
        private static void PrepareMemberPoses(GalaxyData __instance, long gameTick)
        {
            CentralMultiStarSystem[] hosts = CentralMultiStarRuntime.SimulationSystems(__instance);
            if (hosts == null) return;
            foreach (CentralMultiStarSystem system in hosts) system?.Kinematics.Update(gameTick);
        }

        internal struct VesselGroups
        {
            internal CentralMultiStarSystem Source, Destination;
        }

        private static VesselGroups ResolveGroups(PlanetFactory factory, ref ShipData ship)
        {
            CentralMultiStarSystem[] systems = CentralMultiStarRuntime.SimulationSystems(factory.planet.galaxy);
            if (systems == null) return default;
            int sourceIndex = ship.planetA / 100 - 1;
            int destinationIndex = ship.planetB / 100 - 1;
            return new VesselGroups
            {
                Source = (uint)sourceIndex < (uint)systems.Length ? systems[sourceIndex] : null,
                Destination = sourceIndex != destinationIndex && (uint)destinationIndex < (uint)systems.Length
                    ? systems[destinationIndex] : null
            };
        }

        private static int FirstSourceAstro(int astroId, ref VesselGroups groups) => groups.Source == null ? astroId : astroId + 1;
        private static int FirstDestinationAstro(int astroId, ref VesselGroups groups) => groups.Destination == null ? astroId : astroId + 1;

        internal static void SelectMember(ref VesselGroups groups, ref ShipData ship, int cadence, float speed,
            ref int astroId, ref double dot, ref double distanceSquared, out AstroData selected)
        {
            selected = default;
            if (cadence != 1) return;
            float margin = 5000f + speed;
            SelectFromGroup(groups.Source, ref ship, margin, ref astroId, ref dot, ref distanceSquared, ref selected);
            SelectFromGroup(groups.Destination, ref ship, margin, ref astroId, ref dot, ref distanceSquared, ref selected);
        }

        private static void SelectFromGroup(CentralMultiStarSystem system, ref ShipData ship, float margin,
            ref int astroId, ref double dot, ref double distanceSquared, ref AstroData selected)
        {
            if (system == null) return;
            var members = system.Kinematics;
            for (int i = 0; i < members.Count; i++)
            {
                // Native steering multiplies a selected stellar radius by 2.5.
                float radius = (float)Math.Max(members.PhysicsRadii[i], members.OccupiedRadii[i] / 2.5);
                VectorLF3 offset = ship.uPos - members.Positions[i];
                double squared = offset.sqrMagnitude;
                double approach = -VectorLF3.Dot((VectorLF3)ship.uVel, offset);
                float reach = radius + margin;
                if (squared < 1e-16 || squared >= distanceSquared || squared >= reach * reach ||
                    (approach <= 0 && squared >= radius * radius * 7f)) continue;
                astroId = system.Host.astroId;
                distanceSquared = squared;
                dot = Math.Max(0, approach);
                selected = new AstroData
                {
                    id = astroId, type = EAstroType.Star, uRadius = radius,
                    uPos = members.Positions[i], uPosNext = members.NextPositions[i],
                    uRot = Quaternion.identity, uRotNext = Quaternion.identity
                };
            }
        }

        private static ref AstroData ReadObstacle(AstroData[] astroPoses, int astroId, ref AstroData selected)
        {
            if (selected.id == astroId) return ref selected;
            return ref astroPoses[astroId];
        }

        internal static void LimitMovement(ref ShipData ship, VectorLF3 start, ref VesselGroups groups)
        {
            CentralStarKinematics source = groups.Source?.Kinematics;
            CentralStarKinematics destination = groups.Destination?.Kinematics;
            if (source == null && destination == null) return;
            VectorLF3 end = ship.uPos;
            int passes = (source?.Count ?? 0) + (destination?.Count ?? 0);
            for (int pass = 0; pass < passes; pass++)
            {
                bool adjusted = source != null && CentralDarkFogObstacles.KeepOutside(source, start, ref ship.uPos);
                adjusted |= destination != null && CentralDarkFogObstacles.KeepOutside(destination, start, ref ship.uPos);
                if (!adjusted) break;
            }
            if (ship.uPos == end) return;
            VectorLF3 step = ship.uPos - start;
            if (step.sqrMagnitude > 1e-16) ship.uVel = step.normalized;
        }
    }
}
