using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using static TitanWorlds.Migration.GalaxyDependencyIndex;

namespace TitanWorlds.Migration
{
    // Called at the end of the opted-in native load, before the first gameplay tick.
    // Only value data escapes. Do not request scans, load factories or run enemy AI here.
    internal static class SavedGalaxyAnalyzer
    {
        // GameData.NewGame activates vegetation collection for every planet
        // before play. In older, partially activated worlds the bit can instead
        // reflect factory initialization. Never infer that a terrain edit is safe.
        internal static bool CollectionActiveEverywhere(GalaxyData galaxy)
        {
            // Validate the entire snapshot even after the first inactive planet.
            // StarData.systemRadius can read the last planet before the per-body pass.
            Check(galaxy?.stars != null && galaxy.stars.Length == galaxy.starCount);
            bool active = true;
            foreach (var star in galaxy.stars)
            {
                Check(star?.planets != null && star.planets.Length == star.planetCount);
                foreach (var planet in star.planets)
                {
                    Check(planet != null);
                    active &= planet.vegeCollectionActive;
                }
            }
            return active;
        }

        internal static bool HasSurfaceProgress(PlanetData planet, bool activeEverywhere) =>
            (!activeEverywhere && planet.vegeCollectionActive) ||
            planet.modData != null && Array.Exists(planet.modData, b => b != 0);

        internal static GalaxyDependencyIndex Capture(GameData data, P2Contract world)
        {
            var galaxy = data.galaxy;
            Check(galaxy != null && galaxy.starCount == world.Stars.Length &&
                data.dysonSpheres?.Length == galaxy.starCount && data.history != null);
            var index = new GalaxyDependencyIndex(Array.ConvertAll(world.Stars, s => s.Bodies.Length));
            bool activeEverywhere = CollectionActiveEverywhere(galaxy);
            foreach (var star in galaxy.stars)
            {
                HostDependencies host = index.Get(star.id);
                Check(star.index == star.id - 1 && star == galaxy.stars[star.index] &&
                    star.planetCount == host.Bodies);
                if (data.history.HasFeatureKey(3000000 + star.id)) host.Reasons |= Protection.Visited;
                if (data.history.GetStarPin(star.id) != EPin.Auto) host.Reasons |= Protection.Marked;
                if (!string.IsNullOrEmpty(star.overrideName)) host.Reasons |= Protection.Named;
                if (star == data.localStar || star == data.localPlanet?.star) host.Reasons |= Protection.Local;
                if (data.dysonSpheres[star.index] != null) host.Reasons |= Protection.Dyson;
                // Do not rely on localStar having been restored yet when loading in space.
                double radius = (star.systemRadius + 1d) * 40000d;
                if ((data.mainPlayer.uPosition - star.uPosition).sqrMagnitude <= radius * radius)
                    host.Reasons |= Protection.Local;
                for (int i = 0; i < star.planets.Length; i++)
                {
                    var planet = star.planets[i];
                    Check(planet.star == star && planet.id == star.id * 100 + i + 1);
                    if (planet.scanned) host.Scanned++;
                    if (planet.factory != null || planet.factoryIndex >= 0) host.Reasons |= Protection.Factory;
                    if (HasSurfaceProgress(planet, activeEverywhere))
                        host.Reasons |= Protection.Surface;
                    if (!string.IsNullOrEmpty(planet.overrideName)) host.Reasons |= Protection.Named;
                    if (data.history.GetPlanetPin(planet.id) != EPin.Auto) host.Reasons |= Protection.Marked;
                }
            }
            // A manually named or pinned identity must not become a different
            // planet, even if the player opts in to minor changes on that host.
            var prefs = data.preferences;
            if (prefs?.astroNameOverride != null)
                foreach (int astro in prefs.astroNameOverride.Keys) index.Mark(astro, Protection.Named);
            if (prefs?.greenPrebuildWarningAstroIds != null)
                foreach (int astro in prefs.greenPrebuildWarningAstroIds) index.Mark(astro, Protection.Warning);
            var navigation = data.mainPlayer.navigation;
            if (navigation != null)
            {
                index.Mark(navigation.naviAstroId, Protection.Navigation);
                index.Mark(navigation._indicatorAstroId, Protection.Navigation);
            }
            for (int i = 0; i < data.factoryCount; i++)
            {
                PlanetFactory factory = data.factories[i];
                HostDependencies host = index.Get(factory.planetId / 100);
                host.Reasons |= Protection.Factory;
                host.Factories++;
                var bases = factory.enemySystem?.bases;
                if (bases == null) continue;
                for (int j = 1; j < bases.cursor; j++)
                {
                    DFGBaseComponent ground = bases.buffer[j];
                    if (ground == null || ground.id == 0) continue;
                    Check(ground.id == j);
                    host.Bases++;
                    host.Reasons |= Protection.GroundBase;
                    index.Mark(ground.hiveAstroId, Protection.GroundBase);
                }
            }
            Traffic(data, index);
            if (world.UsesCombatLayout) Fog(data, index);
            else Check(data.spaceSector == null || !data.spaceSector.isCombatMode);
            return index;
        }

