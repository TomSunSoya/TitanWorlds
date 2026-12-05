using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class Rev2WeaponAndOrbitTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("continuous laser, local projectile and pit anchor follow their owning factory radius",
                P5DysonUiTests.WithReferences(FactoryGeometry));
            run("stock ejector misses high slots and checks beyond the selected insertion point",
                P5DysonUiTests.WithReferences(EjectorCounterexamples));
            run("ejector finite path includes the two endpoints and respects host ownership",
                P5DysonUiTests.WithReferences(EjectorGeometry));
            run("revision 2 weapon, pit and ejector changes match the shipped CIL",
                P5DysonUiTests.WithReferences(ExactIl));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FactoryGeometry()
        {
            PlanetFactory small = Factory(200f), large = Factory(1000f);
            SkillSystem skills = Bare<SkillSystem>();
            skills.astroFactories = new PlanetFactory[203];
            skills.astroFactories[101] = small;
            skills.astroFactories[202] = large;
            Check(LocalWeaponGeometryPatches.LaserRadius(198.5f, skills, 101) == 198.5f &&
                LocalWeaponGeometryPatches.LaserRadius(198.5f, skills, 202) == 998.5f, "beam factory selection");
            Vector3 origin = new Vector3(-60, 998, 0), direction = new Vector3(1, 0, 0), center = Vector3.zero;
            Check(!Phys.RayCastSphere(ref origin, ref direction, 120, ref center, 198.5f, out _) &&
                Phys.RayCastSphere(ref origin, ref direction, 120, ref center,
                    LocalWeaponGeometryPatches.LaserRadius(198.5f, skills, 202), out _), "stock beam misses the large horizon");
            float deep = 997.25f * 997.25f, shallow = 997.75f * 997.75f;
            float threshold = LocalWeaponGeometryPatches.ProjectileThreshold(39006.25f, large);
            Check(deep >= 39006.25f && deep < threshold && shallow >= threshold &&
                LocalWeaponGeometryPatches.ProjectileThreshold(39006.25f, small) == 39006.25f, "projectile retires below the recovered inset only");
            Check(EnemyPitAnchorPatch.ResolveRadius(201f, small) == 201f &&
                EnemyPitAnchorPatch.ResolveRadius(201f, large) == 1001f, "one unit above the owning surface");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EjectorCounterexamples()
        {
            (StarData star, AstroData[] astros) = System();
            var origin = new VectorLF3(10000, 0, 0);
            var target = new VectorLF3(0, 0, 10000);
            VectorLF3 along = (target - origin).normalized;
            double length = (target - origin).magnitude;
            astros[101].uPos = origin;
            astros[101].uRot = new Quaternion(0.38268343f, 0f, 0f, 0.9238795f);
            var swarm = Bare<DysonSwarm>();
            swarm.starData = star;
            swarm.orbitCursor = 2;
            swarm.orbits = new SailOrbit[2];
            swarm.orbits[1] = new SailOrbit { id = 1, enabled = true, radius = 10000, up = new Vector3(0, 1, 0) };
            var ejector = new EjectorComponent { id = 1, entityId = 1, planetId = 101, orbitId = 1, runtimeOrbitId = 1,
                findingOrbitId = 1, bulletCount = 1, chargeSpend = 12000000, coldSpend = 12000000, localRot = Quaternion.identity };
            EjectorComponent.ETargetState Native()
            {
                EjectorComponent fixture = ejector;
                fixture.InternalUpdate(1, 1, swarm, astros, new AnimData[2], new int[1]);
                return fixture.targetState;
            }

            astros[104] = new AstroData { uRadius = 200, uPos = (origin + target) * 0.5 };
            Check(Native() == EjectorComponent.ETargetState.OK &&
                EjectorObstructionPatch.IsBlocked(star, astros, 101, origin, along, length), "#104 crosses the segment after #103");
            astros[104] = default;
            astros[102] = new AstroData { uRadius = 200, uPos = target + along * 400 };
            Check(Native() == EjectorComponent.ETargetState.Blocked &&
                !EjectorObstructionPatch.IsBlocked(star, astros, 101, origin, along, length), "#102 is beyond the insertion point and its margin");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EjectorGeometry()
        {
            (StarData star, AstroData[] astros) = System();
            VectorLF3 start = new VectorLF3(0, 0, 0);
            VectorLF3 direction = new VectorLF3(1, 0, 0);
            bool Blocked() => EjectorObstructionPatch.IsBlocked(star, astros, 101, start, direction, 1000);
            void Place(int id, double x, double y) => astros[id] = new AstroData { uRadius = 200, uPos = new VectorLF3(x, y, 0) };
            Place(101, 0, 0);
            Place(201, 500, 0);
            Check(!Blocked(), "source and adjacent host omitted");
            Place(132, 500, 320);
            Check(Blocked(), "high-slot tangency included");
            Place(132, 500, 320.01);
            Check(!Blocked(), "outside tangent passes");
            Place(132, 1319, 0);
            Check(Blocked(), "beyond-center sphere reaches the insertion endpoint");
            Place(132, 1321, 0);
            Check(!Blocked(), "fully behind insertion point passes");
            Place(132, -319, 0);
            Check(Blocked(), "sphere crossing the muzzle endpoint blocks");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactIl()
        {
            var targets = new[]
            {
                (typeof(LocalLaserContinuous), "TickSkillLogic", typeof(LocalWeaponGeometryPatches), "ContinuousLaser", "LaserRadius", 1),
                (typeof(LocalGeneralProjectile), "TickSkillLogic", typeof(LocalWeaponGeometryPatches), "Projectile", "ProjectileThreshold", 1),
                (typeof(UIEnemyBriefInfo), "_OnUpdate", typeof(EnemyPitAnchorPatch), "Rewrite", "AnchorRadius", 1),
                (typeof(EjectorComponent), "InternalUpdate", typeof(EjectorObstructionPatch), "Rewrite", "IsBlocked", 2)
            };
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            foreach (var (type, name, patch, rewrite, hook, count) in targets)
            {
                MethodInfo target = type.GetMethod(name, flags);
                IList native = P5DysonUiTests.OriginalInstructions(target);
                FieldInfo operand = native[0].GetType().GetField("operand");
                var result = ((IEnumerable)patch.GetMethod(rewrite, flags).Invoke(null, BindingFlags.DoNotWrapExceptions,
                    null, new object[] { native, target }, null)).Cast<object>().ToArray();
                Check(result.Count(i => operand.GetValue(i) is MethodInfo method && method.DeclaringType == patch && method.Name == hook) == count,
                    name + " verifies its exact native hook count");
            }
        }

        private static (StarData, AstroData[]) System()
        {
            var star = new StarData { id = 1, planetCount = 5, planets = new PlanetData[5] };
            int[] ids = { 101, 102, 104, 132, 201 };
            for (int i = 0; i < ids.Length; i++) star.planets[i] = new PlanetData { id = ids[i], radius = 200f };
            return (star, new AstroData[204]);
        }

        private static PlanetFactory Factory(float radius)
        {
            PlanetFactory factory = Bare<PlanetFactory>();
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory,
                new PlanetData { radius = radius, scale = 1f, type = EPlanetType.Desert });
            return factory;
        }

        private static T Bare<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
