using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Adapts relay targeting and landing branches without changing the factory hash save format.</summary>
    internal static class ScaledDarkFogPatches
    {
        private const float NativeRockRadius = 200f;
        private const float RelayHoverHeight = 70f;
        private const int NativeLandingScanLimit = 150;

        internal static int Install(Harmony harmony)
        {
            string[] relayMethods =
            {
                nameof(DFRelayComponent.SearchTargetPlaceProcess), nameof(DFRelayComponent.RelaySailLogic),
                nameof(DFRelayComponent.CarrierSailLogic), "CheckLandCondition", "EraseLandingObstacles"
            };
            HarmonyMethod relayHook = PatchHelpers.Hook(typeof(ScaledDarkFogPatches), nameof(AdaptRelayGeometry));
            HarmonyMethod bombHook = PatchHelpers.Hook(typeof(ScaledDarkFogPatches), nameof(AdaptBombGeometry));
            HarmonyMethod lancerHook = PatchHelpers.Hook(typeof(ScaledDarkFogPatches), nameof(AdaptLancerTarget));
            foreach (string name in relayMethods)
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(DFRelayComponent), name), transpiler: relayHook);
            foreach (Type tool in new[] { typeof(Bomb_EMCapsule), typeof(Bomb_Explosive), typeof(Bomb_Liquid) })
                harmony.Patch(PatchHelpers.DeclaredMethod(tool, nameof(Bomb_EMCapsule.TickSkillLogic)), transpiler: bombHook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(Bomb_EMCapsule), nameof(Bomb_EMCapsule.BombFactoryObjects)),
                transpiler: bombHook);
            foreach (string name in new[] { nameof(EnemyUnitComponent.ApproachToTargetPoint_SLancer),
                nameof(EnemyUnitComponent.Attack_SLancer), nameof(EnemyUnitComponent.RunBehavior_OrbitTarget_SLancer) })
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(EnemyUnitComponent), name), transpiler: lancerHook);
            return relayMethods.Length + 7 + ScaledLancerFacilityPatches.Install(harmony);
        }

        internal static float RelayHoverRadius(PlanetData planet) =>
            RockyRadius(planet) + RelayHoverHeight;

        internal static double CarrierDepartureRadius(PlanetData planet) =>
            RelayHoverRadius(planet) + RelayHoverHeight;

        internal static int LandingScanLimit(PlanetData planet) =>
            RockyRadius(planet) > NativeRockRadius ? int.MaxValue : NativeLandingScanLimit;

        internal static int NaturalSearchCellSpan(PlanetData planet) =>
            RockyRadius(planet) > NativeRockRadius ? 2 : 1;

        private static float RockyRadius(PlanetData planet) =>
            planet != null && planet.type != EPlanetType.Gas && planet.realRadius > 0
                ? planet.realRadius : NativeRockRadius;

        private static PlanetData TargetPlanet(GalaxyData galaxy, int astroId) =>
            galaxy?.stars != null && astroId > 0 ? galaxy.PlanetById(astroId) : null;

        private static float MarkerHoverRadius(DFRelayComponent relay) =>
            RelayHoverRadius(TargetPlanet(relay.hive?.galaxy, relay.dstMarkerAstroId));

        private static float TargetHoverRadius(DFRelayComponent relay) =>
            RelayHoverRadius(TargetPlanet(relay.hive?.galaxy, relay.targetAstroId));

        private static double TargetHoverRadiusDouble(DFRelayComponent relay) => TargetHoverRadius(relay);

        private static double TargetCarrierDepartureRadius(DFRelayComponent relay) =>
            CarrierDepartureRadius(TargetPlanet(relay.hive?.galaxy, relay.targetAstroId));

        private static int ExpandedLandingScanLimit(PlanetFactory factory) => LandingScanLimit(factory.planet);

        private static int SearchCellSpan(DFRelayComponent relay) =>
            NaturalSearchCellSpan(TargetPlanet(relay.hive?.galaxy, relay.searchAstroId));

        private static float BombSurfaceRadius(SkillSystem skills, int astroId) =>
            RockyRadius(TargetPlanet(skills.sector.galaxy, astroId));

        private static float BombRelayRadius(SkillSystem skills, int astroId) =>
            BombSurfaceRadius(skills, astroId) + RelayHoverHeight;

        private static float AssaultSurfaceRadius(ref EnemyUnitComponent unit, EnemyDFHiveSystem hive) =>
            RockyRadius(TargetPlanet(hive.galaxy, unit.assaults.targetAstroId)) + 0.5f;

        private static double AssaultSurfaceRadiusDouble(ref EnemyUnitComponent unit, EnemyDFHiveSystem hive) =>
            AssaultSurfaceRadius(ref unit, hive);

        private static double HatredSurfaceRadius(ref EnemyUnitComponent unit, EnemyDFHiveSystem hive) =>
            RockyRadius(TargetPlanet(hive.galaxy, unit.hatred.max.objectId)) + 0.5;

        private static IEnumerable<CodeInstruction> AdaptRelayGeometry(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            switch (__originalMethod.Name)
            {
                case nameof(DFRelayComponent.SearchTargetPlaceProcess):
                {
                    MethodInfo hash = typeof(SimpleHash).GetMethod(nameof(SimpleHash.GenerateHashMask));
                    Replace(code, i => code[i].opcode == OpCodes.Ldc_I4_1 && code[i + 1].Calls(hash),
                        OpCodes.Ldarg_0, nameof(SearchCellSpan), 1, __originalMethod);
                    Replace(code, i => PatchHelpers.IsFloat(code[i], 270f) && code[i + 1].opcode == OpCodes.Ldarg_0,
                        OpCodes.Ldarg_0, nameof(MarkerHoverRadius), 1, __originalMethod);
                    break;
                }
                case nameof(DFRelayComponent.RelaySailLogic):
                    Replace(code, i => PatchHelpers.IsFloat(code[i], 270f) && code[i + 1].opcode == OpCodes.Sub,
                        OpCodes.Ldarg_0, nameof(TargetHoverRadius), 1, __originalMethod);
                    break;
                case nameof(DFRelayComponent.CarrierSailLogic):
                    Replace(code, i => PatchHelpers.IsDouble(code[i], 270d) && code[i + 1].opcode == OpCodes.Sub,
                        OpCodes.Ldarg_0, nameof(TargetHoverRadiusDouble), 2, __originalMethod);
                    Replace(code, i => PatchHelpers.IsDouble(code[i], 340d) &&
                        (code[i + 1].opcode == OpCodes.Ble_Un || code[i + 1].opcode == OpCodes.Ble_Un_S),
                        OpCodes.Ldarg_0, nameof(TargetCarrierDepartureRadius), 1, __originalMethod);
                    break;
                case "CheckLandCondition":
                case "EraseLandingObstacles":
                    // For enlarged planets the legacy bucket table saturates position
                    // coordinates. The existing dense branches use exact distances,
                    // including the radial projection used when erasing obstacles.
                    Replace(code, i => i > 0 && code[i - 1].opcode == OpCodes.Add &&
                        PatchHelpers.IsInt(code[i], NativeLandingScanLimit) &&
                        (code[i + 1].opcode == OpCodes.Bgt || code[i + 1].opcode == OpCodes.Bgt_S),
                        OpCodes.Ldarg_1, nameof(ExpandedLandingScanLimit), 1, __originalMethod);
                    break;
                default:
                    throw new InvalidOperationException("Unexpected relay target " + __originalMethod.Name);
            }
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptBombGeometry(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo target = __originalMethod.DeclaringType.GetField(nameof(Bomb_EMCapsule.nearPlanetAstroId));
            var targetLoad = new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, target) };
            bool groundDamage = __originalMethod.Name == nameof(Bomb_EMCapsule.BombFactoryObjects);
            int relayReads = __originalMethod.DeclaringType == typeof(Bomb_Explosive) ? 2 : 1;
            Replace(code, i => PatchHelpers.IsFloat(code[i], 270f), OpCodes.Ldarg_1,
                nameof(BombRelayRadius), relayReads, __originalMethod, targetLoad);
            if (groundDamage)
                Replace(code, i => PatchHelpers.IsFloat(code[i], NativeRockRadius), OpCodes.Ldarg_1,
                    nameof(BombSurfaceRadius), 1, __originalMethod, targetLoad);
            return code;
        }

        private static IEnumerable<CodeInstruction> AdaptLancerTarget(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            bool approach = __originalMethod.Name == nameof(EnemyUnitComponent.ApproachToTargetPoint_SLancer);
            string replacement = approach ? nameof(AssaultSurfaceRadius) :
                __originalMethod.Name == nameof(EnemyUnitComponent.Attack_SLancer) ? nameof(HatredSurfaceRadius) :
                nameof(AssaultSurfaceRadiusDouble);
            Replace(code, i => approach ? PatchHelpers.IsFloat(code[i], 200.5f) :
                PatchHelpers.IsDouble(code[i], 200.5), OpCodes.Ldarg_0,
                replacement, 1, __originalMethod, new CodeInstruction(OpCodes.Ldarg_2));
            return code;
        }

        private static void Replace(List<CodeInstruction> code, Func<int, bool> match, OpCode argument,
            string replacement, int expected, MethodBase nativeMethod, params CodeInstruction[] additionalArguments)
        {
            MethodInfo helper = PatchHelpers.DeclaredMethod(typeof(ScaledDarkFogPatches), replacement);
            int changed = 0;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (!match(i)) continue;
                code[i].opcode = argument;
                code[i].operand = null;
                foreach (CodeInstruction input in additionalArguments)
                    code.Insert(++i, new CodeInstruction(input.opcode, input.operand));
                code.Insert(++i, new CodeInstruction(OpCodes.Call, helper));
                changed++;
            }
            if (changed != expected)
                throw new InvalidOperationException(nativeMethod.DeclaringType.Name + "." + nativeMethod.Name +
                    " expected " + expected + " native anchors for " + replacement + ", found " + changed + ".");
        }
    }
}
