using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Keep unsupported moving-host operations out of the native simulation.</summary>
    internal static class MasterMechanics
    {
        private static readonly MethodInfo RouteBan = AccessTools.DeclaredMethod(typeof(GalacticTransport),
            nameof(GalacticTransport.IsAstro2AstroBanExist), new[] { typeof(int), typeof(int), typeof(int) });

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(MasterMechanics);
            PatchHelpers.Prefix(harmony, typeof(UIGame), nameof(UIGame.OpenDysonEditor), patch, nameof(AllowDysonEditor));
            PatchHelpers.Prefix(harmony, typeof(BuildTool_Click), nameof(BuildTool_Click.CreatePrebuilds), patch, nameof(AllowClickBuild));
            PatchHelpers.Prefix(harmony, typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CreatePrebuilds), patch, nameof(AllowBlueprintBuild));
            PatchHelpers.Prefix(harmony, typeof(PlanetFactory), "CheckDysonSphereConditionAfterConstruction", patch, nameof(AllowFactoryDyson));
            PatchHelpers.Prefix(harmony, typeof(PlayerMove_Sail), nameof(PlayerMove_Sail.ThrowSolarSailLogic_Sandbox), patch, nameof(AllowSailThrow));

            var station = typeof(StationComponent);
            harmony.Patch(PatchHelpers.DeclaredMethod(station, nameof(StationComponent.RematchRemotePairs)),
                transpiler: PatchHelpers.Hook(patch, nameof(FilterRemotePairs)));
            PatchHelpers.Prefix(harmony, station, "DispatchSupplyShip", patch, nameof(AllowRemoteDispatch));
            PatchHelpers.Prefix(harmony, station, "DispatchDemandShip", patch, nameof(AllowRemoteDispatch));
            PatchHelpers.Postfix(harmony, typeof(UIStationWindow), "_OnOpen", patch, nameof(ExplainStationRestriction));
            return 9;
        }

        private static bool AllowDysonEditor(UIGame __instance)
        {
            // The native editor synthesizes star zero's sphere if no sphere exists.
            if (!MasterGalaxyAdapter.TryGetMemberCount(__instance.gameData?.galaxy, out _)) return true;
            PatchHelpers.ShowGameTip(
                "The Dyson editor is unavailable in experimental moving-star galaxies.",
                "实验移动恒星星系暂不可用戴森球编辑器。");
            return false;
        }

        private static bool AllowClickBuild(BuildTool_Click __instance)
        {
            if (!MasterGalaxyAdapter.IsMovingHost(__instance.planet?.star)) return true;
            foreach (BuildPreview preview in __instance.buildPreviews)
                if (PatchHelpers.RequiresDysonFacility(preview)) return ExplainDysonBuildRestriction();
            return true;
        }

        private static bool AllowBlueprintBuild(BuildTool_BlueprintPaste __instance)
        {
            if (!MasterGalaxyAdapter.IsMovingHost(__instance.planet?.star)) return true;
            for (int i = 0; i < __instance.bpCursor; i++)
                if (PatchHelpers.RequiresDysonFacility(__instance.bpPool[i])) return ExplainDysonBuildRestriction();
            return true;
        }

        private static bool ExplainDysonBuildRestriction()
        {
            PatchHelpers.ShowGameTip(
                "Dyson launchers and ray receivers are unavailable on planets orbiting moving stars.",
                "移动恒星所属行星暂不能建造电磁轨道弹射器、垂直发射井或射线接收站。");
            return false;
        }

        private static bool AllowFactoryDyson(PlanetFactory __instance) =>
            !MasterGalaxyAdapter.IsMovingHost(__instance.planet?.star);

        private static bool AllowSailThrow(PlayerMove_Sail __instance)
        {
            if (!MasterGalaxyAdapter.IsMovingHost(GameMain.localStar)) return true;
            if (PatchHelpers.IsSandboxSailThrow(__instance))
                PatchHelpers.ShowGameTip("Solar sails cannot be launched at a moving star.", "暂不能向移动恒星发射太阳帆。");
            return false;
        }

        private static IEnumerable<CodeInstruction> FilterRemotePairs(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo filter = PatchHelpers.DeclaredMethod(typeof(MasterMechanics), nameof(RouteBlocked));
            int matches = 0;
            foreach (CodeInstruction instruction in code)
            {
                if (!instruction.Calls(RouteBan)) continue;
                instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                instruction.operand = filter;
                matches++;
            }
            // Supply and demand branches each check the same endpoints at both
            // planet and star level, before adding to either station's pairs.
            if (matches != 4)
                throw new InvalidOperationException("The remote dispatch guard expected four native route-ban checks, found " + matches + ".");
            return code;
        }

        private static bool RouteBlocked(GalacticTransport transport, int fromAstroId, int toAstroId, int itemId) =>
            InvolvesMovingHost(transport.gameData?.galaxy, fromAstroId, toAstroId) ||
            transport.IsAstro2AstroBanExist(fromAstroId, toAstroId, itemId);

        private static bool AllowRemoteDispatch(StationComponent __instance, StationComponent other, ref bool __result)
        {
            if (other == null || !InvolvesMovingHost(GameMain.galaxy, __instance.planetId, other.planetId)) return true;
            __result = false;
            return false;
        }

        private static bool InvolvesMovingHost(GalaxyData galaxy, int fromAstroId, int toAstroId)
        {
            return MasterGalaxyAdapter.TryGetMemberCount(galaxy, out int members) &&
                MasterRuntimePolicy.HasMovingEndpoint(members, fromAstroId, toAstroId);
        }

        private static void ExplainStationRestriction()
        {
            if (MasterGalaxyAdapter.IsMovingHost(GameMain.localPlanet?.star))
                PatchHelpers.ShowGameTip(
                    "Logistics vessels do not dispatch to or from moving stars. Local drones remain available.",
                    "物流运输船暂不往返移动恒星。星球内物流无人机仍可工作。");
        }
    }
}
