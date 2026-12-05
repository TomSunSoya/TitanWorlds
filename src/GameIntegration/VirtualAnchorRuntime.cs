using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Keeps P5 identity outside the expanded generator. Native ownership, seeds,
    /// themes, body IDs and geometry remain intact; presentation is registered only
    /// after the unmodified native snapshot passed validation and its frozen hash.
    /// </summary>
    internal static class VirtualAnchorRuntime
    {
        private sealed class World
        {
            internal VirtualAnchorContract Contract;
            internal StarData Anchor;
            internal PlanetData[] Planets;
            internal float[] NativePlanetLuminosities;
            internal readonly VirtualAnchorMechanics.Lighting Lighting = new VirtualAnchorMechanics.Lighting();
        }

        private static readonly ConditionalWeakTable<GalaxyData, World> Worlds =
            new ConditionalWeakTable<GalaxyData, World>();
        private static bool _enabled;
        private static VirtualAnchorContract _loaded;

        internal static void ResolveDescriptor(GameDesc desc, string context)
        {
            if (desc == null) return;
            bool marked = desc.galaxyAlgo == VirtualAnchorContract.CustomGalaxyAlgorithm;
            if (context == GenerationContext.NewGame || context == GenerationContext.Preview)
            {
                bool selected = GalaxySetupHooks.TryGetSelection(desc, out GalaxySetupHooks.Selection selection) &&
                    selection.Settings.VirtualAnchor;
                if (!selected)
                {
                    if (marked) throw Invalid("gameDesc", "the marked virtual-anchor descriptor has no matching frozen selection.");
                    return;
                }
                FrozenNewGameSettings settings = selection.Settings;
                if (settings.Mode != GenerationMode.Simple || settings.Expanded || settings.CopyMaster() != null ||
                    settings.Seed != desc.galaxySeed || settings.StarCount != desc.starCount)
                    throw Invalid("gameDesc", "the virtual-anchor descriptor no longer matches the frozen Simple configuration.");
                if (desc.galaxyAlgo != UniverseGen.algoVersion && !marked)
                    throw Invalid("gameDesc.galaxyAlgo", "a virtual anchor must start from the native generation algorithm.");
                desc.galaxyAlgo = VirtualAnchorContract.CustomGalaxyAlgorithm;
                return;
            }
            if (marked && context != GenerationContext.Load)
                throw Invalid("gameDesc.galaxyAlgo", "a virtual-anchor save reached an unmanaged generation path; refusing to generate.");
        }

        internal static void BeginGeneration(GameDesc desc, GenerationInput input, string context)
        {
            _loaded = null;
            _enabled = desc != null && desc.galaxyAlgo == VirtualAnchorContract.CustomGalaxyAlgorithm;
            if (!_enabled) return;
            if (context != GenerationContext.Load) return;
            string path = P2Runtime.LoadSavePath;
            if (path == null) throw Invalid("save", "the virtual-anchor metadata cannot be resolved outside a save-load entry point.");
            VirtualAnchorContract contract;
            try { contract = VirtualAnchorMetadataStore.Load(path); }
            catch (Exception e)
            {
                throw new TitanWorldsGenerationException("Persistence", "save",
                    "Virtual-anchor metadata could not be verified: " + e.Message, e);
            }
            if (TitanWorldsPlugin.Identity == null || !TitanWorldsPlugin.Identity.StaticVerified)
                throw Invalid("contract.identity", "the original assembly identity is not verified.");
            if (!string.IsNullOrEmpty(contract.GameVersion) &&
                !string.IsNullOrEmpty(TitanWorldsPlugin.Identity.GameVersion) &&
                !GameBuildIdentity.IsSameMajorGameVersion(contract.GameVersion, TitanWorldsPlugin.Identity.GameVersion))
            {
                throw Invalid("contract.identity",
                    "the virtual-anchor save was created by major game version '" + contract.GameVersion +
                    "', which is incompatible with current version '" + TitanWorldsPlugin.Identity.GameVersion + "'.");
            }
            if (!string.Equals(contract.AssemblySha256, TitanWorldsPlugin.Identity.AssemblySha256,
                    StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(contract.GameVersion) &&
                 !string.Equals(contract.GameVersion, TitanWorldsPlugin.Identity.GameVersion,
                     StringComparison.Ordinal)))
            {
                TitanWorldsPlugin.SafeLogWarning(
                    "TW_VIRTUAL_ANCHOR_BUILD_DIFFERENT saveGameVersion=" + (contract.GameVersion ?? "") +
                    " currentGameVersion=" + (TitanWorldsPlugin.Identity.GameVersion ?? "") +
                    " saveAssemblySha256=" + (contract.AssemblySha256 ?? "") +
                    " currentAssemblySha256=" + (TitanWorldsPlugin.Identity.AssemblySha256 ?? ""));
            }
            if (!VirtualAnchorContract.SameGenerationInput(contract.Input, input))
                throw Invalid("contract.input", "the main-save generation settings differ from the immutable virtual-anchor contract.");
            _loaded = contract;
        }

        internal static VirtualAnchorContract FinishGeneration(GalaxyData galaxy, GalaxySnapshot nativeSnapshot)
        {
            if (!_enabled) return null;
            string hiveLayout = nativeSnapshot.Input.IsPeaceMode ? null : NativeHiveLayoutHash(galaxy);
            string assembly = TitanWorldsPlugin.Identity.AssemblySha256;
            string game = TitanWorldsPlugin.Identity.GameVersion;
            VirtualAnchorContract contract = _loaded ?? (hiveLayout == null
                ? VirtualAnchorContract.Create(nativeSnapshot, assembly, game)
                : VirtualAnchorContract.CreateCombat(nativeSnapshot, assembly, game, hiveLayout));
            string hash = VirtualAnchorContract.ComputeNativeTopologySha256(nativeSnapshot, contract.Input);
            if (hash != contract.NativeTopologySha256 || galaxy.birthPlanetId != contract.BirthPlanetId ||
                galaxy.birthStarId != contract.AnchorStarId)
                throw Invalid("contract.nativeTopologySha256", "native regeneration differs from the virtual-anchor save contract.");
            if (hiveLayout != contract.NativeHiveLayoutSha256)
                throw Invalid("contract.nativeHiveLayoutSha256", "native hive slot regeneration differs from the combat virtual-anchor contract.");
            StarData anchor = galaxy.stars[0];
            if (anchor == null || anchor.id != 1 || anchor.index != 0 || !ReferenceEquals(anchor.galaxy, galaxy))
                throw Invalid("anchor", "the native birth-star identity is inconsistent.");
            var state = new World { Contract = contract, Anchor = anchor, Planets = anchor.planets,
                NativePlanetLuminosities = new float[anchor.planetCount] };
            for (int i = 0; i < anchor.planetCount; i++)
                state.NativePlanetLuminosities[i] = state.Planets[i].luminosity;
            Worlds.Add(galaxy, state);
            // Register before mutation so the failure finalizer can restore the
            // original bodies even if the rest of generation fails.
            for (int i = 0; i < anchor.planetCount; i++) state.Planets[i].luminosity = 0;
            nativeSnapshot.VirtualAnchor = true;
            return contract;
        }

        internal static string NativeHiveLayoutHash(GalaxyData galaxy)
        {
            var hosts = JsonValue.Array(null);
            foreach (StarData star in galaxy.stars)
            {
                AstroOrbitData[] source = star.hiveAstroOrbits;
                if (source == null || source.Length != 8)
                    throw Invalid("hives[" + star.id + "]", "expected all eight native slots.");
                var slots = JsonValue.Array(null);
                foreach (AstroOrbitData orbit in source)
                    slots.Items.Add(JsonValue.Array(new List<JsonValue> {
                        JsonValue.Number(orbit.orbitRadius), JsonValue.Number(orbit.orbitInclination),
                        JsonValue.Number(orbit.orbitLongitude), JsonValue.Number(orbit.orbitPhase),
                        JsonValue.Number(orbit.orbitalPeriod)
                    }));
                hosts.Items.Add(JsonValue.Object(null).Add("host", JsonValue.Number(star.id)).Add("slots", slots));
            }
            return SnapshotJson.Hash(hosts.ToJson());
        }

        internal static bool IsAnchor(StarData star) => TryGetAnchorWorld(star, out _);

        internal static VirtualAnchorMechanics.Lighting LightingFor(StarData star) =>
            TryGetAnchorWorld(star, out World state) ? state.Lighting : null;

        private static bool TryGetAnchorWorld(StarData star, out World state)
        {
            state = null;
            return star != null && star.id == 1 && star.index == 0 &&
                star.galaxy?.stars != null && star.galaxy.stars.Length > 0 && ReferenceEquals(star.galaxy.stars[0], star) &&
                Worlds.TryGetValue(star.galaxy, out state) && ReferenceEquals(state.Anchor, star);
        }

        private static bool TryGetWorld(GalaxyData galaxy, out World state)
        {
            state = null;
            return galaxy != null && Worlds.TryGetValue(galaxy, out state) && IsAnchor(state.Anchor);
        }

        internal static bool TryGetContract(GalaxyData galaxy, out VirtualAnchorContract contract)
        {
            if (TryGetWorld(galaxy, out World state))
            {
                contract = state.Contract;
                return true;
            }
            contract = null;
            return false;
        }

        // Identity survives changes to the descriptor and to individual in-game star records.
        internal static bool HasRegisteredWorld(GalaxyData galaxy) =>
            galaxy != null && Worlds.TryGetValue(galaxy, out _);

        internal static bool MatchesContract(GameData data, out VirtualAnchorContract contract)
        {
            contract = null;
            if (data?.gameDesc == null || !TryGetWorld(data.galaxy, out World state)) return false;
            contract = state.Contract;
            contract.Validate();
            GenerationInput input = VanillaSnapshotAdapter.CaptureInput(data.gameDesc);
            input.EffectiveThemeIds = ThemeProto.themeIds == null ? null : (int[])ThemeProto.themeIds.Clone();
            if (!VirtualAnchorContract.SameGenerationInput(contract.Input, input)) return false;
            if (contract.Version == VirtualAnchorContract.CombatSchemaVersion &&
                NativeHiveLayoutHash(data.galaxy) != contract.NativeHiveLayoutSha256) return false;
            GalaxySnapshot snapshot = VanillaSnapshotAdapter.CaptureResult(data.galaxy, contract.Input);
            PlanetSnapshot[] bodies = snapshot.Stars[0].Planets;
            if (bodies.Length != state.NativePlanetLuminosities.Length) return false;
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i].Luminosity != 0) return false;
                bodies[i].Luminosity = state.NativePlanetLuminosities[i];
            }
            return VirtualAnchorContract.ComputeNativeTopologySha256(snapshot) == contract.NativeTopologySha256;
        }

        internal static void Detach(GalaxyData galaxy)
        {
            if (galaxy == null || !Worlds.TryGetValue(galaxy, out World state)) return;
            Worlds.Remove(galaxy);
            RestoreWorld(state);
        }

        internal static void Clear()
        {
            EndGeneration();
            UIPlanetDetail detail = UIRoot.instance?.uiGame?.planetDetail;
            bool refreshDetail = GameMain.isRunning && detail != null && detail.active && IsAnchor(detail.planet?.star);
            foreach (var entry in Worlds) RestoreWorld(entry.Value);
            Worlds.Clear();
            // The solar row is built on planet selection. Its periodic refresh only updates resources.
            if (refreshDetail)
                PatchHelpers.DeclaredMethod(typeof(UIPlanetDetail), "OnPlanetDataSet", Type.EmptyTypes).Invoke(detail, null);
        }

        private static void RestoreWorld(World state)
        {
            for (int i = 0; i < state.NativePlanetLuminosities.Length; i++)
                state.Planets[i].luminosity = state.NativePlanetLuminosities[i];
            try { state.Lighting.Restore(); }
            catch (Exception e)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_ANCHOR_LIGHT_RESTORE_FAILED " + e.GetType().Name + ": " + e.Message);
            }
        }

        internal static void EndGeneration() { _enabled = false; _loaded = null; }

        private static TitanWorldsGenerationException Invalid(string path, string reason)
        { return new TitanWorldsGenerationException("VirtualAnchor", path, reason); }
    }
}
