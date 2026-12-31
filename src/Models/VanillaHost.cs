using System;
using System.IO;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Persistence;

namespace TitanWorlds.Models
{
    // Native star systems retain their own orbit numbering, asteroid belts, theme
    // draws and hive slot order. They never pass through the expanded orbit planner.
    internal static class VanillaHost
    {
        internal static StarContract Capture(StarData star, int birthId, bool combat)
        {
            var row = new StarContract { Index = star.index, Seed = star.seed, Bodies = new BodyContract[star.planetCount] };
            using var bytes = new MemoryStream();
            using var w = new BinaryWriter(bytes);
            w.Write(star.id); w.Write(star.seed); w.Write(star.mass); w.Write(star.radius);
            w.Write(star.uPosition.x); w.Write(star.uPosition.y); w.Write(star.uPosition.z);
            w.Write(star.luminosity); w.Write(star.dysonRadius); w.Write(star.orbitScaler);
            w.Write(star.asterBelt1OrbitIndex); w.Write(star.asterBelt2OrbitIndex);
            w.Write(star.asterBelt1Radius); w.Write(star.asterBelt2Radius);
            w.Write(star.initialHiveCount); w.Write(star.maxHiveCount);
            for (int i = 0; i < row.Bodies.Length; i++)
            {
                PlanetData p = star.planets[i];
                bool moon = p.orbitAround > 0, gas = p.type == EPlanetType.Gas;
                row.Bodies[i] = new BodyContract
                {
                    Index = i, IsMoon = moon, Gas = gas, Birth = p.id == birthId,
                    PrimaryOrdinal = moon ? p.orbitAround : p.number, MoonSlot = moon ? p.number : 0,
                    OrbitIndex = p.orbitIndex, ParentOrdinal = p.orbitAround,
                    ParentIndex = moon ? p.orbitAroundPlanet.index : 0,
                    Radius = (int)p.radius, GasScale = gas ? (int)p.scale : 0,
                    InfoSeed = p.infoSeed, GenSeed = p.seed, SizeCategory = SizeChoices.Classify(gas, p.gasItems),
                    ActualRadius = p.realRadius, ThemeId = p.theme, OrbitRadiusAu = p.orbitRadius,
                    OrbitalPeriodSeconds = p.orbitalPeriod
                };
                w.Write(p.id); w.Write(p.algoId); w.Write(p.mod_x); w.Write(p.mod_y);
                w.Write(p.rotationPeriod); w.Write(p.rotationPhase); w.Write(p.obliquity);
                w.Write(p.orbitInclination); w.Write(p.orbitLongitude); w.Write(p.orbitPhase);
                w.Write((int)p.singularity); w.Write((int)p.type); w.Write(p.precision); w.Write(p.segment);
            }
            if (combat)
            {
                P2Contract.Require(star.hiveAstroOrbits?.Length == CombatHiveOrbitPlanner.SlotCount,
                    "native.hiveOrbits", "The original hive slots are missing.");
                row.HiveOrbits = Array.ConvertAll(star.hiveAstroOrbits, h => new CombatHiveOrbit(
                    h.orbitRadius, h.orbitInclination, h.orbitLongitude, h.orbitPhase, h.orbitalPeriod));
            }
            w.Flush();
            row.NativeIdentity = SnapshotJson.ToHex(SaveFileHash.Compute(bytes.ToArray()));
            return row;
        }

        internal static void Validate(P2Contract world, StarContract star)
        {
            string path = "stars[" + star.Index + "].native";
            P2Contract.Require(star.NativeIdentity?.Length == 64 && star.NativeIdentity.All(Uri.IsHexDigit) &&
                star.Bodies != null && star.Bodies.Length >= 1 && star.Bodies.Length <= PlanetaryLayout.MaximumBodies,
                path, "Invalid native identity or planet count.");
            int primaries = 0, births = 0;
            for (int i = 0; i < star.Bodies.Length; i++)
            {
                var p = star.Bodies[i];
                P2Contract.Require(p != null && p.Index == i && p.OrbitIndex > 0 &&
                    p.ActualRadius == (p.Gas ? 800 : 200) && p.Radius == (p.Gas ? 80 : 200) &&
                    p.GasScale == (p.Gas ? 10 : 0) &&
                    (p.Gas ? p.SizeCategory == PlanetSizeCategory.GasGiant || p.SizeCategory == PlanetSizeCategory.IceGiant
                        : p.SizeCategory == PlanetSizeCategory.Rocky) &&
                    p.ThemeId > 0 && Array.IndexOf(world.EffectiveThemeIds, p.ThemeId) >= 0 &&
                    p.OrbitRadiusAu > 0 && double.IsFinite(p.OrbitRadiusAu) &&
                    p.OrbitalPeriodSeconds > 0 && double.IsFinite(p.OrbitalPeriodSeconds),
                    path, "Invalid native body, theme, size or orbit.");
                if (p.IsMoon)
                    P2Contract.Require(!p.Gas && p.ParentIndex >= 0 && p.ParentIndex < i &&
                        !star.Bodies[p.ParentIndex].IsMoon && p.ParentOrdinal == star.Bodies[p.ParentIndex].PrimaryOrdinal &&
                        p.PrimaryOrdinal == p.ParentOrdinal && p.MoonSlot > 0, path, "Invalid native moon parent.");
                else
                    P2Contract.Require(p.ParentIndex == 0 && p.ParentOrdinal == 0 && p.MoonSlot == 0 &&
                        p.PrimaryOrdinal == ++primaries, path, "Invalid native primary.");
                if (p.Birth)
                {
                    births++;
                    P2Contract.Require(!p.Gas && star.Index == 0 && world.BirthPlanetId == 101 + i, path, "Birth identity changed.");
                }
            }
            P2Contract.Require(births == (star.Index == 0 ? 1 : 0), path, "Missing or duplicate native birth world.");
            if (world.UsesCombatLayout)
            {
                P2Contract.Require(star.HiveOrbits?.Length == CombatHiveOrbitPlanner.SlotCount, path, "Missing hive slots.");
                // Vanilla uses an unsorted, slot-specific draw. Validate every value
                // here and require exact slot-by-slot reproduction on native replay.
                foreach (var h in star.HiveOrbits)
                    P2Contract.Require(h.RadiusAu > 0 && float.IsFinite(h.RadiusAu) && h.PeriodSeconds > 0 &&
                        double.IsFinite(h.PeriodSeconds) && float.IsFinite(h.InclinationDegrees) &&
                        float.IsFinite(h.LongitudeDegrees) && float.IsFinite(h.PhaseDegrees), path, "Invalid native hive slot.");
            }
            else P2Contract.Require(star.HiveOrbits == null, path, "Unexpected native hive slots.");
        }
    }
}
