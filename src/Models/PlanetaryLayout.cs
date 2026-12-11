using System;
using System.Collections.Generic;
using TitanWorlds.Diagnostics;

namespace TitanWorlds.Models
{
    /// <summary>A bounded integer distribution. Null weights give each value equal weight.</summary>
    public sealed class WeightedCount
    {
        public const int MaximumWeight = 1000;
        public int Minimum;
        public int Maximum;
        public int[] Weights;

        public WeightedCount(int minimum, int maximum, int[] weights = null)
        {
            Minimum = minimum;
            Maximum = maximum;
            Weights = weights;
        }

        public WeightedCount Clone() => new WeightedCount(Minimum, Maximum, (int[])Weights?.Clone());

        public bool Allows(int value) => Weight(value) > 0;

        internal int Weight(int value) => value < Minimum || value > Maximum ? 0 :
            Weights == null ? 1 : Weights[value - Minimum];

        internal bool HasMultipleValues()
        {
            int enabled = 0;
            for (int i = Minimum; i <= Maximum; i++)
                if (Allows(i) && ++enabled == 2) return true;
            return false;
        }

        internal void Validate(int lower, int upper, string path)
        {
            P2Profile.Require(Minimum >= lower && Maximum >= Minimum && Maximum <= upper, path,
                $"Choose an ordered range within {lower}..{upper}.");
            if (Weights == null) return;
            P2Profile.Require(Weights.Length == Maximum - Minimum + 1, path + ".weights",
                "Supply one weight per value in the selected range.");
            int total = 0;
            foreach (int weight in Weights)
            {
                P2Profile.Require(weight >= 0 && weight <= MaximumWeight, path + ".weights",
                    $"Each weight must be from 0 to {MaximumWeight}.");
                total += weight;
            }
            P2Profile.Require(total > 0, path + ".weights", "At least one value must have positive weight.");
        }

        internal JsonValue ToJson()
        {
            JsonValue weights = Weights == null ? JsonValue.Null() : JsonValue.Array(null);
            if (Weights != null)
                foreach (int weight in Weights) weights.Items.Add(JsonValue.Number(weight));
            return JsonValue.Object(null).Add("minimum", JsonValue.Number(Minimum))
                .Add("maximum", JsonValue.Number(Maximum)).Add("weights", weights);
        }

        internal static WeightedCount FromJson(JsonValue doc, string path)
        {
            PlanetaryLayout.RequireFields(doc, path, "minimum", "maximum", "weights");
            return new WeightedCount(doc.Get("minimum").AsInt(), doc.Get("maximum").AsInt(),
                doc.Get("weights").AsIntArrayOrNull());
        }
    }

    /// <summary>Moon slots and relative attraction for one class of primary.</summary>
    public sealed class MoonPreference
    {
        public int Capacity;
        public int Affinity;

        public MoonPreference(int capacity, int affinity)
        {
            Capacity = capacity;
            Affinity = affinity;
        }

        public MoonPreference Clone() => new MoonPreference(Capacity, Affinity);

        internal void Validate(string path)
        {
            P2Profile.Require(Capacity >= 0 && Capacity <= PlanetaryLayout.MaximumMoonsPerParent,
                path + ".capacity", $"Allow 0..{PlanetaryLayout.MaximumMoonsPerParent} moon slots per parent.");
            P2Profile.Require(Affinity >= 0 && Affinity <= WeightedCount.MaximumWeight,
                path + ".affinity", $"Choose an affinity from 0 to {WeightedCount.MaximumWeight}.");
        }

        internal JsonValue ToJson() => JsonValue.Object(null).Add("capacity", JsonValue.Number(Capacity))
            .Add("affinity", JsonValue.Number(Affinity));

        internal static MoonPreference FromJson(JsonValue doc, string path)
        {
            PlanetaryLayout.RequireFields(doc, path, "capacity", "affinity");
            return new MoonPreference(doc.Get("capacity").AsInt(), doc.Get("affinity").AsInt());
        }
    }

    /// <summary>Configurable body counts, radius distributions and satellite allocation for a logical system.</summary>
    public sealed class PlanetaryLayout
    {
        public const int MaximumPrimaries = 16;
        public const int MaximumBodies = 32;
        public const int MaximumMoonsPerParent = 8;
        private const string LegacyVersion = "titanworlds-planetary-layout-1";
        private const string RandomSizeVersion = "titanworlds-planetary-layout-2";
        private const string OrderedSizeVersion = "titanworlds-planetary-layout-3";
        public const string BirthSizeVersion = "titanworlds-planetary-layout-4";
        private const string Path = "planetaryLayout";

