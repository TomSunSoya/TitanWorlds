using System;
using TitanWorlds.Api;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    public enum GenerationMode
    {
        Simple,
        Expert,
        Master
    }

    /// <summary>The editable settings for a future game, independent of any active world.</summary>
    public sealed class NewGameSettings
    {
        public const int MinStarCount = 20;
        private const int DefaultMaxStarCount = 80;
        // The game's cluster key keeps at most 999 as the star count, so more systems would share one metadata record.
        internal const int CeilingStarCount = 999;
        /// <summary>The most systems a new game may have: 80, or half the star capacity (at most 999) once a mod raised it.</summary>
        public static int MaxStarCount => MaxStarCountFor(StarCapacity.MaxStars);

        /// <summary>The most systems a world may have under this star capacity.</summary>
        internal static int MaxStarCountFor(int capacity) => capacity == StarCapacity.Default ? DefaultMaxStarCount :
            Math.Clamp(capacity / 2, DefaultMaxStarCount, CeilingStarCount);

        /// <summary>Whether a start leaves vanilla generation: expanded or Master, never a virtual anchor.</summary>
        internal static bool ExpandsWorld(bool virtualAnchor, bool expanded, GenerationMode mode) =>
            !virtualAnchor && (expanded || mode == GenerationMode.Master);

        /// <summary>The most systems this start may have: a plain vanilla start keeps the game's own 80.</summary>
        internal int StarLimit => VirtualAnchor || ExpandsWorld(VirtualAnchor, Expanded, Mode) ? MaxStarCount : DefaultMaxStarCount;

        /// <summary>Why a saved or joined world of this many systems is refused at the current capacity, or null.</summary>
        internal static string TooManySystemsReason(int systems) => systems <= MaxStarCount || systems > CeilingStarCount ? null :
            "This world has " + systems + " systems, but Titan Worlds allows " + MaxStarCount + " when " + StarCapacity.Clause +
            ". It was made with a raised star capacity: load it with the mod that raised it.";

        public const int MaxSeed = 99999999;

        public GenerationMode Mode;
        public bool Expanded;
        public bool VirtualAnchor;
        // Historical configurations omit this setting and keep their old rules.
        public bool? AstrophysicalRules;
        public int Seed;
        public int StarCount = 64;
        public P2Profile Layout = P2Profile.CreateDefault();
        public MasterDesign Master;
        internal GalaxyEdits Edits;

        public static NewGameSettings CreateNewGeneration() => CreateNewGeneration(true);

        public static NewGameSettings CreateNewGeneration(bool? astrophysicalRules) => new NewGameSettings
        { Layout = P2Profile.CreateNewGeneration(), AstrophysicalRules = astrophysicalRules };

        public static NewGameSettings CreateNaturalGeneration() => new NewGameSettings
        { Layout = P2Profile.CreateNewGeneration(PlanetaryLayout.CreatePeripheral()), AstrophysicalRules = true };

        public NewGameSettings Clone()
        {
            var copy = (NewGameSettings)MemberwiseClone();
            copy.Layout = Layout?.Clone();
            copy.Master = Master?.Clone();
            copy.Edits = Edits?.Clone();
            return copy;
        }

        public void Validate()
        {
            if (Mode != GenerationMode.Simple && Mode != GenerationMode.Expert && Mode != GenerationMode.Master)
                throw new TitanWorldsGenerationException("Profile", "mode", "Choose Simple, Expert or Master mode.");
            if (Seed < 0 || Seed > MaxSeed)
                throw new TitanWorldsGenerationException("Profile", "seed", "Enter a seed from 0 to 99999999.");
            if (StarCount < MinStarCount || StarCount > StarLimit)
                throw new TitanWorldsGenerationException("Profile", "starCount", "Choose " + MinStarCount + " to " + StarLimit + " stars.");
            Edits?.Validate(Seed, StarCount, Mode == GenerationMode.Master && !VirtualAnchor ? Master : null, Layout);
            if (VirtualAnchor)
            {
                if (Mode != GenerationMode.Simple)
                    throw new TitanWorldsGenerationException("Profile", "virtualAnchor",
                        "The experimental virtual anchor requires Simple mode with vanilla planets.");
                // The editable expanded and Master values stay dormant during P5.
                return;
            }
            P2Profile.Validate(Layout);
            if (AstrophysicalRules == true && !Layout.UsesSizeMultipliers)
                throw new TitanWorldsGenerationException("Profile", "astrophysicalRules",
                    "Astrophysical rules require an effective-radius multiplier layout.");
            if (Layout.UsesVariedSurface || Layout.UsesNaturalLayout)
                throw new TitanWorldsGenerationException("Profile", "profile.generatorVersion",
                    "The varied surface generator stamp belongs to a frozen save contract.");
            if (!Layout.UsesSizeMultipliers &&
                Layout.GeneratorVersionStamp != P2Profile.ScaledGeneratorVersion)
                throw new TitanWorldsGenerationException("Profile", "profile.generatorVersion",
                    "This user profile requires a different version of Titan Worlds.");
            if (Mode == GenerationMode.Master)
            {
                if (Master == null)
                    throw new TitanWorldsGenerationException("Profile", "master", "Choose a Master system template.");
                Master.Validate();
                if ((Master.IsCentral || Master.UsesGalaxyMultiplicity) && !Layout.UsesSizeMultipliers)
                    throw new TitanWorldsGenerationException("Profile", "master.central",
                        "A central system requires the effective-radius multiplier generator.");
                foreach (MasterStar host in Master.Stars)
                    if (host.Layout.GeneratorVersionStamp != Layout.GeneratorVersionStamp ||
                        host.Layout.PlanetaryLayout != null && host.Layout.PlanetaryLayout.VersionStamp != Layout.PlanetaryLayout?.VersionStamp)
                        throw new TitanWorldsGenerationException("Profile", "master.layout.generatorVersion",
                            "All hosts must use the same legacy-radius or multiplier semantics as this design.");
                if (Layout.PlanetaryLayout != null)
                {
                    PlanetaryLayout birth = Master.Stars[0].Layout.PlanetaryLayout;
                    P2Profile.Require(birth != null, "master.birth", "Choose the exact starting system layout.");
                    birth.Validate(birth: true, requireExact: true);
                    P2Profile.Require(birth.BirthSizeSteps == Layout.PlanetaryLayout.BirthSizeSteps,
                        "master.birth.birthSizeSteps", "Choose the same birth size in the starting and outer layouts.");
                }
            }
        }

        public FrozenNewGameSettings Freeze()
        {
            Validate();
            return new FrozenNewGameSettings(this);
        }
    }

    /// <summary>The settings shared by the completed preview and the corresponding new game.</summary>
    public sealed class FrozenNewGameSettings
    {
        private readonly P2Profile _layout;
        private readonly MasterDesign _master;
        private readonly GalaxyEdits _edits;
        internal GalaxyEdits CopyEdits() => _edits?.Clone();
        internal bool HasEdits => _edits != null;
        internal bool RequiresBirthFlyby => _edits?.RequiresBirthFlyby == true;
        internal bool RequiresDesignedPhysics => _edits?.HasMultiple == true || RequiresBirthFlyby;

        internal FrozenNewGameSettings(NewGameSettings settings)
        {
            Mode = settings.Mode;
            _edits = settings.Edits?.Clone();
            VirtualAnchor = settings.VirtualAnchor;
            Expanded = !VirtualAnchor && settings.Expanded;
            UsesAstrophysicalRules = !VirtualAnchor && (Expanded || settings.Mode == GenerationMode.Master) &&
                settings.AstrophysicalRules == true;
            Seed = settings.Seed;
            StarCount = settings.StarCount;
            _layout = VirtualAnchor ? P2Profile.CreateDefault() : settings.Layout.Clone();
            _master = Mode == GenerationMode.Master ? settings.Master.Clone() : null;
        }

        public GenerationMode Mode { get; }
        public bool Expanded { get; }
        public bool VirtualAnchor { get; }
        public bool UsesAstrophysicalRules { get; }
        internal bool ExpandsWorld => NewGameSettings.ExpandsWorld(VirtualAnchor, Expanded, Mode);
        public int Seed { get; private set; }
        public int StarCount { get; }
        public bool RequiresMovingStars => _master != null && !_master.IsCentral && _master.Stars.Length > 1;
        internal bool UsesSizeMultipliers => _layout.UsesSizeMultipliers;
        internal string CentralPreviewFingerprint { get; set; }
        /// <summary>The census budget a Nebula host's preview used; null for a local start.</summary>
        internal int? CensusBudget { get; set; }

        public P2Profile CopyLayout() { return _layout.Clone(); }
        public MasterDesign CopyMaster() { return _master?.Clone(); }

        // Frozen layouts are only exposed through defensive copies. Each candidate
        // shares the validated template and owns its own preview fingerprint.
        internal FrozenNewGameSettings WithSeed(int seed)
        {
            if (seed < 0 || seed > NewGameSettings.MaxSeed) throw new ArgumentOutOfRangeException(nameof(seed));
            if (_edits != null && seed != Seed) throw new InvalidOperationException("Clear host designs before changing seed.");
            var copy = (FrozenNewGameSettings)MemberwiseClone();
            copy.Seed = seed;
            copy.CentralPreviewFingerprint = null;
            return copy;
        }
    }
}
