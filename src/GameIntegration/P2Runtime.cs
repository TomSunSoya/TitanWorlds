using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Api;
using TitanWorlds.Compatibility;
using TitanWorlds.Configuration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Per-generation P2 state machine. It resolves whether a generation is vanilla,
    /// an expanded new world or an expanded save load, freezes/restores the immutable
    /// contract, and exposes the contract to the system builder.
    /// All entry points run inside the existing single-generation guard.
    /// </summary>
    internal static class P2Runtime
    {
        internal const string ModeVanilla = "Vanilla";
        internal const string ModeExpandedNew = "ExpandedNewGame";
        internal const string ModeExpandedPreview = "ExpandedPreview";
        internal const string ModeExpandedLoad = "ExpandedLoad";

        internal static string Mode = ModeVanilla;
        internal static P2Contract LoadedContract;
        internal static P2Contract BuildingContract;
        internal static P2Contract CurrentContract;
        private static readonly ConditionalWeakTable<GalaxyData, P2Contract> WorldContracts =
            new ConditionalWeakTable<GalaxyData, P2Contract>();
        private static GalaxyData _publishedGalaxy;
        internal static P2Profile SelectedProfile;
        private static MasterDesign _selectedMaster;
        private static FrozenNewGameSettings _selectedSettings;
        private static FrozenNewGameSettings _generationSettings;

        private static List<StarContract> _buildingStars;
        internal sealed class LoadScope
        {
            internal LoadScope(string path, LoadScope previous, GalaxyData publishedGalaxy)
            {
                Path = path;
                Previous = previous;
                WorldBeforeLoad = publishedGalaxy;
            }
            internal readonly string Path;
            internal readonly LoadScope Previous;
            internal P2Contract LegacyBuildPlane;
            internal GalaxyData WorldBeforeLoad;
        }

        [ThreadStatic] private static LoadScope _loadScope;

        internal static bool ImportingLegacyBuildPlane => _loadScope?.LegacyBuildPlane != null &&
            ReferenceEquals(CurrentContract, _loadScope.LegacyBuildPlane);

        internal static string LoadSavePath => _loadScope?.Path;

        internal static bool IsExpanded
        {
            get { return Mode != ModeVanilla; }
        }

        /// <summary>
        /// Called from the load entry before GameData.Import runs, so the save name is
        /// available when CreateGalaxy resolves the custom metadata.
        /// </summary>
        internal static LoadScope PushLoadScope(string path) =>
            _loadScope = new LoadScope(path, _loadScope, _publishedGalaxy);

        internal static void PopLoadScope(LoadScope scope)
        {
            if (scope == null || !ReferenceEquals(_loadScope, scope)) return;
            _loadScope = scope.Previous;
            // A nested native import may have published its own simulation hosts even when
            // its caller restores GameMain.data only after LoadCurrentGame returns.
            if (_loadScope != null && !ReferenceEquals(_publishedGalaxy, scope.WorldBeforeLoad))
                PublishWorld(scope.WorldBeforeLoad);
        }

        /// <summary>
        /// Decide the generation mode before the descriptor is captured. For an explicit
        /// new-game profile the in-range identity marker is written into
        /// GameDesc.galaxyAlgo; vanilla itself only range-checks that field. No existing
        /// vanilla save is ever rewritten here.
        /// </summary>
        internal static void ResolveDescriptor(GameDesc desc, string context)
        {
            if (desc == null) return; // InputValidation reports the real error.
            if (context == GenerationContext.NewGame || context == GenerationContext.Preview)
                HostWorldSync.RestoreDescriptor(desc);
            // The P5 marker retains the native planet backend and has its own strict
            // sidecar. It must never select the expanded P2 star builder.
            if (desc.galaxyAlgo == VirtualAnchorContract.CustomGalaxyAlgorithm) return;
            bool marked = P2Contract.DescriptorIsCustom(desc);
            if (context == GenerationContext.NewGame || context == GenerationContext.Preview)
            {
                // A Nebula client never reads its own profile: the host's world decides.
                if (HostWorldSync.ResolveClientDescriptor(desc, context, marked)) return;
                ResolveNewOrPreviewDescriptor(desc, context, marked);
                return;
            }
            if (marked)
            {
                if (context == GenerationContext.Vanilla)
                {
                    throw new TitanWorldsGenerationException("Persistence", "gameDesc.galaxyAlgo",
                        "a Titan Worlds custom descriptor reached an unmanaged generation path; refusing to generate.");
                }
                return;
            }
            // Save load / unmanaged vanilla generation. A sidecar without the marker in
            // the main save means the files no longer belong together.
            if (context == GenerationContext.Load && LoadSavePath != null &&
                File.Exists(SaveMetadataStore.SidecarPath(LoadSavePath)))
            {
                throw new TitanWorldsGenerationException("Persistence", "save",
                    "custom save metadata exists but the main save does not carry the Titan Worlds identity marker. " +
                    "Refusing to treat it as a vanilla save; restore the correct main save or remove the orphaned metadata.");
            }
        }

        private static void ResolveNewOrPreviewDescriptor(GameDesc desc, string context, bool marked)
        {
            // A descriptor reused from a preview may already carry the custom
            // marker. Resolve the selected profile in both cases so preview and
            // the final new game are built from the same immutable parameters.
            P2Profile profile;
            string error;
            bool selected;
            bool virtualAnchor = false;
            if (HostWorldSync.TryClientSelection(desc, out GalaxySetupHooks.Selection selection) ||
                GalaxySetupHooks.TryGetSelection(desc, out selection))
            {
                virtualAnchor = selection.Settings.VirtualAnchor;
                if (desc.galaxySeed != selection.Settings.Seed || desc.starCount != selection.Settings.StarCount)
                    throw new TitanWorldsGenerationException("Profile", "gameDesc",
                        "the new-game descriptor no longer matches the previewed seed and star count.");
                profile = selection.Settings.CopyLayout();
                _selectedMaster = selection.Settings.CopyMaster();
                _selectedSettings = selection.Settings;
                if (selection.Settings.RequiresMovingStars)
                    throw new TitanWorldsGenerationException("Master design", "master.stars",
                        "宽距多星已停用。已有宽距存档仍可读取。 Wide-separation multi-star designs are retired.");
                selected = selection.Settings.ExpandsWorld;
                error = null;
            }
            else
            {
                _selectedMaster = null;
                _selectedSettings = null;
                selected = ProfileStore.TryGetSelected(out profile, out error);
                if (error == null && LegacyGlobalProfileSelection.SuspendGlobalSelection(desc, profile, context,
                    marked, out LegacyGlobalProfileSelection pending))
                {
                    if (pending != null)
                    {
                        TitanWorldsPlugin.SafeLogInfo("TW_LEGACY_PROFILE_PENDING name=" + pending.Name);
                        TitanWorldsRuntime.Enqueue(pending.Message(Localization.CurrentLanguageLCID == 2052));
                    }
                    return;
                }
            }
            if (error != null) throw new TitanWorldsGenerationException("Profile", "selectedProfile", error);
            if (!selected)
            {
                if (marked) throw new TitanWorldsGenerationException("Profile", "selectedProfile",
                    "the descriptor is marked as a Titan Worlds world but no profile is selected. " +
                    "Select the profile again instead of silently generating a vanilla world.");
                return;
            }
            P2Profile.Validate(profile);
            if (!virtualAnchor)
                RequireNoResidualBlock();
            RequireDesignerBuild(_selectedSettings?.HasEdits == true);
            if (P2Contract.DesignNeedsCentralMultiStar(_selectedMaster) || _selectedSettings?.RequiresDesignedPhysics == true)
                RequireCentralCompatibility(_selectedSettings?.RequiresBirthFlyby == true);
            if (!profile.UsesSizeMultipliers)
                throw new TitanWorldsGenerationException("Profile", "profile.generatorVersion",
                    "For a new game, choose an effective-radius multiplier profile. " +
                    "Open Titan Worlds and save a new multiplier design under a different name. Existing saves keep their original sizes.");
            if (desc.galaxyAlgo != UniverseGen.algoVersion && desc.galaxyAlgo != P2Contract.CustomGalaxyAlgorithm)
            {
                throw new TitanWorldsGenerationException("Profile", "gameDesc.galaxyAlgo",
                    "an expanded world must start from the vanilla generation algorithm descriptor.");
            }
            if (NewGameSettings.TooManySystemsReason(desc.starCount) is string tooMany)
                throw new TitanWorldsGenerationException("Profile", "gameDesc.starCount", tooMany);
            if (desc.starCount < NewGameSettings.MinStarCount || desc.starCount > NewGameSettings.MaxStarCount)
            {
                throw new TitanWorldsGenerationException("Profile", "gameDesc.starCount",
                    "expanded generation is limited to the validated " + NewGameSettings.MinStarCount + ".." +
                    NewGameSettings.MaxStarCount + " star range.");
            }
            SelectedProfile = profile;
            desc.galaxyAlgo = P2Contract.CustomGalaxyAlgorithm;
        }

        /// <summary>Freeze the contract for a new/preview generation, or restore one for load.</summary>
        private static void RequireNoResidualBlock()
        {
            if (Migration.MigrationSession.Blocked)
                throw new TitanWorldsGenerationException("Compatibility", "upgrade", "Restart DSP after an incomplete scan observer removal.");
            if (!OptionalPatchGroups.ResidualPatchesBlockWorlds) return;
            throw new TitanWorldsGenerationException("Compatibility", "optionalPatches",
                OptionalPatchGroups.ResidualReason ?? "optional patch cleanup could not be verified.");
        }

        private static void RequireDesignerBuild(bool designed)
        {
            if (designed && TitanWorldsPlugin.Identity?.StaticVerified != true)
                throw new TitanWorldsGenerationException("Compatibility", "assembly",
                    "the original assembly identity is not verified.");
        }

        private static void RequireCentralCompatibility(bool birthFlyby)
        {
            if (TitanWorldsPlugin.CentralPhysicsAvailable) return;
            string reason = TitanWorldsPlugin.CentralUnavailableReason;
            if (string.IsNullOrEmpty(reason))
                reason = "the central multi-star physical dependency group matched no audited profile.";
            string blocked = birthFlyby
                ? "The chosen starting star is blocked because its guide flyby protection could not be verified for this DSP build ("
                : "Central multi-star worlds are blocked because their physical behaviour could not be verified for this DSP build (";
            throw new TitanWorldsGenerationException("Compatibility", "master.central",
                blocked + reason + "). Ordinary single-star and virtual-anchor worlds remain available.");
        }

        internal static void RequireCompatibilityForWorld(P2Contract contract)
        {
            if (contract == null) return;
            RequireDesignerBuild(contract.Edits != null);
            RequireNoResidualBlock();
            if (contract.RequiresCentralPhysics)
                RequireCentralCompatibility(contract.Edits?.RequiresBirthFlyby == true);
        }

        /// <summary>The suns a new census may hold: the lobby host's budget when joining, else this install's (0: no provider).</summary>
        internal static int CensusBudget => CensusBudgetFor(_generationSettings);

        internal static int CensusBudgetFor(FrozenNewGameSettings settings) =>
            settings?.CensusBudget ?? (WideSystems.HasSunProvider ? StarCapacity.MaxStars : 0);

        internal static void BeginGeneration(GameDesc desc, GenerationInput input, string context)
        {
            if (desc != null && P2Contract.DescriptorIsCustom(desc))
                RequireNoResidualBlock();
            P2Profile selected = SelectedProfile;
            MasterDesign master = _selectedMaster;
            FrozenNewGameSettings settings = _selectedSettings;
            ResetPerGeneration();
            SelectedProfile = selected;
            _generationSettings = settings;
            if (!P2Contract.DescriptorIsCustom(desc))
            {
                Mode = ModeVanilla;
                return;
            }
            if (context == Migration.MigrationGeneration.Context)
            {
                var candidate = Migration.MigrationGeneration.Claim(desc);
                // Redrawn census rows are empty until the native stellar pass.
                if (candidate.Edits?.HasMultiple == true)
                {
                    RequireCentralCompatibility(candidate.Edits.RequiresBirthFlyby);
                    CentralMultiStarRuntime.RequireAvailable(input.IsPeaceMode, candidate.UsesCombatLayout);
                }
                AdoptContract(input, candidate, false);
                return;
            }
            if (context == GenerationContext.Load)
            {
                ResolveLoad(input);
                return;
            }
            if (HostWorldSync.HostContract is P2Contract hostContract)
            {
                AdoptContract(input, hostContract, HostWorldSync.HostLegacyBuildPlane);
                return;
            }
            if (SelectedProfile == null)
            {
                throw new TitanWorldsGenerationException("Persistence", "contract",
                    "the expanded descriptor has no selected profile to build from.");
            }
            var contract = PrepareNewSurfaceContract(SelectedProfile, master, settings?.UsesAstrophysicalRules == true);
            contract.AttachEdits(settings?.CopyEdits());
            SelectedProfile = contract.Profile;
            contract.Input = input;
            contract.UsesCombatLayout = !input.IsPeaceMode;
            if (context == GenerationContext.NewGame && WideSystems.NewGameBlockReason(contract.UsesWideSystems) is string wideReason)
                throw new TitanWorldsGenerationException("Central multi-star", "master.wide", wideReason);
            RequireCombatConsumers(input.IsPeaceMode);
            RequireCapacityConsumers(contract);
            contract.EffectiveThemeIds = input.EffectiveThemeIds;
            contract.AssemblySha256 = TitanWorldsPlugin.Identity == null ? "" : TitanWorldsPlugin.Identity.AssemblySha256;
            contract.GameVersion = TitanWorldsPlugin.Identity == null ? "" : TitanWorldsPlugin.Identity.GameVersion;
            contract.BirthStarId = 1;
            BuildingContract = contract;
            _buildingStars = new List<StarContract>(input.RequestedStarCount);
            Mode = context == GenerationContext.Preview ? ModeExpandedPreview : ModeExpandedNew;
        }

        internal static P2Contract PrepareNewSurfaceContract(P2Profile profile, MasterDesign design) =>
            PrepareNewSurfaceContract(profile, design, false);

        internal static P2Contract PrepareNewSurfaceContract(P2Profile profile, MasterDesign design, bool astrophysical)
        {
            P2Profile layout = profile.Clone();
            MasterDesign master = design?.Clone();
            P2Profile naturalBirth = null;
            if (layout.UsesSizeMultipliers)
            {
                // Only new generation upgrades the surface layout. Saved worlds
                // restore the exact stamped grid and resource policy instead.
                bool natural = layout.PlanetaryLayout != null;
                bool randomSizes = layout.PlanetaryLayout?.RandomizeAllSizes == true;
                layout.GeneratorVersionStamp = natural ? layout.PlanetaryLayout.GeneratorVersion(astrophysical) :
                    astrophysical ? P2Profile.AstrophysicalGeneratorVersion :
                    master?.UsesVariedSurface == true ? P2Profile.MasterVariedSurfaceGeneratorVersion : P2Profile.SurfaceGeneratorVersion;
                if (natural && master == null)
                {
                    naturalBirth = P2Profile.CreateNewGeneration();
                    naturalBirth.GeneratorVersionStamp = layout.GeneratorVersionStamp;
                    naturalBirth.PlanetaryLayout = PlanetaryLayout.CreateBirth(layout.PlanetaryLayout);
                    if (randomSizes)
                    {
                        naturalBirth.PlanetaryLayout.RockySizes = layout.PlanetaryLayout.RockySizes.Clone();
                        naturalBirth.PlanetaryLayout.GiantSizes = layout.PlanetaryLayout.GiantSizes.Clone();
                    }
                }
                else if (master != null)
                {
                    if (astrophysical || natural) master.UsesVariedSurface = false;
                    foreach (MasterStar host in master.Stars)
                    {
                        if (natural && host.Layout.PlanetaryLayout == null)
                            host.Layout.PlanetaryLayout = master.Stars[0].Layout.PlanetaryLayout?.Clone() ??
                                PlanetaryLayout.CreateBirth(layout.PlanetaryLayout);
                        host.Layout.GeneratorVersionStamp = layout.GeneratorVersionStamp;
                    }
                }
            }
            return new P2Contract
            {
                GeneratorVersion = layout.GeneratorVersionStamp, Profile = layout, Master = master, NaturalBirthProfile = naturalBirth,
                UsesUndampedVeinScreening = layout.GeneratorVersionStamp == P2Profile.BirthSizeAstrophysicalGeneratorVersion
            };
        }

        private static void ResolveLoad(GenerationInput input)
        {
            string path = LoadSavePath;
            if (path == null)
            {
                throw new TitanWorldsGenerationException("Persistence", "save",
                    "custom save metadata cannot be resolved outside a save-load entry point.");
            }
            string mainHash = SaveMetadataStore.HashFile(path);
            SidecarLoadResult loaded;
            try
            {
                loaded = Migration.MigrationSession.Observing(path)
                    ? Migration.MigrationFiles.LoadPair(path, mainHash) : SaveMetadataStore.Load(path, mainHash);
            }
            catch (Exception e)
            {
                throw new TitanWorldsGenerationException("Persistence", "save",
                    "custom save metadata could not be verified (" + e.GetType().Name + ": " + e.Message + ").", e);
            }
            if (loaded.Error != null)
            {
                throw new TitanWorldsGenerationException("Persistence", "save", loaded.Error);
            }
            if (loaded.Contract?.Upgrades != null && Migration.MigrationFiles.Pending(path) &&
                !Migration.MigrationSession.Observing(path))
                throw new TitanWorldsGenerationException("Persistence", "upgrade",
                    "This older verification slot is quarantined. Keep the source and create a new copy.");
            AdoptContract(input, loaded.Contract, loaded.LegacyBuildPlane);
            Migration.MigrationSession.Bind(path, mainHash);
        }

        /// <summary>
        /// Pre-checks a Nebula host's previewed settings before a client adopts them, so an install lacking
        /// central physics, a sun provider or clean optional patches refuses before the host pauses for it.
        /// </summary>
        internal static void RequireAdoptableSettings(FrozenNewGameSettings settings)
        {
            if (settings == null || settings.VirtualAnchor) return;
            MasterDesign master = settings.CopyMaster();
            if (!settings.Expanded && master == null) return;
            if (TitanWorldsPlugin.Identity == null || !TitanWorldsPlugin.Identity.StaticVerified)
            {
                throw new TitanWorldsGenerationException("Compatibility", "assembly",
                    "the original assembly identity is not verified.");
            }
            RequireNoResidualBlock();
            RequireDesignerBuild(settings.HasEdits);
            if (P2Contract.DesignNeedsCentralMultiStar(master) || settings.RequiresDesignedPhysics)
                RequireCentralCompatibility(settings.RequiresBirthFlyby);
            if (WideSystems.NewGameBlockReason(master?.UsesWideSystems == true) is string wideReason)
                throw new TitanWorldsGenerationException("Sun provider", "master.wide", wideReason);
        }

        /// <summary>
        /// The checks a contract must pass before a generation adopts it, whether from a save or a Nebula host.
        /// A client runs them when it imports the host's world, so a refusal comes before the host pauses for it.
        /// </summary>
        internal static void RequireAdoptable(P2Contract contract)
        {
            if (TitanWorldsPlugin.Identity == null || !TitanWorldsPlugin.Identity.StaticVerified)
            {
                throw new TitanWorldsGenerationException("Compatibility", "assembly",
                    "the original assembly identity is not verified.");
            }
            RequireCompatibilityForWorld(contract);
            bool peace = contract.Input.IsPeaceMode;
            RequireCombatConsumers(peace);
            RequireCapacityConsumers(contract);
            if (contract.NeedsCentralMultiStar)
                CentralMultiStarRuntime.RequireAvailable(peace, contract.UsesCombatLayout);
            else if (contract.HasMovingHierarchy)
                MasterRuntimePolicy.RequireAvailable(TitanWorldsPlugin.MovingStarSystemsEnabled, peace);
            if (SunMapping.LoadBlockReason(contract.Suns, contract.WideHosts().Select(h => (h.Id, h.Members.Length)).ToArray(),
                contract.Stars.Length, WideSystems.Provider) is string sunBlock)
                throw new TitanWorldsGenerationException("Sun provider", "sunProvider", sunBlock);
            if (contract.Profile != null && contract.Profile.TerrestrialRadius != 200 &&
                contract.GeneratorVersion == P2Profile.LegacyGeneratorVersion)
            {
                throw new TitanWorldsGenerationException("Persistence", "contract.generatorVersion",
                    "this expanded save uses an older foundation-grid representation; recreate it with the current generator. Keep the old save only for diagnosis.");
            }
            if (!string.IsNullOrEmpty(contract.GameVersion) &&
                !string.IsNullOrEmpty(TitanWorldsPlugin.Identity.GameVersion) &&
                !GameBuildIdentity.IsSameMajorGameVersion(contract.GameVersion, TitanWorldsPlugin.Identity.GameVersion))
            {
                throw new TitanWorldsGenerationException("Persistence", "contract.gameVersion",
                    "the save was created by major game version '" + contract.GameVersion +
                    "', which is incompatible with current version '" + TitanWorldsPlugin.Identity.GameVersion + "'.");
            }
        }

        /// <summary>Restore a frozen contract (save sidecar or Nebula host) as the generation to reproduce.</summary>
        private static void AdoptContract(GenerationInput input, P2Contract contract, bool legacyBuildPlane)
        {
            RequireAdoptable(contract);
            if (!string.Equals(contract.AssemblySha256, TitanWorldsPlugin.Identity.AssemblySha256,
                    StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(contract.GameVersion) &&
                 !string.Equals(contract.GameVersion, TitanWorldsPlugin.Identity.GameVersion,
                     StringComparison.OrdinalIgnoreCase)))
            {
                TitanWorldsPlugin.SafeLogWarning(
                    "TW_SAVE_BUILD_DIFFERENT saveGameVersion=" + (contract.GameVersion ?? "") +
                    " currentGameVersion=" + (TitanWorldsPlugin.Identity.GameVersion ?? "") +
                    " saveAssemblySha256=" + (contract.AssemblySha256 ?? "") +
                    " currentAssemblySha256=" + (TitanWorldsPlugin.Identity.AssemblySha256 ?? ""));
            }
            VerifyDescriptorMatchesContract(input, contract);
            LoadedContract = contract;
            if (_loadScope != null) _loadScope.LegacyBuildPlane = legacyBuildPlane ? contract : null;
            Mode = ModeExpandedLoad;
        }

        private static void RequireCombatConsumers(bool peace)
        {
            if (!peace && CountConsumerPatches.CombatBlockReason is string reason)
                throw new TitanWorldsGenerationException("Dark Fog", "expanded.planetConsumers", reason);
        }

        private static void RequireCapacityConsumers(P2Contract contract)
        {
            if (CountConsumerPatches.CapacityBlockReason(contract) is string reason)
                throw new TitanWorldsGenerationException("Planetary layout", "expanded.planetConsumers", reason);
        }

        internal static void VerifyDescriptorMatchesContract(GenerationInput input, P2Contract contract)
        {
            GenerationInput expected = contract.Input;
            Mismatch(expected.Seed != input.Seed, "input.seed", "save descriptor seed differs from the contract.");
            Mismatch(expected.RequestedStarCount != input.RequestedStarCount, "input.starCount",
                "save descriptor star count differs from the contract.");
            Mismatch(expected.AlgorithmVersion != input.AlgorithmVersion, "input.algorithmVersion",
                "save descriptor algorithm marker differs from the contract.");
            Mismatch(expected.ResourceMultiplier != input.ResourceMultiplier, "input.resourceMultiplier",
                "save descriptor resource multiplier differs from the contract.");
            Mismatch(expected.StarNameLcid != input.StarNameLcid, "input.starNameLcid",
                "save descriptor name language differs from the contract.");
            Mismatch(expected.PlayerProto != input.PlayerProto, "input.playerProto",
                "save descriptor player prototype differs from the contract.");
            Mismatch(expected.IsPeaceMode != input.IsPeaceMode, "input.isPeaceMode",
                "save descriptor peace mode differs from the contract.");
            // isSandboxMode can legitimately flip when the vanilla death flow
            // converts a run to sandbox; it does not participate in galaxy generation.
            // Peace mode does change Dark Fog generation, so it stays strict.
            Mismatch(!SameThemes(expected.RequestedThemeIds, input.RequestedThemeIds), "input.requestedThemeIds",
                "save descriptor theme set differs from the contract.");
            Mismatch(!SameThemes(expected.EffectiveThemeIds, input.EffectiveThemeIds), "input.effectiveThemeIds",
                "the current theme order differs from the creation-time theme order.");
            Mismatch(!string.Equals(expected.CreationVersion, input.CreationVersion, StringComparison.Ordinal),
                "input.creationVersion", "save descriptor creation version differs from the contract.");
            Mismatch((expected.Combat == null) != (input.Combat == null), "input.combat",
                "save descriptor combat settings differ from the contract.");
            if (expected.Combat != null && input.Combat != null)
            {
                Mismatch(expected.Combat.Aggressiveness != input.Combat.Aggressiveness ||
                        expected.Combat.InitialLevel != input.Combat.InitialLevel ||
                        expected.Combat.InitialGrowth != input.Combat.InitialGrowth ||
                        expected.Combat.InitialColonize != input.Combat.InitialColonize ||
                        expected.Combat.MaxDensity != input.Combat.MaxDensity ||
                        expected.Combat.GrowthSpeedFactor != input.Combat.GrowthSpeedFactor ||
                        expected.Combat.PowerThreatFactor != input.Combat.PowerThreatFactor ||
                        expected.Combat.BattleThreatFactor != input.Combat.BattleThreatFactor ||
                        expected.Combat.BattleExpFactor != input.Combat.BattleExpFactor,
                    "input.combat", "save descriptor combat settings differ from the contract.");
            }
        }

        internal static void VerifySaveDescriptor(GameDesc gameDesc, P2Contract contract)
        {
            GenerationInput current = VanillaSnapshotAdapter.CaptureInput(gameDesc);
            current.EffectiveThemeIds = ThemeProto.themeIds == null ? null : (int[])ThemeProto.themeIds.Clone();
            VerifyDescriptorMatchesContract(current, contract);
        }

        private static void Mismatch(bool bad, string path, string reason)
        {
            if (bad) throw new TitanWorldsGenerationException("Persistence", path, reason);
        }

        private static bool SameThemes(int[] a, int[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>Contract for one star during CreateStarPlanets, or null for vanilla.</summary>
        internal static void ApplyContractBirthIds(GalaxyData galaxy)
        {
            if (!IsExpanded || galaxy == null) return;
            P2Contract world = LoadedContract ?? BuildingContract;
            if (world?.Edits?.For(1)?.Planets is PlanetTree tree && tree.Nodes.Any(n => n.ThemeId > 0))
            {
                StarContract star0 = Mode == ModeExpandedLoad
                    ? LoadedContract?.Stars?[0]
                    : (_buildingStars != null && _buildingStars.Count > 0 ? _buildingStars[0] : null);
                if (star0 != null)
                {
                    galaxy.birthStarId = 1;
                    galaxy.birthPlanetId = ContractFactory.BirthPlanetId(star0);
                }
            }
        }

        internal static StarContract StarContractFor(int starIndex, int starSeed)
        {
            if (Mode == ModeExpandedLoad)
            {
                if (LoadedContract == null || starIndex < 0 || starIndex >= LoadedContract.Stars.Length)
                    throw new TitanWorldsGenerationException("Persistence", "stars[" + starIndex + "]",
                        "the frozen contract does not cover this star.");
                StarContract star = LoadedContract.Stars[starIndex];
                if (star.Seed != starSeed)
                    throw new TitanWorldsGenerationException("Persistence", "stars[" + starIndex + "].seed",
                        "regenerated star seed differs from the frozen contract; the world cannot be reproduced.");
                return star;
            }
            if (Mode == ModeExpandedNew || Mode == ModeExpandedPreview)
            {
                if (BuildingContract == null) throw new TitanWorldsGenerationException("Persistence", "contract",
                    "the expanded contract was not initialized.");
                StarContract star = ContractFactory.CreateForWorld(BuildingContract, starIndex, starSeed);
                _buildingStars.Add(star);
                return star;
            }
            return null;
        }

        /// <summary>Finalize the new contract or verify the restored one.</summary>
        internal static P2Contract FinishGeneration(GalaxyData galaxy, bool fastProbe,
            GalaxySetupHooks.Selection panel = null)
        {
            if (!IsExpanded) return null;
            if (Mode == ModeExpandedLoad)
            {
                LoadedContract.ValidateStructure();
                Migration.VanillaWorld.Verify(galaxy, LoadedContract);
                CentralMultiStarRuntime.ValidateGalaxy(galaxy, LoadedContract);
                ExpandedSystemGenerator.ValidateCombatNeighbors(galaxy, LoadedContract);
                return LoadedContract;
            }
            if (_buildingStars == null || _buildingStars.Count == 0 ||
                _buildingStars.Count > BuildingContract.Input.RequestedStarCount)
            {
                throw new TitanWorldsGenerationException("Persistence", "contract.stars",
                    "the frozen contract did not cover the generated stars.");
            }
            BuildingContract.Stars = _buildingStars.ToArray();
            BuildingContract.BirthPlanetId = ContractFactory.BirthPlanetId(BuildingContract.Stars[0]);
            BuildingContract.ValidateStructure();
            CentralMultiStarRuntime.ValidateGalaxy(galaxy, BuildingContract);
            ExpandedSystemGenerator.ValidateCombatNeighbors(galaxy, BuildingContract);
            if (fastProbe) return BuildingContract;
            if (PreviewAnalysis.ShouldDefer(BuildingContract, panel?.AllowDeferredAnalysis == true,
                Mode == ModeExpandedPreview))
            {
                panel.DeferredContract = BuildingContract;
                return BuildingContract;
            }
            BuildingContract.InputFingerprint = P2ContractJson.ComputeInputFingerprint(BuildingContract);
            BuildingContract.ContractSha256 = P2ContractJson.ComputeNewWorldHash(BuildingContract);
            if ((BuildingContract.HasCentralMultiStar || BuildingContract.HasGalacticMultiplicity ||
                BuildingContract.UsesNaturalLayout && _generationSettings != null) && Mode == ModeExpandedNew &&
                _generationSettings?.CentralPreviewFingerprint != BuildingContract.InputFingerprint)
                throw new TitanWorldsGenerationException("Generation", "profile.preview",
                    "The generated systems differ from the finalized preview. Refresh the preview before starting.");
            return BuildingContract;
        }

        internal static void ResetPerGeneration()
        {
            Mode = ModeVanilla;
            LoadedContract = null;
            BuildingContract = null;
            _buildingStars = null;
            SelectedProfile = null;
            _selectedMaster = null;
            _selectedSettings = null;
            _generationSettings = null;
        }

        internal static void Clear()
        {
            CurrentContract = null;
            _publishedGalaxy = null;
            WorldContracts.Clear();
            _loadScope = null;
            WorldFeatureState.Publish(null, null);
            ResetPerGeneration();
        }

        internal static P2Contract ContractFor(GalaxyData galaxy) =>
            galaxy != null && WorldContracts.TryGetValue(galaxy, out var world) ? world : null;

        internal static void RegisterWorld(GalaxyData galaxy, P2Contract contract)
        {
            if (galaxy == null || contract == null) return;
            if (!ReferenceEquals(WorldContracts.GetValue(galaxy, _ => contract), contract))
                throw new InvalidOperationException("A different contract already owns this galaxy.");
        }

        // The native owner has assigned this galaxy, or a nested load is returning to it.
        internal static void PublishWorld(GalaxyData galaxy)
        {
            _publishedGalaxy = galaxy;
            CurrentContract = ContractFor(galaxy);
            CentralMultiStarRuntime.PublishSimulationHosts(galaxy, CurrentContract);
            WorldFeatureState.Publish(galaxy, CurrentContract);
        }

        internal static void UnregisterWorld(GalaxyData galaxy)
        {
            if (galaxy == null) return;
            WorldContracts.Remove(galaxy);
            for (var scope = _loadScope; scope != null; scope = scope.Previous)
                if (ReferenceEquals(scope.WorldBeforeLoad, galaxy)) scope.WorldBeforeLoad = null;
            if (ReferenceEquals(_publishedGalaxy, galaxy)) PublishWorld(null);
        }
    }
}
