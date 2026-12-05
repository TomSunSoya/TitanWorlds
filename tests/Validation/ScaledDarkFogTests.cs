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
    internal static class ScaledDarkFogTests
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        internal static void Register(Action<string, Action> run)
        {
            ScaledGroundCombatTests.Register(run);
            SurfaceContactTests.Register(run);
            run("relay and carrier hold the native clearance across all rocky multipliers and vanilla fallback",
                P5DysonUiTests.WithReferences(RelayHeights));
            run("expanded relay uses exact dense obstacle checks across the native 150/151 threshold",
                P5DysonUiTests.WithReferences(LandingQueries));
            run("scaled native marker, departure, landing and weapon patch locations each match exactly",
                P5DysonUiTests.WithReferences(ExactScaledPatchSites));
            run("native relay and weapons scan through planet 32 within one host",
                P5DysonUiTests.WithReferences(ExactCombatWindowSites));
            run("failed combat scan identifies the exact unavailable consumer",
                P5DysonUiTests.WithReferences(CombatFailureScope));
            ScaledLancerFacilityTests.Register(run);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RelayHeights()
        {
            for (int steps = 2; steps <= 10; steps++)
            {
                var planet = new PlanetData { radius = 200f, scale = steps * 0.5f, type = EPlanetType.Desert };
                float expected = planet.realRadius + 70f;
                Near(ScaledDarkFogPatches.RelayHoverRadius(planet), expected, "natural and marked hover radius");
                Near(ScaledDarkFogPatches.CarrierDepartureRadius(planet), expected + 70f, "carrier departure");
                foreach (Vector3 radial in new[] { new Vector3(1, 0, 0), new Vector3(2, 15, -1).normalized })
                {
                    Vector3 marked = radial * planet.realRadius;
                    marked *= ScaledDarkFogPatches.RelayHoverRadius(planet) / marked.magnitude;
                    Near(marked.magnitude, expected, "marked equatorial or high-latitude physical target");
                }
            }
            var giant = new PlanetData { radius = 80f, scale = 50f, type = EPlanetType.Gas };
            Near(ScaledDarkFogPatches.RelayHoverRadius(giant), 270, "no relay geometry change on giants");
            Near(ScaledDarkFogPatches.RelayHoverRadius(null), 270, "missing native target");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LandingQueries()
        {
            var stock = new PlanetData { radius = 200, scale = 1, type = EPlanetType.Desert };
            var large = new PlanetData { radius = 200, scale = 2.5f, type = EPlanetType.Desert };
            Check(150 <= ScaledDarkFogPatches.LandingScanLimit(stock) &&
                151 > ScaledDarkFogPatches.LandingScanLimit(stock), "stock preserves both branches");
            Check(150 <= ScaledDarkFogPatches.LandingScanLimit(large) &&
                151 <= ScaledDarkFogPatches.LandingScanLimit(large), "all enlarged factories use the native dense branch");
            // Frozen native bucket-map witness. The absolute coordinate is inserted
            // in bucket 280. The query row's distance for 280 is 2020 cm, outside
            // the original 20.1 m loop, although the radial erasure condition holds.
            float shell = large.realRadius + 0.2f;
            var target = new Vector3(-152.72443f, -472.52994f, -59.92287f);
            var obstacle = new Vector3(-189.55005f, -522.36598f, -70.91259f);
            Check((obstacle.normalized * shell - target).magnitude < 20.1f &&
                (obstacle - target).magnitude > 20.1f, "raw insertion and projected erasure differ");
            var simple = new SimpleHash();
            simple.InitHashBits(42, 496, 0);
            Check(!simple.MaskPass(SimpleHash.GenerateHashMask(-0.25f, 496, 0, 1)), "native single-span mask misses a nearby obstacle");
            Check(simple.MaskPass(SimpleHash.GenerateHashMask(-0.25f, 496, 0,
                ScaledDarkFogPatches.NaturalSearchCellSpan(large))), "two spans retain all <=43 m candidates");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactScaledPatchSites()
        {
            Check(typeof(DFRelayComponent).Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"),
                "native test target is the audited DSP assembly");
            Type relay = typeof(DFRelayComponent), lancer = typeof(EnemyUnitComponent);
            var targets = new[]
            {
                (relay, "SearchTargetPlaceProcess", "AdaptRelayGeometry", 2, 1),
                (relay, "RelaySailLogic", "AdaptRelayGeometry", 1, 1),
                (relay, "CarrierSailLogic", "AdaptRelayGeometry", 3, 1),
                (relay, "CheckLandCondition", "AdaptRelayGeometry", 1, 1),
                (relay, "EraseLandingObstacles", "AdaptRelayGeometry", 1, 1),
                (typeof(Bomb_EMCapsule), "TickSkillLogic", "AdaptBombGeometry", 1, 3),
                (typeof(Bomb_Explosive), "TickSkillLogic", "AdaptBombGeometry", 2, 3),
                (typeof(Bomb_Liquid), "TickSkillLogic", "AdaptBombGeometry", 1, 3),
                (typeof(Bomb_EMCapsule), "BombFactoryObjects", "AdaptBombGeometry", 2, 3),
                (lancer, "ApproachToTargetPoint_SLancer", "AdaptLancerTarget", 1, 2),
                (lancer, "Attack_SLancer", "AdaptLancerTarget", 1, 2),
                (lancer, "RunBehavior_OrbitTarget_SLancer", "AdaptLancerTarget", 1, 2)
            };
            foreach (var (type, target, transform, changed, size) in targets)
            {
                MethodInfo method = type.GetMethod(target, Declared);
                IList code = P5DysonUiTests.OriginalInstructions(method);
                int before = code.Count;
                MethodInfo transpiler = typeof(ScaledDarkFogPatches).GetMethod(transform, Static);
                var after = InvokeTransform(transpiler, code, method);
                Check(after.Length - before == changed * size, target + " selects only the expected anchor count");
                Check(after.Count(c => c.Operand is MethodInfo called && called.DeclaringType == typeof(ScaledDarkFogPatches)) == changed,
                    target + " inserts the assigned replacement calls");
                if (target is "CheckLandCondition" or "EraseLandingObstacles")
                    Check(after.Count(c => c.Op == OpCodes.Ldc_R4 && Equals(c.Operand, 270f)) == 3,
                        target + " preserves all three native hash coordinates");

                var original = P5DysonUiTests.OriginalInstructions(method);
                original.Clear();
                try
                {
                    InvokeTransform(transpiler, original, method);
                    throw new InvalidOperationException(target + " accepted a missing native anchor");
                }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
                {
                    Check(error.InnerException.Message.Contains(target), "failed native check identifies the exact consumer");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactCombatWindowSites()
        {
            Type player = typeof(PlayerAction_Combat);
            var targets = new[]
            {
                (typeof(DFRelayComponent), "SetCarrierRealized", 10, 33, false),
                (typeof(GeneralProjectile), "TickSkillLogic", 8, 32, true),
                (typeof(GeneralExpImpProjectile), "TickSkillLogic", 8, 32, true),
                (typeof(SpaceLaserOneShot), "TickSkillLogic", 8, 32, true),
                (typeof(GeneralMissile), "TickSkillLogic", 8, 32, true),
                (typeof(Bomb_EMCapsule), "TickSkillLogic", 8, 32, true),
                (typeof(Bomb_Explosive), "TickSkillLogic", 8, 32, true),
                (typeof(Bomb_Liquid), "TickSkillLogic", 8, 32, true),
                (player, "CalculateBombCurvePoints", 8, 32, true),
                (player, "CanAttackHatredTarget", 8, 33, false),
                (player, "SearchTarget", 8, 33, false),
                (player, "SearchTargetManually", 8, 33, false)
            };
            Type widening = typeof(CountConsumerPatches).GetNestedType("WidenTranspiler", BindingFlags.NonPublic);
            MethodInfo record = widening.GetMethod("Record", Static), transform = widening.GetMethod("Transform", Static);
            foreach (var (type, target, oldLimit, newLimit, inclusive) in targets)
            {
                MethodInfo method = type.GetMethod(target, Declared);
                IList code = P5DysonUiTests.OriginalInstructions(method);
                var before = Snapshot(code);
                record.Invoke(null, new object[] { method, 1, oldLimit, newLimit, false });
                var after = InvokeTransform(transform, code, method);
                int[] changed = Enumerable.Range(0, before.Length).Where(i => before[i] != after[i]).ToArray();
                Check(after.Length == before.Length && changed.Length == 1, type.Name + "." + target + " exact window");
                int index = changed[0];
                Check((sbyte)after[index].Operand == newLimit, target + " widened bound");
                OpCode branch = after.Skip(index + 2).Take(8).Select(c => c.Op).First(IsWindowBranch);
                Check(inclusive == (branch == OpCodes.Ble || branch == OpCodes.Ble_S), target + " inclusive or exclusive loop");
                int[] ids = Enumerable.Range(200 + (inclusive ? 1 : 0), newLimit).ToArray();
                Check(new[] { 208, 209, 210, 218, 232 }.All(ids.Contains) && !ids.Contains(233) && !ids.Contains(300),
                    target + " iterates final planet and does not read next host");
                record.Invoke(null, new object[] { method, 2, oldLimit, newLimit, false });
                IList wrong = P5DysonUiTests.OriginalInstructions(method);
                Check(Snapshot(wrong).SequenceEqual(InvokeTransform(transform, wrong, method)), target + " refuses partial transform");
            }
        }

        private static bool IsWindowBranch(OpCode op) =>
            op == OpCodes.Blt || op == OpCodes.Blt_S || op == OpCodes.Ble || op == OpCodes.Ble_S;

        private static void CombatFailureScope()
        {
            var optional = new CountConsumerPatches.Result { Name = "UISpaceGuide.CheckVisible", Detail = "test mismatch" };
            var essential = new CountConsumerPatches.Result { Name = "DFRelayComponent.SetCarrierRealized",
                RequiredForCombat = true, Detail = "test mismatch" };
            Check(CountConsumerPatches.DescribeCombatFailure(new[] { optional }) == null, "an independent UI failure does not gate combat");
            string diagnostic = CountConsumerPatches.DescribeCombatFailure(new[] { essential, optional });
            Check(diagnostic.Contains(essential.Name) && !diagnostic.Contains(optional.Name), "only required failed targets reported");
        }

        private static (OpCode Op, object Operand)[] InvokeTransform(MethodInfo transform, IList original, MethodInfo native) =>
            Snapshot(((IEnumerable)transform.Invoke(null, new object[] { original, native })).Cast<object>().ToList());

        private static (OpCode Op, object Operand)[] Snapshot(IList code)
        {
            if (code.Count == 0) return Array.Empty<(OpCode, object)>();
            FieldInfo opcode = code[0].GetType().GetField("opcode"), operand = code[0].GetType().GetField("operand");
            return code.Cast<object>().Select(c => ((OpCode)opcode.GetValue(c), operand.GetValue(c))).ToArray();
        }

        private static void Near(double actual, double expected, string reason) =>
            Check(Math.Abs(actual - expected) < 0.001, reason);

        private static void Check(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }
    }
}
