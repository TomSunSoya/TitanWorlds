using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    // 29659. Keep the native environment code in charge of thresholds, damage,
    // immunity, orbit control and death. Only change the stellar reference frame.
    internal static class StellarEnvironment
    {
        internal static int Install(Harmony harmony)
        {
            PatchHelpers.Transpiler(harmony, typeof(PlayerController), "UpdateAstroEnvironmentDamage",
                typeof(StellarEnvironment), nameof(Damage));
            PatchHelpers.Transpiler(harmony, typeof(ArmorWreckage), "UpdatePhysic",
                typeof(StellarEnvironment), nameof(Wreckage));
            return 2;
        }

        private static CodeInstruction Call(string method) => new CodeInstruction(OpCodes.Call,
            PatchHelpers.DeclaredMethod(typeof(StellarEnvironment), method));

        internal static StarData Select(CentralMultiStarSystem system, VectorLF3 point, long tick,
            out VectorLF3 velocity)
        {
            var k = system.Kinematics;
            k.Update(tick);
            int member = k.Nearest(point, k.ViewRadii, out _);
            velocity = k.Velocities[member];
            return system.VisualMembers[member];
        }

        private static StarData Body(StarData host, VectorLF3 point, out VectorLF3 velocity)
        {
            if (TitanWorldsPlugin.CentralPhysicsAvailable &&
                TitanWorldsPlugin.CentralPhysicsVariant == "environment-damage" &&
                CentralMultiStarRuntime.TryGet(host, out var system))
                return Select(system, point, GameMain.gameTick, out velocity);
            velocity = VectorLF3.zero;
            return host;
        }

        private static StarData SailBody(StarData host, PlayerMove_Sail sail, bool hazards, out VectorLF3 velocity)
        {
            if (hazards)
                return Body(host, sail.player.uPosition, out velocity);
            velocity = VectorLF3.zero;
            return host;
        }

        private static StarData DamageBody(StarData host, PlayerController controller) =>
            Body(host, controller.player.uPosition, out _);

        // Visual members do not have independent galaxy records. Both skill
        // targets must still identify the real host, even for a companion hit.
        private static int DamageId(StarData body, PlayerController controller) =>
            (controller.gameData.localStar ?? body).astroId;

        // The single-star guard skips gravity within one metre of the host.
        // At an empty barycentre there are still real stars pulling the player.
        // Supply a contributing origin for that guard; StarGravity then replaces
        // the entire term, with the same per-member singularity guard as usual.
        private static VectorLF3 GravityOrigin(StarData host, PlayerController controller)
        {
            var point = controller.player.uPosition;
            if ((host.uPosition - point).sqrMagnitude <= 1 &&
                CentralMultiStarRuntime.TryGetMembers(host, out var members))
                foreach (var position in members.Positions)
                    if ((position - point).sqrMagnitude > 1) return position;
            return host.uPosition;
        }

        internal static IEnumerable<CodeInstruction> Gravity(IEnumerable<CodeInstruction> instructions)
        {
            var code = CentralStarPhysics.UseMemberGravity(instructions).ToList();
            var origin = PatchHelpers.DeclaredField(typeof(StarData), nameof(StarData.uPosition));
            int i = code.FindIndex(c => c.LoadsField(origin));
            Require(i >= 0 && code.Count(c => c.LoadsField(origin)) == 1, "stellar gravity origin");
            code[i].opcode = OpCodes.Ldarg_0;
            code[i].operand = null;
            code.Insert(i + 1, Call(nameof(GravityOrigin)));
            return code;
        }

        private static IEnumerable<CodeInstruction> Damage(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var star = PatchHelpers.DeclaredGetter(typeof(GameData), "localStar");
            var id = PatchHelpers.DeclaredGetter(typeof(StarData), "astroId");
            int first = code.FindIndex(c => c.Calls(star));
            int source = code.FindIndex(c => c.Calls(id));
            Require(first >= 0 && source > first && code.Count(c => c.Calls(star)) == 1 &&
                code.Count(c => c.Calls(id)) == 1, "stellar damage and source ID");
            code[source].opcode = OpCodes.Ldarg_0;
            code[source].operand = null;
            code.Insert(source + 1, Call(nameof(DamageId)));
            code.InsertRange(first + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), Call(nameof(DamageBody)) });
            return code;
        }

        private static VectorLF3 Relative(VectorLF3 velocity, VectorLF3 drift) => velocity - drift;
        private static VectorLF3 Absolute(VectorLF3 velocity, VectorLF3 drift) => velocity + drift;
        private static double Speed(ref VectorLF3 velocity, VectorLF3 drift) => (velocity - drift).magnitude;
        private static double OrbitDistance(double distance, StarData body, StarData host) =>
            ReferenceEquals(body, host) ? distance : Math.Max(distance, 1e-6);

        // Native code reads/writes the universal velocity in several distinct
        // branches. Convert on the stack only. Never leave player state relative
        // across a callback, a Kill(), or an exception.
        private static void ApplyVelocity(List<CodeInstruction> code, int first, int last,
            FieldInfo field, LocalBuilder drift)
        {
            for (int i = last; i >= first; --i)
            {
                if (!Equals(code[i].operand, field)) continue;
                var load = new CodeInstruction(OpCodes.Ldloc, drift);
                if (code[i].opcode == OpCodes.Ldfld)
                    code.InsertRange(i + 1, new[] { load, Call(nameof(Relative)) });
                else if (code[i].opcode == OpCodes.Stfld)
                {
                    code[i].MoveLabelsTo(load);
                    code.InsertRange(i, new[] { load, Call(nameof(Absolute)) });
                }
                else if (code[i].opcode == OpCodes.Ldflda &&
                    code[i + 1].Calls(PatchHelpers.DeclaredGetter(typeof(VectorLF3), "magnitude")))
                {
                    code[i + 1] = Call(nameof(Speed));
                    code.Insert(i + 1, load);
                }
                // SoftLimit's ref parameters already go through LimitMembers.
            }
        }

        internal static IEnumerable<CodeInstruction> Sail(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = CentralStarPhysics.UseMemberSail(instructions).ToList();
            var local = PatchHelpers.DeclaredGetter(typeof(GameMain), "localStar");
            int read = code.FindIndex(c => c.Calls(local));
            int slot = PatchHelpers.LocalIndex(code[read + 1]);
            var setting = PatchHelpers.DeclaredField(typeof(GameDesc), "isEnvDamageMode");
            var assistCall = PatchHelpers.DeclaredMethod(typeof(CentralStarPhysics), "SailAssist");
            var poseCall = PatchHelpers.DeclaredMethod(typeof(CentralStarPhysics), "SailPose");
            int mode = code.FindIndex(c => c.LoadsField(setting));
            int assist = code.FindIndex(c => c.Calls(assistCall)) - 2;
            int pose = code.FindIndex(c => c.Calls(poseCall)) - 2;
            var visual = PatchHelpers.DeclaredField(typeof(PlayerMove_Sail), "visual_uvel");
            var kill = PatchHelpers.DeclaredMethod(typeof(Player), "Kill", Type.EmptyTypes);
            int end = code.FindLastIndex(c => c.Calls(kill));
            Require(read >= 0 && mode > read && assist > mode && pose > assist && end > pose &&
                PatchHelpers.StoresLocal(code[mode + 1]) && code.Count(c => c.Calls(kill)) == 2,
                "sail environment boundaries");
            int integration = code.FindIndex(assist, c => c.StoresField(visual));
            var type = PatchHelpers.DeclaredField(typeof(StarData), "type");
            int contact = code.FindIndex(integration, c => c.LoadsField(type)) - 1;
            Require(assist < pose && pose < integration && integration < contact && PatchHelpers.LoadsLocal(code[assist], slot) &&
                contact < end, "sail flight and contact ranges");

            var host = new CodeInstruction(code[assist].opcode, code[assist].operand);
            int flagSlot = PatchHelpers.LocalIndex(code[mode + 1]);
            int flagRead = code.FindIndex(mode + 2, c => PatchHelpers.LoadsLocal(c, flagSlot));
            Require(flagRead > mode && flagRead < assist, "native hazard flag");
            var enabled = code[flagRead];
            var body = generator.DeclareLocal(typeof(StarData));
            var drift = generator.DeclareLocal(typeof(VectorLF3));
            // Use the current member only for orbit, pose and contact. Planet
            // enumeration and system discovery continue to read the host local.
            for (int i = assist; i <= end; i++)
            {
                if (PatchHelpers.LoadsLocal(code[i], slot))
                {
                    code[i].opcode = OpCodes.Ldloc;
                    code[i].operand = body;
                }
            }

            var velocity = PatchHelpers.DeclaredField(typeof(Player), nameof(Player.uVelocity));
            var radius = PatchHelpers.DeclaredGetter(typeof(StarData), "viewRadius");
            int assistEnd = code.FindLastIndex(pose, c => c.Calls(radius));
            Require(assistEnd > assist && code[assistEnd + 7].StoresField(velocity), "atmosphere velocity");
            int poseVelocity = code.FindIndex(pose, c => c.LoadsField(velocity));
            Require(poseVelocity < integration && poseVelocity > pose, "pose velocity");
            ApplyVelocity(code, contact, end, velocity, drift);
            ApplyVelocity(code, poseVelocity, poseVelocity, velocity, drift);
            ApplyVelocity(code, assist, assistEnd + 7, velocity, drift);
            // Do not divide by zero on arrival exactly at a moving member's
            // centre. The actual position/distance used for damage is unchanged.
            var magnitude = PatchHelpers.DeclaredGetter(typeof(VectorLF3), "magnitude");
            int distance = code.FindIndex(assist, c => c.Calls(magnitude));
            Require(distance > assist && distance < assistEnd && PatchHelpers.StoresLocal(code[distance + 1]),
                "stellar orbit distance");
            code.InsertRange(distance + 1, new[] {
                new CodeInstruction(OpCodes.Ldloc, body), new CodeInstruction(host.opcode, host.operand),
                Call(nameof(OrbitDistance))
            });
            code.InsertRange(mode + 2, new[] {
                host, new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(enabled.opcode, enabled.operand),
                new CodeInstruction(OpCodes.Ldloca, drift), Call(nameof(SailBody)), new CodeInstruction(OpCodes.Stloc, body)
            });
            return code;
        }

        private static IEnumerable<CodeInstruction> Wreckage(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            var near = PatchHelpers.DeclaredField(typeof(ArmorWreckage), "nearStar");
            var position = PatchHelpers.DeclaredField(typeof(StarData), "uPosition");
            var mode = PatchHelpers.DeclaredField(typeof(GameDesc), "isEnvDamageMode");
            int start = code.FindIndex(c => c.LoadsField(mode));
            int center = code.FindIndex(start, c => c.LoadsField(position));
            Require(start >= 0 && center > start + 3 && PatchHelpers.LoadsLocal(code[center - 3]) &&
                code[center - 1].LoadsField(near), "wreckage position");
            var point = code[center - 3];
            var body = generator.DeclareLocal(typeof(StarData));
            var drift = generator.DeclareLocal(typeof(VectorLF3));
            var velocity = PatchHelpers.DeclaredField(typeof(ArmorWreckage), "uVel");
            int end = code.FindLastIndex(c => c.LoadsField(near));
            int last = code.FindIndex(end, c => c.StoresField(velocity));
            last = code.FindIndex(last + 1, c => c.StoresField(velocity));
            Require(last > end && code.Skip(start).Take(last - start).Count(c => c.LoadsField(near)) == 7,
                "wreckage member reads");
            ApplyVelocity(code, start, last, velocity, drift);
            bool first = true;
            for (int i = start; i < code.Count; i++)
            {
                if (!code[i].LoadsField(near)) continue;
                if (first)
                {
                    first = false;
                    code.InsertRange(i + 1, new[] {
                        new CodeInstruction(point.opcode, point.operand), new CodeInstruction(OpCodes.Ldloca, drift),
                        Call(nameof(Body)), new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Stloc, body)
                    });
                }
                else
                {
                    Require(code[i - 1].opcode == OpCodes.Ldarg_0, "wreckage owner");
                    code[i - 1].opcode = OpCodes.Nop;
                    code[i].opcode = OpCodes.Ldloc;
                    code[i].operand = body;
                }
            }
            return code;
        }

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("Unexpected DSP 29659 " + detail);
        }
    }
}
