using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class SurfaceContactPatches
    {
        private const double NativeRockRadius = 200;

        internal static int Install(Harmony harmony)
        {
            Patch(typeof(TrashSystem), nameof(TrashSystem.Gravity), nameof(AdaptFlight),
                typeof(TrashData).MakeByRefType(), typeof(AstroData[]), typeof(double), typeof(int), typeof(double),
                typeof(int), typeof(PlanetRawData));
            Patch(typeof(TrashSystem), nameof(TrashSystem.AddTrashOnPlanet), nameof(AdaptTrashSpawn),
                typeof(int), typeof(int), typeof(int), typeof(int), typeof(PlanetData));
            Patch(typeof(TrashSystem), nameof(TrashSystem.AddTrashFromGroundEnemy), nameof(AdaptTrashSpawn),
                typeof(int), typeof(int), typeof(int), typeof(int), typeof(PlanetFactory));
            Patch(typeof(TrashSystem), nameof(TrashSystem.AddTrash), nameof(AdaptTrashSpawn),
                typeof(int), typeof(int), typeof(int), typeof(int), typeof(int));
            Patch(typeof(PlayerAction_Combat), "CalculateBombCurvePoints", nameof(AdaptFlight),
                typeof(VectorLF3).MakeByRefType(), typeof(VectorLF3).MakeByRefType(), typeof(long));
            foreach (Type bomb in new[] { typeof(Bomb_Explosive), typeof(Bomb_EMCapsule), typeof(Bomb_Liquid) })
                Patch(bomb, nameof(Bomb_Explosive.TickSkillLogic), nameof(AdaptFlight), typeof(SkillSystem), typeof(long));
            Patch(typeof(Bomb_Explosive), nameof(Bomb_Explosive.BombFactoryObjects), nameof(AdaptGroundImpact),
                typeof(SkillSystem), typeof(float), typeof(SkillTarget).MakeByRefType(), typeof(Vector3).MakeByRefType());
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(Bomb_EMCapsule), nameof(Bomb_EMCapsule.BombFactoryObjects),
                typeof(SkillSystem), typeof(float), typeof(Vector3).MakeByRefType()),
                prefix: PatchHelpers.Hook(typeof(SurfaceContactPatches), nameof(GuardCapsuleFactory)));
            TitanWorldsPlugin.SafeLogInfo("TW_SURFACE_CONTACT_PATCHES trashSpawn=3 trashFlight=1 bombFlight=3 preview=1 explosiveImpact=1 capsuleFactoryGuard=1");
            return 10;

            void Patch(Type type, string name, string transform, params Type[] args) =>
                harmony.Patch(PatchHelpers.DeclaredMethod(type, name, args),
                    transpiler: PatchHelpers.Hook(typeof(SurfaceContactPatches), transform));
        }

        internal static double SurfaceThreshold(double nativeThreshold, double radius, PlanetData planet) =>
            IsRocky(planet) && radius > 0 && !double.IsInfinity(radius)
                ? radius + (nativeThreshold - NativeRockRadius) : nativeThreshold;

        internal static bool AllowsTerrainContact(double shell, PlanetData planet) =>
            planet == null ? shell <= 600 : IsRocky(planet);

        internal static double DropFloor(double nativeFloor, PlanetData planet) =>
            IsRocky(planet) && planet.realRadius > 30f && planet.realRadius < NativeRockRadius
                ? SurfaceThreshold(nativeFloor, planet.realRadius, planet) : nativeFloor;

        private static bool IsRocky(PlanetData planet) => planet != null && planet.type != EPlanetType.Gas;

        internal static float BombAltitude(float nativeRadius, SkillSystem skills, int astroId)
        {
            PlanetData planet = Planet(skills?.sector?.galaxy, astroId);
            return (float)SurfaceThreshold(nativeRadius, planet?.realRadius ?? NativeRockRadius, planet);
        }

        private static PlanetData Planet(GalaxyData galaxy, int astroId) =>
            galaxy?.stars != null && astroId > 0 ? galaxy.PlanetById(astroId) : null;

        internal static bool HasRockyFactory(SkillSystem skills, int astroId)
        {
            PlanetFactory[] factories = skills?.astroFactories;
            if (factories == null || (uint)astroId >= factories.Length) return false;
            PlanetData planet = factories[astroId]?.planet;
            return IsRocky(planet) && planet.id == astroId;
        }

        private static bool GuardCapsuleFactory(ref Bomb_EMCapsule __instance, SkillSystem skillSystem) =>
            HasRockyFactory(skillSystem, __instance.nearPlanetAstroId);

        private static IEnumerable<CodeInstruction> AdaptTrashSpawn(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo magnitude = PatchHelpers.DeclaredGetter(typeof(VectorLF3), nameof(VectorLF3.magnitude));
            int floor = Find(code, __originalMethod, "drop projection guard", 1, 1, i =>
                code[i - 1].Calls(magnitude) && PatchHelpers.IsDouble(code[i], 170) &&
                IsBranch(code[i + 1], OpCodes.Bge_Un, OpCodes.Bge_Un_S));
            CodeInstruction[] planetLoad;
            switch (__originalMethod.Name)
            {
                case nameof(TrashSystem.AddTrashOnPlanet):
                    planetLoad = new[] { new CodeInstruction(OpCodes.Ldarg_S, (byte)5) };
                    break;
                case nameof(TrashSystem.AddTrashFromGroundEnemy):
                    planetLoad = new[] { new CodeInstruction(OpCodes.Ldarg_S, (byte)5),
                        new CodeInstruction(OpCodes.Callvirt, PatchHelpers.DeclaredGetter(typeof(PlanetFactory), nameof(PlanetFactory.planet))) };
                    break;
                default:
                    CheckLocal(__originalMethod, 1, typeof(PlanetData));
                    planetLoad = new[] { new CodeInstruction(OpCodes.Ldloc_1) };
                    break;
            }
            AppendCall(code, floor, nameof(DropFloor), planetLoad);
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptFlight(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            Type type = __originalMethod.DeclaringType;
            bool drops = type == typeof(TrashSystem);
            bool preview = type == typeof(PlayerAction_Combat);
            bool explosive = type == typeof(Bomb_Explosive);
            int astro = drops ? 6 : preview ? 17 : explosive ? 109 : 94;
            int radius = astro + 1;
            int distance = astro + (preview ? 6 : 3);
            CheckLocal(__originalMethod, astro, typeof(int));
            CheckLocal(__originalMethod, radius, typeof(double));
            CheckLocal(__originalMethod, distance, typeof(double));
            if (preview) CheckLocal(__originalMethod, 19, typeof(PlanetData));
            else if (!drops) CheckLocal(__originalMethod, 3, typeof(GalaxyData));

            CodeInstruction[] PlanetLoad() => preview ? new[] { Local(19) } :
                drops ? new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld,
                        PatchHelpers.DeclaredField(typeof(TrashSystem), "galaxy")), Local(astro), Call(nameof(Planet)) }
                    : new[] { new CodeInstruction(OpCodes.Ldloc_3), Local(astro), Call(nameof(Planet)) };

            int near = Find(code, __originalMethod, "near-planet distance", 1, 4, i =>
                PatchHelpers.LoadsLocal(code[i - 1], distance) && PatchHelpers.IsDouble(code[i], 800) &&
                IsBranch(code[i + 1], OpCodes.Bge_Un, OpCodes.Bge_Un_S) &&
                PatchHelpers.IsDouble(code[i + 2], 10) && PatchHelpers.IsDouble(code[i + 3], 800) &&
                PatchHelpers.LoadsLocal(code[i + 4], distance));
            int terrain = Find(code, __originalMethod, "terrain sampling distance", 1, 1, i =>
                PatchHelpers.LoadsLocal(code[i - 1], distance) && PatchHelpers.IsDouble(code[i], 210) &&
                IsBranch(code[i + 1], OpCodes.Bge_Un, OpCodes.Bge_Un_S));
            if (!preview)
            {
                int contact = Find(code, __originalMethod, "solid surface outcome", 1, 1, i =>
                    PatchHelpers.LoadsLocal(code[i - 1]) && PatchHelpers.IsDouble(code[i], 600) &&
                    (drops ? IsBranch(code[i + 1], OpCodes.Ble_Un, OpCodes.Ble_Un_S) :
                        IsBranch(code[i + 1], OpCodes.Bgt_Un, OpCodes.Bgt_Un_S)));
                var loads = new List<CodeInstruction>(PlanetLoad()) { Call(nameof(AllowsTerrainContact)) };
                ReplaceLiteral(code, contact, loads);
                code[contact + loads.Count].opcode = drops ? OpCodes.Brtrue : OpCodes.Brfalse;
            }
            if (drops)
            {
                if (!IsBranch(code[terrain - 2], OpCodes.Bne_Un, OpCodes.Bne_Un_S))
                    throw new InvalidOperationException("TrashSystem.Gravity is missing the local planet terrain check.");
                code[terrain - 2].opcode = OpCodes.Bne_Un;
                code[terrain + 1].opcode = OpCodes.Bge_Un;
                code.InsertRange(terrain + 2, new[] { new CodeInstruction(OpCodes.Ldarg_S, (byte)7),
                    new CodeInstruction(OpCodes.Brfalse, code[terrain + 1].operand) });
            }
            AppendCall(code, terrain, nameof(SurfaceThreshold), WithRadius());
            AppendCall(code, near + 3, nameof(SurfaceThreshold), WithRadius());
            AppendCall(code, near, nameof(SurfaceThreshold), WithRadius());

            if (!drops && !preview) AdaptBombGroundBand(code, __originalMethod);
            return code;

            CodeInstruction[] WithRadius()
            {
                var operands = new List<CodeInstruction> { Local(radius) };
                operands.AddRange(PlanetLoad());
                return operands.ToArray();
            }
        }

        private static IEnumerable<CodeInstruction> AdaptGroundImpact(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            AdaptBombGroundBand(code, __originalMethod);
            int vegetation = Find(code, __originalMethod, "vegetation blast height", 1, 4, i =>
                code[i - 1].opcode == OpCodes.Ldarg_2 && PatchHelpers.IsFloat(code[i], 225f) &&
                IsBranch(code[i + 1], OpCodes.Bge_Un, OpCodes.Bge_Un_S) &&
                code[i + 4].opcode == OpCodes.Ldelema && Equals(code[i + 4].operand, typeof(VegeData)));
            AppendCall(code, vegetation, nameof(BombAltitude), BombTargetLoad(__originalMethod));
            return code;
        }

        private static void AdaptBombGroundBand(List<CodeInstruction> code, MethodBase method)
        {
            FieldInfo blast = PatchHelpers.DeclaredField(method.DeclaringType, nameof(Bomb_Explosive.blastRadius1));
            int lower = Find(code, method, "ground direct-hit or impact band", 0, 7, i =>
                PatchHelpers.IsFloat(code[i], 200) && code[i + 1].opcode == OpCodes.Ldarg_0 &&
                code[i + 2].LoadsField(blast) && code[i + 3].opcode == OpCodes.Sub &&
                IsBranch(code[i + 4], OpCodes.Ble_Un, OpCodes.Ble_Un_S) &&
                PatchHelpers.IsFloat(code[i + 6], 250) && IsBranch(code[i + 7], OpCodes.Bge_Un, OpCodes.Bge_Un_S));
            var guard = new List<CodeInstruction>(BombTargetLoad(method)) { Call(nameof(HasRockyFactory)),
                new CodeInstruction(OpCodes.Brfalse, code[lower + 7].operand) };
            code.InsertRange(lower + 8, guard);
            AppendCall(code, lower + 6, nameof(BombAltitude), BombTargetLoad(method));
            AppendCall(code, lower, nameof(BombAltitude), BombTargetLoad(method));
        }

        private static CodeInstruction[] BombTargetLoad(MethodBase method) => new[] {
            new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(method.DeclaringType, nameof(Bomb_Explosive.nearPlanetAstroId)))
        };

        private static bool IsBranch(CodeInstruction instruction, OpCode full, OpCode shortForm) =>
            instruction.opcode == full || instruction.opcode == shortForm;

        private static CodeInstruction Local(int slot) => new CodeInstruction(OpCodes.Ldloc_S, (byte)slot);

        private static CodeInstruction Call(string name) => new CodeInstruction(OpCodes.Call,
            PatchHelpers.DeclaredMethod(typeof(SurfaceContactPatches), name));

        private static void AppendCall(List<CodeInstruction> code, int literal, string helper, CodeInstruction[] loads)
        {
            code.InsertRange(literal + 1, loads);
            code.Insert(literal + 1 + loads.Length, Call(helper));
        }

        private static void ReplaceLiteral(List<CodeInstruction> code, int literal, IList<CodeInstruction> loads)
        {
            code[literal].opcode = loads[0].opcode;
            code[literal].operand = loads[0].operand;
            for (int i = 1; i < loads.Count; i++) code.Insert(literal + i, loads[i]);
        }

        private static void CheckLocal(MethodBase method, int index, Type expected)
        {
            IList<LocalVariableInfo> locals = method.GetMethodBody().LocalVariables;
            if (index >= locals.Count || locals[index].LocalType != expected)
                throw new InvalidOperationException(method.DeclaringType.Name + "." + method.Name +
                    " has an unexpected local " + index + ".");
        }

        private static int Find(List<CodeInstruction> code, MethodBase method, string site,
            int before, int after, Func<int, bool> match)
        {
            int found = -1;
            for (int i = before; i < code.Count - after; i++)
            {
                if (!match(i)) continue;
                if (found >= 0) throw new InvalidOperationException(method.DeclaringType.Name + "." + method.Name +
                    " has more than one native " + site + " anchor.");
                found = i;
            }
            if (found < 0) throw new InvalidOperationException(method.DeclaringType.Name + "." + method.Name +
                " is missing the native " + site + " anchor.");
            return found;
        }
    }
}
