using System;
using System.Linq;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>A canonical census indexed by the original, one-based host ID.</summary>
    internal sealed class GalacticCentralContract
    {
        private int[] _planned;

        internal GalacticCentralContract Clone()
        {
            var copy = new GalacticCentralContract(Maximum, Systems.Length, _coeval, Spread);
            copy._planned = _planned == null ? null : (int[])_planned.Clone();
            for (int i = 0; i < Systems.Length; i++) copy.Systems[i] = Systems[i]?.Clone();
            return copy;
        }

        internal GalacticCentralContract(int maximum, int systemCount, bool coeval = false, CensusSpread spread = null)
        {
            Maximum = maximum;
            Spread = spread;
            _coeval = coeval;
            Systems = new GalacticSystemContract[systemCount];
            Version = GalacticMultiplicity.VersionFor(coeval, spread != null);
        }

        private readonly bool _coeval;

        internal int Maximum { get; }
        /// <summary>Set only when the drawn suns would not fit the star capacity.</summary>
        internal CensusSpread Spread { get; }
        internal string Version { get; }
        internal GalacticSystemContract[] Systems { get; }
        internal CentralMultiStarContract BirthSystem => Systems[0]?.Central;

        /// <summary>The census of a new galaxy: every host's draw, spread when its suns would not fit the budget (0: no sun provider).</summary>
        internal static GalacticCentralContract Create(GalaxyData galaxy, P2Contract world, int budget)
        {
            int maximum = world.Master.Stars.Length, hosts = galaxy.starCount;
            var draws = new int[hosts];
            for (int i = 0; i < hosts; i++)
            {
                StarData star = galaxy.stars[i];
                draws[i] = GalacticSystemContract.Draw(world.Input.Seed, star.id, star.type, star.spectr, star.mass, maximum);
            }
            bool wide = world.UsesWideSystems && budget > 0;
            CensusSpread spread = wide ? CensusSpread.Plan(Reserve(world, draws, out bool[] reserved), reserved, maximum, budget - hosts) : null;
            int[] planned = CountsFor(world, draws, maximum, spread);
            // A client below the host's capacity cannot hold the host's census.
            if (wide && SunMapping.CapacityReason(hosts + planned.Sum(CensusSpread.Appended)) is string capacity)
                throw new TitanWorldsGenerationException("Sun provider", "sunProvider", capacity);
            return new GalacticCentralContract(maximum, hosts, world.UsesAstrophysicalRules, spread) { _planned = planned };
        }

        /// <summary>The log line of a census the spread lowered, or null.</summary>
        internal string SpreadLog => Spread == null ? null :
            "TW_CENSUS_SPREAD systems=" + Systems.Length + " ceiling=" + Spread.Ceiling + " room=" + Spread.Room +
            " lowered=" + Systems.Count(row => row != null && row.Edit == null && row.Count < row.Drawn);

        /// <summary>The member count of this host after the spread.</summary>
        internal int PlannedCount(int hostId)
        {
            ForHost(hostId);
            return _planned[hostId - 1];
        }

        /// <summary>The counts the census starts from: designed hosts keep their design; those and the birth system are reserved.</summary>
        private static int[] Reserve(P2Contract world, int[] draws, out bool[] reserved)
        {
            var counts = (int[])draws.Clone();
            reserved = new bool[draws.Length];
            reserved[0] = true;
            for (int i = 0; i < counts.Length; i++)
                if (world.Edits?.Stellar(i + 1) is HostEdit edit)
                {
                    counts[i] = edit.Members.Length;
                    reserved[i] = true;
                }
            return counts;
        }

        private static int[] CountsFor(P2Contract world, int[] draws, int maximum, CensusSpread spread)
        {
            int[] counts = Reserve(world, draws, out bool[] reserved);
            if (spread == null) return counts;
            // The capacity the world was made at is room + hosts, never the live one: a valid spread replays at any capacity.
            long capacity = (long)spread.Room + draws.Length;
            P2Contract.Require(world.UsesWideSystems && capacity >= StarCapacity.Default && capacity <= StarCapacity.Ceiling &&
                world.Input.RequestedStarCount <= NewGameSettings.MaxStarCountFor((int)capacity), "galactic.spread",
                "The census spread needs wide systems and a capacity the world could have been made at.");
            CensusSpread highest = CensusSpread.Plan(counts, reserved, maximum, spread.Room);
            P2Contract.Require(highest != null && highest.Ceiling == spread.Ceiling, "galactic.spread",
                "The frozen census ceiling is not the highest one that fits its room.");
            return spread.Counts(world.Input.Seed, counts, reserved);
        }

        internal (int[] Counts, int PhysicalStars) CountMembers()
        {
            var counts = new int[MasterDesign.MaxStars];
            int physicalStars = 0;
            foreach (GalacticSystemContract row in Systems)
            {
                if (row == null) continue;
                counts[row.Count - 1]++;
                physicalStars += row.Count;
            }
            return (counts, physicalStars);
        }

        internal GalacticSystemContract ForHost(int hostId)
        {
            P2Contract.Require(hostId > 0 && hostId <= Systems.Length, "galactic.hostId",
                "The physical host is outside the frozen system census.");
            return Systems[hostId - 1];
        }

        internal void Add(GalacticSystemContract row)
        {
            P2Contract.Require(ForHost(row.HostId) == null, row.Path, "Duplicate physical host.");
            Systems[row.HostId - 1] = row;
        }

        internal void Validate(P2Contract world)
        {
            P2Contract.Require(Version == GalacticMultiplicity.VersionFor(world.UsesAstrophysicalRules, Spread != null),
                "galactic.version", "The multiplicity rule differs from the world generator or from the spread.");
            P2Contract.Require(Maximum == world.Master.Stars.Length && Systems.Length == world.Stars.Length,
                "galactic.systems", "The census must cover each native host with the selected maximum.");
            int[] expected = CountsFor(world, Array.ConvertAll(Systems, row => row?.Drawn ?? 1), Maximum, Spread);
            for (int index = 0; index < Systems.Length; index++)
            {
                GalacticSystemContract row = Systems[index];
                P2Contract.Require(row != null && row.HostId == index + 1 &&
                    row.NativeSeed == world.Stars[index].Seed, "galactic.systems[" + index + "]",
                    "The physical host record is missing, duplicated or in the wrong slot.");
                row.CheckDraw(world.Input.Seed, Maximum);
                row.CheckEdit(world.Edits?.Stellar(row.HostId));
                P2Contract.Require(row.Count == expected[index], row.Path,
                    "The frozen count differs from the recorded draw and spread.");
                if (world.UsesAstrophysicalRules)
                    P2Contract.Require(row.Evolution == world.Stars[index].Evolution, row.Path + ".evolution",
                        "Frozen resource evolution must match A and all central companions.");
                row.Central?.ValidatePlanetLimits(world.Stars[index], world.UsesDesignerDysonLimitsFor(row.HostId));
            }
        }

        internal JsonValue ToJson()
        {
            var rows = JsonValue.Array(null);
            foreach (GalacticSystemContract row in Systems) rows.Items.Add(row.ToJson());
            JsonValue doc = JsonValue.Object(null).Add("version", JsonValue.String(Version))
                .Add("maximum", JsonValue.Number(Maximum)).Add("systems", rows);
            return Spread == null ? doc : doc.Add("spread", Spread.ToJson());
        }

        internal static GalacticCentralContract FromJson(JsonValue doc, P2Contract world)
        {
            string version = doc.Get("version").AsString();
            bool coeval = world.UsesAstrophysicalRules;
            P2Contract.Require(version == GalacticMultiplicity.VersionFor(coeval, false) ||
                version == GalacticMultiplicity.VersionFor(coeval, true), "galactic.version", "Unknown galaxy-wide multiplicity rule.");
            P2Contract.Require(version == GalacticMultiplicity.VersionFor(coeval, doc.Has("spread")), "galactic.version",
                "The census has a spread only under a spread version, and a spread version needs its spread.");
            int maximum = doc.Get("maximum").AsInt();
            var rows = doc.Get("systems").AsArray();
            P2Contract.Require(NewGameSettings.TooManySystemsReason(rows.Count) == null, "galactic.systems",
                NewGameSettings.TooManySystemsReason(rows.Count));
            P2Contract.Require(maximum == world.Master.Stars.Length && rows.Count == world.Stars.Length &&
                rows.Count >= 1 && rows.Count <= NewGameSettings.MaxStarCount, "galactic.systems",
                "The census is incomplete or exceeds the number of physical hosts.");
            CensusSpread spread = doc.Has("spread") ? CensusSpread.FromJson(doc.Get("spread")) : null;
            var draws = new int[rows.Count];
            for (int i = 0; i < draws.Length; i++)
            {
                P2Contract.Require(rows[i].Get("hostId").AsInt() == i + 1, "galactic.systems[" + i + "]",
                    "The physical host record is missing, duplicated or in the wrong slot.");
                draws[i] = GalacticSystemContract.Draw(rows[i], world);
            }
            var contract = new GalacticCentralContract(maximum, rows.Count, world.UsesAstrophysicalRules, spread);
            contract._planned = CountsFor(world, draws, maximum, spread);
            for (int i = 0; i < rows.Count; i++)
                contract.Add(GalacticSystemContract.FromJson(rows[i], world, contract._planned[i]));
            P2Contract.Require(contract.ToJson().SameCanonical(doc), "galactic",
                "The census must use native host order with the canonical fields.");
            return contract;
        }
    }

    internal sealed class GalacticSystemContract
    {
        internal const int MaximumPairingAttempts = 24;
        private readonly int _galaxySeed;
        private readonly bool _coeval;

        private GalacticSystemContract(int galaxySeed, int hostId, int nativeSeed, EStarType type,
            ESpectrType spectrum, float mass, float dysonLumino, int maximum, bool coeval, int? count, HostEdit edit,
            CentralStarMember? source)
        {
            _galaxySeed = galaxySeed;
            _coeval = coeval;
            HostId = hostId;
            NativeSeed = nativeSeed;
            PrimaryType = type;
            PrimarySpectrum = spectrum;
            PrimaryMass = mass;
            PrimaryDysonLumino = dysonLumino;
            // Keep an independent snapshot of the stellar instructions for structural checks.
            if (edit != null)
                Edit = new HostEdit { HostId = edit.HostId, NativeSeed = edit.NativeSeed,
                    Members = (StarChoice[])edit.Members.Clone(), Rolls = (int[])edit.Rolls.Clone() };
            PrimarySource = source;
            Drawn = Draw(galaxySeed, hostId, type, spectrum, mass, maximum);
            // A stellar design fixes the count; otherwise the census plan (after any spread) or the seed's draw.
            Count = edit?.Members.Length ?? count ?? Drawn;
            CheckEdit(edit);
        }

        internal int HostId { get; }
        internal int NativeSeed { get; }
        internal int Count { get; }
        /// <summary>The count the seed gives this host; Count is lower when the census spread lowered it.</summary>
        internal int Drawn { get; }
        internal EStarType PrimaryType { get; }
        internal ESpectrType PrimarySpectrum { get; }
        internal float PrimaryMass { get; }
        internal float PrimaryDysonLumino { get; }
        internal bool IsBirth => HostId == 1;
        internal HostEdit Edit { get; }
        internal CentralStarMember? PrimarySource { get; }
        internal bool CustomPrimary => Edit?.HasPrimary == true;
        internal bool MayRefitPairing => _coeval && !IsBirth && Count > 1 && (Edit == null || Edit.HasAutomaticCompanion);
        internal void CheckEdit(HostEdit edit)
        {
            P2Contract.Require((edit == null) == (Edit == null) && (edit == null ||
                edit.HostId == HostId && edit.NativeSeed == NativeSeed && Count == edit.Members.Length &&
                SameChoices(edit) && edit.Rolls.AsSpan().SequenceEqual(Edit.Rolls)),
                Path, "The selected star belongs to a different galaxy.");
            P2Contract.Require(CustomPrimary == PrimarySource.HasValue, Path, "Missing or unexpected primary source.");
            if (!CustomPrimary) return;
            var spec = new MasterStar { Id = 1 };
            HostEdit.ApplyChoice(spec, edit.Members[0]);
            CentralStarMember source = PrimarySource.Value;
            CentralMultiStarContract.ValidateDesignedStar(spec, source, Path);
            P2Contract.Require(source.Type == PrimaryType && source.Spectr == PrimarySpectrum &&
                source.Mass == PrimaryMass && source.DysonLumino == PrimaryDysonLumino, Path,
                "The resulting primary differs from the requested star.");
        }
        private bool SameChoices(HostEdit edit)
        {
            for (int i = 0; i < Count; i++)
                if (edit.Members[i] != Edit.Members[i]) return false;
            return true;
        }

        internal int PairingAttempt { get; set; }
        internal string Path => "galactic.host[" + HostId + "]";
        internal CentralMultiStarContract Central { get; set; }
        internal StellarEvolution Evolution => StellarEvolutionRules.ForHost(PrimaryType, Central);
        internal bool AutoFit(P2Contract world) => !IsBirth || Count != world.Master.Stars.Length || world.Master.AutoFitCentralOrbits;
        internal int PhaseSeed => Seed(GalacticMultiplicity.PhaseStream);
        internal int StellarSeed(int ordinal) => Edit != null && Edit.Members[ordinal] != StarChoice.Auto
            ? Edit.Rolls[ordinal] == 0 ? Seed(GalacticMultiplicity.StellarStream, ordinal)
                : ContractFactory.MixSeed(Seed(GalacticMultiplicity.StellarStream, ordinal), Edit.Rolls[ordinal], 1501)
            : Seed(GalacticMultiplicity.StellarStream, PairingOrdinal(ordinal));
        private int PairingOrdinal(int ordinal) => PairingAttempt * MasterDesign.MaxStars + ordinal;

        private int Seed(int stream, int ordinal = 0) => GalacticMultiplicity.DeriveSeed(_galaxySeed, HostId, stream, ordinal);

        internal static GalacticSystemContract Sample(StarData host, P2Contract world, int? count = null,
            CentralStarMember? source = null) => new GalacticSystemContract(
            world.Input.Seed, host.id, host.seed, host.type, host.spectr, host.mass, host.dysonLumino,
            world.Master.Stars.Length, world.UsesAstrophysicalRules, count, world.Edits?.Stellar(host.id), source);

        internal static int Draw(int galaxySeed, int hostId, EStarType type, ESpectrType spectrum, float mass, int maximum) =>
            hostId == 1 ? maximum : GalacticMultiplicity.SampleCount(galaxySeed, hostId, type, spectrum, mass, maximum);

        /// <summary>The seed's count for a saved host, read from its primary.</summary>
        internal static int Draw(JsonValue doc, P2Contract world) => Draw(world.Input.Seed, doc.Get("hostId").AsInt(),
            (EStarType)doc.Get("primaryType").AsInt(), (ESpectrType)doc.Get("primarySpectrum").AsInt(),
            (float)doc.Get("primaryMass").AsDouble(), world.Master.Stars.Length);

        internal MasterDesign CreateDesign(P2Contract world)
        {
            if (IsBirth && Edit == null) return world.Master;
            MasterDesign design = IsBirth && Count == world.Master.Stars.Length
                ? world.Master.Clone() : MasterDesign.CreateGalacticTemplate(Count);
            design.UsesWideSystems = world.Master.UsesWideSystems;
            foreach (MasterStar member in design.Stars) member.Layout = world.Profile;
            for (int i = 1; i < Count; i++)
            {
                if (Edit != null && Edit.Members[i] != StarChoice.Auto)
                {
                    HostEdit.ApplyChoice(design.Stars[i], Edit.Members[i]);
                    continue;
                }
                (design.Stars[i].StellarType, design.Stars[i].Spectrum) = _coeval
                    ? GalacticMultiplicity.SampleCompanion(_galaxySeed, HostId, PairingOrdinal(i), PrimaryType,
                        PrimarySpectrum, PrimaryMass)
                    : GalacticMultiplicity.SampleCompanion(_galaxySeed, HostId, i);
            }
            return design;
        }

        internal void CheckDraw(int galaxySeed, int maximum)
        {
            P2Contract.Require(Count >= 1 && (Edit == null ? Count <= Drawn : Count <= MasterDesign.MaxStars) &&
                Drawn <= maximum && _galaxySeed == galaxySeed &&
                PairingAttempt >= 0 && PairingAttempt < (MayRefitPairing ? MaximumPairingAttempts : 1) &&
                Enum.IsDefined(typeof(EStarType), PrimaryType) && Enum.IsDefined(typeof(ESpectrType), PrimarySpectrum) &&
                float.IsFinite(PrimaryMass) && PrimaryMass > 0 && float.IsFinite(PrimaryDysonLumino) && PrimaryDysonLumino > 0 &&
                ((Count == 1 && Central == null) || (Count > 1 && Central?.Members.Length == Count)),
                Path, "The native primary, draw or central hierarchy is invalid.");
            if (Central != null)
            {
                CentralStarMember member = Central.Members[0];
                P2Contract.Require(member.Seed == NativeSeed && member.Type == PrimaryType &&
                    member.Spectr == PrimarySpectrum && member.Mass == PrimaryMass && member.DysonLumino == PrimaryDysonLumino,
                    Path, "The central hierarchy does not belong to this native primary.");
            }
        }

        private JsonValue DrawJson()
        {
            var companionSeeds = JsonValue.Array(null);
            for (int i = 1; i < Count; i++)
            {
                JsonValue seed = JsonValue.Object(null).Add("native", JsonValue.Number(StellarSeed(i)));
                if (!IsBirth) seed.Add("type", JsonValue.Number(_coeval
                    ? GalacticMultiplicity.CoevalTypeSeed(_galaxySeed, HostId, PairingOrdinal(i))
                    : Seed(GalacticMultiplicity.TypeStream, i)));
                companionSeeds.Items.Add(seed);
            }
            JsonValue row = JsonValue.Object(null)
                .Add("hostId", JsonValue.Number(HostId)).Add("nativeSeed", JsonValue.Number(NativeSeed))
                .Add("primaryType", JsonValue.Number((int)PrimaryType)).Add("primarySpectrum", JsonValue.Number((int)PrimarySpectrum))
                .Add("primaryMass", JsonValue.Number(PrimaryMass)).Add("primaryDysonLumino", JsonValue.Number(PrimaryDysonLumino))
                .Add("initialCount", JsonValue.Number(Count)).Add("companionSeeds", companionSeeds);
            if (PrimarySource.HasValue) row.Add("primarySource", PrimarySource.Value.ToJson(true));
            if (!IsBirth) row.Add("countSeed", JsonValue.Number(Seed(GalacticMultiplicity.CountStream)));
            if (MayRefitPairing) row.Add("pairingAttempt", JsonValue.Number(PairingAttempt));
            if (Count > 1) row.Add("phaseSeed", JsonValue.Number(PhaseSeed));
            return row;
        }

        private GalacticSystemContract(GalacticSystemContract source)
        {
            _galaxySeed = source._galaxySeed;
            _coeval = source._coeval;
            HostId = source.HostId;
            NativeSeed = source.NativeSeed;
            Count = source.Count;
            Drawn = source.Drawn;
            PrimaryType = source.PrimaryType;
            PrimarySpectrum = source.PrimarySpectrum;
            PrimaryMass = source.PrimaryMass;
            PrimaryDysonLumino = source.PrimaryDysonLumino;
            Edit = source.Edit?.Clone();
            PrimarySource = source.PrimarySource;
            PairingAttempt = source.PairingAttempt;
            Central = source.Central?.Clone();
        }

        internal GalacticSystemContract Clone() => new GalacticSystemContract(this);

        internal bool SameExact(GalacticSystemContract other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || _coeval != other._coeval || HostId != other.HostId || NativeSeed != other.NativeSeed ||
                PrimaryType != other.PrimaryType || PrimarySpectrum != other.PrimarySpectrum ||
                BitConverter.DoubleToInt64Bits(PrimaryMass) != BitConverter.DoubleToInt64Bits(other.PrimaryMass) ||
                BitConverter.DoubleToInt64Bits(PrimaryDysonLumino) != BitConverter.DoubleToInt64Bits(other.PrimaryDysonLumino) ||
                Count != other.Count || IsBirth != other.IsBirth || MayRefitPairing != other.MayRefitPairing)
                return false;
            for (int i = 1; i < Count; i++)
            {
                if (StellarSeed(i) != other.StellarSeed(i)) return false;
                if (!IsBirth)
                {
                    int leftType = _coeval ? GalacticMultiplicity.CoevalTypeSeed(_galaxySeed, HostId, PairingOrdinal(i)) : Seed(GalacticMultiplicity.TypeStream, i);
                    int rightType = other._coeval ? GalacticMultiplicity.CoevalTypeSeed(other._galaxySeed, other.HostId, other.PairingOrdinal(i)) : other.Seed(GalacticMultiplicity.TypeStream, i);
                    if (leftType != rightType) return false;
                }
            }
            if (PrimarySource.HasValue != other.PrimarySource.HasValue) return false;
            if (PrimarySource.HasValue && !PrimarySource.Value.SameBits(other.PrimarySource.Value, true)) return false;
            if (!IsBirth && Seed(GalacticMultiplicity.CountStream) != other.Seed(GalacticMultiplicity.CountStream)) return false;
            if (MayRefitPairing && PairingAttempt != other.PairingAttempt) return false;
            if (Count > 1 && PhaseSeed != other.PhaseSeed) return false;
            if (_coeval && Evolution != other.Evolution) return false;
            if ((Central == null) != (other.Central == null)) return false;
            return Central == null || Central.SameExact(other.Central);
        }

        internal bool HasSameDraw(GalacticSystemContract other) =>
            other != null && DrawJson().SameCanonical(other.DrawJson());

        internal JsonValue ToJson()
        {
            JsonValue row = DrawJson();
            if (_coeval) row.Add("evolution", JsonValue.Number((int)Evolution));
            if (Central != null) row.Add("central", Central.ToJson());
            return row;
        }

        internal static GalacticSystemContract FromJson(JsonValue doc, P2Contract world, int count)
        {
            int id = doc.Get("hostId").AsInt();
            var row = new GalacticSystemContract(world.Input.Seed, id, doc.Get("nativeSeed").AsInt(),
                (EStarType)doc.Get("primaryType").AsInt(), (ESpectrType)doc.Get("primarySpectrum").AsInt(),
                (float)doc.Get("primaryMass").AsDouble(), (float)doc.Get("primaryDysonLumino").AsDouble(),
                world.Master.Stars.Length, world.UsesAstrophysicalRules, count, world.Edits?.Stellar(id),
                doc.Has("primarySource") ? CentralStarMember.FromJson(doc.Get("primarySource"), true) : (CentralStarMember?)null);
            P2Contract.Require(row.Count == doc.Get("initialCount").AsInt(), row.Path,
                "The frozen count differs from the recorded draw.");
            if (row.MayRefitPairing)
            {
                row.PairingAttempt = doc.Get("pairingAttempt").AsInt();
                P2Contract.Require(row.PairingAttempt >= 0 && row.PairingAttempt < MaximumPairingAttempts,
                    row.Path, "The frozen pairing attempt is outside the coeval budget.");
            }
            if (row.Count > 1)
                row.Central = CentralMultiStarContract.FromJson(doc.Get("central"), row.CreateDesign(world),
                    row.PhaseSeed, row.AutoFit(world), row.Path, externalHost: !row.IsBirth, designedPrimary: row.CustomPrimary,
                    completeGroup: world.UsesDesignerDysonLimitsFor(id));
            row.CheckDraw(world.Input.Seed, world.Master.Stars.Length);
            P2Contract.Require(row.ToJson().SameCanonical(doc), row.Path,
                "The frozen seeds or fields differ from the recorded draw.");
            return row;
        }
    }
}
