using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class CourierNavigationPatches
    {
        internal static int Install(Harmony harmony)
        {
            PatchHelpers.Transpiler(harmony, typeof(DispenserComponent), nameof(DispenserComponent.InternalTick),
                typeof(CourierNavigationPatches), nameof(AdjustFlight));
            PatchHelpers.Transpiler(harmony, typeof(DispenserComponent), nameof(DispenserComponent.OnRematchPairs),
                typeof(CourierNavigationPatches), nameof(AdjustRematch));
            return 2;
        }

        // The native player-tracking branch first saves the previous endpoint in begin,
        // then advances along a chord and normalizes. At the antipode this has no tangent.
        private static IEnumerable<CodeInstruction> AdjustFlight(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo normalized = PatchHelpers.DeclaredGetter(typeof(Vector3), nameof(Vector3.normalized));
            int projection = code.FindIndex(i => i.Calls(normalized));
            if (projection < 0 || projection != code.FindLastIndex(i => i.Calls(normalized)) ||
                projection + 9 >= code.Count || code[projection + 3].opcode != OpCodes.Add ||
                !code[projection + 4].Calls(PatchHelpers.DeclaredMethod(typeof(Vector3), "op_Multiply", typeof(Vector3), typeof(float))) ||
                code[projection + 5].opcode != OpCodes.Stobj || !Equals(code[projection + 5].operand, typeof(Vector3)) ||
                !code[projection + 8].LoadsField(PatchHelpers.DeclaredField(typeof(DispenserComponent), nameof(DispenserComponent.workCourierDatas))) ||
                !PatchHelpers.LoadsLocal(code[projection + 9]))
                throw new InvalidOperationException("Unrecognized player courier endpoint projection.");
            var index = code[projection + 9];
            code.InsertRange(projection + 5, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, code[projection + 8].operand),
                new CodeInstruction(index.opcode, index.operand),
                new CodeInstruction(OpCodes.Ldelema, typeof(CourierData)),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(CourierData), nameof(CourierData.begin))),
                new CodeInstruction(OpCodes.Ldarg_S, (byte)4), // playerPos
                new CodeInstruction(OpCodes.Ldarg_S, (byte)7), // courierSpeed
                new CodeInstruction(OpCodes.Ldarg_1), // owning factory
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(CourierNavigationPatches), nameof(PlayerStep)))
            });
            return code;
        }

        internal static Vector3 PlayerStep(Vector3 native, Vector3 previous, Vector3 target, float speed, PlanetFactory factory)
        {
            if (Vector3.Dot(previous, target) >= 0 || DispenserPowerPatches.Multiplier(factory.planet) <= 1) return native;
            VectorLF3 start = previous, finish = target;
            double startRadius = start.magnitude, targetRadius = finish.magnitude;
            VectorLF3 radial = start / startRadius, goal = finish / targetRadius;
            double cosine = Math.Max(-1, Math.Min(1, VectorLF3.Dot(radial, goal)));
            VectorLF3 tangent = goal - radial * cosine;
            double sine = tangent.magnitude;
            double angle = Math.Atan2(sine, cosine);
            // The angular part of the chord uses the geometric mean of the start
            // and next radii. On descent it can exceed the mean of the two endpoints.
            double arc = angle * Math.Max(startRadius, (startRadius + targetRadius) * 0.5);
            double rise = targetRadius - startRadius;
            double step = speed / 60.0;
            if (step <= 0) return previous;
            double fraction = Math.Min(1, step / Math.Sqrt(arc * arc + rise * rise));
            if (fraction >= 1) return target;
            if (sine < 1e-8)
            {
                // At exact opposition either direction is valid. Use a repeatable, nonparallel axis.
                VectorLF3 axis = Math.Abs(radial.y) < 0.9 ? new VectorLF3(0, 1, 0) : new VectorLF3(1, 0, 0);
                tangent = axis - radial * VectorLF3.Dot(axis, radial);
                sine = tangent.magnitude;
            }
            double turn = angle * fraction;
            Vector3 next = (Vector3)((radial * Math.Cos(turn) + tangent * (Math.Sin(turn) / sine)) * (startRadius + rise * fraction));
            VectorLF3 displacement = (VectorLF3)next - start;
            if (displacement.sqrMagnitude <= step * step) return next;

            // Rounding the endpoint to stored float coordinates can put it just
            // outside the sphere. Leave room for that rounding when trimming the chord.
            const double floatUnitRoundoff = 1.0 / 16777216;
            double safeStep = Math.Max(0, step - (startRadius + step) * floatUnitRoundoff);
            return (Vector3)(start + displacement * (safeStep / displacement.magnitude));
        }

        private static IEnumerable<CodeInstruction> AdjustRematch(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int tag = code.FindIndex(i => PatchHelpers.IsInt(i, -100));
            if (tag < 7 || tag != code.FindLastIndex(i => PatchHelpers.IsInt(i, -100)) ||
                code[tag - 1].opcode != OpCodes.Ldarg_3 ||
                (code[tag + 1].opcode != OpCodes.Bge && code[tag + 1].opcode != OpCodes.Bge_S) ||
                !code[tag - 3].LoadsField(PatchHelpers.DeclaredField(typeof(DeliveryLogisticOrder), nameof(DeliveryLogisticOrder.otherId))) ||
                !PatchHelpers.LoadsLocal(code[tag - 5]))
                throw new InvalidOperationException("Unrecognized player courier rematch branch.");
            var index = code[tag - 5];
            code.InsertRange(tag - 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldarg_3), new CodeInstruction(index.opcode, index.operand),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(CourierNavigationPatches), nameof(RetainOrder))),
                new CodeInstruction(OpCodes.Brtrue, code[tag + 1].operand)
            });
            return code;
        }

        internal static bool RetainOrder(DispenserComponent dispenser, PlanetFactory factory, int keyId, int index)
        {
            // -10000 is exclusively the player availability transition. On cold load the
            // package grid and dispenser orders are already imported, and the native caller
            // has just rebuilt valid pairs. Skipping this order preserves its reservation once.
            if (keyId != -10000 || !factory.transport.playerDeliveryEnabled || DispenserPowerPatches.Multiplier(factory.planet) <= 1)
                return false;
            ref CourierData courier = ref dispenser.workCourierDatas[index];
            ref DeliveryLogisticOrder order = ref dispenser.orders[index];
            if (courier.direction <= 0 || order.otherId >= 0 || order.otherId != courier.endId ||
                order.itemId <= 0 || order.itemId != courier.itemId) return false;
            int slot = -(order.otherId + 1);
            if ((uint)slot >= (uint)dispenser.deliveryPackage.grids.Length ||
                dispenser.deliveryPackage.grids[slot].itemId != order.itemId) return false;
            bool supply = courier.itemCount > 0;
            if (supply ? order.otherOrdered != courier.itemCount || order.thisOrdered != 0
                : order.thisOrdered <= 0 || order.otherOrdered != -order.thisOrdered) return false;
            for (int i = 0; i < dispenser.playerPairCount; i++)
            {
                ref SupplyDemandPair pair = ref dispenser.pairs[i];
                if (supply ? pair.supplyId == dispenser.id && pair.demandId == order.otherId
                    : pair.demandId == dispenser.id && pair.supplyId == order.otherId) return true;
            }
            return false;
        }
    }
}
