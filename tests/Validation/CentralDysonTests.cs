using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralDysonTests
    {
        private const int SailUnit = 600, NodeUnit = 1600, FrameUnit = 1600, ShellUnit = 250;
        private const int NodePoints = 30, SegmentPoints = 10, Layers = 10;
        private const float MinNodeChordSquared = 0.0051122503f, MaxFrameChord = 0.518f;
        private const float SegmentLength = 300f;
        private const double LuminosityExponent = 0.33000001311302185;
        private const double MaximumCentralRadius = 62000;

        internal static void Register(Action<string, Action> run)
        {
            run("central Dyson scales stock units once by the exact combined member luminosity", Energy);
            run("central Dyson's native initial layer and swarm fit the frozen interval",
                P5DysonUiTests.WithReferences(OrbitLimits));
            run("supported central types fit native production counters for all two-to-four member combinations", EnergyBounds);
            run("the exact native Dyson IL confirms the stock units, production widths and geometric limits",
                P5DysonUiTests.WithReferences(ProductionIl));
        }

        private static void Energy()
        {
            int milli = new[] { 0.896f, 0.402f, 0.663f, 0.178f }.Sum(CentralDysonEnergy.ToLuminosityMilli);
            Check(milli == 2139 && CentralDysonEnergy.ScaleUnit(101, milli) == 216, "sum member thousandths before scaling");
            Check(CentralDysonEnergy.ScaleUnit(SailUnit, 1771) == 1062 &&
                CentralDysonEnergy.ScaleUnit(NodeUnit, 1771) == 2833 &&
                CentralDysonEnergy.ScaleUnit(FrameUnit, 1771) == 2833 &&
                CentralDysonEnergy.ScaleUnit(ShellUnit, 1771) == 442, "reference central binary retains native unit sizes");
            Check(18L * CentralDysonEnergy.ScaleUnit(NodeUnit, 1771) +
                18L * CentralDysonEnergy.ScaleUnit(ShellUnit, 1771) == 58950,
                "reference binary layer with 18 structure and 18 shell points retains its recorded rate");
            Reject<OverflowException>(() => CentralDysonEnergy.ScaleUnit(int.MaxValue, milli));
        }

        private static void EnergyBounds()
        {
            // The native temperature function is increasing in effective mass.
            // F and cooler have a negative spectral coordinate before it is rounded.
            double[] massBounds = { 0.62, 0.87, 1.22, 1.75 };
            for (int spectrum = 0; spectrum < massBounds.Length; spectrum++)
            {
                double temperatureBoundary = 4500 * Math.Pow(2.6, 0.5 + (spectrum - 3.5) / 4);
                Check(TemperatureAboveBaseline(massBounds[spectrum]) > temperatureBoundary,
                    "each native spectral band has the stated effective-mass upper bound");
            }
            // Random main sequence is filtered to those same four types. White
            // dwarfs have mass <=6 before evolution, age >=1 and a 0.048 maximum multiplier.
            double[] companions = massBounds.Select(mass => Math.Pow(mass, 0.7))
                .Append(Math.Pow(3, 0.7) * 0.048).ToArray();
            double birthMassMaximum = Math.Pow(2, 0.2);
            double birthMassMinimum = Math.Pow(2, -0.2) * (1 - 0.5 * Math.Pow(0.7, 20));
            double birthLuminosityMaximum = Math.Pow(birthMassMaximum, 0.7);
            double birthLuminosityMinimum = Math.Pow(birthMassMinimum, 0.7);
            double birthSpectrumMaximum = 4 * (Math.Log(TemperatureAboveBaseline(birthMassMaximum) / 4500, 2.6) - 0.5);
            Check(birthSpectrumMaximum < 0, "the stock birth spectrum is in the negative branch");
            double birthOrbitScaleMaximum = Math.Max(1, Math.Pow(1.35, birthSpectrumMaximum + 2));
            double birthDysonMaximum = Math.Max(0.28 * birthOrbitScaleMaximum, Math.Pow(2, 0.28) * 1800 / 40000);

            // Count disjoint caps of half the stock minimum node separation.
            // These include the node in the target frame cap as well as its neighbours.
            double halfNodeAngle = Math.Asin((Math.Sqrt(MinNodeChordSquared) - 0.000001) / 2);
            double frameAngle = 2 * Math.Asin((MaxFrameChord + 0.000001) / 2);
            double nodeCap = 1 - Math.Cos(halfNodeAngle);
            int nodesPerLayer = (int)Math.Ceiling(2 / nodeCap);
            int neighbours = (int)Math.Ceiling((1 - Math.Cos(frameAngle + halfNodeAngle)) / nodeCap) - 1;
            int endpointPoints = (int)Math.Ceiling(frameAngle * MaximumCentralRadius / (2 * SegmentLength) + 0.5) * SegmentPoints;
            // A legal non-crossing layer admits at most 2*N faces (Euler).
            // DysonShell enumerates a square of (2*q+1)^2 grid candidates. Using
            // maximum chord 2*R leaves all candidate vertices in the bound.
            double radiusWithRounding = MaximumCentralRadius + 1;
            int gridScale = (int)Math.Ceiling(Math.Pow(radiusWithRounding / 4000, 0.75) + 0.5);
            long cellsPerFace = (long)Math.Ceiling(2 * Math.Pow(4 * radiusWithRounding / (Math.Sqrt(0.75) * 80) + 6 * gridScale, 2));

            // Missing companion slots contribute zero, so this covers two,
            // three and four members with each allowed native stellar type.
            double[] optional = companions.Prepend(0).ToArray();
            foreach (double b in companions)
            foreach (double c in optional)
            foreach (double d in c == 0 ? new[] { 0d } : optional)
            {
                double totalLuminosityMaximum = birthLuminosityMaximum + b + c + d;
                double radius = 2 * birthDysonMaximum * Math.Sqrt(totalLuminosityMaximum / birthLuminosityMinimum) * 40000;
                Check(radius < MaximumCentralRadius, "the central visible-star types stay within the proved sphere radius");
                int milli = MaxMemberMilli(birthLuminosityMaximum) + MaxMemberMilli(b) + MaxMemberMilli(c) + MaxMemberMilli(d);
                int sail = CentralDysonEnergy.ScaleUnit(SailUnit, milli);
                int node = CentralDysonEnergy.ScaleUnit(NodeUnit, milli);
                int frame = CentralDysonEnergy.ScaleUnit(FrameUnit, milli);
                int shell = CentralDysonEnergy.ScaleUnit(ShellUnit, milli);

                long perNode = checked(NodePoints * (long)node + neighbours * (long)endpointPoints * frame);
                Check(perNode < int.MaxValue / 2, "stock node arithmetic has at least a factor of two of Int32 headroom");
                long total = checked(int.MaxValue * (long)sail + Layers * nodesPerLayer * perNode +
                    Layers * 2L * nodesPerLayer * cellsPerFace * shell);
                Check(total < long.MaxValue / 60 / 50, "stock production and its per-second display fit the Int64 ledger");
            }
        }

        private static double TemperatureAboveBaseline(double mass) =>
            Math.Pow(mass, 0.56 + 0.14 / (Math.Log10(mass + 4) / Math.Log10(5))) * 4450;

        private static int MaxMemberMilli(double luminosity) => luminosity <= 0
            ? 0 : (int)Math.Floor(Math.Pow(luminosity, LuminosityExponent) * 1000 + 0.501);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OrbitLimits()
        {
            var radii = CentralDysonIntegration.OrbitLimits(0.1, 0.35, 14000, 18000);
            var sphere = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
            sphere.minOrbitRadius = radii.Minimum;
            sphere.maxOrbitRadius = radii.Maximum;
            sphere.defOrbitRadius = radii.Default;
            sphere.avoidOrbitRadius = 18000;
            sphere.layersSorted = new DysonSphereLayer[10];
            float swarm = sphere.defOrbitRadius;
            sphere.QuerySwarmRadius(ref swarm);
            float layer = MathfFloorThousands(swarm - CentralDysonIntegration.InitialSwarmClearance);
            Check(sphere.QueryLayerRadius(ref layer, out _) &&
                sphere.CheckLayerRadius(layer) == 0 && sphere.CheckSwarmRadius(swarm) == 0 &&
                swarm - layer >= CentralDysonIntegration.InitialSwarmClearance, "native radius checks accept both orbits");
            var narrow = CentralDysonIntegration.OrbitLimits(0.1, 0.1125, 5000, 18000);
            Check(narrow.Minimum == 4000 && narrow.Maximum == 4500 && narrow.Default == 4500,
                "minimum width remains usable after clamping");
            Reject<TitanWorldsGenerationException>(() => CentralDysonIntegration.OrbitLimits(0.1, 0.11, 5000, 18000));
            Reject<TitanWorldsGenerationException>(() => CentralDysonIntegration.OrbitLimits(0.1, 0.45, 5000, 18000));
        }

        private static float MathfFloorThousands(float radius) => (float)Math.Floor(radius / 1000) * 1000;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ProductionIl()
        {
            Type sphere = typeof(DysonSphere);
            Type node = typeof(DysonNode);
            MethodInfo nativeNode = node.GetMethod(nameof(DysonNode.EnergyGenCurrentTick));
            var tick = Instructions(sphere.GetMethod(nameof(DysonSphere.BeforeGameTick)));
            int call = Array.FindIndex(tick, item => Equals(item.Operand, nativeNode));
            Check(call >= 0 && nativeNode.ReturnType == typeof(int) && tick[call + 1].Op == OpCodes.Conv_I8,
                "native node operation is 32-bit and is widened only after returning");
            foreach (string quantity in new[] { "energyGenPerSail", "energyGenPerShell", "energyGenCurrentTick" })
                Check(sphere.GetField(quantity).FieldType == typeof(long) &&
                    tick.Any(item => Equals(item.Operand, sphere.GetField(quantity))), "native long counter " + quantity);
            Check((int)sphere.GetField("kMaxLayerCount").GetRawConstantValue() == Layers &&
                (float)typeof(DysonFrame).GetField("kSegLength").GetRawConstantValue() == SegmentLength &&
                (int)typeof(DysonFrame).GetField("kSpPerSeg").GetRawConstantValue() == SegmentPoints,
                "native layer and frame constants");

            const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
            var freeMode = Instructions(typeof(ABN_FreeModeConfig).GetMethod("CheckFreeMode", privateInstance));
            foreach (var unit in new[]
            {
                (Name: "solarSailEnergyPerTick", Value: SailUnit), (Name: "dysonNodeEnergyPerTick", Value: NodeUnit),
                (Name: "dysonFrameEnergyPerTick", Value: FrameUnit), (Name: "dysonShellEnergyPerTick", Value: ShellUnit)
            })
            {
                int field = Array.FindIndex(freeMode, item => item.Operand is FieldInfo member && member.Name == unit.Name);
                Check(field >= 0 && freeMode[field + 1].Op == OpCodes.Ldc_I4 &&
                    Equals(freeMode[field + 1].Operand, unit.Value), "stock configured unit " + unit.Name);
            }
            Check(Instructions(typeof(DysonSphereLayer).GetMethod(nameof(DysonSphereLayer.NewDysonNode)))
                .Any(item => item.Op == OpCodes.Ldc_I4_S && Equals(item.Operand, (sbyte)NodePoints)), "native node structure cap");
            Check(Instructions(typeof(UIDysonBrush_Node).GetMethod("RecalcCollides", privateInstance))
                .Any(item => item.Op == OpCodes.Ldc_R4 && Equals(item.Operand, MinNodeChordSquared)), "native node spacing");
            Check(Instructions(typeof(UIDysonBrush_Frame).GetMethod("CheckCondition", privateInstance))
                .Any(item => item.Op == OpCodes.Ldc_R4 && Equals(item.Operand, MaxFrameChord)), "native frame reach");
            Check(Instructions(typeof(StarData).GetProperty(nameof(StarData.dysonLumino)).GetMethod)
                .Any(item => item.Op == OpCodes.Ldc_R8 && Equals(item.Operand, LuminosityExponent)), "native luminosity exponent");
        }

        private static (OpCode Op, object Operand)[] Instructions(MethodInfo method)
        {
            IList code = P5DysonUiTests.OriginalInstructions(method);
            Type instruction = code[0].GetType();
            FieldInfo opcode = instruction.GetField("opcode"), operand = instruction.GetField("operand");
            return code.Cast<object>().Select(item => ((OpCode)opcode.GetValue(item), operand.GetValue(item))).ToArray();
        }

        private static void Check(bool passes, string issue)
        {
            if (!passes) throw new InvalidOperationException(issue);
        }

        private static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("An invalid native production or radius was accepted.");
        }
    }
}
