using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.Api;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralApiTests
    {
        private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

        internal static void Register(Action<string, Action> run)
        {
            run("api positions equal the kinematics at every tick and clamp negative ticks",
                P5DysonUiTests.WithReferences(Positions));
            run("api positions use the host position captured at registration", P5DysonUiTests.WithReferences(CapturedHostPosition));
            run("api lists hosts and the live member records, and takes over one system only",
                P5DysonUiTests.WithReferences(Listing));
            run("api generated count ignores stars appended after generation",
                P5DysonUiTests.WithReferences(GeneratedCount));
            run("taking over restores the native sphere luminosity and keeps the other systems",
                P5DysonUiTests.WithReferences(SphereLuminosity));
        }

        private static (GalaxyData Galaxy, CentralMultiStarSystem A, CentralMultiStarSystem B) Galaxy()
        {
            var galaxy = new GalaxyData { starCount = 3, stars = new StarData[3] };
            StarData a = new StarData { id = 2, index = 1, galaxy = galaxy, uPosition = new VectorLF3(4.8e6, 0, 0) };
            StarData b = new StarData { id = 3, index = 2, galaxy = galaxy, uPosition = new VectorLF3(0, 0, 4.8e6) };
            galaxy.stars[0] = new StarData { id = 1, index = 0, galaxy = galaxy };
            galaxy.stars[1] = a;
            galaxy.stars[2] = b;
            CentralMultiStarSystem first = Binary(a, 0.2f), second = Binary(b, 0.6f);
            CentralMultiStarRuntime.Register(galaxy, second);
            CentralMultiStarRuntime.Register(galaxy, first);
            return (galaxy, first, second);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CapturedHostPosition()
        {
            var (galaxy, a, _) = Galaxy();
            var before = new VectorLF3[2];
            CentralSystems.Positions(galaxy, 2, 900, before);
            a.Host.uPosition = new VectorLF3(1e7, 2e7, 3e7);
            var after = new VectorLF3[2];
            CentralSystems.Positions(galaxy, 2, 900, after);
            Check(after[0] == before[0] && after[1] == before[1], "moving the host record afterwards changes nothing");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Positions()
        {
            var (galaxy, a, _) = Galaxy();
            var into = new VectorLF3[2];
            foreach (long tick in new long[] { 0, 1, 2, 900, 123457, 98765432 })
            {
                CentralSystems.Positions(galaxy, 2, tick, into);
                a.Kinematics.Update(tick);
                Check(into[0] == a.Kinematics.Positions[0] && into[1] == a.Kinematics.Positions[1],
                    "same values as the kinematics at tick " + tick);
            }
            CentralSystems.Positions(galaxy, 2, -5, into);
            a.Kinematics.Update(-5);
            Check(into[1] == a.Kinematics.Positions[1], "a negative tick reads tick 0");
            Check(into[1] != into[0], "the members are apart");
            Throws(() => CentralSystems.Positions(galaxy, 1, 0, into), "no system at a plain star");
            Throws(() => CentralSystems.Positions(galaxy, 2, 0, new VectorLF3[1]), "a short array");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Listing()
        {
            var (galaxy, a, b) = Galaxy();
            Check(CentralSystems.HostStarIds(galaxy).SequenceEqual(new[] { 2, 3 }), "hosts ascending");
            Check(CentralSystems.HostStarIds(new GalaxyData()).Count == 0 && CentralSystems.HostStarIds(null).Count == 0,
                "no hosts without systems");
            var members = CentralSystems.Members(galaxy, 2);
            Check(members.Count == 2 && ReferenceEquals(members[0], a.VisualMembers[0]) &&
                ReferenceEquals(members[1], a.VisualMembers[1]), "the very member records, primary first");
            Check(CentralSystems.Members(galaxy, 1).Count == 0 && CentralSystems.Members(galaxy, 99).Count == 0,
                "empty without a system");
            Check(!CentralSystems.IsTakenOver(galaxy, 2) && !CentralSystems.IsTakenOver(galaxy, 3), "free at first");
            CentralSystems.TakeOver(galaxy, 2);
            Check(CentralSystems.IsTakenOver(galaxy, 2) && !CentralSystems.IsTakenOver(galaxy, 3) &&
                a.TakenOver && !b.TakenOver, "only that system");
            Check(!CentralSystems.IsTakenOver(galaxy, 1) && !CentralSystems.IsTakenOver(null, 2), "false without a system");
            Throws(() => CentralSystems.TakeOver(galaxy, 1), "no system at a plain star");
            var other = new GalaxyData { starCount = 3, stars = new StarData[3] };
            Check(!CentralSystems.IsTakenOver(other, 2), "state is per galaxy");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GeneratedCount()
        {
            var (galaxy, a, _) = Galaxy();
            Check(CentralSystems.GeneratedStarCount(galaxy) == 3, "the generated stars");
            // The core appends the members and grows the arrays.
            var grown = new StarData[5];
            Array.Copy(galaxy.stars, grown, 3);
            for (int i = 0; i < 2; i++)
            {
                StarData member = a.VisualMembers[i];
                member.galaxy = galaxy;
                member.index = 3 + i;
                member.id = 4 + i;
                grown[3 + i] = member;
            }
            galaxy.stars = grown;
            galaxy.starCount = 5;
            Check(CentralSystems.GeneratedStarCount(galaxy) == 3, "unchanged by appended stars");
            Check(!CentralMultiStarRuntime.TryGet(a.VisualMembers[1], out _) && CentralSystems.HostStarIds(galaxy).Count == 2,
                "a member that became a galaxy star is not a host");
            var plain = new GalaxyData { starCount = 7 };
            Check(CentralSystems.GeneratedStarCount(plain) == 7 && CentralSystems.GeneratedStarCount(null) == 0,
                "without systems the galaxy's own count");

            var game = new GameData { galaxy = galaxy };
            FactoryCapacityPatch.EnsureCapacity(game);
            Check(game.factories.Length == 18, "factory capacity follows the generated stars, not the appended ones");
            Check(SnapshotRows(galaxy) == 3, "snapshots cover the generated stars only");
        }

        private static int SnapshotRows(GalaxyData galaxy)
        {
            foreach (StarData star in galaxy.stars)
                if (star != null) star.planets = new PlanetData[0];
            return VanillaSnapshotAdapter.CaptureResult(galaxy, new GenerationInput()).Stars.Length;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SphereLuminosity()
        {
            var (galaxy, a, b) = Galaxy();
            MethodInfo hook = typeof(CentralDysonIntegration).GetMethod("FinishLuminosity", PrivateStatic);
            float Run(StarData host, float native)
            {
                object[] arguments = { host, native };
                hook.Invoke(null, arguments);
                return (float)arguments[1];
            }
            Check(Run(a.Host, 0.5f) == (float)a.Contract.DysonLumino, "the centered sum before a takeover");
            CentralSystems.TakeOver(galaxy, 2);
            Check(Run(a.Host, 0.5f) == 0.5f, "the native value after it");
            Check(Run(b.Host, 0.5f) == (float)b.Contract.DysonLumino, "another system keeps its sum");
        }

        private static CentralMultiStarSystem Binary(StarData host, float companionLight)
        {
            var visual = new[]
            {
                new StarData { seed = 42, type = EStarType.MainSeqStar, spectr = ESpectrType.G, mass = 1, radius = 1,
                    luminosity = 1, temperature = 5700, lightBalanceRadius = 1, habitableRadius = 1, orbitScaler = 1, dysonRadius = 0.3f },
                new StarData { seed = 43, type = EStarType.MainSeqStar, spectr = ESpectrType.M, mass = 0.5f, radius = 0.65f,
                    luminosity = companionLight, temperature = 3500, lightBalanceRadius = 0.5f, habitableRadius = 0.5f,
                    orbitScaler = 0.6f, dysonRadius = 0.2f }
            };
            host.mass = visual[0].mass;
            host.radius = visual[0].radius;
            var contract = new CentralMultiStarContract(MasterDesign.CreateCentralTemplate(2), 2468,
                visual.Select(star => new CentralStarMember(star)).ToArray());
            contract.SetPlanetLimits(0.8, 0.7);
            return new CentralMultiStarSystem(host, visual, contract);
        }

        private static void Throws(Action action, string message)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Expected an ArgumentException: " + message);
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
