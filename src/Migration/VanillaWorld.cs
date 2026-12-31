using System;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // Capture the game's actual output before GameData.Import restores mutable
    // progress. Never recreate a vanilla galaxy using the player's current profile.
    internal static class VanillaWorld
    {
        internal static P2Contract Capture(GalaxyData galaxy, GenerationInput input, string assembly, string version)
        {
            Require(input.AlgorithmVersion == UniverseGen.algoVersion && galaxy.starCount == input.RequestedStarCount &&
                galaxy.stars?.Length == galaxy.starCount && galaxy.birthStarId == 1, "Unsupported vanilla galaxy.");
            var profile = P2Profile.CreateNewGeneration(PlanetaryLayout.CreatePeripheral());
            var master = MasterDesign.CreateGalacticTemplate(1);
            master.Stars[0].Layout = P2Profile.CreateNewGeneration(PlanetaryLayout.CreateBirth(profile.PlanetaryLayout));
            var world = P2Runtime.PrepareNewSurfaceContract(profile, master, false);
            world.Input = input;
            world.Input.AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm;
            world.EffectiveThemeIds = input.EffectiveThemeIds;
            world.AssemblySha256 = assembly;
            world.GameVersion = version;
            world.BirthStarId = galaxy.birthStarId;
            world.BirthPlanetId = galaxy.birthPlanetId;
            world.UsesCombatLayout = !input.IsPeaceMode;
            world.Edits = new GalaxyEdits(input.Seed, input.RequestedStarCount);
            world.Upgrades = SystemUpgrades.VanillaOverlay();
            world.Stars = Array.ConvertAll(galaxy.stars, s => VanillaHost.Capture(s, galaxy.birthPlanetId, world.UsesCombatLayout));
            world.Galactic = GalacticCentralContract.Create(galaxy, world, 0);
            foreach (var star in galaxy.stars)
                world.Galactic.Add(GalacticSystemContract.Sample(star, world));
            world.ValidateStructure();
            world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
            world.ContractSha256 = P2ContractJson.ComputeNewWorldHash(world);
            return world;
        }

        internal static void Verify(GalaxyData galaxy, P2Contract world)
        {
            if (!world.IsVanillaOverlay) return;
            Require(galaxy.starCount == world.Stars.Length && galaxy.birthStarId == world.BirthStarId &&
                galaxy.birthPlanetId == world.BirthPlanetId, "The native galaxy identity changed.");
            foreach (var s in galaxy.stars)
            {
                if (!world.RetainsNativeHost(s.id)) continue;
                var actual = VanillaHost.Capture(s, galaxy.birthPlanetId, world.UsesCombatLayout);
                Require(GalacticSystemContract.Sample(s, world).HasSameDraw(world.Galactic.ForHost(s.id)) &&
                    P2ContractJson.StarJson(actual, world).ToStorageJson() ==
                    P2ContractJson.StarJson(world.Stars[s.index], world).ToStorageJson(),
                    "A native system or hive orbit changed during replay.");
            }
        }
    }
}