        public WeightedCount Primaries;
        public WeightedCount Giants;
        public WeightedCount Moons;
        public WeightedCount RockySizes;
        public WeightedCount GiantSizes;
        public MoonPreference RockyMoons;
        public MoonPreference GiantMoons;
        public int BirthSizeSteps = SizeChoices.MinimumHalfSteps;
        internal string VersionStamp { get; private set; } = BirthSizeVersion;
        internal bool UsesBirthSize => string.Equals(VersionStamp, BirthSizeVersion, StringComparison.Ordinal);
        internal bool OrderParentSizes => UsesBirthSize || VersionStamp == OrderedSizeVersion;
        internal bool RandomizeAllSizes => OrderParentSizes || VersionStamp == RandomSizeVersion;

        internal string GeneratorVersion(bool astrophysical)
        {
            if (UsesBirthSize)
                return astrophysical ? P2Profile.BirthSizeAstrophysicalGeneratorVersion : P2Profile.BirthSizeGeneratorVersion;
            if (OrderParentSizes)
                return astrophysical ? P2Profile.OrderedSizeAstrophysicalGeneratorVersion : P2Profile.OrderedSizeGeneratorVersion;
            if (RandomizeAllSizes)
                return astrophysical ? P2Profile.RandomSizeAstrophysicalGeneratorVersion : P2Profile.RandomSizeGeneratorVersion;
            return astrophysical ? P2Profile.NaturalAstrophysicalGeneratorVersion : P2Profile.NaturalGeneratorVersion;
        }

        public static PlanetaryLayout CreateBirth() => CreateBirth(true, true, usesBirthSize: true);

        // Explicit legacy switches still select the same layout revision when replayed.
        public static PlanetaryLayout CreateBirth(bool randomizeAllSizes = true, bool? orderParentSizes = null) =>
            CreateBirth(randomizeAllSizes, orderParentSizes, usesBirthSize: false);

        public static PlanetaryLayout CreateBirth(bool randomizeAllSizes, bool? orderParentSizes, bool usesBirthSize)
        {
            PlanetaryLayout layout = CreatePeripheral(randomizeAllSizes, orderParentSizes, usesBirthSize);
            layout.Primaries = new WeightedCount(9, 9);
            layout.Giants = new WeightedCount(1, 1);
            layout.Moons = new WeightedCount(6, 6);
            if (!randomizeAllSizes)
            {
                layout.RockySizes = new WeightedCount(SizeChoices.MinimumHalfSteps, SizeChoices.MinimumHalfSteps);
                layout.GiantSizes = new WeightedCount(SizeChoices.MinimumHalfSteps, SizeChoices.MinimumHalfSteps);
            }
            return layout;
        }

        internal static PlanetaryLayout CreateBirth(PlanetaryLayout source)
        {
            PlanetaryLayout birth = CreateBirth(source.RandomizeAllSizes, source.OrderParentSizes, source.UsesBirthSize);
            birth.BirthSizeSteps = source.BirthSizeSteps;
            return birth;
        }

        public static PlanetaryLayout CreatePeripheral() => CreatePeripheral(true, true, usesBirthSize: true);

        public static PlanetaryLayout CreatePeripheral(bool randomizeAllSizes = true, bool? orderParentSizes = null) =>
            CreatePeripheral(randomizeAllSizes, orderParentSizes, usesBirthSize: false);

        public static PlanetaryLayout CreatePeripheral(bool randomizeAllSizes, bool? orderParentSizes, bool usesBirthSize) => new PlanetaryLayout
        {
            VersionStamp = ResolveVersion(randomizeAllSizes, orderParentSizes ?? randomizeAllSizes, usesBirthSize),
            Primaries = new WeightedCount(2, 12, new[] { 2, 4, 7, 10, 12, 12, 10, 7, 4, 2, 1 }),
            Giants = new WeightedCount(0, 4, new[] { 14, 28, 14, 4, 1 }),
            Moons = new WeightedCount(0, 12, new[] { 4, 6, 9, 11, 13, 12, 10, 8, 6, 4, 3, 2, 1 }),
            RockySizes = new WeightedCount(2, 10, new[] { 38, 30, 20, 12, 7, 4, 2, 1, 1 }),
            GiantSizes = new WeightedCount(2, 10, new[] { 42, 28, 18, 10, 6, 3, 2, 1, 1 }),
            RockyMoons = new MoonPreference(3, 1),
            GiantMoons = new MoonPreference(6, 3)
        };

