using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Generation;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>
    /// Immutable generation contract for one expanded world. It is stored in the save
    /// sidecar and restored before UniverseGen.CreateGalaxy on load. It records the
    /// descriptor, the profile parameters, the explicit per-star layout and every
    /// per-body seed, so reproduction never depends on current defaults or a later
    /// layout algorithm change.
    /// </summary>
    public sealed class P2Contract
    {
        public const string SchemaName = "titanworlds-p2-contract";
        public const int SchemaVersion = 1;
        public const int MultiplierSchemaVersion = 2;
        public const int CombatSchemaVersion = 3;
        public const int AstrophysicalSchemaVersion = 4;
        public const int NaturalLayoutSchemaVersion = 5;
        public const string MasterSchemaName = "titanworlds-p4-contract";
        public const int MasterSchemaVersion = 1;
        public const int MovingMasterSchemaVersion = 2;
        public const int MultiplierMasterSchemaVersion = 3;
        public const int CentralMasterSchemaVersion = 5;
        public const int GalacticMasterSchemaVersion = 6;
        public const int CombatMasterSchemaVersion = 7;
        public const int AstrophysicalMasterSchemaVersion = 8;
        public const int NaturalMasterLayoutSchemaVersion = 9;
        internal const int DesignerSchemaVersion = 10;
        internal GalaxyEdits Edits;
        internal SystemUpgrades Upgrades;
        internal bool IsVanillaOverlay => Upgrades?.Vanilla == true;
        internal bool RetainsNativeHost(int id) => IsVanillaOverlay && !Upgrades.Hosts.ContainsKey(id);
        internal bool ScreenVeinsFor(int hostId) => UsesUndampedVeinScreening ||
            (UsesAstrophysicalRules && Upgrades?.Extended == false && Upgrades.Hosts.ContainsKey(hostId));
        // Unmarked designer saves retain their original planet and Dyson intervals.
        internal bool UsesDesignerDysonLimits;
        internal bool UsesDesignerDysonLimitsFor(int hostId) =>
            Upgrades != null && Upgrades.Hosts.TryGetValue(hostId, out SystemUpgrades.Rule rule)
                ? rule.DesignerClearance : UsesDesignerDysonLimits && Edits?.For(hostId) != null;

        /// <summary>
        /// Custom identity marker stored in GameDesc.galaxyAlgo. Vanilla only range-checks
        /// this field (20200101..20591231) and always writes 20200403 itself, so an
        /// in-range marker persists in the ordinary save without changing vanilla
        /// generation. This is the main-save identity: a sidecar cannot be mistaken for
        /// a vanilla save.
        /// </summary>
        public const int CustomGalaxyAlgorithm = 20260401;

        public string GeneratorVersion = P2Profile.ScaledGeneratorVersion;
        public int LayoutVersion = P2Profile.LayoutVersion;
        public P2Profile Profile;
        internal P2Profile NaturalBirthProfile;
        public MasterDesign Master;
        internal CentralMultiStarContract Central;
        internal GalacticCentralContract Galactic;
        public GenerationInput Input;
        public int[] EffectiveThemeIds;
        public StarContract[] Stars;
        public int BirthStarId;
        public int BirthPlanetId;
        public string AssemblySha256;
        public string GameVersion;
        public string InputFingerprint;   // canonical hash of descriptor+profile+layout+seeds
        public string ContractSha256;     // canonical hash of the complete contract document
        internal bool UsesCombatLayout;
        // Sun mapping of the wide hosts, outside both contract hashes; SaveMetadataStore keeps it next to the contract.
        internal SunMapping Suns;
        // Layout 4 shipped before undamped screening. Its original scans must
        // still match the veins generated when a player first visits the body.
        internal bool UsesUndampedVeinScreening;

        public bool HasCustomMarker
        {
            get { return Input != null && Input.AlgorithmVersion == CustomGalaxyAlgorithm; }
        }

        internal bool HasCentralMultiStar => Edits?.Stellar(1) is HostEdit birth ? birth.Members.Length > 1 : Master?.IsCentral == true;
        internal bool HasGalacticMultiplicity => Master?.UsesGalaxyMultiplicity == true;
        internal bool UsesWideSystems => Master?.UsesWideSystems == true;

        /// <summary>The wide hosts as (star id, frozen member records), ascending.</summary>
        internal (int Id, CentralStarMember[] Members)[] WideHosts() => Galactic?.Systems == null ?
            new (int, CentralStarMember[])[0] :
            Galactic.Systems.Where(row => row?.Central?.IsWide == true).OrderBy(row => row.HostId)
                .Select(row => (row.HostId, row.Central.Members)).ToArray();
        internal CentralMultiStarContract BirthCentral => HasGalacticMultiplicity ? Galactic?.BirthSystem : Central;
        internal bool HasMovingHierarchy => Master?.Stars?.Length > 1 && !Master.IsCentral;

        /// <summary>
        /// True only when the world actually depends on central multi-star
        /// behaviour. Galaxy-wide multiplicity with a maximum of one, or a frozen
        /// census whose every host has one star, keeps the ordinary single-star
        /// contract and must not be treated as a central world.
        /// </summary>
        internal bool NeedsCentralMultiStar
        {
            get
            {
                if (Master == null) return false;
                if (Master.UsesGalaxyMultiplicity)
                {
                    if (Galactic?.Systems != null)
                    {
                        foreach (GalacticSystemContract row in Galactic.Systems)
                            if (row != null && row.Count > 1) return true;
                        return false;
                    }
                    return Edits?.HasMultiple == true || Master.Stars != null && Master.Stars.Length > 1;
                }
                return Master.IsCentral && Master.Stars != null && Master.Stars.Length > 1;
            }
        }

        // A manually chosen birth primary uses the guide flyby patch even if
        // the entire galaxy contains only single-star systems.
        internal bool RequiresCentralPhysics => NeedsCentralMultiStar || Edits?.RequiresBirthFlyby == true;

        internal static bool DesignNeedsCentralMultiStar(MasterDesign design)
        {
            if (design == null) return false;
            if (design.UsesGalaxyMultiplicity || design.IsCentral)
                return design.Stars != null && design.Stars.Length > 1;
            return false;
        }
        public bool UsesSizeMultipliers => P2Profile.IsMultiplierGenerator(GeneratorVersion);
        internal bool UsesGenOneTerrain => GeneratorVersion == P2Profile.LegacyGeneratorVersion;
        internal bool UsesVariedSurface => GeneratorVersion == P2Profile.MasterVariedSurfaceGeneratorVersion;
        internal bool UsesNaturalLayout => P2Profile.IsNaturalGenerator(GeneratorVersion);
        internal bool UsesAstrophysicalRules => P2Profile.IsAstrophysicalGenerator(GeneratorVersion);
        internal bool UsesAreaVeins => UsesVariedSurface || UsesAstrophysicalRules || UsesNaturalLayout;
        internal bool UsesRefinedSurface => UsesAreaVeins || GeneratorVersion == P2Profile.SurfaceGeneratorVersion;

        internal P2Contract DeepClone()
        {
            var copy = (P2Contract)MemberwiseClone();
            copy.Edits = Edits?.Clone();
            copy.Upgrades = Upgrades?.Clone();
            copy.Profile = Profile?.Clone();
            copy.NaturalBirthProfile = NaturalBirthProfile?.Clone();
            copy.Master = Master?.Clone();
            copy.Central = Central?.Clone();
            copy.Galactic = Galactic?.Clone();
            copy.Suns = Suns?.Clone();
            int[] themes = EffectiveThemeIds == null ? null : (int[])EffectiveThemeIds.Clone();
            copy.EffectiveThemeIds = themes;
            if (Input != null)
            {
                var input = new GenerationInput
                {
                    AlgorithmVersion = Input.AlgorithmVersion,
                    Seed = Input.Seed,
                    RequestedStarCount = Input.RequestedStarCount,
                    ResourceMultiplier = Input.ResourceMultiplier,
                    RequestedThemeIds = Input.RequestedThemeIds == null ? null : (int[])Input.RequestedThemeIds.Clone(),
                    EffectiveThemeIds = ReferenceEquals(Input.EffectiveThemeIds, EffectiveThemeIds)
                        ? themes : (Input.EffectiveThemeIds == null ? null : (int[])Input.EffectiveThemeIds.Clone()),
                    CreationVersion = Input.CreationVersion,
                    StarNameLcid = Input.StarNameLcid,
                    PlayerProto = Input.PlayerProto,
                    IsPeaceMode = Input.IsPeaceMode,
                    IsSandboxMode = Input.IsSandboxMode,
                    Combat = Input.Combat == null ? null : new CombatSnapshot
                    {
                        Aggressiveness = Input.Combat.Aggressiveness,
                        InitialLevel = Input.Combat.InitialLevel,
                        InitialGrowth = Input.Combat.InitialGrowth,
                        InitialColonize = Input.Combat.InitialColonize,
                        MaxDensity = Input.Combat.MaxDensity,
                        GrowthSpeedFactor = Input.Combat.GrowthSpeedFactor,
                        PowerThreatFactor = Input.Combat.PowerThreatFactor,
                        BattleThreatFactor = Input.Combat.BattleThreatFactor,
                        BattleExpFactor = Input.Combat.BattleExpFactor
                    }
                };
                copy.Input = input;
            }
            if (Stars != null)
            {
                bool astro = UsesAstrophysicalRules;
                copy.Stars = new StarContract[Stars.Length];
                for (int i = 0; i < Stars.Length; i++)
                {
                    StarContract s = Stars[i];
                    if (s == null) continue;
                    var sc = new StarContract
                    {
                        Index = s.Index,
                        Seed = s.Seed,
                        HiveOrbits = s.HiveOrbits == null ? null : (CombatHiveOrbit[])s.HiveOrbits.Clone(),
                        NativeIdentity = s.NativeIdentity,
                        Evolution = s.Evolution,
                        UnavailableReserves = s.UnavailableReserves
                    };
                    if (s.Bodies != null)
                    {
                        sc.Bodies = new BodyContract[s.Bodies.Length];
                        for (int j = 0; j < s.Bodies.Length; j++)
                        {
                            BodyContract b = s.Bodies[j];
                            if (b == null) continue;
                            var bc = new BodyContract
                            {
                                Index = b.Index, IsMoon = b.IsMoon, Gas = b.Gas, Birth = b.Birth,
                                PrimaryOrdinal = b.PrimaryOrdinal, MoonSlot = b.MoonSlot, OrbitIndex = b.OrbitIndex,
                                ParentOrdinal = b.ParentOrdinal, ParentIndex = b.ParentIndex,
                                Radius = b.Radius, GasScale = b.GasScale, InfoSeed = b.InfoSeed, GenSeed = b.GenSeed,
                                SizeCategory = b.SizeCategory, ActualRadius = b.ActualRadius, ThemeId = b.ThemeId,
                                OrbitRadiusAu = b.OrbitRadiusAu, OrbitalPeriodSeconds = b.OrbitalPeriodSeconds,
                                Surface = b.Surface, ThemeOverride = b.ThemeOverride, Rotation = b.Rotation,
                                IncludeVeins = b.IncludeVeins, ExcludeVeins = b.ExcludeVeins
                            };
                            if (astro) CloneEvolutionVeins(b, bc);
                            sc.Bodies[j] = bc;
                        }
                    }
                    copy.Stars[i] = sc;
                }
            }
            return copy;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CloneEvolutionVeins(BodyContract source, BodyContract target)
        {
            if (source.EvolutionVeins != null)
                target.EvolutionVeins = (EvolutionVeinGoal[])source.EvolutionVeins.Clone();
        }

        public static bool DescriptorIsCustom(GameDesc desc)
        {
            return desc != null && desc.galaxyAlgo == CustomGalaxyAlgorithm;
        }

        public int TotalBodies
        {
            get
            {
                int total = 0;
                if (Stars != null) foreach (StarContract star in Stars) if (star != null) total += star.Bodies.Length;
                return total;
            }
        }

        public P2Profile LayoutFor(int starIndex)
        {
            if (UsesNaturalLayout && Edits?.For(starIndex + 1)?.Planets is PlanetTree tree)
                return tree.Project(starIndex == 0 ? Master.Stars[0].Layout : Profile, starIndex == 0);
            if (starIndex == 0 && NaturalBirthProfile != null) return NaturalBirthProfile;
            MasterStar[] hosts = Master?.Stars;
            if ((Master?.IsCentral == true || HasCentralMultiStar) && starIndex != 0) return Profile;
            return hosts != null && (uint)starIndex < (uint)hosts.Length ? hosts[starIndex].Layout : Profile;
        }

        internal void AttachEdits(GalaxyEdits edits)
        {
            Edits = edits;
            UsesDesignerDysonLimits = edits != null;
            if (edits?.For(1)?.Planets is PlanetTree tree)
            {
                int size = tree.Find(tree.BirthKey).Steps;
                Profile.PlanetaryLayout.BirthSizeSteps = size;
                Master.Stars[0].Layout.PlanetaryLayout.BirthSizeSteps = size;
            }
        }

        public void ValidateStructure() => ValidateStructure(false);

        public void ValidateStructure(bool allowPendingSizes)
        {
            P2Profile.Validate(Profile);
            P2Contract.Require(Input != null, "input", "contract descriptor snapshot is missing.");
            P2Contract.Require(NewGameSettings.TooManySystemsReason(Input.RequestedStarCount) == null, "input.starCount",
                NewGameSettings.TooManySystemsReason(Input.RequestedStarCount));
            Edits?.Validate(Input.Seed, Input.RequestedStarCount, Master, Profile, Upgrades);
            P2Contract.Require(Input.AlgorithmVersion == CustomGalaxyAlgorithm, "input.algorithmVersion",
                "the custom identity marker is missing.");
            P2Contract.Require(Input.Seed != int.MinValue, "input.seed", "invalid seed.");
            P2Contract.Require(Input.RequestedStarCount >= NewGameSettings.MinStarCount &&
                Input.RequestedStarCount <= NewGameSettings.MaxStarCount, "input.starCount",
                "star count is outside the validated " + NewGameSettings.MinStarCount + ".." + NewGameSettings.MaxStarCount + " range.");
            P2Contract.Require(Stars != null && Stars.Length > 0 && Stars.Length <= Input.RequestedStarCount, "stars",
                "the contract layout must cover 1..requested stars (vanilla may reduce the actual count).");
            Upgrades?.Validate(this);
            Require(!UsesDesignerDysonLimits || Edits != null, "dysonClearance",
                "The designer Dyson rule requires a system design.");
            if (Edits != null)
            {
                Require(UsesCombatLayout == !Input.IsPeaceMode, "hiveLayout",
                    "The designer combat layout must match the saved game mode.");
                Require(UsesUndampedVeinScreening == UsesAstrophysicalRules || Upgrades != null, "veinScreening",
                    "An astrophysical designer world requires its original vein screening rule.");
                foreach (int id in Edits.Hosts.Keys)
                    Require(id <= Stars.Length, "designer.host", "An edited host is missing from the actual galaxy.");
                if (Edits.For(1)?.Planets is PlanetTree tree)
                    Require(Master.Stars[0].Layout?.PlanetaryLayout?.BirthSizeSteps == tree.Find(tree.BirthKey).Steps,
                        "designer.birth", "The frozen birth template does not match the edited birth size.");
            }
            P2Contract.Require(EffectiveThemeIds != null && EffectiveThemeIds.Length > 0, "effectiveThemeIds",
                "the creation-time theme order is missing.");
            P2Contract.Require(P2Profile.IsKnownGeneratorVersion(GeneratorVersion),
                "generatorVersion", "unsupported generator version.");
            Require(!UsesUndampedVeinScreening || GeneratorVersion == P2Profile.BirthSizeAstrophysicalGeneratorVersion,
                "veinScreening", "Undamped vein screening requires an astrophysical layout-4 world.");
            Require(UsesVariedSurface == (Master?.UsesVariedSurface == true), "generatorVersion",
                "the varied surface generator must match the frozen Master template.");
            Require(Master == null || UsesAstrophysicalRules == Master.UsesAstrophysicalRules &&
                (!UsesAstrophysicalRules || !HasMovingHierarchy), "master",
                "the frozen Master layouts must use the selected surface generator.");
            P2Contract.Require(UsesSizeMultipliers ? Profile.GeneratorVersionStamp == GeneratorVersion : !Profile.UsesSizeMultipliers,
                "profile.generatorVersion", "the profile size semantics differ from the contract generator.");
            Require((NaturalBirthProfile != null) == (UsesNaturalLayout && Master == null), "birthLayout",
                "Only non-Master planetary layout contracts require a separate birth layout.");
            Require(UsesNaturalLayout == (Profile.PlanetaryLayout != null), "profile.planetaryLayout",
                "The planetary layout must match the frozen generator.");
            if (UsesNaturalLayout)
            {
                P2Profile.Validate(LayoutFor(0));
                P2Profile birth = LayoutFor(0);
                Require(birth.GeneratorVersionStamp == GeneratorVersion, "birthLayout.generatorVersion",
                    "The starting system must use the same planetary generator.");
                birth.PlanetaryLayout.Validate(birth: true, requireExact: true);
                Require(birth.PlanetaryLayout.BirthSizeSteps == Profile.PlanetaryLayout.BirthSizeSteps,
                    "birthLayout.birthSizeSteps", "The starting system and outer layout must agree on the birth size.");
            }
            P2Contract.Require(LayoutVersion == P2Profile.LayoutVersion, "layoutVersion", "unsupported layout version.");
            P2Contract.Require(BirthStarId == 1, "birthStarId", "the vanilla birth star is stars[0].");
            if (Master != null)
            {
                Master.Validate();
                P2Contract.Require(Master.Stars.Length <= Stars.Length, "master.stars",
                    "the generated galaxy has fewer stars than the Master hierarchy.");
                P2Contract.Require(UsesSizeMultipliers ||
                    GeneratorVersion == P2Profile.ScaledGeneratorVersion, "generatorVersion",
                    "the Master hierarchy requires a supported scaled-grid generator.");
            }
            if (HasCentralMultiStar)
            {
                Require(UsesSizeMultipliers && (Input.IsPeaceMode || UsesCombatLayout), "central",
                    "Central systems require multiplier layouts and a compatible combat contract.");
                Require(allowPendingSizes || BirthCentral != null, "central", "The frozen central system is missing.");
                foreach (MasterStar member in Master.Stars)
                    Require(member.Layout.GeneratorVersionStamp == GeneratorVersion,
                        "central.layout", "All members must retain the frozen generator version.");
            }
            if (!HasCentralMultiStar || HasGalacticMultiplicity)
                Require(Central == null, "central", "A birth-only contract requires the legacy central Master schema.");
            if (HasGalacticMultiplicity)
            {
                Require(UsesSizeMultipliers, "galactic", "Galaxy-wide Master requires multiplier layouts.");
                Require(allowPendingSizes || Galactic != null, "galactic", "The frozen galaxy-wide systems are missing.");
            }
            else Require(Galactic == null, "galactic", "A system census requires a galaxy-wide Master design.");
            if (UsesCombatLayout)
                Require(!Input.IsPeaceMode && Input.Combat != null && !HasMovingHierarchy, "hiveLayout",
                    "A new combat layout requires Dark Fog, frozen combat settings and stationary hosts.");
            int total = 0;
            int expectedTotal = 0;
            bool orderParentSizes = P2Profile.IsOrderedSizeGenerator(GeneratorVersion);
            bool usesBirthSize = P2Profile.IsBirthSizeGenerator(GeneratorVersion);
            for (int i = 0; i < Stars.Length; i++)
            {
                StarContract star = Stars[i];
                string path = "stars[" + i + "]";
                P2Contract.Require(star != null, path, "star contract is missing.");
                P2Contract.Require(star.Index == i, path + ".index", "star contract index is out of order.");
                HostEdit design = Edits?.For(i + 1);
                if (design != null)
                {
                    Require(design.NativeSeed == star.Seed, path, "The host differs from the edited system.");
                    if (design.Planets != null) ContractFactory.VerifyDesign(this, star);
                }
                P2Contract.Require(star.Seed != int.MinValue, path + ".seed", "star seed is invalid.");
                if (RetainsNativeHost(i + 1))
                {
                    VanillaHost.Validate(this, star);
                    expectedTotal += star.Bodies.Length;
                    total += star.Bodies.Length;
                    continue;
                }
                if (UsesCombatLayout && (!allowPendingSizes || star.HiveOrbits != null))
                    CombatHiveOrbitPlanner.ValidateFrozen(i + 1, star.HiveOrbits);
                else if (!UsesCombatLayout)
                    Require(star.HiveOrbits == null, path + ".hiveOrbits", "Frozen hive slots require a combat layout.");
                P2Profile layout = LayoutFor(i);
                P2Contract.Require(UsesSizeMultipliers || Master != null
                    ? layout.GeneratorVersionStamp == GeneratorVersion : !layout.UsesSizeMultipliers, path + ".profile.generatorVersion",
                    "all hosts must retain the contract's size semantics.");
                if (UsesNaturalLayout)
                {
                    Require(star.Bodies != null && star.Bodies.Length >= 1 && star.Bodies.Length <= PlanetaryLayout.MaximumBodies,
                        path + ".bodies", $"Each system must contain 1..{PlanetaryLayout.MaximumBodies} bodies.");
                    expectedTotal += star.Bodies.Length;
                }
                else
                {
                    expectedTotal += layout.BodiesPerSystem;
                    Require(star.Bodies != null && star.Bodies.Length == layout.BodiesPerSystem,
                        path + ".bodies", "each system must contain exactly the contract body count.");
                }
                var orbitIndices = new HashSet<int>();
                var moonSlots = new HashSet<(int, int)>();
                int birthCount = 0;
                int primaryCount = 0;
                int gasCount = 0;
                int moonCount = 0;
                int rockyAtMaximum = 0;
                int rockyBelowMaximum = 0;
                double rockyMaximum = layout.UsesVariedSurface
                    ? SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, layout.TerrestrialSizeSteps)
                    : 0;
                for (int j = 0; j < star.Bodies.Length; j++)
                {
                    BodyContract body = star.Bodies[j];
                    RequireBody(body != null, path, j, "", "body contract is missing.");
                    RequireBody(body.Index == j, path, j, ".index", "body index is out of order.");
                    RequireBody(body.InfoSeed != int.MinValue && body.GenSeed != int.MinValue,
                        path, j, ".seeds", "body seeds are invalid.");
                    RequireBody(body.Radius > 0 && body.Radius <= (UsesSizeMultipliers ? 1000 : 400), path, j, ".radius",
                        "body radius is outside the contracted size range.");
                    if (UsesSizeMultipliers)
                    {
                        ValidateMultiplierBody(body, layout, path, j, allowPendingSizes);
                        if (!allowPendingSizes || body.ThemeId != 0)
                        {
                            RequireBody(Array.IndexOf(EffectiveThemeIds, body.ThemeId) >= 0, path, j, ".themeId",
                                "the final native theme is outside the frozen theme order.");
                            if (UsesAstrophysicalRules)
                            {
                                bool enlargedRock = !body.Gas && (usesBirthSize || !body.Birth) &&
                                    body.ActualRadius > SizeChoices.RockyBaselineRadius;
                                RequireBody(body.Surface?.IsValid(enlargedRock) == true, path, j, ".surface",
                                    "invalid or missing frozen surface parameters.");
                            }
                        }
                    }
                    RequireBody(body.OrbitIndex >= 1 && body.OrbitIndex <= 16, path, j, ".orbitIndex",
                        "body orbit index is outside the audited table.");
                    if (!body.IsMoon)
                    {
                        primaryCount++;
                        RequireBody(body.PrimaryOrdinal == primaryCount, path, j, ".primaryOrdinal",
                            "primary ordinals must be consecutive and start at 1.");
                        RequireBody(orbitIndices.Add(body.OrbitIndex), path, j, ".orbitIndex",
                            "duplicate main-orbit index.");
                        if (UsesNaturalLayout)
                            RequireBody(body.OrbitIndex == body.PrimaryOrdinal, path, j, ".orbitIndex",
                                "Primary orbits must use consecutive native slots.");
                        if (body.Gas)
                        {
                            gasCount++;
                            RequireBody(!body.Birth, path, j, ".birth", "a gas giant cannot be the birth world.");
                            if (!UsesSizeMultipliers)
                            {
                                RequireBody(body.GasScale >= P2Profile.MinimumGasScale &&
                                    body.GasScale <= P2Profile.MaximumGasScale, path, j, ".gasScale", "gas-giant scale is outside the legacy supported range.");
                                if (Master != null)
                                    RequireBody(body.GasScale == layout.GasGiantScale, path, j, ".gasScale",
                                        "gas-giant scale differs from the assigned host layout.");
                            }
                        }
                        else
                        {
                            RequireBody(UsesSizeMultipliers || body.Radius == layout.TerrestrialRadius || body.Birth,
                                path, j, ".radius", "terrestrial radius differs from the profile.");
                            if (!body.Birth && layout.UsesVariedSurface)
                            {
                                if (body.ActualRadius == rockyMaximum) rockyAtMaximum++;
                                else rockyBelowMaximum++;
                            }
                        }
                    }
                    else
                    {
                        moonCount++;
                        RequireBody(!body.Gas, path, j, ".gas", "a gas giant cannot be a moon.");
                        RequireBody(body.ParentOrdinal > 0 && body.ParentIndex >= 0 && body.ParentIndex < j,
                            path, j, ".parent", "a moon parent must be an earlier body.");
                        BodyContract parent = star.Bodies[body.ParentIndex];
                        RequireBody(!parent.IsMoon, path, j, ".parent",
                            "nested moons are not supported.");
                        if (orderParentSizes && !parent.Gas && parent.ActualRadius > 0 && body.ActualRadius > 0)
                            RequireBody(body.ActualRadius <= parent.ActualRadius, path, j, ".actualRadius",
                                "A moon cannot exceed its rocky parent's effective radius.");
                        RequireBody(parent.PrimaryOrdinal == body.ParentOrdinal,
                            path, j, ".parent", "moon parent ordinal and index are inconsistent.");
                        RequireBody(moonSlots.Add((body.ParentOrdinal, body.MoonSlot)), path, j, ".moonSlot",
                            "duplicate moon slot.");
                        if (UsesNaturalLayout)
                        {
                            MoonPreference preference = parent.Gas ? layout.PlanetaryLayout.GiantMoons : layout.PlanetaryLayout.RockyMoons;
                            RequireBody(body.MoonSlot > 0 && body.MoonSlot <= preference.Capacity && body.OrbitIndex == body.MoonSlot &&
                                (preference.Affinity > 0 || body.Birth), path, j, ".moonSlot",
                                "The frozen moon exceeds its parent's enabled satellite slots.");
                        }
                        else if (Master != null)
                            RequireBody(body.MoonSlot > 0 && body.MoonSlot <= layout.MaxMoonsPerParent &&
                                body.OrbitIndex == body.MoonSlot, path, j, ".moonSlot",
                                "moon slot or orbit index differs from the assigned host layout.");
                        if (layout.DefersInnerMoons && body.MoonSlot > 1)
                            RequireBody(moonSlots.Contains((body.ParentOrdinal, body.MoonSlot - 1)), path, j, ".moonSlot",
                                "moon slots must be consecutive and ordered within each parent.");
                        RequireBody(UsesSizeMultipliers || body.Radius == layout.MoonRadius || body.Birth, path, j, ".radius",
                            "non-birth moons must keep the supported moon radius.");
                    }
                    if (body.Birth)
                    {
                        if (!UsesSizeMultipliers)
                            RequireBody(body.Radius == layout.BirthPlanetRadius, path, j, ".radius",
                                "the birth world must keep the vanilla radius.");
                        birthCount++;
                        if (layout.DefersInnerMoons)
                            RequireBody(j == 2 && body.IsMoon && body.ParentOrdinal == 2 && body.MoonSlot == 1 &&
                                star.Bodies[body.ParentIndex].Gas, path, j, ".birth",
                                "the first moon of the first giant must be the birth world.");
                    }
                    total++;
                }
                if (UsesNaturalLayout)
                    Require(layout.PlanetaryLayout.Allows(primaryCount, gasCount, moonCount, i == 0), path + ".bodies",
                        "The frozen primary, giant and moon counts do not fit the configured ranges and capacities.");
                else
                {
                    Require(primaryCount == layout.PrimaryPlanetCount, path + ".primaries",
                        "primary count differs from the profile.");
                    Require(gasCount == layout.GasGiantsPerSystem, path + ".gasGiants",
                        "gas-giant count differs from the profile.");
                    Require(moonCount == layout.MoonsPerSystem, path + ".moons",
                        "moon count differs from the profile.");
                }
                if (layout.UsesVariedSurface)
                {
                    Require(rockyAtMaximum > 0, path + ".primaries", "one rocky primary must reach the selected upper size.");
                    if (layout.TerrestrialSizeSteps > SizeChoices.MinimumHalfSteps && rockyAtMaximum + rockyBelowMaximum > 1)
                        Require(rockyBelowMaximum > 0, path + ".primaries", "one rocky primary must be smaller than the upper size.");
                }
                if (UsesAstrophysicalRules && !allowPendingSizes)
                    StellarEvolutionRules.Validate(star, path);
                if (i == 0)
                {
                    P2Contract.Require(birthCount == 1, path + ".birth", "the birth star needs exactly one birth world.");
                    P2Contract.Require(BirthPlanetId == 101 + BirthBodyIndex(Stars[0]), "birthPlanetId",
                        "the recorded birth planet id does not match the contract layout.");
                }
                else
                {
                    P2Contract.Require(birthCount == 0, path + ".birth", "only the birth star owns the birth world.");
                }
            }
            P2Contract.Require(total == expectedTotal, "bodies", "total body count differs from the contract.");
            Central?.ValidatePlanetLimits(Stars[0]);
            Galactic?.Validate(this);
        }

        public static int BirthBodyIndex(StarContract star)
        {
            for (int i = 0; i < star.Bodies.Length; i++) if (star.Bodies[i].Birth) return i;
            return -1;
        }

        private static void ValidateMultiplierBody(BodyContract body, P2Profile layout, string starPath, int bodyIndex, bool allowPending)
        {
            if (allowPending && body.Gas && body.SizeCategory == PlanetSizeCategory.Unknown && body.ActualRadius == 0) return;
            bool giant = body.SizeCategory == PlanetSizeCategory.GasGiant || body.SizeCategory == PlanetSizeCategory.IceGiant;
            RequireBody(body.SizeCategory != PlanetSizeCategory.Unknown && giant == body.Gas &&
                (!giant || (!body.Birth && !body.IsMoon)), starPath, bodyIndex, ".sizeCategory", "the final category must match the native body role.");
            int steps = giant ? layout.GiantSizeSteps : body.Birth || body.IsMoon ? 2 : layout.TerrestrialSizeSteps;
            if (body.Birth && P2Profile.IsBirthSizeGenerator(layout.GeneratorVersionStamp))
                steps = layout.PlanetaryLayout.BirthSizeSteps;
            else if (layout.UsesNaturalLayout && !body.Birth && (!body.IsMoon || layout.PlanetaryLayout.RandomizeAllSizes))
            {
                WeightedCount choices = giant ? layout.PlanetaryLayout.GiantSizes : layout.PlanetaryLayout.RockySizes;
                RequireBody(SizeChoices.TryGetHalfSteps(body.SizeCategory, body.ActualRadius, out steps) &&
                    choices.Allows(steps), starPath, bodyIndex, ".actualRadius",
                    "The effective radius is outside the frozen layout distribution.");
            }
            else if (layout.UsesVariedSurface && !giant && !body.Birth && !body.IsMoon)
            {
                RequireBody(SizeChoices.TryGetHalfSteps(body.SizeCategory, body.ActualRadius, out int actualSteps) &&
                    actualSteps <= steps, starPath, bodyIndex, ".actualRadius",
                    "the frozen rocky radius must be an allowed half-step up to the selected maximum.");
                steps = actualSteps;
            }
            double expected = SizeChoices.EffectiveRadius(body.SizeCategory, steps);
            RequireBody(body.ActualRadius == expected && body.Radius == (giant ? 80 : (int)expected) &&
                (!giant || body.GasScale == expected / 80.0), starPath, bodyIndex, ".actualRadius", "the final effective radius differs from its category multiplier.");
            if (allowPending && body.ThemeId == 0 && body.OrbitRadiusAu == 0 && body.OrbitalPeriodSeconds == 0) return;
            RequireBody(body.ThemeId > 0, starPath, bodyIndex, ".themeId", "the final native theme is missing.");
            RequireBody(body.OrbitRadiusAu > 0 && !double.IsInfinity(body.OrbitRadiusAu) &&
                body.OrbitRadiusAu == (double)(float)body.OrbitRadiusAu &&
                body.OrbitalPeriodSeconds > 0 && !double.IsInfinity(body.OrbitalPeriodSeconds), starPath, bodyIndex, ".orbit",
                "the final native orbit must have finite positive radius and period.");
        }

        private static void RequireBody(bool condition, string starPath, int bodyIndex, string suffix, string reason)
        {
            if (!condition)
                throw new Validation.TitanWorldsGenerationException("Contract", starPath + ".bodies[" + bodyIndex + "]" + suffix, reason);
        }

        internal static void Require(bool condition, string path, string reason)
        {
            if (!condition) throw new Validation.TitanWorldsGenerationException("Contract", path, reason);
        }
    }

    public sealed class StarContract
    {
        public int Index;
        public int Seed;
        public BodyContract[] Bodies;
        internal CombatHiveOrbit[] HiveOrbits;
        internal string NativeIdentity;
        internal StellarEvolution Evolution;
        internal StellarEvolution UnavailableReserves;
    }

    public sealed class BodyContract
    {
        public int Index;
        public bool IsMoon;
        public bool Gas;
        public bool Birth;
        public int PrimaryOrdinal;
        public int MoonSlot;
        public int OrbitIndex;
        public int ParentOrdinal;
        public int ParentIndex;
        public int Radius;
        public int GasScale;
        public int InfoSeed;
        public int GenSeed;
        public PlanetSizeCategory SizeCategory;
        public double ActualRadius;
        public int ThemeId;
        public double OrbitRadiusAu;
        public double OrbitalPeriodSeconds;
        internal AstrophysicalSurface Surface;
        internal EvolutionVeinGoal[] EvolutionVeins;
        // In-memory designer overrides hydrated from P2Contract.Edits (not serialized separately).
        internal int ThemeOverride;
        internal BodyRotationChoice Rotation;
        internal uint IncludeVeins;
        internal uint ExcludeVeins;
    }
}
