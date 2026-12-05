using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class PlayerFleetNavigationTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("player fleet occlusion and steering distinguish members, an empty barycentre and planets",
                P5DysonUiTests.WithReferences(CentralMembers));
            run("native fleet orbit and fighter tick accept only verified patch anchors",
                P5DysonUiTests.WithReferences(NativeAnchors));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void OrbitSelection()
        {
            var giant = new PlanetData { id = 701, radius = 800, scale = 5 };
            var moon = new PlanetData { id = 732, radius = 200, uPosition = new VectorLF3(5200, 0, 0) };
            var host = new StarData { id = 7, planetCount = 2, planets = new[] { giant, moon } };
            var sector = Bare<SpaceSector>();
            sector.galaxy = new GalaxyData { starCount = 8, stars = new StarData[8] };
            sector.galaxy.stars[6] = host;
            sector.galaxy.stars[7] = new StarData
            {
                id = 8, planetCount = 1, planets = new[] { new PlanetData { id = 801, radius = 4000 } }
            };
            sector.galaxyAstros = new AstroData[900];
            sector.galaxyAstros[700] = new AstroData { uRot = Quaternion.identity, uRadius = 1200, id = 700 };
            sector.combatSpaceSystem = Bare<CombatSpaceSystem>();
            sector.combatSpaceSystem.fleets = new DataPool<FleetComponent> { buffer = new FleetComponent[2] };
            var craft = new CraftData { astroId = 700, fleetId = 1, pos = new VectorLF3(4100, 0, 0) };
            Check(sector.GetNearestPlanet(700, out double distance, ref craft.pos, true) == moon && distance == 1100,
                "stock nearest centre must be the moon");
            Check(FleetComponent.DetermineOrbitingAstro(sector, ref craft) == 0, "stock fleet misses the giant");
            Check(PlayerFleetNavigationPatches.SelectOrbitPlanet(host, craft.pos) == 701, "100-unit giant clearance qualifies");
            Check(PlayerFleetNavigationPatches.SelectOrbitPlanet(host, new VectorLF3(5500, 0, 0)) == 732,
                "100-unit clearance qualifies at a high moon slot");
            Check(PlayerFleetNavigationPatches.SelectOrbitPlanet(host, new VectorLF3(4600, 0, 0)) == 0,
                "moon exactly at radius plus 400 is out of range, and adjacent host is isolated");
            sector.combatSpaceSystem.fleets.buffer[1].target = new SkillTarget { astroId = 732 };
            Check(FleetComponent.DetermineOrbitingAstro(sector, ref craft) == 732, "native manual order precedes the replacement");
            sector.combatSpaceSystem.fleets.buffer[1].target = default;
            craft.pos = new VectorLF3(0, 0, 1500);
            giant.uPosition = new VectorLF3(-6000, 0, 0);
            Check(PlayerFleetNavigationPatches.SelectOrbitPlanet(host, craft.pos) == 0 &&
                FleetComponent.DetermineOrbitingAstro(sector, ref craft) == 700, "native star fallback still applies");
            host.planets[0] = moon;
            host.planets[1] = giant;
            giant.radius = moon.radius;
            giant.scale = 1;
            giant.uPosition = new VectorLF3(5400, 0, 0);
            Check(PlayerFleetNavigationPatches.SelectOrbitPlanet(host, new VectorLF3(5300, 0, 0)) == 701,
                "equal clearances prefer the lowest native astro ID");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CentralMembers()
        {
            var host = new StarData { id = 1, planetCount = 1 };
            MasterDesign design = MasterDesign.CreateCentralTemplate(2);
            var visual = new[] { Star(ESpectrType.G), Star(ESpectrType.M) };
            var contract = new CentralMultiStarContract(design, 12, visual.Select(star => new CentralStarMember(star)).ToArray());
            contract.SetPlanetLimits(0.9, 0.8);
            var system = new CentralMultiStarSystem(host, visual, contract);
            CentralStarKinematics members = system.Kinematics;
            members.Update(123);
            var astros = new AstroData[103];
            astros[100] = new AstroData { uRadius = 1000 };
            astros[101] = new AstroData { uPos = new VectorLF3(0, 0, 12000), uRadius = 200 };
            VectorLF3 axis = (members.Positions[1] - members.Positions[0]).normalized;
            VectorLF3 across = VectorLF3.Cross(axis, new VectorLF3(0, 1, 0)).normalized;
            VectorLF3 offset = across * 2500;
            VectorLF3 at = members.Positions[0];
            VectorLF3 target = at + offset;
            Check(PlayerFleetNavigationPatches.IsOccluded(host, members, astros, at - offset, target), "member clips the ray");
            Check(PlayerFleetNavigationPatches.TrySteer(host, members, astros, at - offset, offset * 2, 300, 0,
                ref target), "steering detects the offset stellar member");
            Check(!PlayerFleetNavigationPatches.IsOccluded(host, members, astros, -offset, offset), "the barycentre is empty");
            Check(PlayerFleetNavigationPatches.IsOccluded(host, members, astros, new VectorLF3(0, 0, 10000),
                new VectorLF3(0, 0, 14000)), "planet retains native occlusion");
            VectorLF3 fast = at + across * 16000;
            VectorLF3 start = at - across * 16000;
            Check(CentralDarkFogObstacles.KeepOutside(members, start, ref fast) &&
                !CentralDarkFogObstacles.IntersectsStep(start, fast, at, members.NextPositions[0], members.OccupiedRadii[0]),
                "one tick of fast movement cannot tunnel through a member");
        }

        private static StarData Star(ESpectrType spectrum) => new StarData
        {
            seed = 73, type = EStarType.MainSeqStar, spectr = spectrum,
            radius = 0.75f, mass = 1, luminosity = 1, lightBalanceRadius = 1,
            habitableRadius = 1, orbitScaler = 1, dysonRadius = 0.28f
        };

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeAnchors()
        {
            Check(typeof(FleetComponent).Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"),
                "tests must use the supported DSP assembly");
            CheckRewrite(typeof(FleetComponent).GetMethod(nameof(FleetComponent.DetermineOrbitingAstro)),
                "RewriteOrbitSelection", "SelectPlanetForFleet");
            CheckRewrite(typeof(CombatSpaceSystem).GetMethod(nameof(CombatSpaceSystem.GameTick)),
                "RewriteUnitStep", "BeginUnitStep", "LimitUnitStep");
        }

        private static void CheckRewrite(MethodInfo target, string name, params string[] expected)
        {
            IList stock = P5DysonUiTests.OriginalInstructions(target);
            FieldInfo operand = stock[0].GetType().GetField("operand");
            var emit = new DynamicMethod("FleetNavigationShape", typeof(void), Type.EmptyTypes).GetILGenerator();
            foreach (LocalVariableInfo local in target.GetMethodBody().LocalVariables) emit.DeclareLocal(local.LocalType, local.IsPinned);
            MethodInfo transform = typeof(PlayerFleetNavigationPatches).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
            var patched = (IEnumerable)transform.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
                new object[] { stock, target, emit }, null);
            string[] injected = patched.Cast<object>().Select(instruction => operand.GetValue(instruction)).OfType<MethodInfo>()
                .Where(method => method.DeclaringType == typeof(PlayerFleetNavigationPatches)).Select(method => method.Name).ToArray();
            Check(injected.SequenceEqual(expected), "unexpected fleet navigation calls in " + target.Name);
        }

        private static T Bare<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        private static void Check(bool assertion, string detail)
        {
            if (!assertion) throw new InvalidOperationException(detail);
        }
    }
}
