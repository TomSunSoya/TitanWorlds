using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class SurfaceContactTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("stock trash contact deletes the 3x rocky witness at shell 600.35 and lands the 2.5x control",
                P5DysonUiTests.WithReferences(StockDebrisWitness));
            run("ground contact keeps relative altitude, rocky and giant outcomes, and legacy moon drops",
                P5DysonUiTests.WithReferences(RelativeSurface));
            run("explosive vegetation damage uses the impact planet and the native strict 25-unit ceiling",
                P5DysonUiTests.WithReferences(VegetationBlastBand));
            run("surface contact IL rewrites exact native consumers and preserves A4 bomb relay bounds",
                P5DysonUiTests.WithReferences(NativeSites));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StockDebrisWitness()
        {
            var system = (TrashSystem)RuntimeHelpers.GetUninitializedObject(typeof(TrashSystem));
            var astros = new AstroData[133];
            astros[100] = new AstroData { id = 100, type = EAstroType.Star, uRadius = 1200 };
            var center = new VectorLF3(20000, 0, 0);
            foreach (float radius in new[] { 200f, 500f, 600f, 1000f })
            {
                astros[101] = new AstroData
                {
                    id = 101, type = EAstroType.Planet, uRadius = radius, uPos = center, uPosNext = center,
                    uRot = Quaternion.identity, uRotNext = Quaternion.identity
                };
                var trash = new TrashData { nearStarId = 100, life = 120, uPos = center + new VectorLF3(radius + 0.2, 0, 0) };
                bool vanillaKeeps = system.Gravity(ref trash, astros, 1d / 60d, 100, 0, 0, null);
                Assert(vanillaKeeps == (radius < 600) && trash.landPlanetId == (radius < 600 ? 101 : 0),
                    "stock Gravity outcome for radius " + radius);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RelativeSurface()
        {
            foreach (float radius in new[] { 100f, 200f, 500f, 600f, 1000f })
            {
                var rock = new PlanetData { id = 101, radius = radius, scale = 1, type = EPlanetType.Desert };
                Assert(SurfaceContactPatches.SurfaceThreshold(800, radius, rock) == radius + 600, "flight ownership and gravity boost");
                Assert(SurfaceContactPatches.SurfaceThreshold(210, radius, rock) == radius + 10, "terrain sampling gate");
                Assert(SurfaceContactPatches.SurfaceThreshold(200, radius, rock) == radius &&
                    SurfaceContactPatches.SurfaceThreshold(250, radius, rock) == radius + 50, "ground weapon gates");
                Assert(SurfaceContactPatches.AllowsTerrainContact(radius + 0.35, rock), "rock shell retains native bounce and item lifetime");
                Assert(SurfaceContactPatches.DropFloor(170, rock) == Math.Min(170, radius - 30), "legacy moon guard");
            }
            var giant = new PlanetData { radius = 80, scale = 50, type = EPlanetType.Gas };
            Assert(SurfaceContactPatches.SurfaceThreshold(800, 4000, giant) == 800 &&
                SurfaceContactPatches.SurfaceThreshold(210, 4000, giant) == 210 &&
                !SurfaceContactPatches.AllowsTerrainContact(4000.35, giant), "giants retain stock flight and dissipate on contact");
            Assert(!SurfaceContactPatches.AllowsTerrainContact(800, null) &&
                SurfaceContactPatches.AllowsTerrainContact(500, null), "missing astro type uses stock contact fallback");
            Assert(!SurfaceContactPatches.HasRockyFactory(null, 232), "unloaded or missing sector cannot enter ground target scan");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VegetationBlastBand()
        {
            var planets = new[] { 100f, 200f, 1000f }.Select((radius, index) =>
                new PlanetData { id = 101 + index, type = EPlanetType.Desert, radius = radius, scale = 1f }).ToArray();
            var sector = (SpaceSector)RuntimeHelpers.GetUninitializedObject(typeof(SpaceSector));
            sector.galaxy = new GalaxyData { stars = new[] { new StarData { planets = planets } } };
            var skills = (SkillSystem)RuntimeHelpers.GetUninitializedObject(typeof(SkillSystem));
            skills.sector = sector;
            foreach (var planet in planets)
            {
                float radius = planet.realRadius;
                float ceiling = SurfaceContactPatches.BombAltitude(225f, skills, planet.id);
                Assert(radius + 0.35f < ceiling && radius + 24.99f < ceiling && ceiling == radius + 25f,
                    "vegetation ceiling for astro " + planet.id);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeSites()
        {
            const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly;
            var checks = new[]
            {
                (typeof(TrashSystem), nameof(TrashSystem.AddTrashOnPlanet), "AdaptTrashSpawn", new[] { "DropFloor" }),
                (typeof(TrashSystem), nameof(TrashSystem.AddTrashFromGroundEnemy), "AdaptTrashSpawn", new[] { "DropFloor" }),
                (typeof(TrashSystem), nameof(TrashSystem.AddTrash), "AdaptTrashSpawn", new[] { "DropFloor" }),
                (typeof(TrashSystem), nameof(TrashSystem.Gravity), "AdaptFlight",
                    new[] { "SurfaceThreshold", "SurfaceThreshold", "SurfaceThreshold", "AllowsTerrainContact" }),
                (typeof(Bomb_Explosive), nameof(Bomb_Explosive.BombFactoryObjects), "AdaptGroundImpact",
                    new[] { "BombAltitude", "BombAltitude", "HasRockyFactory", "BombAltitude" }),
                (typeof(Bomb_Explosive), nameof(Bomb_Explosive.TickSkillLogic), "AdaptFlight", BombFlightCalls()),
                (typeof(Bomb_EMCapsule), nameof(Bomb_EMCapsule.TickSkillLogic), "AdaptFlight", BombFlightCalls()),
                (typeof(Bomb_Liquid), nameof(Bomb_Liquid.TickSkillLogic), "AdaptFlight", BombFlightCalls()),
                (typeof(PlayerAction_Combat), "CalculateBombCurvePoints", "AdaptFlight",
                    new[] { "SurfaceThreshold", "SurfaceThreshold", "SurfaceThreshold" })
            };
            foreach (var (type, member, transform, expected) in checks)
            {
                MethodInfo method = type.GetMethod(member, declared);
                IList original = P5DysonUiTests.OriginalInstructions(method);
                FieldInfo field = original[0].GetType().GetField("operand");
                if (member == nameof(Bomb_Explosive.TickSkillLogic))
                {
                    MethodInfo relay = typeof(ScaledDarkFogPatches).GetMethod("AdaptBombGeometry",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    IEnumerable relayInstructions = (IEnumerable)relay.Invoke(null, new object[] { original, method });
                    original = (IList)relayInstructions;
                }
                MethodInfo patch = typeof(SurfaceContactPatches).GetMethod(transform, BindingFlags.Static | BindingFlags.NonPublic);
                var after = ((IEnumerable)patch.Invoke(null, new object[] { original, method })).Cast<object>().ToArray();
                MethodInfo[] calls = after.Select(c => field.GetValue(c)).OfType<MethodInfo>().ToArray();
                string[] own = calls.Where(c => c.DeclaringType == typeof(SurfaceContactPatches) && c.Name != "Planet")
                    .Select(c => c.Name).ToArray();
                Assert(own.SequenceEqual(expected), type.Name + "." + member + " patch anchors");
                if (member == nameof(Bomb_Explosive.TickSkillLogic))
                    Assert(calls.Count(c => c.DeclaringType == typeof(ScaledDarkFogPatches) && c.Name == "BombRelayRadius") ==
                        (type == typeof(Bomb_Explosive) ? 2 : 1), type.Name + " still uses the R+70 relay band");
            }

            static string[] BombFlightCalls() => new[] { "BombAltitude", "BombAltitude", "HasRockyFactory",
                "SurfaceThreshold", "SurfaceThreshold", "SurfaceThreshold", "AllowsTerrainContact" };
        }

        private static void Assert(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }
    }
}
