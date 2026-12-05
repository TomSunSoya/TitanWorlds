using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class PlayerFleetNavigationPatches
    {
        private const float OrbitClearance = 400f;

        internal static int Install(Harmony harmony)
        {
            Type craft = typeof(CraftData).MakeByRefType();
            Type position = typeof(VectorLF3).MakeByRefType();
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(FleetComponent), nameof(FleetComponent.DetermineOrbitingAstro),
                typeof(SpaceSector), craft), transpiler: Hook(nameof(RewriteOrbitSelection)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UnitComponent), nameof(UnitComponent.GetAstroAvoidanceTargetPos),
                typeof(SpaceSector), typeof(float), typeof(int), position, craft), prefix: Hook(nameof(CentralAvoidance)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UnitComponent), nameof(UnitComponent.IsPlanetaryOcclusion),
                typeof(SpaceSector), typeof(int), position, craft), prefix: Hook(nameof(CentralOcclusion)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(CombatSpaceSystem), nameof(CombatSpaceSystem.GameTick),
                typeof(long)), transpiler: Hook(nameof(RewriteUnitStep)));
            return 4;
        }

        private static HarmonyMethod Hook(string name) => PatchHelpers.Hook(typeof(PlayerFleetNavigationPatches), name);
        private static MethodInfo Own(string name) => PatchHelpers.DeclaredMethod(typeof(PlayerFleetNavigationPatches), name);

        private static IEnumerable<CodeInstruction> RewriteOrbitSelection(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo nearest = PatchHelpers.DeclaredMethod(typeof(SpaceSector), nameof(SpaceSector.GetNearestPlanet),
                typeof(int), typeof(double).MakeByRefType(), typeof(VectorLF3).MakeByRefType(), typeof(bool));
            FieldInfo craftPosition = PatchHelpers.DeclaredField(typeof(CraftData), nameof(CraftData.pos));
            MethodInfo radius = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius));
            MethodInfo astroId = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.astroId));
            int call = FindUnique(code, __originalMethod, nearest);
            int start = call - 6;
            int end = call + 12;
            if (start < 0 || end >= code.Count || code[start].opcode != OpCodes.Ldarg_0 ||
                !PatchHelpers.LoadsLocal(code[start + 1], 1) || code[start + 3].opcode != OpCodes.Ldarg_1 ||
                !code[start + 4].LoadsField(craftPosition, byAddress: true) || code[start + 5].opcode != OpCodes.Ldc_I4_1 ||
                !PatchHelpers.StoresLocal(code[call + 1], 2) || !PatchHelpers.LoadsLocal(code[call + 2], 3) ||
                !PatchHelpers.LoadsLocal(code[call + 3], 2) || !code[call + 4].Calls(radius) ||
                !PatchHelpers.IsFloat(code[call + 5], OrbitClearance) || code[call + 6].opcode != OpCodes.Add ||
                code[call + 7].opcode != OpCodes.Conv_R8 ||
                (code[call + 8].opcode != OpCodes.Bge_Un_S && code[call + 8].opcode != OpCodes.Bge_Un) ||
                !PatchHelpers.LoadsLocal(code[call + 9], 2) || !code[call + 10].Calls(astroId) ||
                code[call + 11].opcode != OpCodes.Ret)
                throw new InvalidOperationException("Unexpected fleet automatic orbit selection in " + __originalMethod + ": " +
                    string.Join(" | ", code.GetRange(Math.Max(0, start), Math.Min(19, code.Count - Math.Max(0, start)))));

            LocalBuilder selected = generator.DeclareLocal(typeof(int));
            var replacement = new[]
            {
                code[start], code[start + 1], code[start + 3], code[start + 4],
                new CodeInstruction(OpCodes.Call, Own(nameof(SelectPlanetForFleet))),
                new CodeInstruction(OpCodes.Stloc, selected),
                new CodeInstruction(OpCodes.Ldloc, selected),
                new CodeInstruction(OpCodes.Brfalse, code[call + 8].operand),
                new CodeInstruction(OpCodes.Ldloc, selected),
                new CodeInstruction(OpCodes.Ret)
            };
            code.RemoveRange(start, end - start);
            code.InsertRange(start, replacement);
            return code;
        }

        private static int SelectPlanetForFleet(SpaceSector sector, int starAstroId, ref VectorLF3 localPosition)
        {
            sector.TransformFromAstro_ref(starAstroId, out VectorLF3 position, ref localPosition);
            return SelectOrbitPlanet(sector.galaxy.StarById(starAstroId / 100), position);
        }

        internal static int SelectOrbitPlanet(StarData star, VectorLF3 position)
        {
            int bestId = 0;
            double bestClearance = OrbitClearance;
            for (int i = 0; i < star.planetCount; i++)
            {
                PlanetData planet = star.planets[i];
                float radius = planet.realRadius;
                double distanceSquared = (position - planet.uPosition).sqrMagnitude;
                double reach = radius + OrbitClearance;
                if (distanceSquared >= reach * reach) continue;
                double clearance = Math.Sqrt(distanceSquared) - radius;
                int id = planet.astroId;
                if (clearance < bestClearance || (clearance == bestClearance && id < bestId))
                {
                    bestClearance = clearance;
                    bestId = id;
                }
            }
            return bestId;
        }

        private static bool CentralAvoidance(SpaceSector sector, float speed, int targetAstroId,
            ref VectorLF3 targetUPos, ref CraftData craft, ref bool __result)
        {
            StarData host = CentralHost(sector, craft.astroId);
            if (!CentralMultiStarRuntime.TryGetMembers(host, out CentralStarKinematics members)) return true;
            sector.TransformFromAstro_ref(craft.astroId, out VectorLF3 start, ref craft.pos);
            Vector3 zero = default;
            sector.galaxyAstros[targetAstroId].VelocityU(ref zero, out Vector3 targetVelocity);
            VectorLF3 path = targetUPos - start + (VectorLF3)(craft.vel - targetVelocity);
            __result = TrySteer(host, members, sector.galaxyAstros, start, path, speed, targetAstroId, ref targetUPos);
            return false;
        }

        internal static bool TrySteer(StarData host, CentralStarKinematics members, AstroData[] astros,
            VectorLF3 start, VectorLF3 path, float speed, int targetAstroId, ref VectorLF3 target)
        {
            double length = path.magnitude;
            if (length < 1e-34) return false;
            VectorLF3 direction = path / length;
            double lookahead = 5000f + speed;
            double closest = double.MaxValue;
            VectorLF3 detour = default;
            for (int i = 0; i < host.planetCount; i++)
            {
                ref AstroData planet = ref astros[host.astroId + i + 1];
                float radius = planet.uRadius;
                if (radius < 1f) continue;
                bool isTarget = targetAstroId == host.astroId + i + 1;
                CheckSteeringObstacle(planet.uPos - start, direction, length, radius + lookahead,
                    radius + (isTarget ? 20f : 50f), 2 * radius + (isTarget ? 70f : 100f),
                    ref closest, ref detour);
            }

            // Approximate the linear motion over the bounded steering horizon. The
            // actual position update below also checks the exact one-tick relative step.
            for (int i = 0; i < members.Count; i++)
            {
                double radius = Math.Max(members.PhysicsRadii[i], members.OccupiedRadii[i]);
                double ahead = Math.Min(length, radius + lookahead);
                double travelTime = ahead / Math.Max(1, speed);
                VectorLF3 relativePath = direction * ahead - members.Velocities[i] * travelTime;
                double relativeLength = relativePath.magnitude;
                if (relativeLength < 1e-34) continue;
                CheckSteeringObstacle(members.Positions[i] - start, relativePath / relativeLength, relativeLength,
                    radius + lookahead, radius + 150, 2 * radius + 200, ref closest, ref detour);
            }

            if (closest == double.MaxValue) return false;
            target = start + detour.normalized * length;
            return true;
        }

        private static void CheckSteeringObstacle(VectorLF3 offset, VectorLF3 direction, double length, double reach,
            double exclusion, double steering, ref double closest, ref VectorLF3 detour)
        {
            double along = VectorLF3.Dot(offset, direction);
            double squared = offset.sqrMagnitude;
            if (along >= length || along < 0 || squared - along * along >= exclusion * exclusion) return;
            double distance = Math.Sqrt(squared);
            if (distance > reach || distance >= closest) return;
            closest = distance;
            VectorLF3 near = distance > 1e-34 ? offset * ((distance - exclusion) / distance) : -direction * exclusion;
            VectorLF3 lateral = direction * VectorLF3.Dot(near, direction) - near;
            if (lateral.sqrMagnitude < 1e-20)
            {
                VectorLF3 axis = Math.Abs(direction.y) < 0.9 ? new VectorLF3(0, 1, 0) : new VectorLF3(0, 0, 1);
                lateral = axis - direction * VectorLF3.Dot(axis, direction);
            }
            detour = near + lateral.normalized * steering;
        }

        private static bool CentralOcclusion(SpaceSector sector, int starAstroId, ref VectorLF3 targetUPos,
            ref CraftData craft, ref bool __result)
        {
            StarData host = CentralHost(sector, starAstroId);
            if (!CentralMultiStarRuntime.TryGetMembers(host, out CentralStarKinematics members)) return true;
            sector.TransformFromAstro_ref(starAstroId, out VectorLF3 start, ref craft.pos);
            __result = IsOccluded(host, members, sector.galaxyAstros, start, targetUPos);
            return false;
        }

        internal static bool IsOccluded(StarData host, CentralStarKinematics members, AstroData[] astros,
            VectorLF3 start, VectorLF3 target)
        {
            for (int i = 0; i < members.Count; i++)
            {
                VectorLF3 center = members.Positions[i];
                if (CentralDarkFogObstacles.IntersectsStep(start, target, center, center,
                    Math.Max(members.PhysicsRadii[i], members.OccupiedRadii[i]))) return true;
            }

            VectorLF3 direction = target - start;
            double length = direction.magnitude;
            if (length == 0) return false;
            direction /= length;
            for (int i = 0; i < host.planetCount; i++)
            {
                ref AstroData planet = ref astros[host.astroId + i + 1];
                float radius = planet.uRadius;
                if (radius < 1f) break;
                VectorLF3 offset = planet.uPos - start;
                double along = VectorLF3.Dot(offset, direction);
                if (along >= 0 && along < length && offset.sqrMagnitude - along * along < radius * radius) return true;
            }
            return false;
        }

        private readonly struct UnitStep
        {
            internal readonly CentralStarKinematics Members;
            internal readonly int AstroId;
            internal readonly VectorLF3 Start, LocalStart;

            internal UnitStep(CentralStarKinematics members, int astroId, VectorLF3 start, VectorLF3 localStart)
            {
                Members = members;
                AstroId = astroId;
                Start = start;
                LocalStart = localStart;
            }
        }

        private static UnitStep BeginUnitStep(SpaceSector sector, ref CraftData craft)
        {
            StarData host = CentralHost(sector, craft.astroId);
            if (!CentralMultiStarRuntime.TryGetMembers(host, out CentralStarKinematics members)) return default;
            sector.TransformFromAstro_ref(craft.astroId, out VectorLF3 start, ref craft.pos);
            return new UnitStep(members, craft.astroId, start, craft.pos);
        }

        private static void LimitUnitStep(SpaceSector sector, ref CraftData craft, UnitStep step)
        {
            if (step.Members == null || craft.astroId != step.AstroId || craft.owner <= 0) return;
            ref AstroData frame = ref sector.galaxyAstros[step.AstroId];
            VectorLF3 end = default;
            Maths.QRotateLF_ref(ref frame.uRotNext, ref craft.pos, ref end);
            end += frame.uPosNext;
            if (!CentralDarkFogObstacles.KeepOutside(step.Members, step.Start, ref end)) return;
            end -= frame.uPosNext;
            Maths.QInvRotateLF_refout(ref frame.uRotNext, ref end, out craft.pos);
            craft.vel = (Vector3)((craft.pos - step.LocalStart) * CentralStarKinematics.TicksPerSecond);
        }

        private static StarData CentralHost(SpaceSector sector, int astroId) =>
            SpaceSector.IsGalaxyAstro(astroId) && astroId % 100 == 0 ? sector.galaxy.StarById(astroId / 100) : null;

        private static IEnumerable<CodeInstruction> RewriteUnitStep(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo fire = PatchHelpers.DeclaredMethod(typeof(UnitComponent), nameof(UnitComponent.UpdateFireCondition));
            MethodInfo switchFrame = PatchHelpers.DeclaredMethod(typeof(UnitComponent), nameof(UnitComponent.DetermineCraftAstroId));
            FieldInfo sector = PatchHelpers.DeclaredField(typeof(CombatSpaceSystem), "spaceSector");
            int begin = FindUnique(code, __originalMethod, fire) + 1;
            int finish = FindUnique(code, __originalMethod, switchFrame) - 4;
            const int craftSlot = 25;
            var locals = __originalMethod.GetMethodBody().LocalVariables;
            if (finish <= begin || locals[craftSlot].LocalType != typeof(CraftData).MakeByRefType() ||
                !PatchHelpers.LoadsLocal(code[begin - 5], craftSlot) || code[finish + 1].opcode != OpCodes.Ldarg_0 ||
                !code[finish + 2].LoadsField(sector) || !PatchHelpers.LoadsLocal(code[finish + 3], craftSlot))
                throw new InvalidOperationException("Unexpected player unit tick positions in " + __originalMethod);

            LocalBuilder step = generator.DeclareLocal(typeof(UnitStep));
            Insert(code, finish, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, sector),
                new CodeInstruction(OpCodes.Ldloc_S, (byte)craftSlot), new CodeInstruction(OpCodes.Ldloc, step),
                new CodeInstruction(OpCodes.Call, Own(nameof(LimitUnitStep)))
            });
            Insert(code, begin, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, sector),
                new CodeInstruction(OpCodes.Ldloc_S, (byte)craftSlot),
                new CodeInstruction(OpCodes.Call, Own(nameof(BeginUnitStep))), new CodeInstruction(OpCodes.Stloc, step)
            });
            return code;
        }

        private static int FindUnique(List<CodeInstruction> code, MethodBase target, MethodInfo call)
        {
            int index = code.FindIndex(instruction => instruction.Calls(call));
            if (index < 0 || index != code.FindLastIndex(instruction => instruction.Calls(call)))
                throw new InvalidOperationException("Expected one " + call.Name + " call in " + target);
            return index;
        }

        private static void Insert(List<CodeInstruction> code, int index, CodeInstruction[] insertion)
        {
            CodeInstruction original = code[index];
            code[index] = new CodeInstruction(original.opcode, original.operand);
            original.opcode = insertion[0].opcode;
            original.operand = insertion[0].operand;
            insertion[0] = original;
            code.InsertRange(index, insertion);
        }
    }
}
