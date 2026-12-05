using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralPhotovoltaicTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("directional photovoltaic capacity uses the companion incidence and inverse-square flux",
                P5DysonUiTests.WithReferences(CompanionLighting));
            run("coincident and unregistered stars retain exact native photovoltaic strength and capacity",
                P5DysonUiTests.WithReferences(NativeLimit));
            run("published central photovoltaic frames are repeatable on parallel factory workers",
                P5DysonUiTests.WithReferences(ConcurrentFrames));
            run("exact PowerSystem.GameTick replaces only the photovoltaic refresh call",
                P5DysonUiTests.WithReferences(NativeCallSite));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CompanionLighting()
        {
            var planetToCenter = new VectorLF3(0, 0, -10000);
            var positions = new[] { new MasterVector(0.375, 0, 0), new MasterVector(-0.375, 0, 0), default };
            var members = new[] { Member(1), Member(3), Member(2) };
            var panel = new PowerGeneratorComponent { x = -0.8f, z = 0.6f, genEnergyPerTick = 10000 };
            Check(panel.EnergyCap_PV(0, 0, -1, 1.2f) == 0, "Panel faces away from the center.");
            for (int count = 2; count <= 3; count++)
            {
                var frame = new CentralPhotovoltaicPatches.SolarFrame();
                frame.SetDirections(planetToCenter, Quaternion.identity, positions.AsSpan(0, count), members.AsSpan(0, count));
                long result = frame.Capacity(ref panel, 0, 0, -1, 1.2f);
                double outer = 15000 * 15000d + 10000 * 10000d;
                double expectedFraction = (3 / outer) / (4 / outer + (count == 3 ? 2 / 100000000d : 0));
                Check(result > 0 && Math.Abs(panel.currentStrength - expectedFraction * 1.2) < 1e-6,
                    "Only the bright companion's flux contributes in this direction.");
                Check(result == panel.capacityCurrentTick && result == (long)(panel.currentStrength * 10000f),
                    "The stock integer conversion and cached capacity agree.");
            }

            // A local half-turn about the Y axis swaps the directions of the two
            // off-center stars. The same physical panel has the same capacity.
            var rotated = new CentralPhotovoltaicPatches.SolarFrame();
            rotated.SetDirections(planetToCenter, new Quaternion(0, 1, 0, 0), positions.AsSpan(0, 2), members.AsSpan(0, 2));
            panel.x = 0.8f;
            panel.z = -0.6f;
            Check(rotated.Capacity(ref panel, 0, 0, 1, 1.2f) == 9000, "Planet-local quaternion rotates the panel directions.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeLimit()
        {
            var frame = new CentralPhotovoltaicPatches.SolarFrame();
            var members = new[] { Member(0.3f), Member(1.9f), Member(2.2f), Member(0.1f) };
            frame.SetDirections(new VectorLF3(1000.25, -3333.5, 15000.125), Quaternion.identity, new MasterVector[4], members);
            var noHost = new CentralPhotovoltaicPatches.SolarFrame();
            noHost.Prepare(new PlanetData { star = new StarData() }, 51);
            Check(frame.Prepared && noHost.Prepared, "Both native cases cache their dispatch decision.");
            var direction = new Vector3(0.12f, -0.29f, 0.95f).normalized;
            for (int i = 0; i < 101; i++)
            {
                var original = new PowerGeneratorComponent { x = 0.17f, y = 0.59f, z = i / 50f - 1f, genEnergyPerTick = 9783643 };
                var coincident = original;
                var single = original;
                long stock = original.EnergyCap_PV(direction.x, direction.y, direction.z, 0.85f);
                Check(frame.Capacity(ref coincident, direction.x, direction.y, direction.z, 0.85f) == stock &&
                    noHost.Capacity(ref single, direction.x, direction.y, direction.z, 0.85f) == stock &&
                    coincident.currentStrength == original.currentStrength && single.currentStrength == original.currentStrength,
                    "The zero-gap and single-star/P5 paths match the exact native float result and long capacity.");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ConcurrentFrames()
        {
            var fixture = GalacticCentralContractTests.Generate(12345678, 20, 3);
            try
            {
                StarData host = fixture.Galaxy.stars[0];
                Check(CentralMultiStarRuntime.TryGet(host, out CentralMultiStarSystem group), "Registered triple test system.");
                CentralMultiStarRuntime.PublishSimulationHosts(fixture.Galaxy, fixture.World);
                Check(CentralMultiStarRuntime.PhotovoltaicSystem(host) == null, "Old central contract retains stock photovoltaics.");
                Check(ReferenceEquals(CentralMultiStarRuntime.SimulationSystems(fixture.Galaxy)[host.id - 1], group),
                    "Older central groups are still published for vessel navigation.");
                P2Contract changed = P2Runtime.PrepareNewSurfaceContract(fixture.World.Profile, fixture.World.Master, true);
                CentralMultiStarRuntime.PublishSimulationHosts(fixture.Galaxy, changed);
                Check(ReferenceEquals(CentralMultiStarRuntime.PhotovoltaicSystem(host), group) &&
                    CentralMultiStarRuntime.PhotovoltaicSystem(new StarData { galaxy = fixture.Galaxy, id = host.id }) == null,
                    "Publication preserves identity and gates on the frozen generator.");

                const int samples = 4096;
                long Capacity(int index)
                {
                    double angle = index * 0.07;
                    var planet = new PlanetData
                    {
                        star = host,
                        uPosition = host.uPosition + new VectorLF3(Math.Cos(angle) * 60000, 0, Math.Sin(angle) * 60000),
                        runtimeRotation = Quaternion.identity
                    };
                    var panel = new PowerGeneratorComponent { x = 0.6f, z = 0.8f, genEnergyPerTick = 13000 };
                    var frame = new CentralPhotovoltaicPatches.SolarFrame();
                    frame.Prepare(planet, index * 7919L);
                    return frame.Capacity(ref panel, 0, 0, -1, 1.2f);
                }

                long[] serial = Enumerable.Range(0, samples).Select(Capacity).ToArray();
                Check(serial.Distinct().Count() > 50, "The captured phases and directions produce a nontrivial range.");
                Parallel.For(0, samples, index =>
                    Check(serial[index] == Capacity(index), "A concurrent frame differs at index " + index));
                Check(group.Kinematics.Tick == long.MinValue, "Factory workers never update the mutable presentation cache.");
                CentralMultiStarRuntime.Unregister(fixture.Galaxy);
                Check(CentralMultiStarRuntime.PhotovoltaicSystem(host) == null, "Galaxy detachment unpublishes factory access.");
            }
            finally { CentralMultiStarRuntime.Unregister(fixture.Galaxy); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeCallSite()
        {
            MethodInfo tick = typeof(PowerSystem).GetMethod(nameof(PowerSystem.GameTick),
                new[] { typeof(long), typeof(bool), typeof(bool), typeof(int) });
            MethodInfo native = typeof(PowerGeneratorComponent).GetMethod(nameof(PowerGeneratorComponent.EnergyCap_PV));
            Check(tick.MetadataToken == 0x06000ed4 && native.MetadataToken == 0x060009cc && tick.GetMethodBody().InitLocals &&
                tick.Module.ModuleVersionId == new Guid("4da04a9a-1afb-4478-934f-c1a2256c5347"), "Wrong native assembly shape.");
            IList original = P5DysonUiTests.OriginalInstructions(tick);
            Type instruction = original[0].GetType();
            FieldInfo operand = instruction.GetField("operand");
            FieldInfo opcode = instruction.GetField("opcode");
            int call = Enumerable.Range(0, original.Count).Single(i => Equals(native, operand.GetValue(original[i])));
            var emitter = new DynamicMethod("SolarVerifiedTranspile", typeof(void), Type.EmptyTypes).GetILGenerator();
            foreach (LocalVariableInfo local in tick.GetMethodBody().LocalVariables)
                emitter.DeclareLocal(local.LocalType, local.IsPinned);

            MethodInfo transform = typeof(CentralPhotovoltaicPatches).GetMethod("Transpile", BindingFlags.NonPublic | BindingFlags.Static);
            var patched = ((IEnumerable)transform.Invoke(null, new object[] { original, emitter })).Cast<object>().ToArray();
            Check(patched.Length == original.Count + 3 &&
                original.Cast<object>().Take(call).SequenceEqual(patched.Take(call)) &&
                original.Cast<object>().Skip(call + 1).SequenceEqual(patched.Skip(call + 4)),
                "Only the existing refresh call is rewritten and all control flow instructions keep their identity.");
            Check((OpCode)opcode.GetValue(patched[call]) == OpCodes.Ldloca &&
                ((LocalBuilder)operand.GetValue(patched[call])).LocalType == typeof(CentralPhotovoltaicPatches.SolarFrame) &&
                (OpCode)opcode.GetValue(patched[call + 1]) == OpCodes.Ldarg_0 &&
                (OpCode)opcode.GetValue(patched[call + 2]) == OpCodes.Ldarg_1 &&
                ((MethodInfo)operand.GetValue(patched[call + 3])).Name == "Refresh", "The wrapper takes the tick's own frame, power system and time.");
        }

        private static CentralStarMember Member(float luminosity) => new CentralStarMember(new StarData { luminosity = luminosity });

        private static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
    }
}
