using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static NewGameSettings DysonDraft(bool astro)
        {
            var s = Draft();
            s.AstrophysicalRules = astro;
            var hosts = GalacticCentralContractTests.NativeHosts(Desc(s)).stars;
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var home = Edit(hosts[0], StarChoice.Auto, StarChoice.M);
            var tree = home.Planets = new PlanetTree();
            tree.Add(0, false, 10);
            tree.Add(0, true, 4);
            tree.BirthKey = tree.Add(2, false, 2).Key;
            tree.Add(0, false, 2);
            for (int i = 0; i < 3; i++) tree.Add(1, false, 10);
            s.Edits.Hosts.Add(1, home);
            // G primary, accretion disk, giant, automatic primary and planets-only.
            foreach (var host in new[] { Edit(hosts[4], StarChoice.G), Edit(hosts[5], StarChoice.BlackHole),
                Edit(hosts[6], StarChoice.RedGiant), Edit(hosts[7], StarChoice.Auto), Edit(hosts[16]) })
            {
                host.Planets = new PlanetTree();
                host.Planets.Add(0, true, 10);
                host.Planets.Add(0, false, 2);
                s.Edits.Hosts.Add(host.HostId, host);
            }
            return s;
        }

        private static double FirstSurface(StarContract star)
        {
            var bodies = star.Bodies;
            double radius = bodies[0].ActualRadius;
            foreach (var body in bodies)
                if (body.IsMoon && body.ParentIndex == bodies[0].Index)
                    radius = Math.Max(radius, 40000 * body.OrbitRadiusAu + body.ActualRadius);
            return bodies[0].OrbitRadiusAu * 40000 - radius;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DesignerDysonGeometry()
        {
            foreach (bool combat in new[] { false, true })
            foreach (bool astro in new[] { false, true })
            {
                var s = DysonDraft(astro);
                var world = Generate(s, null, combat, inspect: InspectDesignerDyson);
                var json = P2ContractJson.FromRoundTrip(world).ToStorageJson();
                var restored = P2ContractJson.FromJson(JsonValue.Parse(json));
                Generate(s, restored, combat, inspect: InspectDesignerDyson);
                Require(restored.InputFingerprint == world.InputFingerprint && restored.ContractSha256 == world.ContractSha256);
            }
        }

        private static void InspectDesignerDyson(GalaxyData galaxy, P2Contract world)
        {
            Require(world.UsesDesignerDysonLimits && world.BirthPlanetId == 103);
            var birth = world.Stars[0].Bodies;
            Require(birth[2].Birth && birth.Skip(3).Count(b => b.IsMoon && b.ParentIndex == 0) == 3);
            Require(Math.Abs(FirstSurface(world.Stars[0]) - world.BirthCentral.InnermostEdgeAu * 40000) < 0.001);
            foreach (int id in world.Edits.Hosts.Keys)
            {
                StarData host = galaxy.stars[id - 1];
                StarContract planets = world.Stars[id - 1];
                var sphere = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
                sphere.starData = host;
                sphere.layersSorted = new DysonSphereLayer[10];
                sphere.avoidOrbitRadius = (float)(planets.Bodies[0].OrbitRadiusAu * 40000);
                sphere.defOrbitRadius = (float)Math.Round(host.dysonRadius * 40000 / 100) * 100;
                if (id == 1) CentralDysonIntegration.ApplySystem(sphere, world.BirthCentral, 1, 1, 1, 1);
                else
                {
                    sphere.energyGenPerSail = 791;
                    sphere.gravity = 319;
                    CentralDysonIntegration.ApplyDesignedSingle(sphere, world);
                    Require(sphere.energyGenPerSail == 791 && sphere.gravity == 319);
                    Require(sphere.minOrbitRadius >= Math.Max(host.physicsRadius, host.acdiskRadius * 800));
                }
                Require(sphere.maxOrbitRadius <= FirstSurface(planets) - 999.95 &&
                    sphere.maxOrbitRadius <= sphere.avoidOrbitRadius - 2199.95);
                float swarm = sphere.defOrbitRadius;
                sphere.QuerySwarmRadius(ref swarm);
                float layer = (float)Math.Floor((swarm - 500) / 1000) * 1000;
                Require(sphere.QueryLayerRadius(ref layer, out _) && sphere.CheckLayerRadius(layer) == 0 &&
                    sphere.CheckSwarmRadius(swarm) == 0 && swarm - layer >= 500);
                float unsafeRadius = (float)Math.Ceiling(FirstSurface(planets) + 1);
                Require(sphere.CheckLayerRadius(unsafeRadius) != 0 && sphere.CheckSwarmRadius(unsafeRadius) != 0);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DesignerDysonPersistence()
        {
            var s = DysonDraft(true);
            var old = Generate(s, null, true, legacyDyson: true);
            string before = P2ContractJson.ToCanonicalJson(old);
            Require(!before.Contains("dysonClearance") &&
                old.BirthCentral.InnermostEdgeAu * 40000 > FirstSurface(old.Stars[0]) + 1000);
            var loaded = P2ContractJson.FromJson(JsonValue.Parse(before));
            Require(!loaded.UsesDesignerDysonLimits);
            Generate(s, loaded, true);
            Require(before == P2ContractJson.ToCanonicalJson(loaded));
            var sphere = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
            sphere.starData = new StarData { id = 5, index = 4 };
            sphere.minOrbitRadius = 1000;
            sphere.maxOrbitRadius = 29000;
            sphere.defOrbitRadius = 13000;
            CentralDysonIntegration.ApplyDesignedSingle(sphere, loaded);
            var marked = Generate(s, null, true);
            sphere.starData.id = 2;
            sphere.starData.index = 1;
            CentralDysonIntegration.ApplyDesignedSingle(sphere, marked);
            Require(sphere.minOrbitRadius == 1000 && sphere.maxOrbitRadius == 29000 && sphere.defOrbitRadius == 13000);

            var plain = Generate(Draft(), null);
            var tag = P2ContractJson.FromRoundTrip(marked).Get("dysonClearance");
            Reject(() => P2ContractJson.FromJson(P2ContractJson.FromRoundTrip(plain).Add("dysonClearance", tag)));
            Reject(() => P2ContractJson.FromJson(P2ContractJson.FromRoundTrip(marked).Add("dysonClearance", tag)));
            Reject(() => P2ContractJson.FromJson(JsonValue.Parse(before).Add("dysonClearance", JsonValue.String("future"))));
            // An old truncated first group cannot be reinterpreted as the new boundary.
            Reject(() => P2ContractJson.FromJson(JsonValue.Parse(before).Add("dysonClearance", tag)));
            var duplicate = P2ContractJson.FromRoundTrip(marked);
            duplicate.Add("hiveLayout", duplicate.Get("hiveLayout"));
            Reject(() => P2ContractJson.FromJson(duplicate));
            var missing = P2ContractJson.FromRoundTrip(marked);
            missing.Members.RemoveAll(m => m.Key == "veinScreening");
            Reject(() => P2ContractJson.FromJson(missing));
            missing = P2ContractJson.FromRoundTrip(marked);
            missing.Members.RemoveAll(m => m.Key == "hiveLayout");
            foreach (var star in missing.Get("stars").Items) star.Members.RemoveAll(m => m.Key == "hiveOrbits");
            Reject(() => P2ContractJson.FromJson(missing));

            // With no geometry change, the marker itself still binds both digests.
            marked.UsesDesignerDysonLimits = false;
            Require(P2ContractJson.ComputeInputFingerprint(marked) != marked.InputFingerprint &&
                P2ContractJson.ComputeContractSha256(marked) != marked.ContractSha256);
        }
    }
}
