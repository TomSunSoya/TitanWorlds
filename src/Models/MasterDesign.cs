using System;
using System.Globalization;
using TitanWorlds.Api;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    public enum MasterSpectrum
    {
        Vanilla,
        M,
        K,
        G,
        F,
        A,
        B,
        O
    }

    public enum MasterStellarType
    {
        Vanilla,
        RedGiant,
        WhiteDwarf,
        NeutronStar,
        BlackHole,
        Giant, // Historical profiles can request a giant of any native spectrum.
        BlueGiant
    }

    public sealed class MasterStar
    {
        public int Id;
        public double MassWeight = 1;
        public MasterSpectrum Spectrum;
        public MasterStellarType StellarType;
        public P2Profile Layout = P2Profile.CreateDefault();

        internal MasterStar Clone()
        {
            var copy = (MasterStar)MemberwiseClone();
            copy.Layout = Layout?.Clone();
            return copy;
        }
    }

    public sealed class MasterOrbit
    {
        public int Id;
        public int LeftId;
        public int RightId;
        public double SeparationAu;
        public double PeriodSeconds;
        public double PeriodMultiplier = 1;
        public double InclinationDegrees;
        public double PhaseDegrees;

        internal MasterOrbit Clone() => (MasterOrbit)MemberwiseClone();
    }

    /// <summary>Double-precision coordinates for the hierarchical orbit model.</summary>
    public readonly struct MasterVector
    {
        public MasterVector(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

        // DSP's GalaxyData.AU in the exact target assembly.
        private const double UniversalUnitsPerAu = 40000.0;

        public MasterVector FromAuRelativeTo(MasterVector universeOrigin) =>
            universeOrigin + this * UniversalUnitsPerAu;

        public MasterVector ToAuRelativeTo(MasterVector universeOrigin) =>
            (this - universeOrigin) * (1.0 / UniversalUnitsPerAu);

        public static MasterVector operator +(MasterVector left, MasterVector right) =>
            new MasterVector(left.X + right.X, left.Y + right.Y, left.Z + right.Z);

        public static MasterVector operator -(MasterVector left, MasterVector right) =>
            new MasterVector(left.X - right.X, left.Y - right.Y, left.Z - right.Z);

        public static MasterVector operator *(MasterVector vector, double scale) =>
            new MasterVector(vector.X * scale, vector.Y * scale, vector.Z * scale);
    }

    /// <summary>A bounded binary hierarchy of physical stars and their owning planet layouts.</summary>
    public sealed class MasterDesign
    {
        public const int MinStars = 1;
        public const int MaxStars = 4;
        public const int FirstOrbitId = MaxStars + 1;
        public const int LastOrbitId = FirstOrbitId + MaxStars - 2;
        public const double MinMassWeight = 0.5;
        public const double MaxMassWeight = 2;
        public const double MinSeparationAu = 8;
        public const double MaxSeparationAu = 100;
        public const double MinPeriodSeconds = 30000;
        public const double MaxPeriodSeconds = 1200000;
        public const double MaxInclinationDegrees = 90;
        public const double FullCircleDegrees = 360;
        public const double MaxReachAu = 50;
        public const double MinimumHostClearanceAu = 0.25;
        public const double CentralMinSeparationAu = 0.02;
        public const double CentralMaxSeparationAu = 0.30;
        public const double GalacticMaxSeparationAu = 16;
        public const double CentralMinPeriodMultiplier = 1;
        public const double CentralMaxPeriodMultiplier = 8;
        internal const double CentralMemberClearanceAu = 0.01;
        internal const double DspGravityConstant = 1.3538551990520382e-06;

        public MasterStar[] Stars;
        public MasterOrbit[] Orbits;
        public bool IsCentral;
        public bool UsesGalaxyMultiplicity;
        public bool AutoFitCentralOrbits;
        public bool UsesWideSystems;
        internal bool UsesVariedSurface;
        internal bool UsesAstrophysicalRules => Stars != null && Stars.Length > 0 && Stars[0].Layout?.UsesAstrophysicalRules == true;

        public static MasterDesign CreateTemplate(int starCount)
        {
            if (starCount < MinStars || starCount > MaxStars)
                throw new ArgumentOutOfRangeException(nameof(starCount));
            var design = new MasterDesign
            {
                Stars = new MasterStar[starCount],
                Orbits = new MasterOrbit[starCount - 1]
            };
            for (int i = 0; i < starCount; i++)
                design.Stars[i] = new MasterStar { Id = i + 1 };

            if (starCount >= 2) design.Orbits[0] = NewOrbit(5, 1, 2, 24, 120000);
            if (starCount == 3) design.Orbits[1] = NewOrbit(6, 5, 3, 60, 360000);
            if (starCount == 4)
            {
                design.Orbits[1] = NewOrbit(6, 3, 4, 24, 120000);
                design.Orbits[2] = NewOrbit(7, 5, 6, 60, 360000);
            }
            return design;
        }

        public MasterDesign Clone()
        {
            return new MasterDesign
            {
                Stars = Stars == null ? null : Array.ConvertAll(Stars, star => star?.Clone()),
                Orbits = Orbits == null ? null : Array.ConvertAll(Orbits, orbit => orbit?.Clone()),
                IsCentral = IsCentral,
                UsesGalaxyMultiplicity = UsesGalaxyMultiplicity,
                AutoFitCentralOrbits = AutoFitCentralOrbits,
                UsesWideSystems = UsesWideSystems,
                UsesVariedSurface = UsesVariedSurface
            };
        }

        public static MasterDesign CreateNewTemplate(int starCount)
        {
            MasterDesign design = CreateTemplate(starCount);
            foreach (MasterStar star in design.Stars) star.Layout = P2Profile.CreateNewGeneration();
            return design;
        }

        public static MasterDesign CreateCentralTemplate(int starCount)
        {
            MasterDesign design = CreateNewTemplate(starCount);
            if (starCount == 1) return design;
            design.IsCentral = true;
            design.Stars[1].Spectrum = MasterSpectrum.M;
            if (starCount >= 3) design.Stars[2].Spectrum = MasterSpectrum.K;
            if (starCount == 4) design.Stars[3].Spectrum = MasterSpectrum.M;
            foreach (MasterOrbit orbit in design.Orbits)
            {
                bool outer = orbit.LeftId >= FirstOrbitId || orbit.RightId >= FirstOrbitId;
                orbit.SeparationAu = outer ? 0.27 : starCount == 2 ? 0.10 : 0.09;
                orbit.PeriodSeconds = 0;
            }
            return design;
        }

        public static MasterDesign CreateGalacticTemplate(int starCount)
        {
            MasterDesign design = CreateCentralTemplate(starCount);
            design.UsesGalaxyMultiplicity = true;
            design.AutoFitCentralOrbits = design.IsCentral;
            return design;
        }

        internal static MasterDesign CreateVariedSurfaceTemplate(int starCount)
        {
            MasterDesign design = CreateGalacticTemplate(starCount);
            if (design.IsCentral)
            {
                design.UsesVariedSurface = true;
                ApplyVariedSurfaceDefaults(design.Stars[0].Layout);
            }
            return design;
        }

        internal static void ApplyVariedSurfaceDefaults(P2Profile layout)
        {
            layout.BodiesPerSystem = 15;
            layout.MoonsPerSystem = 6;
        }

        public void Validate() => BuildHierarchy(adaptOrbits: UsesGalaxyMultiplicity);

        /// <summary>
        /// Checks the occupied extents of generated hosts at every orbital phase
        /// and returns the conservative total radius about the group barycenter.
        /// Each host extent includes its star and all of its owned planet spheres.
        /// </summary>
        public double ValidateClearance(double[] hostExtentAu)
        {
            Require(!IsCentral, "master.stars", "This clearance check belongs to legacy wide systems.");
            HierarchyNode root = BuildHierarchy();
            ValidateExtents(hostExtentAu);
            return MeasureOccupiedReach(root, hostExtentAu, MinimumHostClearanceAu);
        }

        internal OrbitEvaluator ResolveCentralOrbits(int seed, double[] masses, double[] stellarRadiiAu,
            out MasterOrbit[] orbits, out double criticalRadiusAu, out double outerEdgeAu,
            bool adaptOrbits = false, string hostLabel = null)
        {
            Require(IsCentral && masses != null, "master.orbits", "Central orbits require the generated stellar masses.");
            MasterDesign copy = Clone();
            HierarchyNode root = copy.BuildHierarchy(masses, UsesGalaxyMultiplicity);
            copy.ValidateExtents(stellarRadiiAu);
            outerEdgeAu = UsesGalaxyMultiplicity
                ? FitCentralReach(root, stellarRadiiAu, adaptOrbits, hostLabel ?? "Master system")
                : MeasureOccupiedReach(root, stellarRadiiAu, CentralMemberClearanceAu);
            double mu = Math.Max(0.1, Math.Min(root.Left.Mass, root.Right.Mass) / root.Mass);
            criticalRadiusAu = root.Orbit.SeparationAu * (1.60 + 4.12 * mu - 5.09 * mu * mu);
            ResolvePeriods(root);
            orbits = copy.Orbits;
            return new OrbitEvaluator(root, seed);
        }

        /// <summary>
        /// Wide rule: at every node, separation >= reach(left) + reach(right) + gap, with the suns' rooms as
        /// leaf reaches. A requested separation above that stays. False when the system's reach cannot fit.
        /// </summary>
        internal bool TryResolveWideOrbits(int seed, double[] masses, double[] stellarRadiiAu, double[] roomsAu,
            double maxReachAu, out OrbitEvaluator evaluator, out MasterOrbit[] orbits, out double stellarEdgeAu,
            out double roomReachAu, out string reason)
        {
            Require(IsCentral && UsesWideSystems && masses != null && roomsAu != null && roomsAu.Length == Stars.Length,
                "master.wide", "Wide orbits require a central wide design and one room per member.");
            MasterDesign copy = Clone();
            HierarchyNode root = copy.BuildHierarchy(masses, UsesGalaxyMultiplicity);
            copy.ValidateExtents(stellarRadiiAu);
            roomReachAu = FitWideReach(root, roomsAu);
            evaluator = null;
            orbits = null;
            stellarEdgeAu = 0;
            reason = null;
            if (!(WideSystems.PlanetStartAu(roomReachAu) < maxReachAu))
            {
                reason = string.Format(CultureInfo.InvariantCulture,
                    "The suns' rooms reach {0:F3} AU from the barycentre; the envelope allows {1:F3} AU.", roomReachAu, maxReachAu);
                return false;
            }
            stellarEdgeAu = MeasureRadialReach(root, stellarRadiiAu);
            ResolvePeriods(root);
            orbits = copy.Orbits;
            evaluator = new OrbitEvaluator(root, seed);
            return true;
        }

        private static double FitWideReach(HierarchyNode node, double[] rooms)
        {
            if (node.Orbit == null) return rooms[node.Id - 1];
            double left = FitWideReach(node.Left, rooms);
            double right = FitWideReach(node.Right, rooms);
            node.Orbit.SeparationAu = Math.Max(node.Orbit.SeparationAu, left + right + WideSystems.GapAu);
            return OccupiedReach(node, left, right);
        }

        private static double FitCentralReach(HierarchyNode node, double[] radii, bool automatic, string hostLabel)
        {
            if (node.Orbit == null) return radii[node.Id - 1];
            double left = FitCentralReach(node.Left, radii, automatic, hostLabel);
            double right = FitCentralReach(node.Right, radii, automatic, hostLabel);
            double inner = Math.Max(node.Left.Orbit?.SeparationAu ?? 0, node.Right.Orbit?.SeparationAu ?? 0);
            double minimum = Math.Max(3 * inner, left + right + CentralMemberClearanceAu);
            double requested = node.Orbit.SeparationAu;
            double separation = automatic ? Math.Max(requested, minimum) : requested;
            if (!(separation + 1e-12 >= minimum && separation <= GalacticMaxSeparationAu))
                Require(false, hostLabel + ", " + node.Path + ".separationAu", string.Format(CultureInfo.InvariantCulture,
                    "Nodes {0} and {1} need {2:F4} AU; requested {3:F4} AU, available up to {4:F4} AU. " +
                    "Use at least {2:F4} AU or enable automatic spacing.",
                    node.Left.Id, node.Right.Id, minimum, requested, GalacticMaxSeparationAu));
            node.Orbit.SeparationAu = separation;
            return OccupiedReach(node, left, right);
        }

        private static double OccupiedReach(HierarchyNode node, double left, double right) =>
            Math.Max(left + node.Orbit.SeparationAu * node.Right.Mass / node.Mass,
                right + node.Orbit.SeparationAu * node.Left.Mass / node.Mass);

        private static double MeasureRadialReach(HierarchyNode node, double[] radii) => node.Orbit == null
            ? radii[node.Id - 1]
            : OccupiedReach(node, MeasureRadialReach(node.Left, radii), MeasureRadialReach(node.Right, radii));

        private static void ResolvePeriods(HierarchyNode node)
        {
            if (node.Orbit == null) return;
            double a = node.Orbit.SeparationAu;
            node.Orbit.PeriodSeconds = Math.Sqrt(39.47841760435743 * a * a * a / (DspGravityConstant * node.Mass))
                * node.Orbit.PeriodMultiplier;
            ResolvePeriods(node.Left);
            ResolvePeriods(node.Right);
        }

        private void ValidateExtents(double[] hostExtentAu)
        {
            Require(hostExtentAu != null && hostExtentAu.Length == Stars.Length,
                "master.hostExtentAu", "Provide one occupied extent per host star.");
            for (int i = 0; i < hostExtentAu.Length; i++)
                Require(Finite(hostExtentAu[i]) && hostExtentAu[i] >= 0,
                    "master.stars[" + i + "].extentAu", "A generated host extent must be finite and nonnegative.");
        }

        /// <summary>
        /// Evaluates a circular, mass-weighted hierarchy at elapsed simulation time.
        /// The separation vector from the left to the right child lies in the X/Z plane
        /// at zero inclination. Seed offsets are independent for each orbit ID.
        /// </summary>
        public MasterVector[] Evaluate(int seed, double seconds)
        {
            OrbitEvaluator evaluator = PrepareOrbits(seed);
            var positions = new MasterVector[Stars.Length];
            evaluator.WritePositions(seconds, positions);
            return positions;
        }

        internal OrbitEvaluator PrepareOrbits(int seed)
        {
            // The caller can keep the evaluator while its editable input changes.
            Require(!IsCentral, "master.orbits", "Central orbits require the generated stellar masses.");
            return new OrbitEvaluator(Clone().BuildHierarchy(), seed);
        }

        internal sealed class OrbitEvaluator
        {
            private readonly HierarchyNode _root;
            private readonly int _seed;

            internal OrbitEvaluator(HierarchyNode root, int seed)
            {
                _root = root;
                _seed = seed;
            }

            internal void WritePositions(double seconds, Span<MasterVector> positions)
            {
                Require(Finite(seconds) && seconds >= 0, "master.time", "Orbit time must be finite and nonnegative.");
                Evaluate(_root, default, _seed, seconds, positions);
            }

            internal double MeasureReach(double[] radii) => MeasureRadialReach(_root, radii);

            internal MasterVector PositionAt(int starId, double seconds)
            {
                // Prediction may be called by a worker. The tree is read-only and
                // each call calculates its own position without shared scratch space.
                TryPosition(_root, starId, default, _seed, seconds, out MasterVector position);
                return position;
            }
        }

        private HierarchyNode BuildHierarchy(double[] evolvedMasses = null, bool adaptOrbits = false)
        {
            Require(Stars != null && Stars.Length >= MinStars && Stars.Length <= MaxStars,
                "master.stars", "Choose one to four stars.");
            Require(Orbits != null && Orbits.Length == Stars.Length - 1,
                "master.orbits", "A binary hierarchy needs exactly one fewer orbits than stars.");
            Require(!IsCentral || Stars.Length >= 2, "master.stars", "Central systems have two to four members.");
            Require(!UsesGalaxyMultiplicity || IsCentral == (Stars.Length > 1), "master.stars",
                "A multi-member galactic template must use a fixed central system.");
            Require(!UsesVariedSurface || (UsesGalaxyMultiplicity && IsCentral), "master.surface",
                "Variable rocky sizes require a galaxy-wide multi-star template.");
            Require(!AutoFitCentralOrbits || (UsesGalaxyMultiplicity && IsCentral), "master.orbits",
                "Automatic central spacing requires a multi-member galactic template.");
            Require(!UsesWideSystems || (UsesGalaxyMultiplicity && IsCentral), "master.wide",
                "Wide systems require a multi-member galactic template.");
            Require(evolvedMasses == null || (IsCentral && evolvedMasses.Length == Stars.Length),
                "master.stars", "Provide one generated mass per central member.");

            var nodes = new HierarchyNode[LastOrbitId + 1];
            for (int i = 0; i < Stars.Length; i++)
            {
                MasterStar star = Stars[i];
                string path = "master.stars[" + i + "]";
                Require(star != null, path, "Star is missing.");
                Require(star.Id == i + 1, path + ".id", "Star IDs must be ordered from 1 to the selected star count.");
                Require(InRange(star.MassWeight, MinMassWeight, MaxMassWeight),
                    path + ".massWeight", "Mass weight must be from 0.5 to 2.");
                MasterSpectrum maximumSpectrum = UsesGalaxyMultiplicity ? MasterSpectrum.O :
                    IsCentral ? MasterSpectrum.F : MasterSpectrum.M;
                Require(star.Spectrum >= MasterSpectrum.Vanilla && star.Spectrum <= maximumSpectrum &&
                    (i != 0 || star.Spectrum == MasterSpectrum.Vanilla),
                    path + ".spectrum", "The spectrum must be supported by this design revision and the first star keeps its native spectrum.");
                bool specialCompanion = IsCentral && i != 0 && star.Spectrum == MasterSpectrum.Vanilla &&
                    (star.StellarType == MasterStellarType.WhiteDwarf ||
                        (UsesGalaxyMultiplicity && star.StellarType >= MasterStellarType.RedGiant &&
                            star.StellarType <= MasterStellarType.BlueGiant));
                Require(star.StellarType == MasterStellarType.Vanilla || specialCompanion,
                    path + ".stellarType", "Choose a supported companion type. A special companion uses its native spectrum.");
                Require(!IsCentral || star.MassWeight == 1,
                    path + ".massWeight", "Central systems use the generated stellar masses.");
                ValidateLayout(star.Layout, path);
                double mass = evolvedMasses == null ? star.MassWeight : evolvedMasses[i];
                Require(Finite(mass) && mass > 0, path + ".mass", "Evolved mass must be finite and positive.");
                nodes[star.Id] = new HierarchyNode { Id = star.Id, Mass = mass };
            }

            for (int i = 0; i < Orbits.Length; i++)
            {
                MasterOrbit orbit = Orbits[i];
                string path = "master.orbits[" + i + "]";
                Require(orbit != null, path, "Orbit is missing.");
                Require(orbit.Id >= FirstOrbitId && orbit.Id <= LastOrbitId && nodes[orbit.Id] == null,
                    path + ".id", "Orbit IDs must be unique and from 5 to 7.");
                if (IsCentral)
                {
                    double maxSeparation = UsesGalaxyMultiplicity ? GalacticMaxSeparationAu : CentralMaxSeparationAu;
                    Require(InRange(orbit.SeparationAu, CentralMinSeparationAu, maxSeparation),
                        path + ".separationAu", $"Central orbit separation must be from 0.02 to {maxSeparation} AU.");
                    Require(orbit.PeriodSeconds == 0 && InRange(orbit.PeriodMultiplier,
                        CentralMinPeriodMultiplier, CentralMaxPeriodMultiplier),
                        path + ".periodMultiplier", "Choose a multiplier from 1 to 8 for the calculated period.");
                }
                else
                {
                    Require(InRange(orbit.SeparationAu, MinSeparationAu, MaxSeparationAu),
                        path + ".separationAu", "Orbit separation must be from 8 to 100 AU.");
                    Require(InRange(orbit.PeriodSeconds, MinPeriodSeconds, MaxPeriodSeconds),
                        path + ".periodSeconds", "Orbit period must be from 30,000 to 1,200,000 seconds.");
                }
                Require(InRange(orbit.InclinationDegrees, -MaxInclinationDegrees, MaxInclinationDegrees),
                    path + ".inclinationDegrees", "Inclination must be from −90 to 90 degrees.");
                Require(Finite(orbit.PhaseDegrees) && orbit.PhaseDegrees >= 0 && orbit.PhaseDegrees < FullCircleDegrees,
                    path + ".phaseDegrees", "Phase must be at least 0 and less than 360 degrees.");
                nodes[orbit.Id] = new HierarchyNode { Id = orbit.Id, Orbit = orbit, Path = path };
            }

            var hasParent = new bool[nodes.Length];
            foreach (HierarchyNode node in nodes)
            {
                if (node?.Orbit == null) continue;
                node.Left = Child(nodes, hasParent, node.Orbit.LeftId, node.Path + ".leftId");
                node.Right = Child(nodes, hasParent, node.Orbit.RightId, node.Path + ".rightId");
            }

            HierarchyNode root = null;
            foreach (HierarchyNode node in nodes)
            {
                if (node == null || hasParent[node.Id]) continue;
                Require(root == null, "master.orbits", "The hierarchy must have exactly one root.");
                root = node;
            }
            Require(root != null, "master.orbits", "The hierarchy must have exactly one root.");
            int reachable = Measure(root, IsCentral, adaptOrbits);
            Require(reachable == Stars.Length + Orbits.Length,
                "master.orbits", "Every star and orbit must belong to the same hierarchy without cycles.");
            Require(root.Reach <= MaxReachAu,
                "master.orbits", "A star can move beyond 50 AU from the group barycenter.");
            return root;
        }

        private static void ValidateLayout(P2Profile layout, string path)
        {
            try { P2Profile.Validate(layout); }
            catch (TitanWorldsGenerationException error)
            {
                throw new TitanWorldsGenerationException(error.Stage, path + "." + error.DataPath, error.Reason, error);
            }
            Require(layout.UsesSizeMultipliers ||
                layout.GeneratorVersionStamp == P2Profile.ScaledGeneratorVersion,
                path + ".profile.generatorVersion", "This star's layout requires a different version of Titan Worlds.");
        }

        private static HierarchyNode Child(HierarchyNode[] nodes, bool[] hasParent, int id, string path)
        {
            Require(id > 0 && id < nodes.Length && nodes[id] != null, path, "Select an existing star or orbit.");
            Require(!hasParent[id], path, "Each star or orbit can appear under only one parent.");
            hasParent[id] = true;
            return nodes[id];
        }

        private static int Measure(HierarchyNode node, bool central, bool adaptOrbits)
        {
            // Every node has at most one parent and the root has none. A cycle
            // would therefore be disconnected and is rejected by the reach count.
            if (node.Orbit == null) return 1;
            int count = 1 + Measure(node.Left, central, adaptOrbits) + Measure(node.Right, central, adaptOrbits);
            double separation = node.Orbit.SeparationAu;
            double leftSeparation = node.Left.Orbit?.SeparationAu ?? 0;
            double rightSeparation = node.Right.Orbit?.SeparationAu ?? 0;
            if (central && !adaptOrbits)
                Require(separation + 1e-12 >= 3 * Math.Max(leftSeparation, rightSeparation),
                    node.Path + ".separationAu", "A central outer orbit needs at least three times its inner separation.");
            Require(adaptOrbits || (separation > Math.Max(leftSeparation, rightSeparation) &&
                separation > node.Left.Reach + node.Right.Reach), node.Path + ".separationAu",
                "An outer orbit must be wider than its inner orbits and keep their envelopes apart.");
            node.Mass = node.Left.Mass + node.Right.Mass;
            node.Reach = Math.Max(node.Left.Reach + separation * node.Right.Mass / node.Mass,
                node.Right.Reach + separation * node.Left.Mass / node.Mass);
            return count;
        }

        private static double MeasureOccupiedReach(HierarchyNode node, double[] hostExtentAu, double clearance)
        {
            if (node.Orbit == null) return hostExtentAu[node.Id - 1];
            double leftReach = MeasureOccupiedReach(node.Left, hostExtentAu, clearance);
            double rightReach = MeasureOccupiedReach(node.Right, hostExtentAu, clearance);
            double separation = node.Orbit.SeparationAu;
            double required = leftReach + rightReach + clearance;
            if (separation < required)
                Require(false, node.Path + ".separationAu", string.Format(CultureInfo.InvariantCulture,
                    "Nodes {0} and {1} are {2:F3} AU apart, below the {3:F3} AU required by their occupied radii and " +
                    "{4:F2} AU clearance. Increase their separation.",
                    node.Left.Id, node.Right.Id, separation, required, clearance));
            return Math.Max(leftReach + separation * node.Right.Mass / node.Mass,
                rightReach + separation * node.Left.Mass / node.Mass);
        }

        private static void Evaluate(HierarchyNode node, MasterVector center, int seed, double seconds,
            Span<MasterVector> positions)
        {
            if (node.Orbit == null)
            {
                positions[node.Id - 1] = center;
                return;
            }

            MasterVector relative = ChildSeparation(node.Orbit, seed, seconds);
            Evaluate(node.Left, center - relative * (node.Right.Mass / node.Mass), seed, seconds, positions);
            Evaluate(node.Right, center + relative * (node.Left.Mass / node.Mass), seed, seconds, positions);
        }

        private static bool TryPosition(HierarchyNode node, int starId, MasterVector center, int seed, double seconds,
            out MasterVector position)
        {
            if (node.Orbit == null)
            {
                position = center;
                return node.Id == starId;
            }

            MasterVector relative = ChildSeparation(node.Orbit, seed, seconds);
            return TryPosition(node.Left, starId, center - relative * (node.Right.Mass / node.Mass), seed, seconds, out position) ||
                TryPosition(node.Right, starId, center + relative * (node.Left.Mass / node.Mass), seed, seconds, out position);
        }

        private static MasterVector ChildSeparation(MasterOrbit orbit, int seed, double seconds)
        {
            double turn = (seconds % orbit.PeriodSeconds) / orbit.PeriodSeconds;
            turn += orbit.PhaseDegrees / FullCircleDegrees + PhaseOffset(seed, orbit.Id);
            double angle = turn * (2 * Math.PI);
            double inclination = orbit.InclinationDegrees * (Math.PI / 180);
            double sideways = Math.Sin(angle) * orbit.SeparationAu;
            return new MasterVector(Math.Cos(angle) * orbit.SeparationAu,
                sideways * Math.Sin(inclination), sideways * Math.Cos(inclination));
        }

        private static double PhaseOffset(int seed, int orbitId)
        {
            unchecked
            {
                uint value = (uint)seed ^ ((uint)orbitId * 0x9E3779B9u);
                value ^= value >> 16;
                value *= 0x7FEB352Du;
                value ^= value >> 15;
                value *= 0x846CA68Bu;
                value ^= value >> 16;
                return value / 4294967296.0;
            }
        }

        private static MasterOrbit NewOrbit(int id, int left, int right, double separation, double period) =>
            new MasterOrbit { Id = id, LeftId = left, RightId = right, SeparationAu = separation, PeriodSeconds = period };

        private static bool Finite(double value) => double.IsFinite(value);

        private static bool InRange(double value, double min, double max) => Finite(value) && value >= min && value <= max;

        private static void Require(bool condition, string path, string reason)
        {
            if (!condition) throw new TitanWorldsGenerationException("Master design", path, reason);
        }

        internal sealed class HierarchyNode
        {
            public int Id;
            public string Path;
            public double Mass;
            public double Reach;
            public MasterOrbit Orbit;
            public HierarchyNode Left, Right;
        }
    }
}
