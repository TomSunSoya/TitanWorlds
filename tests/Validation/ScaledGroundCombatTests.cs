using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledGroundCombatTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("ground combat bands track the factory surface and retain the native margins",
                P5DysonUiTests.WithReferences(EngagementBands));
            run("native turret and laser sphere casts block the scaled horizon at their original reach",
                P5DysonUiTests.WithReferences(HorizonCasts));
            run("six engagement paths and both horizon calls bind exact CIL sites",
                P5DysonUiTests.WithReferences(ExactGroundCombatSites));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EngagementBands()
        {
            float[] nativeBounds = { 202f, 206f, 212f, 225f, 228f, 255f };
            foreach (float radius in new[] { 100f, 200f, 500f, 1000f })
            {
                PlanetFactory factory = TestFactory(radius);
                foreach (float bound in nativeBounds)
                    Check(ScaledGroundCombatPatches.RadiusOnFactory(bound, factory) == radius + bound - 200f,
                        "scaled bound " + bound + " on R" + radius);
            }

            const float craft = 1012f;
            const float target = 1000f;
            // The native method derives a radial position from two squared distances.
            float desired = craft + (target * target - craft * craft) / (2f * craft);
            Check(Math.Clamp(desired, 212f, 225f) - craft == -787f, "native upper bound sends the drone underground");
            PlanetFactory large = TestFactory(1000f);
            float lower = ScaledGroundCombatPatches.RadiusOnFactory(212f, large);
            float upper = ScaledGroundCombatPatches.RadiusOnFactory(225f, large);
            Check(Math.Clamp(desired, lower, upper) - craft == 0, "the same drone is already at the scaled minimum");
            Check(Math.Clamp(1100f, lower, upper) - craft == 13f, "the upper cap still limits upward pursuit");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HorizonCasts()
        {
            PlanetFactory large = TestFactory(1000f), stock = TestFactory(200f);
            float turret = ScaledGroundCombatPatches.RadiusOnFactory(197.6f, large);
            float laser = ScaledGroundCombatPatches.RadiusOnFactory(197.5f, large);
            Check(turret == 997.6f && laser == 997.5f, "separate native horizon insets");
            Check(ScaledGroundCombatPatches.RadiusOnFactory(197.6f, stock) == 197.6f &&
                ScaledGroundCombatPatches.RadiusOnFactory(197.5f, stock) == 197.5f &&
                ScaledGroundCombatPatches.RadiusOnFactory(197.5f, null) == 197.5f,
                "vanilla and unavailable factory preserve original literals");

            Vector3 center = Vector3.zero, direction = new Vector3(1f, 0f, 0f);
            var blocked = new Vector3(-60f, 997.3f, 0f);
            var visible = new Vector3(-60f, 997.8f, 0f);
            Check(!Phys.RayCastSphere(blocked, direction, 200f, center, 197.6f), "original turret misses scaled terrain");
            Check(Phys.RayCastSphere(blocked, direction, 200f, center, turret) &&
                !Phys.RayCastSphere(visible, direction, 200f, center, turret), "base turret blocked and visible rays");
            Check(Phys.RayCastSphere(ref blocked, ref direction, 120f, ref center, laser, out RCHCPU hit) && hit.dist < 60f &&
                !Phys.RayCastSphere(ref visible, ref direction, 120f, ref center, laser, out _),
                "local laser clips at the actual intersection and retains the visible target");
            var distant = new Vector3(-250f, 997.3f, 0f);
            Check(!Phys.RayCastSphere(distant, direction, 200f, center, turret) &&
                Phys.RayCastSphere(distant, direction, 250f, center, turret), "base turret ray length stays 200");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactGroundCombatSites()
        {
            var rows = new[]
            {
                (typeof(UnitComponent), "RunBehavior_Engage_AttackLaser_Ground", "AdaptStoredEngagementBand", new[] { 225f, 212f }),
                (typeof(UnitComponent), "RunBehavior_Engage_AttackPlasma_Ground", "AdaptStoredEngagementBand", new[] { 225f, 212f }),
                (typeof(UnitComponent), "RunBehavior_Engage_DefenseShield_Ground", "AdaptStoredEngagementBand", new[] { 225f, 212f }),
                (typeof(EnemyUnitComponent), "RunBehavior_Engage_GRanger", "AdaptStoredEngagementBand", new[] { 225f, 212f }),
                (typeof(EnemyUnitComponent), "RunBehavior_Engage_GRaider", "AdaptInlineEngagementBand", new[] { 206f, 206f, 202f, 202f }),
                (typeof(EnemyUnitComponent), "RunBehavior_Engage_GGuardian", "AdaptInlineEngagementBand", new[] { 255f, 255f, 228f, 228f }),
                (typeof(DFGTurretComponent), "Aim", "AdaptBaseTurretHorizon", new[] { 197.6f }),
                (typeof(LocalLaserOneShot), "TickSkillLogic", "AdaptLocalLaserHorizon", new[] { 197.5f })
            };
            foreach (var (owner, name, transform, bounds) in rows)
            {
                MethodInfo method = owner.GetMethod(name);
                MethodInfo patch = typeof(ScaledGroundCombatPatches).GetMethod(transform,
                    BindingFlags.Static | BindingFlags.NonPublic);
                IList input = P5DysonUiTests.OriginalInstructions(method);
                var instructions = ((IEnumerable)patch.Invoke(null, new object[] { input, method })).Cast<object>().ToArray();
                Type instructionType = instructions[0].GetType();
                FieldInfo operand = instructionType.GetField("operand"), opcode = instructionType.GetField("opcode");
                var inserted = Enumerable.Range(2, instructions.Length - 2).Where(i =>
                    operand.GetValue(instructions[i]) is MethodInfo helper &&
                    helper.DeclaringType == typeof(ScaledGroundCombatPatches) && helper.Name == "RadiusOnFactory").ToArray();
                Check(instructions.Length == input.Count + bounds.Length * 2 && inserted.Length == bounds.Length,
                    name + " changes only the assigned radius reads");
                Check(inserted.Select(i => (float)operand.GetValue(instructions[i - 2])).SequenceEqual(bounds),
                    name + " uses each native bound in its expected order");
                OpCode factoryLoad = owner == typeof(LocalLaserOneShot) ? OpCodes.Ldloc_S : OpCodes.Ldarg_1;
                Check(inserted.All(i => (OpCode)opcode.GetValue(instructions[i - 1]) == factoryLoad),
                    name + " loads the verified factory source");
                var insertedSlots = inserted.SelectMany(i => new[] { i - 1, i }).ToHashSet();
                var retained = instructions.Where((_, i) => !insertedSlots.Contains(i));
                Check(retained.SequenceEqual(input.Cast<object>()), name + " retains every original instruction");
                input.Clear();
                try
                {
                    patch.Invoke(null, new object[] { input, method });
                    throw new InvalidOperationException(name + " accepted absent native pattern");
                }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
                {
                    Check(error.InnerException.Message.Contains(name), "reports affected target");
                }
            }
        }

        private static PlanetFactory TestFactory(float realRadius)
        {
            var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory,
                new PlanetData { radius = 200f, scale = realRadius / 200f, type = EPlanetType.Desert });
            return factory;
        }

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
    }
}
