using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralDarkFogObstacleTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("Dark Fog swept test catches endpoint-clear transit and a moving member", P5DysonUiTests.WithReferences(Swept));
            run("Dark Fog member response slides a crossing without changing a clear path",
                P5DysonUiTests.WithReferences(Avoidance));
            run("Dark Fog moving-obstacle math is independent across concurrent callers",
                P5DysonUiTests.WithReferences(ParallelAgreement));
            run("Dark Fog native logistics, visibility and attack-ship hooks match the supported assembly",
                P5DysonUiTests.WithReferences(RewriteExactMethods));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Swept()
        {
            VectorLF3 left = new VectorLF3(-16000, 0, 0);
            VectorLF3 right = new VectorLF3(16000, 0, 0);
            VectorLF3 zero = VectorLF3.zero;
            Check(CentralDarkFogObstacles.IntersectsStep(left, right, zero, zero, 1200), "high-speed transit crosses at mid-tick");
            Check(CentralDarkFogObstacles.IntersectsStep(zero, zero, left, right, 1200), "moving member crosses a stationary ship");
            Check(!CentralDarkFogObstacles.IntersectsStep(left, right, left + new VectorLF3(0, 1300, 0),
                right + new VectorLF3(0, 1300, 0), 1200), "two parallel world tracks remain separated at matching times");
            Check(!CentralDarkFogObstacles.IntersectsStep(left, right, zero, zero, 0), "zero radius remains a point");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Avoidance()
        {
            VectorLF3 from = new VectorLF3(-16000, 0, 0);
            VectorLF3 to = new VectorLF3(16000, 0, 0);
            VectorLF3 center = VectorLF3.zero;
            VectorLF3 next = new VectorLF3(60, -80, 0);
            Check(CentralDarkFogObstacles.LimitStep(from, ref to, center, next, 1200),
                "an entry gets a safe projected endpoint");
            Check(!CentralDarkFogObstacles.IntersectsStep(from, to, center, next, 1200),
                "the entire corrected relative segment remains outside");
            VectorLF3 headOn = new VectorLF3(1500, 0, 0);
            Check(CentralDarkFogObstacles.LimitStep(from, ref headOn, center, center, 1200) && headOn.y > 0,
                "a head-on ship receives a deterministic lateral direction");
            VectorLF3 miss = new VectorLF3(16000, 5000, 0);
            VectorLF3 unchanged = miss;
            Check(!CentralDarkFogObstacles.LimitStep(new VectorLF3(-16000, 5000, 0), ref miss, center, next, 1200) &&
                miss == unchanged, "clear path preserves the stock endpoint exactly");
            VectorLF3 inside = new VectorLF3(0, 0, 1);
            Check(CentralDarkFogObstacles.LimitStep(center, ref inside, center, next, 1200) &&
                (inside - next).magnitude > 1200, "restored inside point exits the member");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ParallelAgreement()
        {
            var serial = new (bool Limit, VectorLF3 End)[1024];
            (bool Limit, VectorLF3 End) Simulate(int i)
            {
                double offset = i * 18347.0;
                VectorLF3 center = new VectorLF3(offset, 0, 0);
                VectorLF3 next = center + new VectorLF3(60, i % 16, 0);
                VectorLF3 start = center + new VectorLF3(-16000, i % 2 == 0 ? 0 : 700, 0);
                VectorLF3 end = center + new VectorLF3(16000, i % 2 == 0 ? 0 : 700, 0);
                bool changed = CentralDarkFogObstacles.LimitStep(start, ref end, center, next, i % 2 == 0 ? 1200 : 300);
                return (changed, end);
            }

            for (int i = 0; i < serial.Length; i++) serial[i] = Simulate(i);
            Parallel.For(0, serial.Length, i =>
            {
                var independent = Simulate(i);
                Check(independent.Limit == serial[i].Limit && independent.End == serial[i].End,
                    "an adjacent group does not alter this group's trajectory");
            });
            Check(serial.Any(result => result.Limit) && serial.Any(result => !result.Limit), "positive and negative paths");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RewriteExactMethods()
        {
            Check(typeof(DFRelayComponent).Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"),
                "reference uses exact DSP assembly");
            var targets = new[]
            {
                (typeof(DFRelayComponent).GetMethod(nameof(DFRelayComponent.RelaySailLogic)), "KeepRelayOutside"),
                (typeof(DFRelayComponent).GetMethod(nameof(DFRelayComponent.CarrierSailLogic)), "KeepCarrierOutside"),
                (typeof(DFTinderComponent).GetMethod(nameof(DFTinderComponent.TinderSailLogic)), "KeepTinderOutside"),
                (typeof(DFRelayComponent).GetMethod(nameof(DFRelayComponent.SetCarrierRealized)), "KeepRealizedCarrierOutside"),
                (typeof(EnemyUnitComponent).GetMethod(nameof(EnemyUnitComponent.SeekToHive_Space)), "KeepAssaultOutside"),
                (typeof(EnemyUnitComponent).GetMethod(nameof(EnemyUnitComponent.SeekToTargetPoint_Space)), "KeepAssaultOutside"),
                (typeof(EnemyUnitComponent).GetMethod("CheckVisible", BindingFlags.NonPublic | BindingFlags.Instance), "FirstPlanetWhenGrouped"),
                (typeof(EnemyUnitComponent).GetMethod(nameof(EnemyUnitComponent.RunBehavior_Engage_SLancer)), "KeepEngagementOutside")
            };
            MethodInfo transform = typeof(CentralDarkFogObstacles).GetMethod("Transform", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (var (target, hook) in targets)
            {
                IList original = P5DysonUiTests.OriginalInstructions(target);
                FieldInfo operand = original[0].GetType().GetField("operand");
                var emit = new DynamicMethod("DarkFogVerifiedTranspile", typeof(void), Type.EmptyTypes).GetILGenerator();
                foreach (LocalVariableInfo local in target.GetMethodBody().LocalVariables)
                    emit.DeclareLocal(local.LocalType, local.IsPinned);
                var patched = (IEnumerable)transform.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                    new object[] { original, target, emit }, null);
                string[] injected = patched.Cast<object>().Select(instruction => operand.GetValue(instruction))
                    .OfType<MethodInfo>().Where(method => method.DeclaringType == typeof(CentralDarkFogObstacles))
                    .Select(method => method.Name).ToArray();
                string[] expected = hook switch
                {
                    "KeepRealizedCarrierOutside" => new[] { "ReadRealizationRadius", hook },
                    "FirstPlanetWhenGrouped" => new[] { hook },
                    "KeepEngagementOutside" => new[] { "EngagementStarForce", hook },
                    _ => new[] { "PrepareSteeringStar", "ReadSteeringObstacle", "ReadSteeringObstacle", "ReadSteeringObstacle", hook }
                };
                Check(injected.SequenceEqual(expected), "only verified stellar obstacle calls added in " + target.Name);
            }
        }

        private static void Check(bool result, string detail)
        {
            if (!result) throw new InvalidOperationException(detail);
        }
    }
}