        private static string ResolveVersion(bool randomize, bool order, bool useBirthSize)
        {
            P2Profile.Require(!order || randomize, Path + ".version",
                "Parent size ordering requires independently drawn rocky sizes.");
            P2Profile.Require(!useBirthSize || order, Path + ".version",
                "Birth size selection requires ordered parent sizes.");
            if (useBirthSize) return BirthSizeVersion;
            return order ? OrderedSizeVersion : randomize ? RandomSizeVersion : LegacyVersion;
        }

        public PlanetaryLayout Clone() => new PlanetaryLayout
        {
            VersionStamp = VersionStamp, BirthSizeSteps = BirthSizeSteps,
            Primaries = Primaries?.Clone(), Giants = Giants?.Clone(), Moons = Moons?.Clone(),
            RockySizes = RockySizes?.Clone(), GiantSizes = GiantSizes?.Clone(),
            RockyMoons = RockyMoons?.Clone(), GiantMoons = GiantMoons?.Clone()
        };

        public void Validate(bool birth, bool requireExact = false)
        {
            ValidateDimensions();
            if (requireExact)
                P2Profile.Require(Primaries.Minimum == Primaries.Maximum && Giants.Minimum == Giants.Maximum &&
                    Moons.Minimum == Moons.Maximum && (RandomizeAllSizes ||
                    RockySizes.Minimum == RockySizes.Maximum && GiantSizes.Minimum == GiantSizes.Maximum), Path,
                    "Use exact counts for the starting system and the sizes supported by its layout version.");
            foreach (var choice in FeasibleChoices(birth))
                return;
            P2Profile.Require(false, Path, birth
                ? "No weighted combination can place a rocky inner planet, a giant at orbit 2 and the reserved birth moon."
                : "No weighted combination fits the primary count, giant count, moon capacities and total body limit.");
        }

        public bool Allows(int primaries, int giants, int moons, bool birth) =>
            Primaries.Allows(primaries) && Giants.Allows(giants) && Moons.Allows(moons) &&
            Fits(primaries, giants, moons, birth);

        internal IEnumerable<(int Primaries, int Giants, int Moons, long Weight)> FeasibleChoices(bool birth)
        {
            for (int primaries = Primaries.Minimum; primaries <= Primaries.Maximum; primaries++)
            for (int giants = Giants.Minimum; giants <= Math.Min(Giants.Maximum, primaries); giants++)
            for (int moons = Moons.Minimum; moons <= Math.Min(Moons.Maximum, MaximumBodies - primaries); moons++)
            {
                long weight = (long)Primaries.Weight(primaries) * Giants.Weight(giants) * Moons.Weight(moons);
                if (weight > 0 && Fits(primaries, giants, moons, birth)) yield return (primaries, giants, moons, weight);
            }
        }

        private bool Fits(int primaries, int giants, int moons, bool birth)
        {
            if (giants > primaries || primaries + moons > MaximumBodies) return false;
            if (birth && (giants == 0 || giants == primaries || moons == 0 || GiantMoons.Capacity == 0)) return false;
            int rockyParents = primaries - giants;
            // With only two birth primaries, deferred first-orbit moons would
            // follow the outermost planet in the native star.planets array.
            if (birth && primaries == 2) rockyParents--;
            int rockySlots = RockyMoons.Affinity > 0 ? rockyParents * RockyMoons.Capacity : 0;
            int giantSlots = GiantMoons.Affinity > 0 ? giants * GiantMoons.Capacity : birth ? 1 : 0;
            return moons <= rockySlots + giantSlots;
        }

