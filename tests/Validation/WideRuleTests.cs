using System;
using System.Security.Cryptography;
using System.Text;
using TitanWorlds.Api;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class WideRuleTests
    {
        // SHA-256 of the 1.1.3 design JSON of the galactic 2, 3 and 4 star templates.
        private static readonly string[] BaselineHashes =
        {
            "cf105853e2a4f1762525ee2719c19fedc68a2f645fee44e3915882803e1aa7ee",
            "37962210a42186ee6fdf7b1b02ef90ee6a905b6217e3f2faeb1c6a94c4f0b913",
            "7bc117b3d669bc98e884d91fc47ce76dc0e62179d9e5ad9c244d972f326d70fd"
        };
        // Room of a G, K, M, A and a giant G star.
        private const double G = 2.5, K = 2.2, M = 2.0, A = 4.5, Giant = 6;

        public static void Register(Action<string, Action> run)
        {
            run("wide room is 2.5 orbitScaler capped at 6 AU, hive scale 1 unless capped", Rooms);
            run("wide two suns: smallest separation is room + room + 0.5", TwoSuns);
            run("wide three and four suns: every node adds its children's reaches and the gap", ThreeAndFourSuns);
            run("wide planets start at the reach plus the gap", PlanetStart);
            run("wide exact birth spacing stays when large enough and is raised otherwise", ExactSpacing);
            run("wide fallback to compact when the reach leaves no room for planets", FallsBack);
            run("wide design JSON round-trips and is absent without the option", DesignJson);
            run("wide off keeps the 1.1.3 design JSON hashes", UnchangedHashes);
        }

        private static void Rooms()
        {
            Near(2.5, WideSystems.RoomAu(1.0), "G");
            Near(2.0, WideSystems.RoomAu(0.8), "M");
            Near(4.5, WideSystems.RoomAu(1.8), "A");
            Near(6, WideSystems.RoomAu(2.4), "cap reached");
            Near(6, WideSystems.RoomAu(3.3 * 1.2), "giant");
            Near(1, WideSystems.HiveScale(1.0), "uncapped hive scale");
            Near(6 / (2.5 * 3.96), WideSystems.HiveScale(3.96), "capped hive scale");
        }

        private static void TwoSuns()
        {
            Near(5.5, Fit(new[] { G, G })[0], "G+G");
            Near(4.7, Fit(new[] { K, M })[0], "K+M");
            Near(7.5, Fit(new[] { A, G })[0], "A+G");
            Near(9, Fit(new[] { Giant, G })[0], "giant+G");
        }

        private static void ThreeAndFourSuns()
        {
            // Equal masses: the inner pair reaches room + separation / 2 from its barycentre.
            double[] three = Fit(new[] { G, G, G }, out double reachThree);
            Near(5.5, three[0], "inner pair");
            Near(2.5 + 2.75 + 2.5 + 0.5, three[1], "third sun");
            // The pair weighs 2 of 3: its side reaches 5.25 + 8.25 / 3, the third sun's side 2.5 + 8.25 * 2 / 3.
            Near(8, reachThree, "triple reach");
            double[] four = Fit(new[] { G, G, G, G }, out double reachFour);
            Near(5.5, four[0], "first pair");
            Near(5.5, four[1], "second pair");
            Near(5.25 + 5.25 + 0.5, four[2], "pair of pairs");
            Near(5.25 + four[2] * 0.5, reachFour, "quadruple reach");
        }

        private static void PlanetStart()
        {
            Fit(new[] { G, G }, out double reach);
            Near(5.25, reach, "G+G reach");
            Near(5.75, WideSystems.PlanetStartAu(reach), "G+G planets");
            // The heavier sun sits closer to the barycentre, so the lighter one sets the reach.
            Resolve(Wide(2), new[] { K, M }, new[] { 0.64, 0.36 }, out reach);
            Near(2.0 + 4.7 * 0.64 + 0.5, WideSystems.PlanetStartAu(reach), "K+M planets");
            Resolve(Wide(2), new[] { A, G }, new[] { 2.0, 1.0 }, out reach);
            Near(8.0, WideSystems.PlanetStartAu(reach), "A+G planets");
        }

        private static void ExactSpacing()
        {
            MasterDesign design = Wide(2);
            design.Orbits[0].SeparationAu = 6;
            Near(6, Resolve(design, new[] { G, G }, out _)[0], "above the minimum");
            design.Orbits[0].SeparationAu = 3;
            Near(5.5, Resolve(design, new[] { G, G }, out _)[0], "raised to the minimum");
        }

        private static void FallsBack()
        {
            MasterDesign design = Wide(2);
            bool fits = design.TryResolveWideOrbits(1, Ones(2), Radii(2), new[] { G, G }, 6.5,
                out _, out _, out _, out _, out string reason);
            Check(fits && reason == null, "G+G fits 6.5 AU");
            fits = design.TryResolveWideOrbits(1, Ones(2), Radii(2), new[] { G, G }, 5.75,
                out var evaluator, out var orbits, out _, out double reach, out reason);
            Check(!fits && evaluator == null && orbits == null && reason != null && Math.Abs(reach - 5.25) < 1e-9,
                "G+G does not fit 5.75 AU");
        }

        private static void DesignJson()
        {
            MasterDesign design = Wide(3);
            string json = MasterDesignJson.ToJson(design).ToJson();
            Check(json.Contains("\"wide\":true"), "the option is written");
            MasterDesign read = MasterDesignJson.FromJson(TitanWorlds.Diagnostics.JsonValue.Parse(json), central: true, galactic: true);
            Check(read.UsesWideSystems && read.Clone().UsesWideSystems && MasterDesignJson.ToJson(read).ToJson() == json,
                "the option round-trips");
            Check(!MasterDesignJson.ToJson(MasterDesign.CreateGalacticTemplate(3)).ToJson().Contains("wide"), "absent when off");
            MasterDesign single = MasterDesign.CreateGalacticTemplate(1);
            single.UsesWideSystems = true;
            Expect(() => single.Validate(), "a single star cannot be wide");
        }

        private static void UnchangedHashes()
        {
            for (int count = 2; count <= 4; count++)
            {
                string json = MasterDesignJson.ToJson(MasterDesign.CreateGalacticTemplate(count)).ToJson();
                string hash = BitConverter.ToString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).Replace("-", "").ToLowerInvariant();
                Check(hash == BaselineHashes[count - 2], count + " stars");
            }
        }

        private static MasterDesign Wide(int count)
        {
            MasterDesign design = MasterDesign.CreateGalacticTemplate(count);
            design.UsesWideSystems = true;
            return design;
        }

        private static double[] Ones(int count) { var masses = new double[count]; Array.Fill(masses, 1.0); return masses; }
        private static double[] Radii(int count) { var radii = new double[count]; Array.Fill(radii, 0.001); return radii; }

        private static double[] Fit(double[] rooms) => Fit(rooms, out _);
        private static double[] Fit(double[] rooms, out double reach) => Resolve(Wide(rooms.Length), rooms, out reach);

        private static double[] Resolve(MasterDesign design, double[] rooms, out double reach) =>
            Resolve(design, rooms, Ones(rooms.Length), out reach);

        private static double[] Resolve(MasterDesign design, double[] rooms, double[] masses, out double reach)
        {
            Check(design.TryResolveWideOrbits(7, masses, Radii(rooms.Length), rooms, 45,
                out _, out MasterOrbit[] orbits, out _, out reach, out _), "the suns fit");
            return Array.ConvertAll(orbits, orbit => orbit.SeparationAu);
        }

        private static void Near(double expected, double actual, string what)
        {
            if (Math.Abs(expected - actual) > 1e-9) throw new InvalidOperationException(what + ": expected " + expected + ", got " + actual);
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }

        private static void Expect(Action action, string what)
        {
            try { action(); }
            catch (TitanWorlds.Validation.TitanWorldsGenerationException) { return; }
            throw new InvalidOperationException(what);
        }
    }
}
