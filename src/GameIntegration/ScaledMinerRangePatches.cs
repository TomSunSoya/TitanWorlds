using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledMinerRangePatches
    {
        private const float NativeRockRadius = 200f;
        private const int LargeMinerParameterOffset = 2048;

        internal static int Install(Harmony harmony)
        {
            var type = typeof(ScaledMinerRangePatches);
            PatchHelpers.Transpiler(harmony, typeof(BuildTool_Click), nameof(BuildTool_Click.CheckBuildConditions),
                type, nameof(AdaptClick));
            PatchHelpers.Transpiler(harmony, typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CheckBuildConditions),
                type, nameof(AdaptBlueprint));
            PatchHelpers.Transpiler(harmony, typeof(PlayerControlGizmo), nameof(PlayerControlGizmo.OnOutlineDraw),
                type, nameof(AdaptOutline));
            PatchHelpers.Transpiler(harmony, typeof(PlanetFactory), nameof(PlanetFactory.CreateEntityLogicComponents),
                type, nameof(AdaptCompletion));
            return 4;
        }

        private static float NonstandardRockRadius(PlanetFactory factory)
        {
            PlanetData planet = factory?.planet;
            if (planet == null || planet.type == EPlanetType.Gas) return 0f;
            float radius = planet.realRadius;
            return radius > 0f && radius != NativeRockRadius ? radius : 0f;
        }

        private static Vector3 CollectionCenter(Pose pose, bool large) =>
            pose.position + pose.forward * (large ? -10f : -1.2f);

        private static Vector3 ProjectedDelta(Vector3 vein, Pose pose, float radius, bool large)
        {
            pose.position = pose.position.normalized * radius;
            return vein.normalized * radius - CollectionCenter(pose, large);
        }

        internal static bool FitsProjectedVein(Vector3 vein, Pose pose, float radius, bool large)
        {
            Vector3 delta = ProjectedDelta(vein, pose, radius, large);
            if (large)
                return delta.sqrMagnitude <= 100f && Mathf.Abs(Vector3.Dot(delta, -pose.forward)) <= 7.75f &&
                    Mathf.Abs(Vector3.Dot(delta, pose.right)) <= 6.25f;

            Vector3 up = pose.up;
            float rise = Vector3.Dot(up, delta);
            delta -= up * rise;
            return delta.sqrMagnitude <= 60.0625f && Vector3.Dot(delta.normalized, -pose.forward) >= 0.73f &&
                Mathf.Abs(rise) <= 2f;
        }

        private static bool PlacementRange(Vector3 vein, Pose pose, PrefabDesc desc, PlanetFactory factory)
        {
            float radius = NonstandardRockRadius(factory);
            return radius > 0f && desc.veinMiner
                ? FitsProjectedVein(vein, pose, radius, desc.isVeinCollector)
                : MinerComponent.IsTargetVeinInRange(vein, pose, desc);
        }

        private static bool OutlineRange(Vector3 veinPosition, Pose pose, PrefabDesc desc, PlanetFactory factory,
            ref VeinData vein)
        {
            float radius = NonstandardRockRadius(factory);
            return radius > 0f && desc.veinMiner
                ? vein.type != EVeinType.Oil && FitsProjectedVein(veinPosition, pose, radius, desc.isVeinCollector)
                : MinerComponent.IsTargetVeinInRange(veinPosition, pose, desc);
        }

        private static Vector3 BlueprintDelta(Vector3 vein, Vector3 nativeCenter, Pose pose, PlanetFactory factory,
            bool large)
        {
            float radius = NonstandardRockRadius(factory);
            return radius > 0f ? ProjectedDelta(vein, pose, radius, large) : vein - nativeCenter;
        }

        private static int QueryCandidateVeins(NearColliderLogic colliders, Vector3 nativeCenter, float searchRadius,
            ref int[] ids, Pose pose, BuildPreview preview, PlanetFactory factory)
        {
            if (NonstandardRockRadius(factory) == 0f)
                return colliders.GetVeinsInAreaNonAlloc(nativeCenter, searchRadius, ref ids);

            // Both placement tools use the actual building pose for the native
            // collider search. Its physical depth and the oil snap remain native.
            NearColliderLogic owner = factory.planet.physics?.nearColliderLogic;
            if (owner == null) return 0;
            int count = owner.GetVeinsInAreaNonAlloc(CollectionCenter(pose, preview.desc.isVeinCollector),
                searchRadius, ref ids);
            if (preview.filterId == 0) return count;

            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                int id = ids[i];
                if (IsLiveSolidVein(factory.veinPool, factory.veinCursor, id, preview.filterId)) ids[kept++] = id;
            }
            return kept;
        }

        private static bool IsLiveSolidVein(VeinData[] pool, int cursor, int id, int filterId) =>
            id > 0 && id < cursor && id < pool.Length && pool[id].id == id && pool[id].type != EVeinType.Oil &&
                (filterId == 0 || pool[id].productId == filterId);

        internal static bool ValidatePendingBinding(PlanetFactory factory, ref PrebuildData pending, PrefabDesc desc,
            ref int veinCount)
        {
            float radius = NonstandardRockRadius(factory);
            if (radius == 0f || !desc.veinMiner) return false;

            int start = desc.isVeinCollector ? LargeMinerParameterOffset : 0;
            int end = Math.Min(pending.paramCount, pending.parameters?.Length ?? 0);
            if (end <= start)
            {
                veinCount = 0;
                return true;
            }

            var pose = new Pose(pending.pos, pending.rot);
            int write = start;
            for (int index = start; index < end; index++)
            {
                int id = pending.parameters[index];
                if (IsLiveSolidVein(factory.veinPool, factory.veinCursor, id, pending.filterId) &&
                    FitsProjectedVein(factory.veinPool[id].pos, pose, radius, desc.isVeinCollector))
                    pending.parameters[write++] = id;
            }
            Array.Clear(pending.parameters, write, end - write);
            pending.paramCount = write;
            veinCount = write - start;
            return true;
        }

        private static IEnumerable<CodeInstruction> AdaptClick(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            BindQueries(code, __originalMethod, 15, 10);
            BindRangeCalls(code, __originalMethod, 2, nameof(PlacementRange), ToolFactory());
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptBlueprint(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            BindQueries(code, __originalMethod, 20, 15);
            MethodInfo subtract = PatchHelpers.DeclaredMethod(typeof(Vector3), "op_Subtraction", typeof(Vector3), typeof(Vector3));
            FieldInfo veinPosition = PatchHelpers.DeclaredField(typeof(VeinData), nameof(VeinData.pos));
            foreach (int center in new[] { 34, 44 })
            {
                int slot = FindUnique(code, __originalMethod, "blueprint mineral displacement", i =>
                    i >= 2 && code[i].Calls(subtract) && PatchHelpers.LoadsLocal(code[i - 1], center) &&
                    code[i - 2].LoadsField(veinPosition));
                var factory = ToolFactory();
                ReplaceCall(code, slot, nameof(BlueprintDelta), LoadLocal(20), factory[0], factory[1],
                    new CodeInstruction(center == 34 ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
            }
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptOutline(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            ExpectLocal(__originalMethod, 6, typeof(PlanetFactory));
            ExpectLocal(__originalMethod, 35, typeof(VeinData).MakeByRefType());
            BindRangeCalls(code, __originalMethod, 1, nameof(OutlineRange), new[] { LoadLocal(6), LoadLocal(35) });
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptCompletion(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo filter = PatchHelpers.DeclaredField(typeof(PrebuildData), nameof(PrebuildData.filterId));
            ExpectLocal(__originalMethod, 67, typeof(PrebuildData).MakeByRefType());
            ExpectLocal(__originalMethod, 72, typeof(int));
            FindUnique(code, __originalMethod, "prebuild mineral filter", i =>
                i > 0 && i + 1 < code.Count && PatchHelpers.LoadsLocal(code[i - 1], 67) && code[i].LoadsField(filter) &&
                PatchHelpers.StoresLocal(code[i + 1], 68));
            int guard = FindUnique(code, __originalMethod, "prebuild mineral-loop guard", i =>
                i + 4 < code.Count && PatchHelpers.LoadsLocal(code[i], 68) && PatchHelpers.IsBranch(code[i + 1], false) &&
                PatchHelpers.LoadsLocal(code[i + 2], 73) && PatchHelpers.LoadsLocal(code[i + 3], 72) &&
                code[i + 4].opcode == OpCodes.Add);

            // For nonstandard rocks, filter the saved parameter IDs once before
            // the native binding copy, even when filterId is zero. The native
            // loop and the oil extractor still run for other placements.
            CodeInstruction loadFilter = Copy(code[guard]);
            object skipVanillaFilter = code[guard + 1].operand;
            code[guard].opcode = OpCodes.Ldarg_0;
            code[guard].operand = null;
            code.InsertRange(guard + 1, new[]
            {
                LoadLocal(67), new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Ldloca_S, (byte)72),
                Call(nameof(ValidatePendingBinding)), new CodeInstruction(OpCodes.Brtrue, skipVanillaFilter), loadFilter
            });
            return code;
        }

        private static void BindQueries(List<CodeInstruction> code, MethodBase original, int pose, int preview)
        {
            ExpectLocal(original, pose, typeof(Pose));
            ExpectLocal(original, preview, typeof(BuildPreview));
            MethodInfo near = PatchHelpers.DeclaredMethod(typeof(NearColliderLogic), nameof(NearColliderLogic.GetVeinsInAreaNonAlloc),
                typeof(Vector3), typeof(float), typeof(int[]).MakeByRefType());
            FieldInfo scratch = PatchHelpers.DeclaredField(typeof(BuildTool), "_tmp_ids");
            foreach (float reach in new[] { 18f, 12f })
            {
                int site = FindUnique(code, original, "native mineral candidate query", i => i >= 2 && code[i].Calls(near) &&
                    PatchHelpers.IsFloat(code[i - 2], reach) && code[i - 1].opcode == OpCodes.Ldsflda &&
                    Equals(code[i - 1].operand, scratch));
                var factory = ToolFactory();
                ReplaceCall(code, site, nameof(QueryCandidateVeins), LoadLocal(pose), LoadLocal(preview), factory[0], factory[1]);
            }
        }

        private static void BindRangeCalls(List<CodeInstruction> code, MethodBase original, int expected, string helper,
            CodeInstruction[] owner)
        {
            MethodInfo stock = PatchHelpers.DeclaredMethod(typeof(MinerComponent), nameof(MinerComponent.IsTargetVeinInRange),
                typeof(Vector3), typeof(Pose), typeof(PrefabDesc));
            int matched = 0;
            for (int i = code.Count - 1; i >= 0; i--)
            {
                if (!code[i].Calls(stock)) continue;
                ReplaceCall(code, i, helper, owner);
                matched++;
            }
            if (matched != expected) throw new InvalidOperationException(original + " unexpected native mineral range call count " + matched);
        }

        private static void ExpectLocal(MethodBase original, int local, Type type)
        {
            var locals = original.GetMethodBody().LocalVariables;
            if (local >= locals.Count || locals[local].LocalType != type)
                throw new InvalidOperationException(original + " unexpected mining local " + local);
        }

        private static int FindUnique(List<CodeInstruction> code, MethodBase original, string site, Func<int, bool> match)
        {
            int index = -1;
            for (int i = 0; i < code.Count; i++)
            {
                if (!match(i)) continue;
                if (index >= 0) throw new InvalidOperationException(original + " duplicate " + site);
                index = i;
            }
            return index >= 0 ? index : throw new InvalidOperationException(original + " missing " + site);
        }

        private static CodeInstruction[] ToolFactory() => new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(BuildTool), nameof(BuildTool.factory)))
        };

        private static CodeInstruction LoadLocal(int slot) => new CodeInstruction(OpCodes.Ldloc_S, (byte)slot);
        private static CodeInstruction Copy(CodeInstruction instruction) => new CodeInstruction(instruction.opcode, instruction.operand);
        private static CodeInstruction Call(string method) => new CodeInstruction(OpCodes.Call,
            PatchHelpers.DeclaredMethod(typeof(ScaledMinerRangePatches), method));

        private static void ReplaceCall(List<CodeInstruction> code, int index, string helper, params CodeInstruction[] arguments)
        {
            // Preserve Harmony labels on the first replacement instruction.
            code[index].opcode = arguments[0].opcode;
            code[index].operand = arguments[0].operand;
            for (int i = 1; i < arguments.Length; i++) code.Insert(index + i, Copy(arguments[i]));
            code.Insert(index + arguments.Length, Call(helper));
        }
    }
}