        private void ValidateDimensions()
        {
            P2Profile.Require(BirthSizeSteps >= SizeChoices.MinimumHalfSteps &&
                BirthSizeSteps <= (UsesBirthSize ? SizeChoices.MaximumHalfSteps : SizeChoices.MinimumHalfSteps),
                Path + ".birthSizeSteps", UsesBirthSize ? "Choose a birth size from 1× to 5× in half steps." :
                "This layout version requires a 1× birth world.");
            P2Profile.Require(Primaries != null && Giants != null && Moons != null && RockySizes != null &&
                GiantSizes != null && RockyMoons != null && GiantMoons != null, Path, "The planetary layout is incomplete.");
            Primaries.Validate(1, MaximumPrimaries, Path + ".primaries");
            Giants.Validate(0, MaximumPrimaries, Path + ".giants");
            Moons.Validate(0, MaximumBodies - 1, Path + ".moons");
            RockySizes.Validate(SizeChoices.MinimumHalfSteps, SizeChoices.MaximumHalfSteps, Path + ".rockySizes");
            GiantSizes.Validate(SizeChoices.MinimumHalfSteps, SizeChoices.MaximumHalfSteps, Path + ".giantSizes");
            if (RandomizeAllSizes)
            {
                P2Profile.Require(RockySizes.HasMultipleValues(), Path + ".rockySizes", "Enable at least two rocky sizes.");
                P2Profile.Require(OrderParentSizes || GiantSizes.HasMultipleValues(), Path + ".giantSizes", "Enable at least two giant sizes.");
            }
            RockyMoons.Validate(Path + ".rockyMoons");
            GiantMoons.Validate(Path + ".giantMoons");
        }

        public JsonValue ToJson()
        {
            ValidateDimensions();
            JsonValue doc = JsonValue.Object(null).Add("version", JsonValue.String(VersionStamp))
                .Add("primaries", Primaries.ToJson()).Add("giants", Giants.ToJson()).Add("moons", Moons.ToJson())
                .Add("rockySizes", RockySizes.ToJson()).Add("giantSizes", GiantSizes.ToJson())
                .Add("rockyMoons", RockyMoons.ToJson()).Add("giantMoons", GiantMoons.ToJson());
            if (UsesBirthSize) doc.Add("birthSizeSteps", JsonValue.Number(BirthSizeSteps));
            return doc;
        }

        public static PlanetaryLayout FromJson(JsonValue doc)
        {
            P2Profile.Require(doc != null && doc.Has("version"), Path + ".version", "The planetary layout version is required.");
            string version = doc.Get("version").AsString();
            if (version == BirthSizeVersion)
                RequireFields(doc, Path, "version", "primaries", "giants", "moons", "rockySizes", "giantSizes",
                    "rockyMoons", "giantMoons", "birthSizeSteps");
            else
            {
                P2Profile.Require(version == LegacyVersion || version == RandomSizeVersion || version == OrderedSizeVersion,
                    Path + ".version", "Unknown planetary layout version.");
                RequireFields(doc, Path, "version", "primaries", "giants", "moons", "rockySizes", "giantSizes",
                    "rockyMoons", "giantMoons");
            }
            var layout = new PlanetaryLayout
            {
                VersionStamp = version,
                BirthSizeSteps = version == BirthSizeVersion ? doc.Get("birthSizeSteps").AsInt() : SizeChoices.MinimumHalfSteps,
                Primaries = WeightedCount.FromJson(doc.Get("primaries"), Path + ".primaries"),
                Giants = WeightedCount.FromJson(doc.Get("giants"), Path + ".giants"),
                Moons = WeightedCount.FromJson(doc.Get("moons"), Path + ".moons"),
                RockySizes = WeightedCount.FromJson(doc.Get("rockySizes"), Path + ".rockySizes"),
                GiantSizes = WeightedCount.FromJson(doc.Get("giantSizes"), Path + ".giantSizes"),
                RockyMoons = MoonPreference.FromJson(doc.Get("rockyMoons"), Path + ".rockyMoons"),
                GiantMoons = MoonPreference.FromJson(doc.Get("giantMoons"), Path + ".giantMoons")
            };
            layout.ValidateDimensions();
            return layout;
        }

        internal static void RequireFields(JsonValue doc, string path, params string[] names)
        {
            P2Profile.Require(doc != null && doc.Type == JsonValue.Kind.Object && doc.Members.Count == names.Length,
                path, "The planetary layout has missing or unknown fields.");
            foreach (string name in names)
                P2Profile.Require(doc.Has(name), path + "." + name, "This planetary layout field is required.");
        }
    }
}
