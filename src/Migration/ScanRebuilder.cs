using System;
using System.IO;
using System.Linq;
using TitanWorlds.Models;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    internal static class ScanRebuilder
    {
        // The target is a detached replay galaxy. No live queues, scanner flags,
        // terrain or factory are edited. Each step owns just one raw planet.
        internal static byte[] Rebuild(PlanetData planet, BodyContract rule, GameDesc descriptor)
        {
            Require(planet.factory == null && !planet.scanning && planet.data == null,
                "Unexpected live planet in migration preview.");
            PlanetData copy = PlanetData.GetUnloadedCopy(planet);
            try
            {
                UpgradeScanPatches.Regenerate(copy, descriptor);
                copy.NotifyScanEnded();
                Validate(copy, rule);
                return Export(copy);
            }
            finally { PlanetData.ReleaseCopy(copy); }
        }

        private static byte[] Export(PlanetData planet)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            planet.ExportScannedData(writer);
            writer.Flush();
            return buffer.ToArray();
        }

        internal static void Validate(PlanetData planet, BodyContract rule)
        {
            Require(planet.ValidateScanningStatus(out bool error) && !error && !planet.scanning,
                "Native scan validation failed.");
            Require(planet.landPercent >= 0 && planet.landPercent <= 1, "Invalid land fraction.");
            uint actual = 0;
            for (int i = 1; i < planet.veinGroups.Length; i++)
            {
                var group = planet.veinGroups[i];
                if (group.isNull) continue;
                int type = (int)group.type;
                Require(type > 0 && type <= 14 && group.count >= 0 && group.amount >= 0, "Invalid mineral group.");
                ScanSection.Finite(group.pos.x);
                ScanSection.Finite(group.pos.y);
                ScanSection.Finite(group.pos.z);
                if (group.count > 0 && group.amount > 0) actual |= 1u << type;
            }
            Require((rule.ExcludeVeins & actual) == 0 && (rule.IncludeVeins & ~actual) == 0,
                "Terrain cannot satisfy the requested minerals on body " + planet.id + ".");
        }

        internal static void VerifyImport(GalaxyData replay, MigrationPlan plan, P2Contract target,
            ScanSection scans, byte[] payload)
        {
            using var buffer = new MemoryStream(payload, false);
            using var reader = new BinaryReader(buffer);
            replay.ImportRuntimeData(reader);
            Require(buffer.Position == buffer.Length, "Native scan reader did not consume the complete section.");
            foreach (var star in replay.stars)
                foreach (var planet in star.planets)
                {
                    Require(planet.vegeCollectionActive == scans.Vegetation.Contains(planet.id),
                        "Vegetation state changed during replay.");
                    bool scanned = scans.Scans.TryGetValue(planet.id, out var saved);
                    Require(planet.scanned == scanned && (!scanned || saved.SequenceEqual(Export(planet))),
                        "A scan record differs after native read-back.");
                    if (plan.Changes.ContainsKey(star.id))
                        Validate(planet, target.Stars[star.index].Bodies[planet.index]);
                }
        }
    }
}