        private static void Traffic(GameData data, GalaxyDependencyIndex index)
        {
            var transport = data.galacticTransport;
            for (int i = 1; i < transport.stationCursor; i++)
            {
                StationComponent station = transport.stationPool[i];
                if (station == null || station.gid == 0) continue;
                Check(station.gid == i);
                CheckPool(station.workShipDatas, station.workShipCount, first: 0);
                index.Mark(station.planetId, Protection.Logistics);
                for (int k = 0; k < station.workShipCount; k++)
                {
                    var ship = station.workShipDatas[k];
                    index.Mark(ship.planetA, Protection.Transit);
                    index.Mark(ship.planetB, Protection.Transit);
                    if (ship.planetA > 0) index.Link(ship.planetA / 100, ship.planetB, LinkKind.Cargo);
                }
            }
            // GalacticTransport.CalculateAstro2AstroKey uses two 22-bit IDs.
            void Route(long key)
            {
                index.Mark((int)(key & 0x3fffff), Protection.Logistics);
                index.Mark((int)((key >> 22) & 0x3fffff), Protection.Logistics);
            }
            if (transport.astro2astroRoutes != null)
                foreach (long key in transport.astro2astroRoutes.Keys) Route(key);
            if (transport.astro2astroBans != null)
                foreach (long key in transport.astro2astroBans) Route(key);
            var warnings = data.warningSystem;
            if (warnings != null)
                for (int i = 1; i < warnings.warningCursor; i++)
                {
                    var warning = warnings.warningPool[i];
                    if (warning.id == i && warning.astroId > 0) index.Mark(warning.astroId, Protection.Warning);
                }
            var trash = data.trashSystem?.container;
            if (trash != null)
                for (int i = 1; i < trash.trashCursor; i++)
                {
                    if (trash.trashObjPool[i].item == 0) continue;
                    var piece = trash.trashDataPool[i];
                    index.Mark(piece.landPlanetId, Protection.Transit);
                    index.Mark(piece.nearPlanetId, Protection.Transit);
                    if (piece.nearStarId > 0) index.Get(piece.nearStarId).Reasons |= Protection.Transit;
                }
            SpaceSector space = data.spaceSector;
            if (space == null) return;
            for (int i = 1; i < space.craftCursor; i++)
            {
                CraftData craft = space.craftPool[i];
                if (craft.id == i) index.Mark(craft.astroId, Protection.Transit);
            }
        }

