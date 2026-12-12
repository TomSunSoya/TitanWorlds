using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class RemoteVesselPatches
    {
        private const int HomeAstro = 11;
        private const int Ship = 25;
        private const int OtherAstro = 28;
        private const int DockTarget = 37;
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
        private const int SteeringRadius = 95;
        private const int SteeringDistance = 100;
        private const int SteeringClearance = 102;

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
            TitanWorldsPlugin.SafeLogInfo("TW_REMOTE_VESSEL_PATCHES departure=1 endpointScans=2 steeringSelection=1 planetarySteering=1 sweptStep=1 etaMethods=2");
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
            ExpectLocal(locals, DockTarget, typeof(VectorLF3));
            ExpectLocal(locals, SteeringSpeed, typeof(float));
            ExpectLocal(locals, SteeringRadius, typeof(float));
            ExpectLocal(locals, SteeringDistance, typeof(double));
            ExpectLocal(locals, SteeringClearance, typeof(double));

            var code = new List<CodeInstruction>(instructions);
            FieldInfo radius = PatchHelpers.DeclaredField(typeof(AstroData), nameof(AstroData.uRadius));
            int departure = Find(code, 1, "departure radius squared", i =>
                PatchHelpers.LoadsLocal(code[i - 1], DepartureDistanceSquared) && PatchHelpers.LoadsLocal(code[i], HomeAstro) &&
                code[i + 1].LoadsField(radius) && PatchHelpers.LoadsLocal(code[i + 2], HomeAstro) && code[i + 3].LoadsField(radius) &&
                code[i + 4].opcode == OpCodes.Mul && code[i + 5].opcode == OpCodes.Conv_R8 &&
                PatchHelpers.IsDouble(code[i + 6], 2.25) && PatchHelpers.StoresLocal(code[i + 11], NearDeparture), tail: 12);
            int sourceScan = ScanStart(code, SourceHost, SourceIndex);
            int dockWrites = 0;
            for (int i = 1; i < departure; i++)
                if (code[i].operand is MethodInfo transform && transform.DeclaringType == typeof(StationComponent) &&
                    transform.Name == "lpos2upos_out" && code[i - 1].opcode == OpCodes.Ldloca_S &&
                    PatchHelpers.LocalIndex(code[i - 1]) == DockTarget) dockWrites++;
            if (dockWrites != 2) throw new InvalidOperationException("Expected two direction-dependent vessel dock targets.");
            int destinationScan = ScanStart(code, DestinationHost, DestinationIndex);
            int selectedRead = Find(code, destinationScan, "selected obstacle read", i =>
                PatchHelpers.LoadsLocal(code[i - 1], ObstacleId) && code[i].opcode == OpCodes.Ldelema &&
                Equals(code[i].operand, typeof(AstroData)) && PatchHelpers.StoresLocal(code[i + 1], SteeringObstacle), tail: 2);
            int clearance = Find(code, selectedRead, "steering clearance", i =>
                PatchHelpers.LoadsLocal(code[i], SteeringDistance) && PatchHelpers.LoadsLocal(code[i + 1], SteeringRadius) &&
                code[i + 2].opcode == OpCodes.Conv_R8 && PatchHelpers.IsDouble(code[i + 3], 0.82) &&
                code[i + 4].opcode == OpCodes.Mul && code[i + 5].opcode == OpCodes.Sub &&
                PatchHelpers.StoresLocal(code[i + 6], SteeringClearance) && PatchHelpers.LoadsLocal(code[i + 7], SteeringClearance) &&
                PatchHelpers.IsDouble(code[i + 8], 1.0), tail: 9);
            int distance = Find(code, selectedRead, "selected obstacle distance", i =>
                PatchHelpers.LoadsLocal(code[i - 1], ObstacleDistanceSquared) &&
                code[i].Calls(typeof(Math).GetMethod(nameof(Math.Sqrt), new[] { typeof(double) })) &&
                PatchHelpers.StoresLocal(code[i + 1], SteeringDistance), tail: 2);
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
                Load(ReferenceFrameMotion), Load(DockTarget), Load(StepDistance), new CodeInstruction(OpCodes.Ldarg_S, (byte)7),
                new CodeInstruction(OpCodes.Ldloca, groups), Call(nameof(GuideDockApproach)),
                Load(Ship), new CodeInstruction(OpCodes.Ldloc, start),
                Load(ReferenceFrameMotion), new CodeInstruction(OpCodes.Ldarg_S, (byte)7),
                new CodeInstruction(OpCodes.Ldloca, groups), Call(nameof(LimitMovement)));
            Insert(code, movement, Load(Ship), new CodeInstruction(OpCodes.Ldfld, position), new CodeInstruction(OpCodes.Stloc, start));
            // Retain the native comparison and clamp to one after this expression.
            Replace(code, clearance + 2, 4, Load(ObstacleId), new CodeInstruction(OpCodes.Ldloca, groups),
                Call(nameof(SteeringGap)));
            Replace(code, distance, 1, Load(SteeringRadius), Load(ObstacleId), new CodeInstruction(OpCodes.Ldloca, groups),
                Call(nameof(SteeringDistanceFromCenter)));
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
            internal bool PlanetaryClearance;
        }

        private static VesselGroups ResolveGroups(PlanetFactory factory, ref ShipData ship)
        {
            CentralMultiStarSystem[] systems = CentralMultiStarRuntime.SimulationSystems(factory.planet.galaxy);
            int sourceIndex = ship.planetA / 100 - 1;
            int destinationIndex = ship.planetB / 100 - 1;
            return new VesselGroups
            {
                Source = systems != null && (uint)sourceIndex < (uint)systems.Length ? systems[sourceIndex] : null,
                Destination = systems != null && sourceIndex != destinationIndex && (uint)destinationIndex < (uint)systems.Length
                    ? systems[destinationIndex] : null,
                PlanetaryClearance = P2Profile.IsBirthSizeGenerator(P2Runtime.CurrentContract?.GeneratorVersion)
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

        // A restored ship can start at the center. Native divides the offset by this distance
        // before the sweep gets a chance to recover it from inside the planet.
        internal static double SteeringDistanceFromCenter(double squared, float radius, int astroId, ref VesselGroups groups) =>
            squared == 0 && groups.PlanetaryClearance && radius > 200f && astroId % 100 != 0 ? 1.0 : Math.Sqrt(squared);

        internal static double SteeringGap(double distance, float radius, int astroId, ref VesselGroups groups) =>
            groups.PlanetaryClearance && radius > 200f && astroId % 100 != 0
                ? (distance / radius - 0.82) * 200.0
                : distance - radius * 0.82;

        // Strong obstacle steering is useful in transit, but can repel a ship from its own dock,
        // even along an unobstructed approach. Follow a tangent around the destination limb until
        // the native 25 m dock target is visible. Both constructions use the current planet frame.
        internal static void GuideDockApproach(ref ShipData ship, VectorLF3 start, VectorLF3 frameMotion,
            VectorLF3 dock, double stepLength, AstroData[] poses, ref VesselGroups groups)
        {
            if (!groups.PlanetaryClearance || ship.stage != 0) return;
            int id = ship.direction > 0 ? ship.planetB : ship.planetA;
            if ((uint)id >= (uint)poses.Length) return;
            ref AstroData target = ref poses[id];
            double radius = target.uRadius;
            VectorLF3 fromCenter = start - target.uPos;
            if (radius <= 200 || fromCenter.sqrMagnitude >= 1.8 * 1.8 * radius * radius) return;

            // A gas giant's approach zone can contain its moon's launch pad. Keep the
            // native departure frame there, then hand off across the middle 60% of the gap.
            // Using a multiple of the giant's radius could also mask its moon's dock.
            double departureWeight = 1;
            int sourceId = ship.direction > 0 ? ship.planetA : ship.planetB;
            if ((uint)sourceId < (uint)poses.Length && poses[sourceId].uRadius > 0)
            {
                ref AstroData source = ref poses[sourceId];
                double altitude = (start - source.uPos).magnitude - source.uRadius;
                const double margin = SizeOrbitPlanner.SurfaceGap * 0.2;
                if (altitude <= margin) return;
                double fraction = Math.Min(1, (altitude - margin) / (SizeOrbitPlanner.SurfaceGap - 2 * margin));
                departureWeight = fraction * fraction * (3 - 2 * fraction);
            }

            VectorLF3 toDock = dock - start;
            double distance = toDock.magnitude;
            if (distance < 1e-8 || stepLength <= 0) return;
            double radial = fromCenter.magnitude;
            VectorLF3 heading = toDock / distance;
            double length = Math.Min(distance, stepLength);
            double shell = radius + 5.5;
            if (radial > 1e-8 && CentralDarkFogObstacles.IntersectsStep(start, dock, target.uPos, target.uPos, shell))
            {
                VectorLF3 normal = fromCenter / radial;
                VectorLF3 lateral = toDock - normal * VectorLF3.Dot(toDock, normal);
                if (lateral.sqrMagnitude < 1e-12)
                {
                    // At the antipode either limb is valid. Keep the existing lateral heading
                    // when available; a radial arrival starts on a deterministic meridian.
                    lateral = (VectorLF3)ship.uVel - normal * VectorLF3.Dot(ship.uVel, normal);
                    if (lateral.sqrMagnitude < 1e-12)
                    {
                        VectorLF3 axis = Math.Abs(normal.y) < 0.9 ? VectorLF3.unit_y : VectorLF3.unit_z;
                        lateral = axis - normal * VectorLF3.Dot(axis, normal);
                    }
                }
                double lateralFraction = Math.Min(1.0, shell / radial);
                heading = lateral.normalized * lateralFraction - normal * Math.Sqrt(1.0 - lateralFraction * lateralFraction);
                length = Math.Min(length, radius * 0.25);
            }

            // Blend into the approach over 0.3 radii. Use next tick's rotating/translating
            // destination frame so a moving collector cannot slide out from beneath the ship.
            double blend = Math.Min(1.0, (1.8 - radial / radius) / 0.3);
            blend = blend * blend * (3 - 2 * blend) * departureWeight;
            Quaternion rotation = target.uRotNext * new Quaternion(-target.uRot.x, -target.uRot.y, -target.uRot.z, target.uRot.w);
            VectorLF3 travel = Maths.QRotateLF(rotation, heading * length);
            VectorLF3 guided = target.uPosNext + Maths.QRotateLF(rotation, fromCenter) + travel;
            VectorLF3 relativeStep = (ship.uPos - start - frameMotion) * (1 - blend) + travel * blend;
            ship.uPos += (guided - ship.uPos) * blend;
            FaceAlong(ref ship, relativeStep);
            ship.uAngularVel *= (float)(1 - blend);
        }

        internal static void LimitMovement(ref ShipData ship, VectorLF3 start, VectorLF3 frameMotion,
            AstroData[] astroPoses, ref VesselGroups groups)
        {
            CentralStarKinematics source = groups.Source?.Kinematics;
            CentralStarKinematics destination = groups.Destination?.Kinematics;
            if (!groups.PlanetaryClearance && source == null && destination == null) return;
            VectorLF3 end = ship.uPos;
            int passes = (source?.Count ?? 0) + (destination?.Count ?? 0);
            int from = ship.planetA / 100 * 100, to = ship.planetB / 100 * 100;
            if (groups.PlanetaryClearance) passes += from == to ? PlanetaryLayout.MaximumBodies : 2 * PlanetaryLayout.MaximumBodies;
            bool hitPlanet = false;
            for (int pass = 0; pass < passes; pass++)
            {
                var previous = ship.uPos;
                bool adjusted = source != null && CentralDarkFogObstacles.KeepOutside(source, start, ref ship.uPos);
                adjusted |= destination != null && CentralDarkFogObstacles.KeepOutside(destination, start, ref ship.uPos);
                if (groups.PlanetaryClearance)
                {
                    bool planet = LimitPlanets(from, astroPoses, start, ref ship);
                    planet |= from != to && LimitPlanets(to, astroPoses, start, ref ship);
                    hitPlanet |= planet;
                    adjusted |= planet;
                }
                if (!adjusted || previous == ship.uPos) break;
            }
            if (ship.uPos == end) return;
            VectorLF3 step = ship.uPos - start;
            if (hitPlanet) step -= frameMotion; // The native integrator adds this drift independently of heading.
            if (step.sqrMagnitude <= 1e-16) return;
            if (hitPlanet) FaceAlong(ref ship, step);
            else ship.uVel = step.normalized;
        }

        private static void FaceAlong(ref ShipData ship, VectorLF3 step)
        {
            if (step.sqrMagnitude <= 1e-16) return;
            ship.uVel = step.normalized;
            // Next tick derives velocity from uRot. Face along the deflected step while retaining roll.
            Vector3 up = ship.uRot.Up();
            up -= ship.uVel * Vector3.Dot(up, ship.uVel);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.Cross(ship.uVel, ship.uRot.Right());
            Maths.LookRotation(ship.uVel, up.normalized, out ship.uRot);
        }

        private static bool LimitPlanets(int host, AstroData[] poses, VectorLF3 start, ref ShipData ship)
        {
            if (host <= 0 || host >= poses.Length) return false;
            int slots = Math.Min(PlanetaryLayout.MaximumBodies, poses.Length - host - 1);
            bool adjusted = false;
            for (int slot = 1; slot <= slots; slot++)
            {
                int id = host + slot;
                ref AstroData astro = ref poses[id];
                if (astro.uRadius <= 200f) continue;
                double radius = id == ship.planetA || id == ship.planetB
                    ? astro.uRadius + 5.0 : Math.Max(astro.uRadius * 1.02, astro.uRadius + 25.0);
                adjusted |= CentralDarkFogObstacles.LimitStep(start, ref ship.uPos, astro.uPos, astro.uPosNext, radius);
            }
            return adjusted;
        }
    }
}
