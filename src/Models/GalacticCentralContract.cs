using System;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;

namespace TitanWorlds.Models
{
    /// <summary>A canonical census indexed by the original, one-based host ID.</summary>
    internal sealed class GalacticCentralContract
    {
        internal GalacticCentralContract(int maximum, int systemCount, bool coeval = false)
        {
            Maximum = maximum;
            Systems = new GalacticSystemContract[systemCount];
            Version = coeval ? GalacticMultiplicity.CoevalVersion : GalacticMultiplicity.Version;
        }

        internal int Maximum { get; }
        internal string Version { get; }
        internal GalacticSystemContract[] Systems { get; }
        internal CentralMultiStarContract BirthSystem => Systems[0]?.Central;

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
            P2Contract.Require(Version == (world.UsesAstrophysicalRules ? GalacticMultiplicity.CoevalVersion :
                GalacticMultiplicity.Version), "galactic.version", "The multiplicity rule differs from the world generator.");
            P2Contract.Require(Maximum == world.Master.Stars.Length && Systems.Length == world.Stars.Length,
                "galactic.systems", "The census must cover each native host with the selected maximum.");
            for (int index = 0; index < Systems.Length; index++)
            {
                GalacticSystemContract row = Systems[index];
                P2Contract.Require(row != null && row.HostId == index + 1 &&
                    row.NativeSeed == world.Stars[index].Seed, "galactic.systems[" + index + "]",
                    "The physical host record is missing, duplicated or in the wrong slot.");
                row.CheckDraw(world.Input.Seed, Maximum);
                row.CheckEdit(world.Edits?.Stellar(row.HostId));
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
            return JsonValue.Object(null).Add("version", JsonValue.String(Version))
                .Add("maximum", JsonValue.Number(Maximum)).Add("systems", rows);
        }

        internal static GalacticCentralContract FromJson(JsonValue doc, P2Contract world)
        {
            string expected = world.UsesAstrophysicalRules ? GalacticMultiplicity.CoevalVersion : GalacticMultiplicity.Version;
            P2Contract.Require(doc.Get("version").AsString() == expected, "galactic.version",
                "Unknown galaxy-wide multiplicity rule.");
            int maximum = doc.Get("maximum").AsInt();
            var rows = doc.Get("systems").AsArray();
            P2Contract.Require(maximum == world.Master.Stars.Length && rows.Count == world.Stars.Length &&
                rows.Count >= 1 && rows.Count <= NewGameSettings.MaxStarCount, "galactic.systems",
                "The census is incomplete or exceeds the number of physical hosts.");
            var contract = new GalacticCentralContract(maximum, rows.Count, world.UsesAstrophysicalRules);
            foreach (JsonValue item in rows) contract.Add(GalacticSystemContract.FromJson(item, world));
            P2Contract.Require(contract.ToJson().ToJson() == doc.ToJson(), "galactic",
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
            ESpectrType spectrum, float mass, float dysonLumino, int maximum, bool coeval, HostEdit edit, CentralStarMember? source)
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
            Count = edit?.Members.Length ?? (IsBirth ? maximum :
                GalacticMultiplicity.SampleCount(galaxySeed, hostId, type, spectrum, mass, maximum));
            CheckEdit(edit);
        }

        internal int HostId { get; }
        internal int NativeSeed { get; }
        internal int Count { get; }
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

        internal static GalacticSystemContract Sample(StarData host, P2Contract world, CentralStarMember? source = null) => new GalacticSystemContract(
            world.Input.Seed, host.id, host.seed, host.type, host.spectr, host.mass, host.dysonLumino,
            world.Master.Stars.Length, world.UsesAstrophysicalRules, world.Edits?.Stellar(host.id), source);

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
            P2Contract.Require(Count >= 1 && Count <= (Edit == null ? maximum : MasterDesign.MaxStars) && _galaxySeed == galaxySeed &&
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

        internal bool HasSameDraw(GalacticSystemContract other) =>
            other != null && DrawJson().ToJson() == other.DrawJson().ToJson();

        internal JsonValue ToJson()
        {
            JsonValue row = DrawJson();
            if (_coeval) row.Add("evolution", JsonValue.Number((int)Evolution));
            if (Central != null) row.Add("central", Central.ToJson());
            return row;
        }

        internal static GalacticSystemContract FromJson(JsonValue doc, P2Contract world)
        {
            int id = doc.Get("hostId").AsInt();
            var row = new GalacticSystemContract(world.Input.Seed, id, doc.Get("nativeSeed").AsInt(),
                (EStarType)doc.Get("primaryType").AsInt(), (ESpectrType)doc.Get("primarySpectrum").AsInt(),
                (float)doc.Get("primaryMass").AsDouble(), (float)doc.Get("primaryDysonLumino").AsDouble(),
                world.Master.Stars.Length, world.UsesAstrophysicalRules, world.Edits?.Stellar(id),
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
            P2Contract.Require(row.ToJson().ToJson() == doc.ToJson(), row.Path,
                "The frozen seeds or fields differ from the recorded draw.");
            return row;
        }
    }
}
