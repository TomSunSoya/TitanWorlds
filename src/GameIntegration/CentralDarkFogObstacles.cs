using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Keep native Dark Fog navigation and ownership while replacing its stellar obstacle with actual members.</summary>
    internal static class CentralDarkFogObstacles
    {
        private const double TickDuration = 1.0 / CentralStarKinematics.TicksPerSecond;
        private const double SurfaceSkin = 0.5;

        private enum SailKind { Relay, Carrier, Tinder, Unit }

        private readonly struct SailLocals
        {
            internal readonly SailKind Kind;
            internal readonly Type ForwardType;
            internal readonly int HostId, Position, Forward, Margin, Candidate, Nearest, Obstacle;

            internal SailLocals(SailKind kind, Type forwardType, int hostId, int position, int forward, int margin,
                int candidate, int nearest, int obstacle)
            {
                Kind = kind; ForwardType = forwardType;
                HostId = hostId; Position = position; Forward = forward; Margin = margin;
                Candidate = candidate; Nearest = nearest; Obstacle = obstacle;
            }
        }

        private struct SteeringStar
        {
            internal bool IsCentral;
            internal AstroData Record;
        }

        internal static int Install(Harmony harmony)
        {
            var hook = PatchHelpers.Hook(typeof(CentralDarkFogObstacles), nameof(Transform));
            Type array = typeof(AstroData[]);
            Type enemy = typeof(EnemyData).MakeByRefType();
            Type anim = typeof(AnimData).MakeByRefType();
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(DFRelayComponent), nameof(DFRelayComponent.RelaySailLogic),
                typeof(SpaceSector), array, array, enemy, anim, typeof(bool)), transpiler: hook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(DFRelayComponent), nameof(DFRelayComponent.CarrierSailLogic),
                typeof(long), array, array), transpiler: hook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(DFTinderComponent), nameof(DFTinderComponent.TinderSailLogic),
                typeof(SpaceSector), array, array, enemy, anim), transpiler: hook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(DFRelayComponent), nameof(DFRelayComponent.SetCarrierRealized),
                typeof(bool), typeof(SpaceSector), typeof(int), array), transpiler: hook);
            foreach (string method in new[] { nameof(EnemyUnitComponent.SeekToHive_Space), nameof(EnemyUnitComponent.SeekToTargetPoint_Space) })
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(EnemyUnitComponent), method,
                    typeof(SpaceSector), typeof(EnemyDFHiveSystem), enemy, typeof(PrefabDesc)), transpiler: hook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(EnemyUnitComponent), "CheckVisible", typeof(StarData), typeof(SpaceSector),
                typeof(VectorLF3).MakeByRefType(), typeof(VectorLF3).MakeByRefType(), typeof(int)),
                prefix: PatchHelpers.Hook(typeof(CentralDarkFogObstacles), nameof(CheckMemberVisibility)), transpiler: hook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(EnemyUnitComponent), nameof(EnemyUnitComponent.RunBehavior_Engage_SLancer),
                typeof(SpaceSector), typeof(EnemyDFHiveSystem), enemy), transpiler: hook);
            return 8;
        }

        // The two relay paths and the tinder path have the same native obstacle loop.
        // Local numbers belong to the verified DSP assembly and their types and use sites
        // are asserted before replacing only the three reads in that loop.
        internal static IEnumerable<CodeInstruction> Transform(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            switch (__originalMethod.Name)
            {
                case nameof(DFRelayComponent.RelaySailLogic):
                    PatchSail(code, __originalMethod, generator, new SailLocals(SailKind.Relay, typeof(VectorLF3), 2, 11, 15, 27, 41, 23, 47));
                    break;
                case nameof(DFRelayComponent.CarrierSailLogic):
                    PatchSail(code, __originalMethod, generator, new SailLocals(SailKind.Carrier, typeof(Vector3), 37, 26, 33, 53, 54, 49, 60));
                    break;
                case nameof(DFTinderComponent.TinderSailLogic):
                    PatchSail(code, __originalMethod, generator, new SailLocals(SailKind.Tinder, typeof(Vector3), -1, 10, 9, 35, 36, 31, 42));
                    break;
                case nameof(DFRelayComponent.SetCarrierRealized):
                    PatchRealization(code, __originalMethod);
                    break;
                case nameof(EnemyUnitComponent.SeekToHive_Space):
                    PatchSail(code, __originalMethod, generator, new SailLocals(SailKind.Unit, typeof(Vector3), 14, 6, 11, 29, 30, 25, 36));
                    break;
                case nameof(EnemyUnitComponent.SeekToTargetPoint_Space):
                    PatchSail(code, __originalMethod, generator, new SailLocals(SailKind.Unit, typeof(VectorLF3), 15, 6, 12, 35, 36, 31, 42));
                    break;
                case "CheckVisible":
                    PatchVisibility(code, __originalMethod);
                    break;
                case nameof(EnemyUnitComponent.RunBehavior_Engage_SLancer):
                    PatchEngagement(code, __originalMethod);
                    break;
                default:
                    throw new InvalidOperationException("Unexpected Dark Fog obstacle method " + __originalMethod.Name);
            }
            return code;
        }

        private static void PatchSail(List<CodeInstruction> code, MethodBase target, ILGenerator generator, SailLocals slots)
        {
            ExpectLocal(target, slots.Position, typeof(VectorLF3));
            ExpectLocal(target, slots.Forward, slots.ForwardType);
            ExpectLocal(target, slots.Margin, typeof(float));
            ExpectLocal(target, slots.Candidate, typeof(int));
            ExpectLocal(target, slots.Nearest, typeof(int));
            ExpectLocal(target, slots.Obstacle, typeof(AstroData).MakeByRefType());
            if (slots.Kind == SailKind.Tinder) ExpectLocal(target, 19, typeof(StarData));
            else if (slots.Kind == SailKind.Unit) ExpectLocal(target, 5, typeof(StarData));
            else ExpectLocal(target, slots.HostId, typeof(int));

            int lookaheadOffset = slots.Kind == SailKind.Carrier || slots.Kind == SailKind.Unit ? 4 : 3;
            int scanStart = Find(code, target, "5000-unit lookahead", i =>
                PatchHelpers.StoresLocal(code[i], slots.Margin) &&
                PatchHelpers.IsFloat(code[i - lookaheadOffset], 5000f));
            FieldInfo astroRadius = PatchHelpers.DeclaredField(typeof(AstroData), nameof(AstroData.uRadius));
            FieldInfo astroPos = PatchHelpers.DeclaredField(typeof(AstroData), nameof(AstroData.uPos));
            int radius = Find(code, target, "scanned obstacle radius", i =>
                AstroAddress(code, i, slots.Candidate) && code[i + 1].LoadsField(astroRadius));
            int position = Find(code, target, "scanned obstacle position", i =>
                AstroAddress(code, i, slots.Candidate) && code[i + 1].LoadsField(astroPos));
            int steering = Find(code, target, "selected steering obstacle", i =>
                AstroAddress(code, i, slots.Nearest) && PatchHelpers.StoresLocal(code[i + 1], slots.Obstacle));
            int movement = FindMovement(code, target, slots.Kind);
            if (!(scanStart < radius && radius < position && position < steering && steering < movement))
                throw Missing(target, "native scan and movement order");

            var correctedStep = new List<CodeInstruction>();
            AddHost(correctedStep, slots.Kind);
            switch (slots.Kind)
            {
                case SailKind.Carrier:
                    ExpectLocal(target, 7, typeof(DFCarrierData).MakeByRefType());
                    correctedStep.Add(LoadLocal(7));
                    correctedStep.Add(new CodeInstruction(OpCodes.Ldflda, PatchHelpers.DeclaredField(typeof(DFCarrierData), nameof(DFCarrierData.upos))));
                    correctedStep.Add(LoadLocal(slots.Position));
                    correctedStep.Add(new CodeInstruction(OpCodes.Call, Own(nameof(KeepCarrierOutside))));
                    break;
                case SailKind.Unit:
                    ExpectLocal(target, 2, typeof(Vector3).MakeByRefType());
                    correctedStep.Add(LoadLocal(2));
                    correctedStep.Add(LoadAddress(slots.Position));
                    correctedStep.Add(new CodeInstruction(OpCodes.Call, Own(nameof(KeepAssaultOutside))));
                    break;
                case SailKind.Tinder:
                case SailKind.Relay:
                    correctedStep.Add(new CodeInstruction(OpCodes.Ldarg_S, (byte)4));
                    correctedStep.Add(LoadAddress(slots.Position));
                    correctedStep.Add(new CodeInstruction(OpCodes.Call, Own(slots.Kind == SailKind.Tinder ? nameof(KeepTinderOutside) : nameof(KeepRelayOutside))));
                    break;
            }
            InsertBefore(code, movement, correctedStep);

            LocalBuilder star = generator.DeclareLocal(typeof(SteeringStar));
            ReplaceAstroRead(code, steering, slots.HostId, star);
            ReplaceAstroRead(code, position, slots.HostId, star);
            ReplaceAstroRead(code, radius, slots.HostId, star);

            var prepare = new List<CodeInstruction>();
            AddHost(prepare, slots.Kind);
            prepare.Add(LoadLocal(slots.Position));
            prepare.Add(LoadLocal(slots.Forward));
            if (slots.ForwardType == typeof(Vector3))
                prepare.Add(new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(VectorLF3), "op_Implicit", typeof(Vector3))));
            prepare.Add(LoadLocal(slots.Margin));
            prepare.Add(new CodeInstruction(OpCodes.Call, Own(nameof(PrepareSteeringStar))));
            prepare.Add(new CodeInstruction(OpCodes.Stloc, star));
            InsertBefore(code, scanStart + 1, prepare);
        }

        private static int FindMovement(List<CodeInstruction> code, MethodBase target, SailKind kind)
        {
            if (kind == SailKind.Unit)
            {
                FieldInfo zField = PatchHelpers.DeclaredField(typeof(VectorLF3), nameof(VectorLF3.z));
                return Find(code, target, "assault universe-to-host position write", i =>
                    code[i - 1].StoresField(zField) && code[i - 2].opcode == OpCodes.Add &&
                    code[i - 3].opcode == OpCodes.Mul && Equals(code[i - 4].operand, TickDuration) &&
                    PatchHelpers.LoadsLocal(code[i], 0) && PatchHelpers.LoadsLocal(code[i + 1], 6));
            }
            if (kind == SailKind.Relay)
            {
                int native = Find(code, target, "relay universe-to-host transform", i =>
                    code[i].operand is MethodInfo method &&
                    method.DeclaringType == typeof(SpaceSector) && method.Name == nameof(SpaceSector.InverseTransformToAstro_ref) &&
                    code[i - 8].opcode == OpCodes.Ldarg_1 && PatchHelpers.LoadsLocal(code[i - 7], 2));
                return native - 8;
            }
            FieldInfo z = PatchHelpers.DeclaredField(typeof(VectorLF3), nameof(VectorLF3.z));
            return Find(code, target, "complete universe position write", i =>
                code[i - 1].StoresField(z) && (kind == SailKind.Carrier
                    ? code[i - 3].LoadsField(z) && PatchHelpers.LoadsLocal(code[i - 4], 34) &&
                        PatchHelpers.LoadsLocal(code[i], 29) && Equals(code[i + 1].operand, 6d)
                    : PatchHelpers.LoadsLocal(code[i], 15) && PatchHelpers.IsBranch(code[i + 1], false) &&
                        code[i + 2].opcode == OpCodes.Ldarg_0 && PatchHelpers.IsFloat(code[i + 3], 1f)));
        }

        private static void PatchVisibility(List<CodeInstruction> code, MethodBase target)
        {
            MethodInfo getter = PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.astroId));
            int slot = Find(code, target, "visibility astro loop start", i =>
                code[i - 2].Calls(getter) && PatchHelpers.StoresLocal(code[i - 1], 2) &&
                PatchHelpers.LoadsLocal(code[i], 2) && PatchHelpers.StoresLocal(code[i + 1], 3));
            InsertBefore(code, slot + 1, new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, Own(nameof(FirstPlanetWhenGrouped)))
            });
        }

        private static void PatchEngagement(List<CodeInstruction> code, MethodBase target)
        {
            ExpectLocal(target, 8, typeof(VectorLF3).MakeByRefType());
            ExpectLocal(target, 41, typeof(StarData));
            for (int slot = 28; slot <= 30; slot++) ExpectLocal(target, slot, typeof(float));
            FieldInfo vx = PatchHelpers.DeclaredField(typeof(Vector3), nameof(Vector3.x));
            FieldInfo galaxyAstros = PatchHelpers.DeclaredField(typeof(SpaceSector), nameof(SpaceSector.galaxyAstros));
            int movement = Find(code, target, "engagement position integration", i =>
                code[i - 1].opcode == OpCodes.Stind_R8 && code[i - 2].opcode == OpCodes.Add &&
                code[i - 3].opcode == OpCodes.Mul && Equals(code[i - 4].operand, TickDuration) &&
                PatchHelpers.LoadsLocal(code[i], 10) && code[i + 1].LoadsField(vx));
            int loopStart = Find(code, target, "engagement astro loop start", i =>
                PatchHelpers.LoadsLocal(code[i], 42) && PatchHelpers.StoresLocal(code[i + 1], 44) &&
                (code[i + 2].opcode == OpCodes.Br || code[i + 2].opcode == OpCodes.Br_S) &&
                code[i + 4].LoadsField(galaxyAstros));

            InsertBefore(code, movement, new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Ldarg_3),
                new CodeInstruction(OpCodes.Call, Own(nameof(KeepEngagementOutside)))
            });
            InsertBefore(code, loopStart + 1, new List<CodeInstruction>
            {
                LoadLocal(41), LoadLocal(8), LoadAddress(28), LoadAddress(29), LoadAddress(30),
                new CodeInstruction(OpCodes.Call, Own(nameof(EngagementStarForce)))
            });
        }

        private static void PatchRealization(List<CodeInstruction> code, MethodBase target)
        {
            ExpectLocal(target, 12, typeof(VectorLF3));
            ExpectLocal(target, 24, typeof(int));
            FieldInfo uRadius = PatchHelpers.DeclaredField(typeof(AstroData), nameof(AstroData.uRadius));
            FieldInfo upos = PatchHelpers.DeclaredField(typeof(DFCarrierData), nameof(DFCarrierData.upos));
            int radius = Find(code, target, "legacy stellar point clamp", i =>
                code[i - 1].opcode == OpCodes.Ldelema && Equals(code[i - 1].operand, typeof(AstroData)) &&
                PatchHelpers.LoadsLocal(code[i - 2], 24) && code[i].LoadsField(uRadius));
            int point = Find(code, target, "realized carrier position write", i =>
                code[i].StoresField(upos) && PatchHelpers.LoadsLocal(code[i - 1], 12));
            InsertBefore(code, point - 1, new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                LoadAddress(12),
                new CodeInstruction(OpCodes.Call, Own(nameof(KeepRealizedCarrierOutside)))
            });
            InsertBefore(code, radius + 1, new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                LoadLocal(24),
                new CodeInstruction(OpCodes.Ldarg_3),
                new CodeInstruction(OpCodes.Call, Own(nameof(ReadRealizationRadius)))
            });
        }

        private static void ReplaceAstroRead(List<CodeInstruction> code, int index, int hostId, LocalBuilder star)
        {
            var use = new List<CodeInstruction>();
            if (hostId >= 0) use.Add(LoadLocal(hostId));
            else
            {
                use.Add(LoadLocal(19));
                use.Add(new CodeInstruction(OpCodes.Callvirt, PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.astroId))));
            }
            use.Add(new CodeInstruction(OpCodes.Ldloca, star));
            InsertBefore(code, index, use);
            code[index + use.Count].opcode = OpCodes.Call;
            code[index + use.Count].operand = Own(nameof(ReadSteeringObstacle));
        }

        private static void AddHost(List<CodeInstruction> list, SailKind kind)
        {
            if (kind == SailKind.Tinder) list.Add(LoadLocal(19));
            else if (kind == SailKind.Unit) list.Add(LoadLocal(5));
            else
            {
                list.Add(new CodeInstruction(OpCodes.Ldarg_0));
                list.Add(new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(DFRelayComponent), nameof(DFRelayComponent.hive))));
                list.Add(new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(EnemyDFHiveSystem), nameof(EnemyDFHiveSystem.starData))));
            }
        }

        private static bool AstroAddress(List<CodeInstruction> code, int index, int slot) =>
            code[index].opcode == OpCodes.Ldelema && Equals(code[index].operand, typeof(AstroData)) &&
            (code[index - 2].opcode == OpCodes.Ldarg_2 ||
                code[index - 2].LoadsField(PatchHelpers.DeclaredField(typeof(SpaceSector), nameof(SpaceSector.galaxyAstros)))) &&
            PatchHelpers.LoadsLocal(code[index - 1], slot);

        private static void InsertBefore(List<CodeInstruction> code, int index, List<CodeInstruction> insert)
        {
            CodeInstruction original = code[index];
            code[index] = new CodeInstruction(original.opcode, original.operand);
            // Preserve the native instruction's branch labels and exception blocks
            // on the first instruction actually executed at that site.
            original.opcode = insert[0].opcode;
            original.operand = insert[0].operand;
            insert[0] = original;
            code.InsertRange(index, insert);
        }

        private static int Find(List<CodeInstruction> code, MethodBase target, string shape, Func<int, bool> match)
        {
            int found = -1;
            for (int i = 8; i + 4 < code.Count; i++)
            {
                if (!match(i)) continue;
                if (found >= 0) throw Missing(target, shape);
                found = i;
            }
            return found >= 0 ? found : throw Missing(target, shape);
        }

        private static CodeInstruction LoadLocal(int slot) => new CodeInstruction(OpCodes.Ldloc_S, (byte)slot);
        private static CodeInstruction LoadAddress(int slot) => new CodeInstruction(OpCodes.Ldloca_S, (byte)slot);

        private static void ExpectLocal(MethodBase target, int slot, Type type)
        {
            var locals = target.GetMethodBody().LocalVariables;
            if (slot >= locals.Count || locals[slot].LocalType != type) throw Missing(target, "local " + slot + " " + type.Name);
        }

        private static MethodInfo Own(string name) => PatchHelpers.DeclaredMethod(typeof(CentralDarkFogObstacles), name);

        private static InvalidOperationException Missing(MethodBase target, string shape) =>
            new InvalidOperationException("Expected one " + shape + " in " + target.DeclaringType.Name + "." + target.Name + ".");

        private static bool TryGetUpdated(StarData host, out CentralMultiStarSystem system, out CentralStarKinematics members)
        {
            if (!CentralMultiStarRuntime.TryGet(host, out system))
            {
                members = null;
                return false;
            }
            members = system.Kinematics;
            members.Update(GameMain.gameTick);
            return true;
        }

        private static SteeringStar PrepareSteeringStar(StarData host, VectorLF3 point, VectorLF3 heading, float margin)
        {
            if (!TryGetUpdated(host, out _, out CentralStarKinematics members)) return default;
            double nearest = double.PositiveInfinity;
            int bestIndex = -1;
            float bestRadius = 0f;
            for (int i = 0; i < members.Count; i++)
            {
                // Native steering applies a 2.5 multiplier after choosing the star.
                // Preserve that steering envelope and cover the compact core disk.
                float radius = (float)Math.Max(members.PhysicsRadii[i], members.OccupiedRadii[i] / 2.5);
                VectorLF3 from = point - members.Positions[i];
                double distance = from.sqrMagnitude;
                double along = -Dot(heading, from);
                float reach = radius + margin;
                if ((along <= 0 && distance >= radius * radius * 7f) || distance >= nearest || distance >= reach * reach)
                    continue;
                nearest = distance;
                bestIndex = i;
                bestRadius = radius;
            }
            if (bestIndex < 0) return new SteeringStar { IsCentral = true };
            return new SteeringStar
            {
                IsCentral = true,
                Record = new AstroData
                {
                    id = host.astroId,
                    type = EAstroType.Star,
                    uRadius = bestRadius,
                    uPos = members.Positions[bestIndex],
                    uPosNext = members.NextPositions[bestIndex],
                    uRot = Quaternion.identity,
                    uRotNext = Quaternion.identity
                }
            };
        }

        private static ref AstroData ReadSteeringObstacle(AstroData[] astros, int index, int hostId, ref SteeringStar star)
        {
            if (index == hostId && star.IsCentral) return ref star.Record;
            return ref astros[index];
        }

        private static float ReadRealizationRadius(float radius, DFRelayComponent relay, int index, int starAstroId) =>
            index == starAstroId && CentralMultiStarRuntime.TryGet(relay.hive?.starData, out _) ? 0f : radius;

        private static void KeepRelayOutside(StarData host, ref EnemyData enemy, ref VectorLF3 end) =>
            KeepAssaultOutside(host, ref enemy.vel, ref end);

        private static void KeepTinderOutside(StarData host, ref EnemyData enemy, ref VectorLF3 start)
        {
            if (KeepOutside(host, start, ref enemy.pos))
                enemy.vel = (enemy.pos - start) * CentralStarKinematics.TicksPerSecond;
        }

        private static void KeepCarrierOutside(StarData host, ref VectorLF3 end, VectorLF3 start) =>
            KeepOutside(host, start, ref end);

        private static void KeepAssaultOutside(StarData host, ref Vector3 velocity, ref VectorLF3 end)
        {
            VectorLF3 start = end - (VectorLF3)velocity * TickDuration;
            if (KeepOutside(host, start, ref end))
                velocity = (end - start) * CentralStarKinematics.TicksPerSecond;
        }

        private static void KeepEngagementOutside(EnemyDFHiveSystem hive, ref EnemyData enemy)
        {
            StarData host = hive.starData;
            if (enemy.astroId != host.astroId || !TryGetUpdated(host, out _, out CentralStarKinematics members)) return;
            VectorLF3 end = enemy.pos + host.uPosition;
            VectorLF3 start = end - (VectorLF3)enemy.vel * TickDuration;
            if (!KeepOutside(members, start, ref end)) return;
            enemy.vel = (end - start) * CentralStarKinematics.TicksPerSecond;
            enemy.pos = end - host.uPosition;
        }

        private static int FirstPlanetWhenGrouped(int astroId, StarData host) =>
            CentralMultiStarRuntime.TryGet(host, out _) ? astroId + 1 : astroId;

        private static bool CheckMemberVisibility(StarData star, ref VectorLF3 targetUPos, ref VectorLF3 selfUPos,
            int ignoreAstroId, ref bool __result)
        {
            if (star.astroId == ignoreAstroId || !TryGetUpdated(star, out _, out CentralStarKinematics members)) return true;
            for (int i = 0; i < members.Count; i++)
            {
                if (!IntersectsStep(selfUPos, targetUPos, members.Positions[i], members.Positions[i],
                    Math.Max(0, members.OccupiedRadii[i] - 10))) continue;
                __result = false;
                return false;
            }
            return true;
        }

        private static int EngagementStarForce(int astroId, StarData host, ref VectorLF3 localPosition,
            ref float x, ref float y, ref float z)
        {
            if (!TryGetUpdated(host, out _, out CentralStarKinematics members)) return astroId;
            VectorLF3 point = localPosition + host.uPosition;
            double best = double.PositiveInfinity;
            for (int i = 0; i < members.Count; i++)
            {
                VectorLF3 offset = point - members.Positions[i];
                double radius = members.OccupiedRadii[i] + 850;
                double sqrDistance = offset.sqrMagnitude;
                if (sqrDistance >= radius * radius) continue;
                double distance = Math.Sqrt(sqrDistance);
                if (distance - radius >= best) continue;
                best = distance - radius;
                double force = radius / (distance + 0.10000000149011612);
                force *= force;
                x = (float)(offset.x * force);
                y = (float)(offset.y * force);
                z = (float)(offset.z * force);
            }
            return astroId + 1;
        }

        private static bool KeepOutside(StarData host, VectorLF3 start, ref VectorLF3 end)
        {
            return TryGetUpdated(host, out _, out CentralStarKinematics members) && KeepOutside(members, start, ref end);
        }

        internal static bool KeepOutside(CentralStarKinematics members, VectorLF3 start, ref VectorLF3 end)
        {
            bool changed = false;
            for (int pass = 0; pass < members.Count; pass++)
            {
                bool adjusted = false;
                for (int i = 0; i < members.Count; i++)
                {
                    if (!LimitStep(start, ref end, members.Positions[i], members.NextPositions[i], members.OccupiedRadii[i])) continue;
                    adjusted = true;
                    changed = true;
                }
                if (!adjusted) return changed;
            }
            if (!ClearStep(members, start, end) && ClearStep(members, start, start)) end = start;
            return changed;
        }

        private static bool ClearStep(CentralStarKinematics members, VectorLF3 start, VectorLF3 end)
        {
            for (int i = 0; i < members.Count; i++)
                if (IntersectsStep(start, end, members.Positions[i], members.NextPositions[i], members.OccupiedRadii[i]))
                    return false;
            return true;
        }

        private static void KeepRealizedCarrierOutside(DFRelayComponent relay, ref VectorLF3 point)
        {
            if (!TryGetUpdated(relay.hive?.starData, out _, out CentralStarKinematics members)) return;
            for (int pass = 0; pass < members.Count; pass++)
            {
                bool adjusted = false;
                for (int i = 0; i < members.Count; i++)
                {
                    double radius = members.RealizationRadii[i];
                    VectorLF3 current = members.Positions[i];
                    VectorLF3 next = members.NextPositions[i];
                    if (!IntersectsStep(point, point, current, next, radius)) continue;
                    VectorLF3 offset = point - next;
                    VectorLF3 normal = offset.sqrMagnitude < 1e-16 ? new VectorLF3(0, 1, 0) : offset.normalized;
                    point = next + normal * (radius + (next - current).magnitude + SurfaceSkin);
                    adjusted = true;
                }
                if (!adjusted) return;
            }

            // The stock 2R realization halos can overlap at legal binary spacing.
            // If successive projections did not settle, leave the complete swept
            // stellar envelope instead of alternating between two interiors.
            double reach = 0;
            bool overlaps = false;
            for (int i = 0; i < members.Count; i++)
            {
                VectorLF3 current = members.Positions[i];
                VectorLF3 next = members.NextPositions[i];
                double radius = members.RealizationRadii[i];
                overlaps |= IntersectsStep(point, point, current, next, radius);
                reach = Math.Max(reach, radius +
                    Math.Max((current - members.Center).magnitude, (next - members.Center).magnitude));
            }
            if (!overlaps) return;
            VectorLF3 offsetFromCenter = point - members.Center;
            VectorLF3 escape = offsetFromCenter.sqrMagnitude < 1e-16
                ? new VectorLF3(0, 1, 0) : offsetFromCenter.normalized;
            point = members.Center + escape * (reach + SurfaceSkin);
        }

        internal static bool IntersectsStep(VectorLF3 start, VectorLF3 end, VectorLF3 memberStart, VectorLF3 memberEnd,
            double radius)
        {
            VectorLF3 deltaStart = start - memberStart;
            VectorLF3 deltaStep = (end - memberEnd) - deltaStart;
            double len = deltaStep.sqrMagnitude;
            double time = len > 0 ? Math.Max(0, Math.Min(1, -Dot(deltaStart, deltaStep) / len)) : 0;
            return (deltaStart + deltaStep * time).sqrMagnitude < radius * radius;
        }

        internal static bool LimitStep(VectorLF3 start, ref VectorLF3 end, VectorLF3 memberStart, VectorLF3 memberEnd,
            double radius)
        {
            if (!IntersectsStep(start, end, memberStart, memberEnd, radius)) return false;
            VectorLF3 relativeStart = start - memberStart;
            VectorLF3 relativeEnd = end - memberEnd;
            VectorLF3 normal = relativeStart.sqrMagnitude > 1e-16
                ? relativeStart.normalized : new VectorLF3(0, 1, 0);
            double forward = Dot(relativeEnd, normal);
            VectorLF3 corrected = relativeEnd + normal * (radius + SurfaceSkin - forward);
            VectorLF3 tangential = relativeEnd - normal * forward;
            if (tangential.sqrMagnitude < 1e-12)
            {
                VectorLF3 axis = Math.Abs(normal.y) < 0.9 ? new VectorLF3(0, 1, 0) : new VectorLF3(0, 0, 1);
                VectorLF3 tangent = (axis - normal * Dot(axis, normal)).normalized;
                corrected += tangent * Math.Min((relativeEnd - relativeStart).magnitude, radius);
            }
            // For an outside start, both ends of the relative step are in the
            // outside tangent half-space. A restored point already inside exits.
            end = memberEnd + corrected;
            return true;
        }

        private static double Dot(VectorLF3 left, VectorLF3 right) => left.x * right.x + left.y * right.y + left.z * right.z;
    }
}