        internal static void Fog(GameData data, GalaxyDependencyIndex index)
        {
            SpaceSector sector = data.spaceSector;
            Check(sector != null && sector.isCombatMode && sector.dfHives.Length == index.Hosts.Length);
            var seen = new HashSet<int>();
            for (int i = 0; i < sector.dfHives.Length; i++)
            {
                EnemyDFHiveSystem previous = null;
                for (var hive = sector.dfHives[i]; hive != null; hive = hive.nextSibling)
                {
                    Check(seen.Add(hive.hiveAstroId) && hive.starData == data.galaxy.stars[i] && hive.prevSibling == previous);
                    previous = hive;
                    index.Hive(i + 1, hive.hiveAstroId, hive.hiveOrbitIndex, hive.tindersArrivingInTransit);
                    Check(sector.dfHivesByAstro[hive.hiveAstroId - HiveBase] == hive);
                    if (data.history.GetHivePin(hive.hiveAstroId - HiveBase) != EPin.Auto)
                        index.Get(i + 1).Reasons |= Protection.Marked;
                    ReadHive(index, hive, i + 1);
                }
            }
            foreach (var hive in sector.dfHivesByAstro)
                if (hive != null) Check(seen.Contains(hive.hiveAstroId));
            index.VerifyArrivals();
            for (int i = 1; i < sector.enemyCursor; i++)
            {
                var enemy = sector.enemyPool[i];
                if (enemy.id == 0) continue;
                Check(enemy.id == i);
                // A structure carried by its own hive moves with the retained orbit.
                if (seen.Contains(enemy.astroId) && enemy.astroId == enemy.originAstroId) continue;
                index.Mark(enemy.astroId, Protection.Combat);
                index.Mark(enemy.originAstroId, Protection.Combat);
            }
            CombatReferences.Collect(sector, index);
        }

        internal static void ReadHive(GalaxyDependencyIndex index, EnemyDFHiveSystem hive, int host)
        {
            Check(hive.relays != null && hive.tinders != null && hive.units != null);
            CheckPool(hive.relays.buffer, hive.relays.cursor);
            CheckPool(hive.tinders.buffer, hive.tinders.cursor);
            CheckPool(hive.units.buffer, hive.units.cursor);
            for (int i = 1; i < hive.relays.cursor; i++)
            {
                var relay = hive.relays.buffer[i];
                if (relay == null || relay.id == 0) continue;
                Check(relay.id == i && relay.hiveAstroId == hive.hiveAstroId);
                bool moving = relay.stage != -2 || relay.direction != 0 || relay.baseId != 0 ||
                    relay.searchBaseId != 0 || relay.searchEntityCursor != 0 || relay.dstMarkerId != 0 ||
                    relay.baseState != 0 || relay.carrierDatas != null &&
                    Array.Exists(relay.carrierDatas, c => c.direction != 0 || c.matter > 0);
                index.Relay(host, relay.searchAstroId, relay.targetAstroId, relay.dstMarkerAstroId, moving);
            }
            for (int i = 1; i < hive.tinders.cursor; i++)
            {
                var seed = hive.tinders.buffer[i];
                if (seed.id == 0) continue;
                Check(seed.id == i && seed.originHiveAstroId == hive.hiveAstroId);
                index.Tinder(host, seed.originHiveAstroId, seed.targetHiveAstroId);
                if (seed.direction != 0 || seed.stage != 2) index.Get(host).Reasons |= Protection.Tinder;
            }
            for (int i = 1; i < hive.units.cursor; i++)
            {
                var unit = hive.units.buffer[i];
                if (unit.id == 0) continue;
                Check(unit.id == i);
                if (unit.assaults.count == 0 && unit.assaults.targetAstroId == 0 &&
                    unit.behavior <= EEnemyBehavior.SeekForm) continue;
                index.Get(host).Reasons |= Protection.Combat;
                index.Mark(unit.assaults.targetAstroId, Protection.Combat);
                index.Link(host, unit.assaults.targetAstroId, LinkKind.Assault);
            }
            var hatred = hive.hatredAstros;
            foreach (var item in new[] { hatred.max, hatred.h1, hatred.h2, hatred.h3, hatred.h4, hatred.h5, hatred.h6, hatred.min })
            {
                if (item.value <= 0 || item.isNull) continue;
                index.Get(host).Reasons |= Protection.Combat;
                index.Mark(item.objectId, Protection.Combat);
            }
            if (hive.currentIncomingAssaultingUnitCount > 0 || hive.currentIncomingAttackingUnitCount > 0 ||
                hive.currentIncomingAttackingPlayerUnitCount > 0) index.Get(host).Reasons |= Protection.Combat;
        }
    }
}
