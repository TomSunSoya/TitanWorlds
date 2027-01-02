using System;
using System.Globalization;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    internal readonly struct CentralStarMember
    {
        internal readonly int Seed;
        internal readonly EStarType Type;
        internal readonly ESpectrType Spectr;
        internal readonly float Mass, Radius, Luminosity, Temperature, Color, Age, Level, DiskRadius;
        internal readonly float LightBalanceRadius, HabitableRadius, OrbitScaler, DysonRadius, DysonLumino;
        internal readonly float ClassFactor, Lifetime, ResourceCoef;

        internal CentralStarMember(StarData star) : this(star.seed, star.type, star.spectr, star.mass, star.radius,
            star.luminosity, star.temperature, star.color, star.age, star.level, star.acdiskRadius,
            star.lightBalanceRadius, star.habitableRadius, star.orbitScaler, star.dysonRadius, star.dysonLumino,
            star.classFactor, star.lifetime, star.resourceCoef) { }

        private CentralStarMember(int seed, EStarType type, ESpectrType spectr, float mass, float radius,
            float luminosity, float temperature, float color, float age, float level, float diskRadius,
            float lightBalanceRadius, float habitableRadius, float orbitScaler, float dysonRadius, float dysonLumino,
            float classFactor, float lifetime, float resourceCoef)
        {
            Seed = seed; Type = type; Spectr = spectr;
            Mass = mass; Radius = radius; Luminosity = luminosity; Temperature = temperature;
            Color = color; Age = age; Level = level; DiskRadius = diskRadius;
            LightBalanceRadius = lightBalanceRadius; HabitableRadius = habitableRadius;
            OrbitScaler = orbitScaler; DysonRadius = dysonRadius; DysonLumino = dysonLumino;
            ClassFactor = classFactor; Lifetime = lifetime; ResourceCoef = resourceCoef;
        }

        /// <summary>Exact comparison of every frozen field.</summary>
        internal bool SameAs(in CentralStarMember o) =>
            Seed == o.Seed && Type == o.Type && Spectr == o.Spectr && Mass == o.Mass && Radius == o.Radius &&
            Luminosity == o.Luminosity && Temperature == o.Temperature && Color == o.Color && Age == o.Age &&
            Level == o.Level && DiskRadius == o.DiskRadius && LightBalanceRadius == o.LightBalanceRadius &&
            HabitableRadius == o.HabitableRadius && OrbitScaler == o.OrbitScaler && DysonRadius == o.DysonRadius &&
            DysonLumino == o.DysonLumino && ClassFactor == o.ClassFactor && Lifetime == o.Lifetime &&
            ResourceCoef == o.ResourceCoef;

        /// <summary>Bit-exact comparison matching JsonValue.SameValue.</summary>
        internal bool SameBits(in CentralStarMember o, bool extended) =>
            Seed == o.Seed && Type == o.Type && Spectr == o.Spectr &&
            Bits(Mass) == Bits(o.Mass) && Bits(Radius) == Bits(o.Radius) &&
            Bits(Luminosity) == Bits(o.Luminosity) && Bits(Temperature) == Bits(o.Temperature) &&
            Bits(Color) == Bits(o.Color) && Bits(Age) == Bits(o.Age) &&
            Bits(Level) == Bits(o.Level) && Bits(DiskRadius) == Bits(o.DiskRadius) &&
            Bits(LightBalanceRadius) == Bits(o.LightBalanceRadius) && Bits(HabitableRadius) == Bits(o.HabitableRadius) &&
            Bits(OrbitScaler) == Bits(o.OrbitScaler) && Bits(DysonRadius) == Bits(o.DysonRadius) &&
            Bits(DysonLumino) == Bits(o.DysonLumino) &&
            (!extended || (Bits(ClassFactor) == Bits(o.ClassFactor) &&
                Bits(Lifetime) == Bits(o.Lifetime) && Bits(ResourceCoef) == Bits(o.ResourceCoef)));

        private static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

        internal double PhysicalRadiusAu => Radius * 1200f / SizeOrbitPlanner.UnitsPerAu;
        internal double OccupiedRadiusAu => Math.Max(Radius * 1200f, DiskRadius * 800f) / SizeOrbitPlanner.UnitsPerAu;
        internal double VisualRadiusAu => Type switch
        {
            EStarType.BlackHole => Radius * 800f * 10f / SizeOrbitPlanner.UnitsPerAu,
            EStarType.NeutronStar => Math.Max(OccupiedRadiusAu, 2000.0 / SizeOrbitPlanner.UnitsPerAu),
            _ => OccupiedRadiusAu
        };

        internal JsonValue ToJson(bool extended = false)
        {
            JsonValue result = JsonValue.Object(null)
                .Add("seed", JsonValue.Number(Seed)).Add("type", JsonValue.Number((int)Type)).Add("spectr", JsonValue.Number((int)Spectr))
                .Add("mass", JsonValue.Number(Mass)).Add("radius", JsonValue.Number(Radius)).Add("luminosity", JsonValue.Number(Luminosity))
                .Add("temperature", JsonValue.Number(Temperature)).Add("color", JsonValue.Number(Color)).Add("age", JsonValue.Number(Age))
                .Add("level", JsonValue.Number(Level)).Add("diskRadius", JsonValue.Number(DiskRadius))
                .Add("lightBalanceRadius", JsonValue.Number(LightBalanceRadius)).Add("habitableRadius", JsonValue.Number(HabitableRadius))
                .Add("orbitScaler", JsonValue.Number(OrbitScaler)).Add("dysonRadius", JsonValue.Number(DysonRadius))
                .Add("dysonLumino", JsonValue.Number(DysonLumino));
            if (extended)
                result.Add("classFactor", JsonValue.Number(ClassFactor)).Add("lifetime", JsonValue.Number(Lifetime))
                    .Add("resourceCoef", JsonValue.Number(ResourceCoef));
            return result;
        }

        internal static CentralStarMember FromJson(JsonValue member, bool extended = false) => new CentralStarMember(
            member.Get("seed").AsInt(), (EStarType)member.Get("type").AsInt(), (ESpectrType)member.Get("spectr").AsInt(),
            Float(member, "mass"), Float(member, "radius"), Float(member, "luminosity"), Float(member, "temperature"),
            Float(member, "color"), Float(member, "age"), Float(member, "level"), Float(member, "diskRadius"),
            Float(member, "lightBalanceRadius"), Float(member, "habitableRadius"), Float(member, "orbitScaler"),
            Float(member, "dysonRadius"), Float(member, "dysonLumino"),
            extended ? Float(member, "classFactor") : 0, extended ? Float(member, "lifetime") : 0,
            extended ? Float(member, "resourceCoef") : 0);

        internal bool Matches(MasterStar design)
        {
            if (Type != RequestedType(design.StellarType)) return false;
            if (design.StellarType == MasterStellarType.RedGiant) return Spectr <= ESpectrType.K;
            if (design.StellarType == MasterStellarType.BlueGiant) return Spectr is ESpectrType.B or ESpectrType.O;
            if (Type == EStarType.GiantStar) return true;
            if (Type != EStarType.MainSeqStar) return Spectr == ESpectrType.X;
            return design.Spectrum == MasterSpectrum.Vanilla
                ? Spectr <= ESpectrType.F : (int)design.Spectrum - 1 == (int)Spectr;
        }

        internal static EStarType RequestedType(MasterStellarType type) => type switch
        {
            MasterStellarType.RedGiant or MasterStellarType.Giant or MasterStellarType.BlueGiant => EStarType.GiantStar,
            MasterStellarType.WhiteDwarf => EStarType.WhiteDwarf,
            MasterStellarType.NeutronStar => EStarType.NeutronStar,
            MasterStellarType.BlackHole => EStarType.BlackHole,
            _ => EStarType.MainSeqStar
        };

        private static float Float(JsonValue source, string field)
        {
            double exact = source.Get(field).AsDouble();
            float value = (float)exact;
            P2Contract.Require(float.IsFinite(value) && exact == value, "central.members." + field, "The stellar field is not a native float.");
            return value;
        }
    }

    internal sealed class CentralMultiStarContract
    {
        internal const string Version = "titanworlds-central-1";
        internal const string GalacticVersion = "titanworlds-central-2";
        internal const string WideVersion = "titanworlds-central-4";
        private const double PlanetAvoidanceAu = 2200.0 / SizeOrbitPlanner.UnitsPerAu;
        internal const double RequiredDysonInterval = 1000.0;
        private const double RequiredDysonIntervalAu = RequiredDysonInterval / SizeOrbitPlanner.UnitsPerAu;
        private readonly MasterDesign _design;
        private readonly int _seed;
        private readonly bool _adaptOrbits;
        private readonly double[] _masses;
        private readonly double[] _radii;
        private readonly float _nativeDysonMinimum;
        private readonly double _nominalDyson;
        private readonly int _dysonMilli;
        private readonly string _hostLabel;
        private MasterDesign.OrbitEvaluator _positions;
        private double _energyRadiusAu;

        internal bool UsesGalacticGeometry { get; }
        /// <summary>Spaced by the wide rule; false for a compact design or a save frozen compact.</summary>
        internal bool IsWide { get; private set; }
        internal double[] RoomsAu { get; private set; }
        internal double RoomReachAu { get; private set; }
        internal CentralStarMember[] Members { get; }
        internal MasterOrbit[] Orbits { get; private set; }
        internal float TotalMass { get; }
        internal float TotalLuminosity { get; }
        internal float LightBalanceRadius { get; }
        internal float HabitableRadius { get; }
        internal float OrbitScaler { get; }
        internal float NominalDysonRadius { get; private set; }
        internal double DysonLumino { get; }
        internal double CriticalRadiusAu { get; private set; }
        internal double StellarEdgeAu { get; private set; }
        internal double PhysicalEdgeAu { get; private set; }
        internal double VisualEdgeAu { get; private set; }
        internal double InnermostOrbitAu { get; private set; }
        internal double InnermostEdgeAu { get; private set; }
        internal double MinimumDysonAu { get; private set; }
        internal double MaximumDysonAu { get; private set; }
        internal double PlanetaryBoundaryAu => IsWide
            ? WideSystems.PlanetStartAu(Math.Max(RoomReachAu, StellarEdgeAu))
            : Math.Max(Math.Max(CriticalRadiusAu, StellarEdgeAu),
                UsesGalacticGeometry ? MinimumDysonAu + RequiredDysonIntervalAu + PlanetAvoidanceAu : 0);
        internal float DefaultDysonRadius => (float)Math.Min(MaximumDysonAu, Math.Max(MinimumDysonAu, NominalDysonRadius));

        internal CentralMultiStarContract(MasterDesign design, int seed, CentralStarMember[] members,
            bool adaptOrbits = false, string hostLabel = null, bool externalHost = false, bool designedPrimary = false)
        {
            P2Contract.Require(design?.IsCentral == true && members != null && members.Length == design.Stars.Length,
                "central.members", "Provide one frozen stellar record per central member.");
            Members = (CentralStarMember[])members.Clone();
            UsesGalacticGeometry = design.UsesGalaxyMultiplicity;
            _design = design.Clone();
            _seed = seed;
            _adaptOrbits = adaptOrbits;
            _hostLabel = hostLabel ?? (externalHost ? "outer system" : "birth system");
            _masses = new double[members.Length];
            _radii = new double[members.Length];
            double totalMass = 0, totalLuminosity = 0, lightSquared = 0, habitableSquared = 0;
            int dysonMilli = 0;
            for (int i = 0; i < members.Length; i++)
            {
                CentralStarMember member = members[i];
                if (UsesGalacticGeometry) ValidateNativeMember(design.Stars[i], member, i, externalHost || designedPrimary, _hostLabel);
                else ValidateMember(design.Stars[i], member, i);
                _masses[i] = member.Mass;
                _radii[i] = member.OccupiedRadiusAu;
                totalMass += member.Mass;
                totalLuminosity += member.Luminosity;
                lightSquared += (double)member.LightBalanceRadius * member.LightBalanceRadius;
                habitableSquared += (double)member.HabitableRadius * member.HabitableRadius;
                dysonMilli = checked(dysonMilli + CentralDysonEnergy.ToLuminosityMilli(member.DysonLumino));
            }
            _dysonMilli = dysonMilli;
            TotalMass = (float)totalMass;
            TotalLuminosity = (float)totalLuminosity;
            DysonLumino = dysonMilli / 1000.0;
            CentralStarMember primary = members[0];
            double factor = Math.Sqrt(totalLuminosity / primary.Luminosity);
            bool compact = UsesGalacticGeometry && primary.Type >= EStarType.WhiteDwarf;
            LightBalanceRadius = (float)(compact ? Math.Sqrt(lightSquared) : primary.LightBalanceRadius * factor);
            HabitableRadius = (float)(compact ? Math.Sqrt(habitableSquared) : primary.HabitableRadius * factor);
            double orbitScaler = primary.OrbitScaler * factor;
            OrbitScaler = (float)(UsesGalacticGeometry ? Math.Min(6, orbitScaler) : orbitScaler);
            float nativeDysonMinimum = primary.Radius * 1200f * 1.5f;
            if (UsesGalacticGeometry && primary.Type == EStarType.GiantStar) nativeDysonMinimum *= 0.6f;
            _nativeDysonMinimum = nativeDysonMinimum;
            _nominalDyson = primary.DysonRadius * factor;

            ResolveOrbits(design.UsesWideSystems);
            P2Contract.Require(float.IsFinite(TotalMass) && float.IsFinite(TotalLuminosity) && float.IsFinite(OrbitScaler) &&
                float.IsFinite(NominalDysonRadius) && float.IsFinite(LightBalanceRadius) && float.IsFinite(HabitableRadius),
                "central.system", "The combined stellar quantities exceed native precision.");
        }

        // Everything that depends on the separations. Wide systems have no critical radius; they keep the native energy cap.
        private void ResolveOrbits(bool wide)
        {
            IsWide = false;
            RoomsAu = null;
            RoomReachAu = 0;
            double stellarEdge = 0;
            if (wide)
            {
                double[] rooms = Array.ConvertAll(Members, m => WideSystems.RoomAu(m.OrbitScaler));
                if (_design.TryResolveWideOrbits(_seed, _masses, _radii, rooms, CombatHiveOrbitPlanner.NativeLocalReachAu,
                        out MasterDesign.OrbitEvaluator evaluator, out MasterOrbit[] wideOrbits, out stellarEdge,
                        out double roomReach, out string reason))
                {
                    IsWide = true;
                    RoomsAu = rooms;
                    RoomReachAu = roomReach;
                    _positions = evaluator;
                    Orbits = wideOrbits;
                    CriticalRadiusAu = 0;
                }
                else throw WideRefusal(null, reason, _hostLabel + " central.wide");
            }
            if (!IsWide)
            {
                _positions = _design.ResolveCentralOrbits(_seed, _masses, _radii, out MasterOrbit[] orbits,
                    out double criticalRadius, out stellarEdge, _adaptOrbits, _hostLabel);
                Orbits = orbits;
                CriticalRadiusAu = criticalRadius;
            }
            StellarEdgeAu = stellarEdge;
            PhysicalEdgeAu = UsesGalacticGeometry ? _positions.MeasureReach(Array.ConvertAll(Members, m => m.PhysicalRadiusAu)) : stellarEdge;
            VisualEdgeAu = UsesGalacticGeometry ? _positions.MeasureReach(Array.ConvertAll(Members, m => m.VisualRadiusAu)) : stellarEdge;
            InnermostOrbitAu = 0;
            InnermostEdgeAu = 0;
            MaximumDysonAu = 0;

            double nativeMinimum = Math.Max(4000f, _nativeDysonMinimum) / SizeOrbitPlanner.UnitsPerAu;
            MinimumDysonAu = IsWide ? nativeMinimum : Math.Max(nativeMinimum, StellarEdgeAu + MasterDesign.CentralMemberClearanceAu);
            _energyRadiusAu = UsesGalacticGeometry ? NativeEnergyRadiusLimitAu(_dysonMilli) : double.PositiveInfinity;
            double minimumOuter = MinimumDysonAu + RequiredDysonIntervalAu;
            if (!(minimumOuter <= _energyRadiusAu))
                P2Contract.Require(false, _hostLabel + " central.dyson", string.Format(CultureInfo.InvariantCulture,
                    "The stellar envelope needs a shell outer edge at {0:F4} AU; native energy allows {1:F4} AU. " +
                    "Use a closer hierarchy or a less luminous companion.",
                    minimumOuter, _energyRadiusAu));
            NominalDysonRadius = (float)(UsesGalacticGeometry
                ? Math.Min(_energyRadiusAu, Math.Max(_nominalDyson, minimumOuter)) : _nominalDyson);
        }

        /// <summary>A wide design that does not fit is refused, never rebuilt compact: the sun provider needs the wide rooms.</summary>
        internal static TitanWorldsGenerationException WideRefusal(string host, string reason, string path) =>
            new TitanWorldsGenerationException("Wide layout", path,
                (host == null ? "The wide layout does not fit: " : "The wide layout of " + host + " does not fit: ") +
                reason + " Change the seed or reduce the layout.");

        // Native node and frame units are both 1600 before luminosity scaling.
        // Use the stock 238 incident-frame bound and the 0.518-chord limit.
        internal static double NativeEnergyRadiusLimitAu(int milli)
        {
            const int nodeStructurePoints = 30;
            const int maxIncidentFrames = 238;
            const double maxFrameAngle = 0.525;
            int unit = CentralDysonEnergy.ScaleUnit(1600, milli);
            long frameBudget = ((long)int.MaxValue / unit - nodeStructurePoints) / maxIncidentFrames;
            double radius = (frameBudget / 10 * 600.0 - 300.0) / maxFrameAngle;
            // The margin covers single-precision orbit, frame and angle rounding.
            // The static 8 AU cap bounds shell CP and total native Int64 generation.
            return Math.Min(8, radius * 0.99 / SizeOrbitPlanner.UnitsPerAu);
        }

        internal static void ValidateDesignedStar(MasterStar spec, CentralStarMember member, string label) =>
            ValidateNativeMember(spec, member, 0, false, label, true);

        private static void ValidateNativeMember(MasterStar spec, CentralStarMember member, int index, bool externalHost, string label, bool matchPrimary = false)
        {
            string path = label + " central.members[" + index + "]";
            bool compact = member.Type >= EStarType.WhiteDwarf;
            bool typeMatches = index == 0 && !matchPrimary
                ? externalHost || member.Type == EStarType.MainSeqStar : member.Matches(spec);
            P2Contract.Require(member.Seed != int.MinValue && Enum.IsDefined(typeof(EStarType), member.Type) &&
                Enum.IsDefined(typeof(ESpectrType), member.Spectr) && typeMatches &&
                (compact ? member.Spectr == ESpectrType.X : member.Spectr != ESpectrType.X),
                path + ".type", "The native type or spectrum differs from this stellar design.");
            float requiredDisk = member.Type switch
            {
                EStarType.BlackHole => member.Radius * 5f,
                EStarType.NeutronStar => member.Radius * 9f,
                _ => 0
            };
            float nativeDyson = (float)Math.Round((float)Math.Pow(member.Luminosity, 0.33000001311302185) * 1000f,
                MidpointRounding.ToEven) / 1000f;
            P2Contract.Require(InRange(member.Mass, 0, 160) && InRange(member.Radius, 0, 64) &&
                InRange(member.Luminosity, 0, 32) && Positive(member.DysonLumino) && member.DysonLumino == nativeDyson &&
                (member.Type == EStarType.BlackHole ? member.Temperature == 0 : InRange(member.Temperature, 0, 100000000)) &&
                member.DiskRadius == requiredDisk && Positive(member.LightBalanceRadius) && Positive(member.OrbitScaler) &&
                Positive(member.DysonRadius) && float.IsFinite(member.HabitableRadius) && member.HabitableRadius >= 0 &&
                (member.Type is not (EStarType.NeutronStar or EStarType.BlackHole) || member.HabitableRadius == 0) &&
                InRange(member.Age, 0, 1.4f) && (compact ? member.Age >= 1 : member.Age < 1) &&
                member.Color >= 0 && member.Color <= 1 && member.Level >= 0 && member.Level <= 1 &&
                float.IsFinite(member.ClassFactor) && Positive(member.Lifetime) && Positive(member.ResourceCoef),
                path, "The evolved stellar record has invalid native fields.");
        }

        private static bool InRange(float value, float exclusiveMinimum, float inclusiveMaximum) =>
            value > exclusiveMinimum && value <= inclusiveMaximum;

        private static void ValidateMember(MasterStar design, CentralStarMember member, int index)
        {
            bool whiteDwarf = design.StellarType == MasterStellarType.WhiteDwarf;
            bool mainSequence = member.Spectr >= ESpectrType.M && member.Spectr <= ESpectrType.F;
            bool exactSpectrum = design.Spectrum == MasterSpectrum.Vanilla || design.Spectrum.ToString() == member.Spectr.ToString();
            P2Contract.Require(member.Seed != int.MinValue && Enum.IsDefined(typeof(ESpectrType), member.Spectr) &&
                (whiteDwarf ? member.Type == EStarType.WhiteDwarf :
                    member.Type == EStarType.MainSeqStar && (index == 0 || mainSequence) && exactSpectrum),
                "central.members[" + index + "].type", "The generated type or spectrum differs from the supported design.");
            P2Contract.Require(Positive(member.Mass) && Positive(member.Radius) && Positive(member.Luminosity) &&
                Positive(member.DysonLumino) && Positive(member.Temperature) && Positive(member.LightBalanceRadius) &&
                Positive(member.OrbitScaler) && Positive(member.DysonRadius) && float.IsFinite(member.HabitableRadius) &&
                member.HabitableRadius >= 0 && float.IsFinite(member.DiskRadius) && member.DiskRadius == 0 &&
                float.IsFinite(member.Age) && float.IsFinite(member.Color) && float.IsFinite(member.Level),
                "central.members[" + index + "]", "Invalid native stellar quantities or an unsupported disk.");
        }

        private static bool Positive(float value) => value > 0 && float.IsFinite(value);

        internal void SetPlanetLimits(double orbitAu, double innerEdgeAu, bool completeGroup = false)
        {
            P2Contract.Require(double.IsFinite(orbitAu) && double.IsFinite(innerEdgeAu) && orbitAu >= innerEdgeAu &&
                orbitAu >= CriticalRadiusAu && innerEdgeAu > StellarEdgeAu,
                "central.innermostOrbitAu", "The first planet does not clear the central stars and the critical orbit.");
            P2Contract.Require(!IsWide || innerEdgeAu >= PlanetaryBoundaryAu - 1e-4,
                "central.innermostOrbitAu", "The first planet starts inside the suns' rooms.");
            InnermostOrbitAu = orbitAu;
            InnermostEdgeAu = innerEdgeAu;
            double clearEdge = completeGroup ? innerEdgeAu - SizeOrbitPlanner.SurfaceGap / SizeOrbitPlanner.UnitsPerAu : innerEdgeAu;
            MaximumDysonAu = Math.Min(_energyRadiusAu, Math.Min(NominalDysonRadius * 2.0,
                Math.Min(clearEdge, orbitAu - PlanetAvoidanceAu)));
            P2Contract.Require(MaximumDysonAu - MinimumDysonAu >= RequiredDysonIntervalAu,
                UsesGalacticGeometry ? _hostLabel + " central.dyson" : "central.dyson",
                "No usable Dyson interval. Decrease the stellar separation or move the inside planet outward.");
        }

        internal void WritePositions(long tick, Span<MasterVector> destination) => _positions.WritePositions(tick / 60.0, destination);

        internal MasterVector[] PositionsAt(long tick)
        {
            var positions = new MasterVector[Members.Length];
            WritePositions(tick, positions);
            return positions;
        }

        internal void SetPlanetLimits(StarContract host, bool completeGroup = false)
        {
            ReadPlanetLimits(host, completeGroup, out double orbit, out double edge);
            SetPlanetLimits(orbit, edge, completeGroup);
        }

        internal void ValidatePlanetLimits(StarContract host, bool completeGroup = false)
        {
            ReadPlanetLimits(host, completeGroup, out double orbit, out double edge);
            P2Contract.Require(orbit == InnermostOrbitAu && edge == InnermostEdgeAu,
                "central.innermostOrbitAu", "The Dyson boundary does not match the first frozen planetary orbit.");
        }

        internal static void ReadPlanetLimits(StarContract host, bool completeGroup, out double orbit, out double edge)
        {
            orbit = 0;
            double extent = 0;
            foreach (BodyContract body in host.Bodies)
            {
                if (!body.IsMoon)
                {
                    // PlanetTree emits the first primary's moons after the birth
                    // moon to keep planet 103. Legacy contracts stopped early.
                    if (orbit != 0)
                    {
                        if (completeGroup) continue;
                        break;
                    }
                    orbit = body.OrbitRadiusAu;
                    extent = body.ActualRadius / SizeOrbitPlanner.UnitsPerAu;
                }
                else if (body.ParentIndex == 0)
                    extent = Math.Max(extent, body.OrbitRadiusAu + body.ActualRadius / SizeOrbitPlanner.UnitsPerAu);
            }
            edge = orbit - extent;
        }

        private CentralMultiStarContract(CentralMultiStarContract source)
        {
            _design = source._design?.Clone();
            _seed = source._seed;
            _adaptOrbits = source._adaptOrbits;
            _masses = source._masses == null ? null : (double[])source._masses.Clone();
            _radii = source._radii == null ? null : (double[])source._radii.Clone();
            _nativeDysonMinimum = source._nativeDysonMinimum;
            _nominalDyson = source._nominalDyson;
            _dysonMilli = source._dysonMilli;
            _hostLabel = source._hostLabel;
            _positions = source._positions;
            _energyRadiusAu = source._energyRadiusAu;
            UsesGalacticGeometry = source.UsesGalacticGeometry;
            IsWide = source.IsWide;
            RoomsAu = source.RoomsAu == null ? null : (double[])source.RoomsAu.Clone();
            RoomReachAu = source.RoomReachAu;
            Members = source.Members == null ? null : (CentralStarMember[])source.Members.Clone();
            Orbits = source.Orbits == null ? null : Array.ConvertAll(source.Orbits, o => o?.Clone());
            TotalMass = source.TotalMass;
            TotalLuminosity = source.TotalLuminosity;
            LightBalanceRadius = source.LightBalanceRadius;
            HabitableRadius = source.HabitableRadius;
            OrbitScaler = source.OrbitScaler;
            NominalDysonRadius = source.NominalDysonRadius;
            DysonLumino = source.DysonLumino;
            CriticalRadiusAu = source.CriticalRadiusAu;
            StellarEdgeAu = source.StellarEdgeAu;
            PhysicalEdgeAu = source.PhysicalEdgeAu;
            VisualEdgeAu = source.VisualEdgeAu;
            InnermostOrbitAu = source.InnermostOrbitAu;
            InnermostEdgeAu = source.InnermostEdgeAu;
            MinimumDysonAu = source.MinimumDysonAu;
            MaximumDysonAu = source.MaximumDysonAu;
        }

        internal CentralMultiStarContract Clone() => new CentralMultiStarContract(this);

        internal bool SameExact(CentralMultiStarContract o)
        {
            if (ReferenceEquals(this, o)) return true;
            if (o == null || IsWide != o.IsWide || UsesGalacticGeometry != o.UsesGalacticGeometry) return false;
            if (Members.Length != o.Members.Length || Orbits.Length != o.Orbits.Length) return false;
            for (int i = 0; i < Members.Length; i++)
                if (!Members[i].SameBits(o.Members[i], UsesGalacticGeometry)) return false;
            for (int i = 0; i < Orbits.Length; i++)
                if (Bits(Orbits[i].PeriodSeconds) != Bits(o.Orbits[i].PeriodSeconds)) return false;
            if (Bits(TotalMass) != Bits(o.TotalMass) || Bits(TotalLuminosity) != Bits(o.TotalLuminosity) ||
                Bits(LightBalanceRadius) != Bits(o.LightBalanceRadius) || Bits(HabitableRadius) != Bits(o.HabitableRadius) ||
                Bits(OrbitScaler) != Bits(o.OrbitScaler) || Bits(NominalDysonRadius) != Bits(o.NominalDysonRadius) ||
                Bits(DysonLumino) != Bits(o.DysonLumino) || Bits(CriticalRadiusAu) != Bits(o.CriticalRadiusAu) ||
                Bits(StellarEdgeAu) != Bits(o.StellarEdgeAu) || Bits(InnermostOrbitAu) != Bits(o.InnermostOrbitAu) ||
                Bits(InnermostEdgeAu) != Bits(o.InnermostEdgeAu) || Bits(MinimumDysonAu) != Bits(o.MinimumDysonAu) ||
                Bits(MaximumDysonAu) != Bits(o.MaximumDysonAu)) return false;
            if (UsesGalacticGeometry)
            {
                for (int i = 0; i < Orbits.Length; i++)
                    if (Bits(Orbits[i].SeparationAu) != Bits(o.Orbits[i].SeparationAu)) return false;
                if (Bits(PhysicalEdgeAu) != Bits(o.PhysicalEdgeAu) || Bits(VisualEdgeAu) != Bits(o.VisualEdgeAu))
                    return false;
                if (IsWide)
                {
                    if ((RoomsAu?.Length ?? 0) != (o.RoomsAu?.Length ?? 0) || Bits(RoomReachAu) != Bits(o.RoomReachAu))
                        return false;
                    for (int i = 0; i < RoomsAu.Length; i++)
                        if (Bits(RoomsAu[i]) != Bits(o.RoomsAu[i])) return false;
                }
            }
            return true;
        }

        private static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

        internal JsonValue ToJson()
        {
            var members = JsonValue.Array(null);
            foreach (CentralStarMember member in Members) members.Items.Add(member.ToJson(UsesGalacticGeometry));
            var periods = JsonValue.Array(null);
            foreach (MasterOrbit orbit in Orbits) periods.Items.Add(JsonValue.Number(orbit.PeriodSeconds));
            string version = IsWide ? WideVersion : UsesGalacticGeometry ? GalacticVersion : Version;
            JsonValue result = JsonValue.Object(null).Add("version", JsonValue.String(version))
                .Add("members", members).Add("periods", periods)
                .Add("totalMass", JsonValue.Number(TotalMass)).Add("totalLuminosity", JsonValue.Number(TotalLuminosity))
                .Add("lightBalanceRadius", JsonValue.Number(LightBalanceRadius)).Add("habitableRadius", JsonValue.Number(HabitableRadius))
                .Add("orbitScaler", JsonValue.Number(OrbitScaler)).Add("nominalDysonRadius", JsonValue.Number(NominalDysonRadius))
                .Add("dysonLumino", JsonValue.Number(DysonLumino)).Add("criticalRadiusAu", JsonValue.Number(CriticalRadiusAu))
                .Add("stellarEdgeAu", JsonValue.Number(StellarEdgeAu)).Add("innermostOrbitAu", JsonValue.Number(InnermostOrbitAu))
                .Add("innermostEdgeAu", JsonValue.Number(InnermostEdgeAu))
                .Add("minimumDysonAu", JsonValue.Number(MinimumDysonAu)).Add("maximumDysonAu", JsonValue.Number(MaximumDysonAu));
            if (UsesGalacticGeometry)
            {
                var separations = JsonValue.Array(null);
                foreach (MasterOrbit orbit in Orbits) separations.Items.Add(JsonValue.Number(orbit.SeparationAu));
                result.Add("separations", separations).Add("physicalEdgeAu", JsonValue.Number(PhysicalEdgeAu))
                    .Add("visualEdgeAu", JsonValue.Number(VisualEdgeAu));
                if (IsWide)
                {
                    var rooms = JsonValue.Array(null);
                    foreach (double room in RoomsAu) rooms.Items.Add(JsonValue.Number(room));
                    result.Add("roomsAu", rooms).Add("roomReachAu", JsonValue.Number(RoomReachAu));
                }
            }
            return result;
        }

        internal static CentralMultiStarContract FromJson(JsonValue doc, MasterDesign design, int seed,
            bool adaptOrbits = false, string hostLabel = null, bool externalHost = false, bool designedPrimary = false,
            bool completeGroup = false)
        {
            string frozen = doc.Get("version").AsString();
            bool wide = frozen == WideVersion;
            string version = design.UsesGalaxyMultiplicity ? wide ? WideVersion : GalacticVersion : Version;
            P2Contract.Require(frozen == version && (!wide || design.UsesWideSystems), "central.version",
                "Unsupported central system revision.");
            if (design.UsesWideSystems && !wide)
            {
                // A system frozen compact in a wide world: keep loading it.
                design = design.Clone();
                design.UsesWideSystems = false;
            }
            var items = doc.Get("members").AsArray();
            P2Contract.Require(items.Count == design.Stars.Length, "central.members", "The member count differs from the design.");
            var members = new CentralStarMember[items.Count];
            for (int i = 0; i < items.Count; i++) members[i] = CentralStarMember.FromJson(items[i], design.UsesGalaxyMultiplicity);
            var result = new CentralMultiStarContract(design, seed, members, adaptOrbits, hostLabel, externalHost, designedPrimary);
            result.SetPlanetLimits(doc.Get("innermostOrbitAu").AsDouble(), doc.Get("innermostEdgeAu").AsDouble(), completeGroup);
            P2Contract.Require(result.ToJson().SameCanonical(doc), "central", "The frozen central quantities differ from the validated model.");
            return result;
        }
    }
}
