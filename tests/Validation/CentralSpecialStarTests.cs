using System;
using System.Runtime.CompilerServices;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralSpecialStarTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("galactic companions use original special stellar types and massive main-sequence spectra",
                P5DysonUiTests.WithReferences(GenerateSpecialCompanions));
            run("galactic external native hosts preserve typed records and keep the native anomaly check valid",
                P5DysonUiTests.WithReferences(NativeHosts));
            run("galactic geometry separates physical, disk and visual bounds and fits both inner pairs",
                P5DysonUiTests.WithReferences(SafeHierarchy));
            run("galactic Dyson shell ceiling bounds the native integer energy paths",
                P5DysonUiTests.WithReferences(NativeEnergy));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GenerateSpecialCompanions()
        {
            var (galaxy, desc) = Fixture(20);
            StarData host = StarGen.CreateBirthStar(galaxy, desc, 12345678);
            galaxy.stars[0] = host;
            foreach (var (kind, spectrum, native, expected) in new[]
            {
                (MasterStellarType.Vanilla, MasterSpectrum.A, EStarType.MainSeqStar, ESpectrType.A),
                (MasterStellarType.Vanilla, MasterSpectrum.B, EStarType.MainSeqStar, ESpectrType.B),
                (MasterStellarType.Vanilla, MasterSpectrum.O, EStarType.MainSeqStar, ESpectrType.O),
                (MasterStellarType.Giant, MasterSpectrum.Vanilla, EStarType.GiantStar, ESpectrType.X),
                (MasterStellarType.BlueGiant, MasterSpectrum.Vanilla, EStarType.GiantStar, ESpectrType.X),
                (MasterStellarType.RedGiant, MasterSpectrum.Vanilla, EStarType.GiantStar, ESpectrType.X),
                (MasterStellarType.WhiteDwarf, MasterSpectrum.Vanilla, EStarType.WhiteDwarf, ESpectrType.X),
                (MasterStellarType.NeutronStar, MasterSpectrum.Vanilla, EStarType.NeutronStar, ESpectrType.X),
                (MasterStellarType.BlackHole, MasterSpectrum.Vanilla, EStarType.BlackHole, ESpectrType.X)
            })
            {
                MasterDesign design = MasterDesign.CreateGalacticTemplate(2);
                design.Stars[1].StellarType = kind;
                design.Stars[1].Spectrum = spectrum;
                design.Validate();
                MasterDesign restored = MasterDesignJson.FromJson(MasterDesignJson.ToJson(design), central: true, galactic: true);
                Check(restored.Stars[1].StellarType == kind && restored.Stars[1].Spectrum == spectrum,
                    "profile round trip preserves the selected companion");
                StarData companion = CentralStarFactory.GenerateCompanion(galaxy, host, desc, design.Stars[1], 2468);
                StarData repeat = CentralStarFactory.GenerateCompanion(galaxy, host, desc, restored.Stars[1], 2468);
                var member = new CentralStarMember(companion);
                Check(member.Type == native && (native == EStarType.GiantStar || member.Spectr == expected),
                    "native result has the requested type or spectrum " + kind + "/" + spectrum);
                Check(member.ToJson(true).ToJson() == new CentralStarMember(repeat).ToJson(true).ToJson(),
                    "native draws repeat exactly");
                Check(companion.galaxy == null && companion.id == 0 && companion.index == -1 && galaxy.stars[1] == null,
                    "companion does not occupy a native galaxy slot");
                if (kind == MasterStellarType.RedGiant) Check(member.Spectr <= ESpectrType.K, "native cool giant");
                if (kind == MasterStellarType.BlueGiant)
                    Check(member.Spectr is ESpectrType.B or ESpectrType.O, "native blue giant spectrum");
                if (spectrum == MasterSpectrum.O) Check(member.Mass > 10 && member.Radius > 2, "massive main sequence retains native size");
                if (kind == MasterStellarType.BlackHole) Check(member.Temperature == 0 && member.DiskRadius > 0, "native black hole");
                if (kind == MasterStellarType.NeutronStar) Check(member.Temperature > 1e7 && member.DiskRadius > 0, "native neutron star");
                var group = new CentralMultiStarContract(design, 12345678,
                    new[] { new CentralStarMember(host), member }, adaptOrbits: true);
                Finish(group);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeHosts()
        {
            var (galaxy, desc) = Fixture(80);
            MasterDesign design = MasterDesign.CreateGalacticTemplate(2);
            bool redGiant = false;
            bool hotterGiant = false;
            foreach (EStarType type in new[] { EStarType.MainSeqStar, EStarType.GiantStar, EStarType.WhiteDwarf,
                EStarType.NeutronStar, EStarType.BlackHole })
            {
                for (int sample = 0; sample < 8; sample++)
                {
                    ESpectrType requested = type == EStarType.MainSeqStar ? ESpectrType.O : ESpectrType.X;
                    StarData host = StarGen.CreateStar(galaxy, new VectorLF3(10, 0, 0), desc,
                        75, 47062 + sample, type, requested);
                    StarData rendered = CentralStarFactory.CopyPrimary(host);
                    galaxy.stars[74] = host;
                    if (type == EStarType.GiantStar)
                    {
                        redGiant |= host.spectr <= ESpectrType.K;
                        hotterGiant |= host.spectr > ESpectrType.K;
                    }
                    Check(host.type == type && rendered.resourceCoef == host.resourceCoef && rendered.luminosity == host.luminosity,
                        "native external host retains its role and resource field");
                    StarData companion = CentralStarFactory.GenerateCompanion(galaxy, host, desc, design.Stars[1], 37111 + sample);
                    var group = new CentralMultiStarContract(design, 12345678,
                        new[] { new CentralStarMember(rendered), new CentralStarMember(companion) },
                        adaptOrbits: true, hostLabel: $"star {host.id}", externalHost: true);
                    Finish(group);
                    float nativeThreshold = type switch
                    {
                        EStarType.GiantStar => Mathf.Pow(host.mass, 0.7f) * 1.6f * 1.1f,
                        EStarType.MainSeqStar => Mathf.Pow(host.mass, 0.7f) * 1.1f,
                        _ => 1
                    };
                    Check(host.luminosity <= nativeThreshold &&
                        (type is not (EStarType.GiantStar or EStarType.MainSeqStar) || host.mass <= 60f),
                        "no special case suppresses the native detector");
                }
            }
            Check(redGiant && hotterGiant, "external native samples cover both cool red and hotter giants");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SafeHierarchy()
        {
            var (galaxy, desc) = Fixture(64);
            StarData host = StarGen.CreateBirthStar(galaxy, desc, 12345678);
            galaxy.stars[0] = host;
            MasterDesign design = MasterDesign.CreateGalacticTemplate(4);
            design.Stars[1].Spectrum = MasterSpectrum.Vanilla;
            design.Stars[1].StellarType = MasterStellarType.BlackHole;
            design.Stars[2].Spectrum = MasterSpectrum.Vanilla;
            design.Stars[2].StellarType = MasterStellarType.RedGiant;
            var members = new CentralStarMember[4];
            members[0] = new CentralStarMember(host);
            for (int i = 1; i < members.Length; i++)
                members[i] = new CentralStarMember(CentralStarFactory.GenerateCompanion(galaxy, host, desc, design.Stars[i], 2468 + i));

            Check(members[1].Mass / members[3].Mass > 50, "native extreme mass ratio");
            Reject(() => new CentralMultiStarContract(design, 73, members, hostLabel: "star 1"),
                "star 1, master.orbits[0].separationAu");
            var group = new CentralMultiStarContract(design, 73, members, adaptOrbits: true);
            Finish(group);
            Check(members[1].VisualRadiusAu > members[1].OccupiedRadiusAu &&
                members[1].OccupiedRadiusAu > members[1].PhysicalRadiusAu &&
                group.VisualEdgeAu >= group.StellarEdgeAu && group.StellarEdgeAu >= group.PhysicalEdgeAu,
                "disk safety and visual fringe use separate boundaries");
            Check(group.Orbits[0].SeparationAu > design.Orbits[0].SeparationAu &&
                group.Orbits[1].SeparationAu > design.Orbits[1].SeparationAu, "both inner pairs grow to their envelopes");
            Check(group.Orbits[2].SeparationAu >= 3 * Math.Max(group.Orbits[0].SeparationAu, group.Orbits[1].SeparationAu),
                "outer hierarchy fits the resolved child orbits");
            Check(ChordCanCrossMember(group), "the native centered sail chord still admits a displaced giant crossing");

            JsonValue record = group.ToJson();
            CentralMultiStarContract loaded = CentralMultiStarContract.FromJson(record, design, 73, adaptOrbits: true);
            foreach (long tick in new[] { 0, 7321, 47303, 320034L })
            {
                MasterVector weighted = default;
                MasterVector[] values = group.PositionsAt(tick);
                MasterVector[] restored = loaded.PositionsAt(tick);
                for (int i = 0; i < values.Length; i++)
                {
                    weighted += values[i] * members[i].Mass;
                    Check((values[i] - restored[i]).Length == 0, "restored positions match the same tick exactly");
                    Check(values[i].Length + members[i].OccupiedRadiusAu <= group.StellarEdgeAu + 1e-12,
                        "the occupied envelope covers every member");
                    for (int j = i + 1; j < values.Length; j++)
                        Check((values[i] - values[j]).Length + 1e-12 >=
                            members[i].OccupiedRadiusAu + members[j].OccupiedRadiusAu + MasterDesign.CentralMemberClearanceAu,
                            "moving disk envelopes remain disjoint");
                }
                Check(weighted.Length <= 1e-12, "barycenter remains fixed");
            }

            string malformed = record.ToJson().Replace("\"temperature\":0,", "\"temperature\":1,");
            Check(malformed != record.ToJson(), "malformed compact fixture actually changes the record");
            Reject(() => CentralMultiStarContract.FromJson(JsonValue.Parse(malformed), design, 73, adaptOrbits: true),
                "birth system central.members[1]");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeEnergy()
        {
            foreach (int milli in new[] { 200, 1000, 4447, 8000, 12558 })
            {
                double radius = CentralMultiStarContract.NativeEnergyRadiusLimitAu(milli) * 40000;
                long nodes = 30 + 238 * 10L * (long)Math.Floor(2 * Math.Asin(0.518 / 2) * radius / 600 + 0.5);
                long nodeEnergy = nodes * (1600L * milli / 1000L);
                Check(nodeEnergy < int.MaxValue, "stock per-node/frame multiply and addition remain Int32");
                long gridScale = Math.Max(1, (long)Math.Floor(Math.Pow(radius / 4000.0, 0.75) + 0.5));
                long width = (long)Math.Ceiling(4 * radius / (gridScale * 80)) + 3;
                long shellPoints = checked(width * width * 2 * gridScale * gridScale);
                long shellEnergy = checked(shellPoints * 6258 * 10 * (250L * milli / 1000));
                long complete = checked(shellEnergy + nodeEnergy * 3129 * 10 + int.MaxValue * (600L * milli / 1000));
                Check(shellPoints < int.MaxValue && complete < long.MaxValue / 60,
                    "shell counters and displayed generation fit stock integer limits");
            }
        }

        private static (GalaxyData, GameDesc) Fixture(int count) =>
            (new GalaxyData { starCount = count, stars = new StarData[count] }, new GameDesc { starNameLCID = 2052 });

        private static bool ChordCanCrossMember(CentralMultiStarContract group)
        {
            double launchRadius = group.InnermostOrbitAu;
            double sailRadius = group.DefaultDysonRadius;
            // EjectorComponent chooses a destination perpendicular to the
            // launching position. Rotate that native chord through this planar fixture.
            foreach (MasterVector[] poses in new[] { group.PositionsAt(0), group.PositionsAt(7321), group.PositionsAt(47303) })
            {
                for (int angle = 0; angle < 360; angle++)
                {
                    double a = angle * Math.PI / 180;
                    var start = new MasterVector(launchRadius * Math.Cos(a), 0, launchRadius * Math.Sin(a));
                    var end = new MasterVector(-sailRadius * Math.Sin(a), 0, sailRadius * Math.Cos(a));
                    MasterVector direction = end - start;
                    for (int i = 1; i < poses.Length; i++)
                    {
                        MasterVector relative = poses[i] - start;
                        double dot = relative.X * direction.X + relative.Z * direction.Z;
                        double fraction = Math.Max(0, Math.Min(1, dot / (direction.Length * direction.Length)));
                        double clear = (relative - direction * fraction).Length;
                        if (clear < group.Members[i].Radius * 800 / 40000) return true;
                    }
                }
            }
            return false;
        }

        private static void Finish(CentralMultiStarContract group)
        {
            double orbit = group.PlanetaryBoundaryAu + 0.2;
            group.SetPlanetLimits(orbit, orbit - 0.05);
            Check(group.DefaultDysonRadius > group.StellarEdgeAu &&
                group.MaximumDysonAu - group.MinimumDysonAu >= 0.025,
                "a native first swarm and shell fit beyond the group");
        }

        private static void Reject(Action action, string path)
        {
            try { action(); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path) { return; }
            throw new InvalidOperationException("Expected generation exception for " + path);
        }

        private static void Check(bool passed, string reason)
        {
            if (!passed) throw new InvalidOperationException(reason);
        }
    }
}
