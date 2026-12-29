using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Gives every central member the native single-star approach behaviour at its
    /// own moving pose. The fixed host centre keeps the record and astro identity
    /// but no longer acts as a body.
    /// </summary>
    internal static class CentralStarPhysics
    {
        private const double Dt = 1.0 / 60.0;
        // Native PlayerMove_Sail star branch constants.
        internal const double AssistStart = 1000.0;
        internal const double AssistTarget = 300.0;
        internal const float HitMargin = 10f;
        internal const float SoftMargin = 80f;
        internal const double FlybyClearance = 500.0;

        private static AccessTools.FieldRef<PlayerMove_Sail, VectorLF3> _sailForce;
        private static long _assistTick = long.MinValue;
        private static int _assistMember = -1;
        private static double _assistWeight;
        private static long _detailTick = long.MinValue;
        private static StarData _detailStar;
        private static CentralStarKinematics _detailMembers;
        private static VectorLF3 _detailPos;
        private static int _detailMember = -1;

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(CentralStarPhysics);
            FeatureDecision branch = FeatureCompatibility.ResolveCentralBranch(TitanWorldsPlugin.Identity);
            if (!branch.Allowed)
            {
                TitanWorldsPlugin.SetCentralCompatibility(false, "", branch.Reason);
                TitanWorldsPlugin.SafeLogWarning("TW_CENTRAL_PHYSICS_UNAVAILABLE " + branch.Reason);
                return 0;
            }
            bool environment = branch.Variant == "environment-damage";
            _sailForce = AccessTools.FieldRefAccess<PlayerMove_Sail, VectorLF3>("uForce");
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlayerController), "ApplyGravity"),
                transpiler: environment
                    ? PatchHelpers.Hook(typeof(StellarEnvironment), nameof(StellarEnvironment.Gravity))
                    : PatchHelpers.Hook(patch, nameof(UseMemberGravity)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlayerMove_Sail), nameof(PlayerMove_Sail.GameTick), typeof(long)),
                transpiler: environment
                    ? PatchHelpers.Hook(typeof(StellarEnvironment), nameof(StellarEnvironment.Sail))
                    : PatchHelpers.Hook(patch, nameof(UseMemberSail)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIGame), "_OnUpdate"),
                transpiler: PatchHelpers.Hook(patch, nameof(UseMemberStarDetail)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(GuideMissionStandardMode), nameof(GuideMissionStandardMode.CalculateCurve)),
                transpiler: PatchHelpers.Hook(patch, nameof(UseGroupFlyby)));
            int count = 4 + (environment ? StellarEnvironment.Install(harmony) : 0);
            TitanWorldsPlugin.SetCentralCompatibility(true, branch.Variant, branch.Reason);
            TitanWorldsPlugin.SafeLogInfo("TW_CENTRAL_PHYSICS_INSTALLED variant=" + branch.Variant +
                " baseline=" + branch.Baseline + " patches=" + count);
            return count;
        }

        private static MethodInfo Own(string name) => PatchHelpers.DeclaredMethod(typeof(CentralStarPhysics), name);

        // ---- Native code shape -------------------------------------------------

        /// <summary>Feeds the native star gravity term through the member sum.</summary>
        internal static IEnumerable<CodeInstruction> UseMemberGravity(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo radius = PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.physicsRadius));
            MethodInfo multiply = PatchHelpers.DeclaredMethod(typeof(VectorLF3), "op_Multiply", typeof(VectorLF3), typeof(double));
            int[] radii = Indices(code, c => c.Calls(radius));
            Require(radii.Length == 2, "Expected the native clamp to read the star physics radius twice.");
            CodeInstruction star = code[radii[1] - 1];
            Require(PatchHelpers.LoadsLocal(star) && PatchHelpers.LoadsLocal(code[radii[0] - 1]) &&
                PatchHelpers.LocalIndex(star) == PatchHelpers.LocalIndex(code[radii[0] - 1]),
                "Expected both physics radius reads on the local star.");
            int term = code.FindIndex(radii[1], c => c.Calls(multiply));
            Require(term > 0 && PatchHelpers.StoresLocal(code[term + 1]) && Indices(code, c => c.Calls(multiply)).Last() == term,
                "Expected one native star gravity term.");
            code.InsertRange(term + 1, new[]
            {
                new CodeInstruction(star.opcode, star.operand),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, Own(nameof(StarGravity)))
            });
            return code;
        }

        /// <summary>
        /// Routes the three native star branches (orbit assist, pose and hard limit)
        /// to the members and gives the general sail controls the nearest member's frame.
        /// </summary>
        internal static IEnumerable<CodeInstruction> UseMemberSail(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo localStar = PatchHelpers.DeclaredGetter(typeof(GameMain), nameof(GameMain.localStar));
            MethodInfo warping = PatchHelpers.DeclaredGetter(typeof(Player), nameof(Player.warping));
            MethodInfo subtract = PatchHelpers.DeclaredMethod(typeof(VectorLF3), "op_Subtraction", typeof(VectorLF3), typeof(VectorLF3));
            MethodInfo softLimit = PatchHelpers.DeclaredMethod(typeof(PlayerMove_Sail), nameof(PlayerMove_Sail.SoftLimit));
            MethodInfo viewRadius = PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.viewRadius));
            FieldInfo player = PatchHelpers.DeclaredField(typeof(PlayerAction), nameof(PlayerAction.player));
            FieldInfo visual = PatchHelpers.DeclaredField(typeof(PlayerMove_Sail), nameof(PlayerMove_Sail.visual_uvel));

            int[] starReads = Indices(code, c => c.Calls(localStar));
            Require(starReads.Length == 1 && PatchHelpers.StoresLocal(code[starReads[0] + 1]), "Expected one cached local star.");
            int starLocal = PatchHelpers.LocalIndex(code[starReads[0] + 1]);

            // The star limit's own arguments read viewRadius + 10 and viewRadius + 80.
            // DSP 0.10.35.29151 emits one star hard-limit call; 0.10.35.29642 emits two
            // (splitting compact-star environmental damage and normal star branches).
            int[] limits = Indices(code, c => c.Calls(softLimit));
            int[] starLimits = limits.Where(index =>
                code.Skip(Math.Max(0, index - 24)).Take(Math.Min(index, 24)).Count(c => c.Calls(viewRadius)) == 2).ToArray();
            Require((starLimits.Length == 1 || starLimits.Length == 2) && limits.Length == starLimits.Length + 2,
                "Expected one or two native star hard limits.");
            foreach (int limitIndex in starLimits)
            {
                code[limitIndex].opcode = OpCodes.Call;
                code[limitIndex].operand = Own(nameof(StarSoftLimit));
            }

            int[] branches = Indices(code, (c, i) => i + 5 < code.Count && PatchHelpers.LoadsLocal(c) && PatchHelpers.LocalIndex(c) == starLocal &&
                PatchHelpers.IsBranch(code[i + 1], false) && code[i + 2].opcode == OpCodes.Ldarg_0 && code[i + 3].LoadsField(player) &&
                code[i + 4].Calls(warping) && PatchHelpers.IsBranch(code[i + 5], true));
            Require(branches.Length == 2 && branches[0] < branches[1] && branches[1] < starLimits[0],
                "Expected the native star orbit and pose branches.");

            int frame = code.FindIndex(c => c.StoresField(visual));
            Require(frame > 1 && frame < branches[0] && code[frame - 1].Calls(subtract) && PatchHelpers.LoadsLocal(code[frame - 2]),
                "Expected the native sail frame before the star branches.");

            // Insert from the end so earlier indices stay valid.
            code.InsertRange(branches[1] + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, Own(nameof(SailPose))) });
            code.InsertRange(branches[0] + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, Own(nameof(SailAssist))) });
            code.InsertRange(frame - 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, Own(nameof(SailFrame))),
                new CodeInstruction(OpCodes.Dup),
                StoreTo(code[frame - 2])
            });
            return code;
        }

        /// <summary>Shows the host's star details inside any member's physics radius.</summary>
        private static IEnumerable<CodeInstruction> UseMemberStarDetail(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo position = PatchHelpers.DeclaredField(typeof(StarData), nameof(StarData.uPosition));
            MethodInfo radius = PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.physicsRadius));
            int[] positions = Indices(code, c => c.LoadsField(position));
            int[] radii = Indices(code, c => c.Calls(radius));
            Require(positions.Length == 1 && radii.Length == 1 && positions[0] < radii[0], "Expected one native star detail distance check.");
            code[positions[0]].opcode = OpCodes.Call;
            code[positions[0]].operand = Own(nameof(DetailCenter));
            code[radii[0]].opcode = OpCodes.Call;
            code[radii[0]].operand = Own(nameof(DetailRadius));
            return code;
        }

        /// <summary>Moves the opening flight's star flyby outside the whole group.</summary>
        private static IEnumerable<CodeInstruction> UseGroupFlyby(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo radius = PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.physicsRadius));
            int[] radii = Indices(code, c => c.Calls(radius));
            Require(radii.Length == 1, "Expected one native opening flyby radius.");
            code[radii[0]].opcode = OpCodes.Call;
            code[radii[0]].operand = Own(nameof(FlybyRadius));
            return code;
        }

        // ---- Native callbacks --------------------------------------------------

        /// <summary>
        /// The native opening curve passes the star at 0.8 physics radii from its centre.
        /// For a central host that point is inside the group, so the curve uses the
        /// frozen all-phase stellar edge plus the native sandbox clearance instead.
        /// </summary>
        internal static float FlybyRadius(StarData star)
        {
            if (!CentralMultiStarRuntime.TryGet(star, out CentralMultiStarSystem system))
            {
                if (star.id == 1 && star.galaxy != null && P2Runtime.ContractFor(star.galaxy)?.Edits?.For(1)?.HasPrimary == true)
                    return (float)((Math.Max(star.physicsRadius, star.acdiskRadius * 800.0) + FlybyClearance) / 0.8);
                return star.physicsRadius;
            }
            double edge = system.Contract.StellarEdgeAu * CentralStarKinematics.UnitsPerAu + FlybyClearance;
            return Math.Max(star.physicsRadius, (float)(edge / 0.8));
        }

        private static VectorLF3 StarGravity(VectorLF3 native, StarData star, PlayerController controller) =>
            CentralMultiStarRuntime.TryGetMembers(star, out CentralStarKinematics members)
                ? members.Gravity(controller.player.uPosition, NewGameDescriptor.EnvironmentDamage(controller.gameData?.gameDesc))
                : native;

        private static VectorLF3 SailFrame(VectorLF3 frame, PlayerMove_Sail sail)
        {
            Player player = sail.player;
            if (GameMain.localPlanet != null || player.warping || sail.controller.gameData.guideRunning ||
                !CentralMultiStarRuntime.TryGetMembers(GameMain.localStar, out CentralStarKinematics members))
                return frame;
            int member = members.Nearest(player.uPosition, members.ViewRadii, out double altitude);
            double weight = AssistWeight(altitude);
            return weight > 0 ? frame + members.Velocities[member] * weight : frame;
        }

        private static StarData SailAssist(StarData star, PlayerMove_Sail sail)
        {
            if (!CentralMultiStarRuntime.TryGetMembers(star, out CentralStarKinematics members)) return star;
            _assistTick = GameMain.gameTick;
            _assistMember = -1;
            _assistWeight = 0;
            Player player = sail.player;
            if (player.warping) return null;

            int member = members.Nearest(player.uPosition, members.ViewRadii, out _);
            VectorLF3 gravity = PlayerMove_Sail.dndMode ? VectorLF3.zero : sail.controller.universalGravity;
            double strength = gravity.magnitude;
            if (!TryOrbitAssist(player.uPosition, player.uVelocity, members.Positions[member], members.Velocities[member],
                    members.ViewRadii[member], strength, sail.input_aff_1, out double weight, out VectorLF3 change))
                return null;

            _assistMember = member;
            _assistWeight = weight;
            GameData data = sail.controller.gameData;
            bool blocked = data.disableController || !player.isAlive;
            if (PlayerMove_Sail.dndMode) change = VectorLF3.zero;
            sail.UseSailEnergy(ref change, 1.5);
            if (!blocked && !data.guideRunning) player.uVelocity += change;
            double cancel = strength * weight * (1.0 - sail.input_aff_2);
            if (cancel > 0.0010000000474974513)
            {
                VectorLF3 force = -gravity * (cancel / strength);
                sail.UseSailEnergy(ref force, Dt, 1.0);
                if (!data.guideRunning) _sailForce(sail) += force;
            }
            return null;
        }

        private static StarData SailPose(StarData star, PlayerMove_Sail sail)
        {
            if (!CentralMultiStarRuntime.TryGetMembers(star, out CentralStarKinematics members)) return star;
            int member = _assistMember;
            double weight = _assistTick == GameMain.gameTick ? _assistWeight : 0;
            _assistTick = long.MinValue;
            _assistMember = -1;
            _assistWeight = 0;
            Player player = sail.player;
            if (member < 0 || weight <= 0 || player.warping) return null;

            VectorLF3 from = player.uPosition - members.Positions[member];
            VectorLF3 to = from + (player.uVelocity - members.Velocities[member]) * Dt;
            Quaternion turn = Quaternion.FromToRotation(from.normalized, to.normalized);
            turn = Quaternion.Slerp(Quaternion.identity, turn, (float)weight);
            if (sail.controller.gameData.disableController || !player.isAlive) return null;
            sail.sailPoser.targetURot = turn * sail.sailPoser.targetURot;
            sail.sailPoser.targetURotWanted = turn * sail.sailPoser.targetURotWanted;
            return null;
        }

        private static void StarSoftLimit(PlayerMove_Sail sail, VectorLF3 center, double hitRadius, double softRadius,
            float strength, ref VectorLF3 position, ref VectorLF3 velocity)
        {
            if (CentralMultiStarRuntime.TryGetMembers(GameMain.localStar, out CentralStarKinematics members))
                LimitMembers(sail, members, strength, ref position, ref velocity);
            else sail.SoftLimit(center, hitRadius, softRadius, strength, ref position, ref velocity);
        }

        private static VectorLF3 DetailCenter(StarData star) =>
            TryNearestBody(star, out CentralStarKinematics members, out int member) ? members.Positions[member] : star.uPosition;

        private static float DetailRadius(StarData star) =>
            TryNearestBody(star, out CentralStarKinematics members, out int member) ? members.PhysicsRadii[member] : star.physicsRadius;

        private static bool TryNearestBody(StarData star, out CentralStarKinematics members, out int member)
        {
            member = -1;
            if (!CentralMultiStarRuntime.TryGetMembers(star, out members)) return false;
            long tick = GameMain.gameTick;
            VectorLF3 pos = GameMain.mainPlayer.uPosition;
            if (_detailTick == tick && ReferenceEquals(_detailStar, star) && ReferenceEquals(_detailMembers, members) && _detailPos == pos)
            {
                member = _detailMember;
                return true;
            }
            member = members.Nearest(pos, members.PhysicsRadii, out _);
            _detailTick = tick;
            _detailStar = star;
            _detailMembers = members;
            _detailPos = pos;
            _detailMember = member;
            return true;
        }

        // ---- Native formulas in the member frame -------------------------------

        internal static double AssistWeight(double altitude) =>
            altitude < AssistStart ? Maths.Clamp01((AssistStart - altitude) / 500.0) : 0.0;

        /// <summary>
        /// PlayerMove_Sail's single-star orbit assist, computed with the mecha velocity
        /// relative to the member and returning the absolute velocity change.
        /// </summary>
        internal static bool TryOrbitAssist(VectorLF3 position, VectorLF3 velocity, VectorLF3 center, VectorLF3 centerVelocity,
            float viewRadius, double gravity, double inputAffect, out double weight, out VectorLF3 velocityChange)
        {
            weight = 0;
            velocityChange = VectorLF3.zero;
            VectorLF3 offset = position - center;
            double distance = offset.magnitude;
            double altitude = distance - viewRadius;
            if (altitude >= AssistStart || distance < 1e-6) return false;

            VectorLF3 normal = offset / distance;
            weight = AssistWeight(altitude);
            VectorLF3 relative = velocity - centerVelocity;
            double free = 1.0 - inputAffect;
            double steer = weight * weight * 0.08 * free * free;
            double radial = relative.x * normal.x + relative.y * normal.y + relative.z * normal.z;
            VectorLF3 tangent = relative - normal * radial;
            double tangentSpeed = tangent.magnitude;
            double centripetal = tangentSpeed * tangentSpeed / distance * Dt;
            double orbitSpeed = Math.Sqrt(gravity * distance * 2.0);
            double tangentTarget = tangentSpeed * (1.0 - steer) + orbitSpeed * steer;
            double radialTarget = altitude > AssistTarget ? -(altitude - AssistTarget) * 0.01 : (AssistTarget - altitude) * 0.1;
            double radialSpeed = radial * (1.0 - steer) + radialTarget * steer - centripetal * weight * free;
            velocityChange = normal * radialSpeed + tangent.normalized * tangentTarget + centerVelocity - velocity;
            return true;
        }

        /// <summary>Applies the native star hard limit to every member in its own frame.</summary>
        internal static void LimitMembers(PlayerMove_Sail sail, CentralStarKinematics members, float strength,
            ref VectorLF3 position, ref VectorLF3 velocity)
        {
            for (int i = 0; i < members.Count; i++)
            {
                VectorLF3 relative = velocity - members.Velocities[i];
                sail.SoftLimit(members.Positions[i], members.ViewRadii[i] + HitMargin, members.ViewRadii[i] + SoftMargin,
                    strength, ref position, ref relative);
                velocity = relative + members.Velocities[i];
            }
        }

        // ---- IL helpers --------------------------------------------------------

        private static int[] Indices(List<CodeInstruction> code, Func<CodeInstruction, bool> match) =>
            Indices(code, (c, _) => match(c));

        private static int[] Indices(List<CodeInstruction> code, Func<CodeInstruction, int, bool> match)
        {
            var result = new List<int>();
            for (int i = 0; i < code.Count; i++)
                if (match(code[i], i)) result.Add(i);
            return result.ToArray();
        }

        private static CodeInstruction StoreTo(CodeInstruction load)
        {
            if (load.opcode == OpCodes.Ldloc_0) return new CodeInstruction(OpCodes.Stloc_0);
            if (load.opcode == OpCodes.Ldloc_1) return new CodeInstruction(OpCodes.Stloc_1);
            if (load.opcode == OpCodes.Ldloc_2) return new CodeInstruction(OpCodes.Stloc_2);
            if (load.opcode == OpCodes.Ldloc_3) return new CodeInstruction(OpCodes.Stloc_3);
            if (load.opcode == OpCodes.Ldloc_S) return new CodeInstruction(OpCodes.Stloc_S, load.operand);
            if (load.opcode == OpCodes.Ldloc) return new CodeInstruction(OpCodes.Stloc, load.operand);
            throw new InvalidOperationException("Expected a native local load.");
        }

        private static void Require(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }
    }
}
