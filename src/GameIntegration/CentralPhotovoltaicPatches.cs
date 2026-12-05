using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class CentralPhotovoltaicPatches
    {
        internal static int Install(Harmony harmony)
        {
            MethodInfo tick = PatchHelpers.DeclaredMethod(typeof(PowerSystem), nameof(PowerSystem.GameTick),
                typeof(long), typeof(bool), typeof(bool), typeof(int));
            if (tick.GetMethodBody()?.InitLocals != true)
                throw new InvalidOperationException("PowerSystem.GameTick must initialize its frame locals.");
            harmony.Patch(tick, transpiler: PatchHelpers.Hook(typeof(CentralPhotovoltaicPatches), nameof(Transpile)));
            return 1;
        }

        internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            MethodInfo stock = PatchHelpers.DeclaredMethod(typeof(PowerGeneratorComponent),
                nameof(PowerGeneratorComponent.EnergyCap_PV), typeof(float), typeof(float), typeof(float), typeof(float));
            MethodInfo refresh = PatchHelpers.DeclaredMethod(typeof(CentralPhotovoltaicPatches), nameof(Refresh));
            var code = new List<CodeInstruction>(instructions);
            int call = code.FindIndex(instruction => instruction.Calls(stock));
            if (call < 0 || code.FindLastIndex(instruction => instruction.Calls(stock)) != call)
                throw new InvalidOperationException("Expected one native photovoltaic capacity call in PowerSystem.GameTick.");

            // This call is inside the native flag2 branch. The new frame is first
            // used only when the tick encounters a panel that needs a refresh.
            LocalBuilder frame = generator.DeclareLocal(typeof(SolarFrame));
            var loadFrame = new CodeInstruction(code[call]) { opcode = OpCodes.Ldloca, operand = frame };
            code[call] = new CodeInstruction(OpCodes.Call, refresh);
            code.InsertRange(call, new[] { loadFrame, new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1) });
            return code;
        }

        internal static long Refresh(ref PowerGeneratorComponent panel, float sx, float sy, float sz, float luminosity,
            ref SolarFrame frame, PowerSystem power, long time)
        {
            if (!frame.Prepared) frame.Prepare(power.factory.planet, time);
            return frame.Capacity(ref panel, sx, sy, sz, luminosity);
        }

        internal struct SolarFrame
        {
            private struct Ray
            {
                internal Vector3 Direction;
                internal double Weight;

                internal float Incidence(ref PowerGeneratorComponent panel) => Mathf.Clamp01(
                    (Direction.x * panel.x + Direction.y * panel.y + Direction.z * panel.z) * 2.5f + 0.8572445f);
            }

            // Zero is the new tick local. Negative means the stock branch was
            // selected once and stays selected across all its power networks.
            private int _count;
            private Ray _first, _second, _third, _fourth;

            internal bool Prepared => _count != 0;

            internal void Prepare(PlanetData planet, long tick)
            {
                _count = -1;
                CentralMultiStarSystem system = CentralMultiStarRuntime.PhotovoltaicSystem(planet.star);
                if (system == null) return;
                CentralStarMember[] members = system.Contract.Members;
                Span<MasterVector> offsets = stackalloc MasterVector[members.Length];
                system.Contract.WritePositions(tick, offsets);
                SetDirections(system.Host.uPosition - planet.uPosition, planet.runtimeRotation, offsets, members);
            }

            internal void SetDirections(VectorLF3 hostMinusPlanet, Quaternion rotation, ReadOnlySpan<MasterVector> offsets,
                ReadOnlySpan<CentralStarMember> members)
            {
                _count = -1;
                bool coincident = true;
                double totalFlux = 0;
                Span<Ray> rays = stackalloc Ray[members.Length];
                for (int i = 0; i < rays.Length; i++)
                {
                    MasterVector offset = offsets[i];
                    coincident &= offset.X == 0 && offset.Y == 0 && offset.Z == 0;
                    double x = hostMinusPlanet.x + offset.X * SizeOrbitPlanner.UnitsPerAu;
                    double y = hostMinusPlanet.y + offset.Y * SizeOrbitPlanner.UnitsPerAu;
                    double z = hostMinusPlanet.z + offset.Z * SizeOrbitPlanner.UnitsPerAu;
                    double squaredDistance = x * x + y * y + z * z;
                    if (!(squaredDistance > 0) || !double.IsFinite(squaredDistance)) return;
                    double inverseDistance = 1 / Math.Sqrt(squaredDistance);
                    var unit = new Vector3((float)(x * inverseDistance), (float)(y * inverseDistance), (float)(z * inverseDistance));
                    rays[i].Direction = Maths.QInvRotate(rotation, unit);
                    rays[i].Weight = members[i].Luminosity / squaredDistance;
                    totalFlux += rays[i].Weight;
                }

                // At zero separation use the exact stock rotation, normalization
                // and integer conversion even at floating-point boundaries.
                if (coincident || !(totalFlux > 0) || !double.IsFinite(totalFlux)) return;
                for (int i = 0; i < rays.Length; i++) rays[i].Weight /= totalFlux;
                _first = rays[0];
                _second = rays[1];
                if (rays.Length > 2) _third = rays[2];
                if (rays.Length > 3) _fourth = rays[3];
                _count = rays.Length;
            }

            internal long Capacity(ref PowerGeneratorComponent panel, float sx, float sy, float sz, float luminosity)
            {
                if (_count < 2) return panel.EnergyCap_PV(sx, sy, sz, luminosity);
                // Evaluate the weighted sum as corrections to the first ray.
                // Equal incidences (including fully lit or dark) stay exact.
                double baseline = _first.Incidence(ref panel);
                double strength = baseline + _second.Weight * (_second.Incidence(ref panel) - baseline);
                if (_count > 2) strength += _third.Weight * (_third.Incidence(ref panel) - baseline);
                if (_count > 3) strength += _fourth.Weight * (_fourth.Incidence(ref panel) - baseline);
                panel.currentStrength = Mathf.Clamp01((float)strength) * luminosity;
                panel.capacityCurrentTick = (long)(panel.currentStrength * (float)panel.genEnergyPerTick);
                return panel.capacityCurrentTick;
            }
        }
    }
}
