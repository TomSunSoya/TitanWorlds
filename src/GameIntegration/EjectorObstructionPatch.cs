using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    internal static class EjectorObstructionPatch
    {
        internal static int Install(Harmony harmony)
        {
            // CheatEnabler's EjectAnyway strips the firing obstruction loop at normal
            // priority; run first regardless of load order and stay safe if already stripped.
            HarmonyMethod hook = PatchHelpers.Hook(typeof(EjectorObstructionPatch), nameof(Rewrite));
            hook.priority = Priority.HigherThanNormal;
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(EjectorComponent), nameof(EjectorComponent.InternalUpdate),
                typeof(float), typeof(long), typeof(DysonSwarm), typeof(AstroData[]), typeof(AnimData[]), typeof(int[])),
                transpiler: hook);
            return 1;
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo planet = PatchHelpers.DeclaredField(typeof(EjectorComponent), nameof(EjectorComponent.planetId));
            FieldInfo state = PatchHelpers.DeclaredField(typeof(EjectorComponent), nameof(EjectorComponent.targetState));
            FieldInfo bulletCount = PatchHelpers.DeclaredField(typeof(EjectorComponent), nameof(EjectorComponent.bulletCount));
            FieldInfo autoOrbit = PatchHelpers.DeclaredField(typeof(EjectorComponent), nameof(EjectorComponent.autoOrbit));
            FieldInfo runtimeOrbitId = PatchHelpers.DeclaredField(typeof(EjectorComponent), nameof(EjectorComponent.runtimeOrbitId));
            var locals = __originalMethod.GetMethodBody().LocalVariables;
            foreach (int slot in new[] { 7, 12, 20 })
                if (locals.Count <= slot || locals[slot].LocalType != typeof(VectorLF3)) throw Missing();

            if (!TryScan(24, out int autoStart, out int autoEnd) ||
                !PatchHelpers.LoadsLocal(code[autoEnd], 23) ||
                !PatchHelpers.StoresLocal(code[autoStart - 1], 23) ||
                code[autoStart - 2].opcode != OpCodes.Ldc_I4_0)
                throw Missing();

            if (TryScan(29, out int fireStart, out int fireEnd))
            {
                int blocked = code.FindIndex(fireStart, fireEnd - fireStart, i => i.StoresField(state));
                if (blocked < fireStart + 4 || !PatchHelpers.IsBranch(code[fireStart - 1], false) ||
                    code[blocked - 4].opcode != OpCodes.Ldc_I4_0 || !PatchHelpers.StoresLocal(code[blocked - 3], 3) ||
                    code[blocked - 1].opcode != OpCodes.Ldc_I4_2)
                    throw Missing();

                var firing = ReadGeometry(12);
                firing.Add(new CodeInstruction(OpCodes.Brfalse, code[fireStart - 1].operand));
                for (int i = blocked - 4; i <= blocked; i++) firing.Add(new CodeInstruction(code[i].opcode, code[i].operand));
                Replace(fireStart, fireEnd, firing);
            }
            else if (!FiringObstructionStripped(code, autoEnd, bulletCount, autoOrbit, runtimeOrbitId))
            {
                throw Missing();
            }

            var selecting = ReadGeometry(20);
            selecting.Add(new CodeInstruction(code[autoStart - 1].opcode, code[autoStart - 1].operand));
            Replace(autoStart - 2, autoEnd, selecting);
            return code;

            bool TryScan(int indexSlot, out int start, out int end)
            {
                start = -1;
                end = -1;
                for (int i = 0; i + 5 < code.Count; i++)
                {
                    if (PatchHelpers.LoadsLocal(code[i], 4) && code[i + 1].opcode == OpCodes.Ldc_I4_1 &&
                        code[i + 2].opcode == OpCodes.Add && PatchHelpers.StoresLocal(code[i + 3], indexSlot))
                    {
                        if (start >= 0) throw Missing();
                        start = i;
                    }
                    if (PatchHelpers.LoadsLocal(code[i], indexSlot) && code[i + 1].opcode == OpCodes.Ldarg_0 &&
                        code[i + 2].LoadsField(planet) && code[i + 3].opcode == OpCodes.Ldc_I4_2 &&
                        code[i + 4].opcode == OpCodes.Add && (code[i + 5].opcode == OpCodes.Ble || code[i + 5].opcode == OpCodes.Ble_S))
                    {
                        if (end >= 0) throw Missing();
                        end = i + 6;
                    }
                }
                if (start < 0 && end < 0) return false;
                if (start < 2 || end <= start || end >= code.Count ||
                    code.GetRange(start, end - start).FindAll(i => PatchHelpers.IsDouble(i, 120d)).Count != 1)
                    throw Missing();
                return true;
            }

            List<CodeInstruction> ReadGeometry(int directionSlot) => new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldarg_3),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(DysonSwarm), nameof(DysonSwarm.starData))),
                new CodeInstruction(OpCodes.Ldarg_S, (byte)4), new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, planet), new CodeInstruction(OpCodes.Ldloc_S, (byte)7),
                new CodeInstruction(OpCodes.Ldloc_S, (byte)directionSlot), new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(EjectorComponent), nameof(EjectorComponent.targetDist))),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(EjectorObstructionPatch), nameof(IsBlocked)))
            };

            void Replace(int start, int end, List<CodeInstruction> replacement)
            {
                // Verified scan branches only target instructions inside the old loop or its join.
                // Retain the entry instruction's metadata for branches from the surrounding method.
                CodeInstruction entry = code[start];
                entry.opcode = replacement[0].opcode;
                entry.operand = replacement[0].operand;
                replacement[0] = entry;
                code.RemoveRange(start, end - start);
                code.InsertRange(start, replacement);
            }

            InvalidOperationException Missing() => new InvalidOperationException("Unexpected ejector obstruction loops in " + __originalMethod);
        }

        private static bool FiringObstructionStripped(List<CodeInstruction> code, int autoEnd,
            FieldInfo bulletCount, FieldInfo autoOrbit, FieldInfo runtimeOrbitId)
        {
            for (int i = autoEnd; i < code.Count; i++)
                if (PatchHelpers.IsDouble(code[i], 120d)) return false;

            int autoOrbitIndex = -1;
            for (int i = autoEnd; i + 1 < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Ldarg_0 || !code[i + 1].LoadsField(autoOrbit)) continue;
                autoOrbitIndex = i;
                break;
            }
            if (autoOrbitIndex < 0) return false;

            int bullet = -1;
            for (int i = autoEnd; i + 1 < autoOrbitIndex; i++)
            {
                if (code[i].opcode != OpCodes.Ldarg_0 || !code[i + 1].LoadsField(bulletCount)) continue;
                if (bullet >= 0) return false;
                bullet = i;
            }
            if (bullet < 0) return false;

            int zero = NextMeaningful(bullet + 2, autoOrbitIndex);
            if (zero < 0 || code[zero].opcode != OpCodes.Ldc_I4_0) return false;
            int compare = NextMeaningful(zero + 1, autoOrbitIndex);
            if (compare < 0 || code[compare].opcode != OpCodes.Cgt) return false;
            int flagStore = NextMeaningful(compare + 1, autoOrbitIndex);
            if (flagStore < 0 || !PatchHelpers.StoresLocal(code[flagStore])) return false;

            var remaining = new List<CodeInstruction>(3);
            for (int i = flagStore + 1; i < autoOrbitIndex; i++)
                if (code[i].opcode != OpCodes.Nop) remaining.Add(code[i]);

            return remaining.Count == 0 ||
                remaining.Count == 3 &&
                remaining[0].opcode == OpCodes.Ldarg_0 &&
                remaining[1].LoadsField(runtimeOrbitId) &&
                PatchHelpers.IsBranch(remaining[2], true);

            int NextMeaningful(int from, int limit)
            {
                for (int i = from; i < limit; i++)
                    if (code[i].opcode != OpCodes.Nop) return i;
                return -1;
            }
        }

        internal static bool IsBlocked(StarData star, AstroData[] astros, int launcherId, VectorLF3 start,
            VectorLF3 direction, double length)
        {
            if (star?.planets == null || launcherId / 100 != star.id || !(length > 0)) return false;
            VectorLF3 segment = direction * length;
            double lengthSquared = segment.sqrMagnitude;
            for (int i = 0; i < star.planetCount; i++)
            {
                PlanetData planet = star.planets[i];
                if (planet == null) continue;
                int id = planet.astroId;
                if (id == launcherId || id / 100 != star.id || (uint)id >= (uint)astros.Length) continue;
                ref AstroData item = ref astros[id];
                if (!(item.uRadius > 1f)) continue;
                double radius = item.uRadius + 120d;
                VectorLF3 offset = item.uPos - start;
                double time = lengthSquared > 0 ? Math.Max(0d, Math.Min(1d, VectorLF3.Dot(offset, segment) / lengthSquared)) : 0d;
                if ((offset - segment * time).sqrMagnitude <= radius * radius) return true;
            }
            return false;
        }
    }
}
