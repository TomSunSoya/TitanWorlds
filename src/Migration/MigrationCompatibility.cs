using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.Migration
{
    // Read-only observer with its own owner. The splice format is intentionally
    // narrower than normal load support. No cross-build inference for a writer.
    internal static class MigrationCompatibility
    {
        internal const string Baseline29659 = "d86023399afab8a02ce05f5f9c25ffb430c7a782e4979c6a5bbb773de4f33f00";
        internal static MethodInfo ScanMethod => PatchHelpers.DeclaredMethod(typeof(GalaxyData),
            nameof(GalaxyData.ImportRuntimeData), new[] { typeof(BinaryReader) });
        internal static MethodInfo SaveMethod => PatchHelpers.DeclaredMethod(typeof(GameSave),
            nameof(GameSave.SaveCurrentGame), typeof(string));
        internal static MethodInfo AutoMethod => PatchHelpers.DeclaredMethod(typeof(GameSave),
            nameof(GameSave.AutoSave), Type.EmptyTypes);

        internal static IEnumerable<MethodInfo> Methods()
        {
            yield return PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.LoadCurrentGame), new[] { typeof(string) });
            yield return SaveMethod;
            yield return AutoMethod;
            yield return PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.SaveAsLastExit), Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameData), nameof(GameData.Import), new[] { typeof(BinaryReader) });
            yield return PatchHelpers.DeclaredMethod(typeof(GameData), nameof(GameData.NewGame), typeof(GameDesc));
            yield return PatchHelpers.DeclaredMethod(typeof(GalaxyData), nameof(GalaxyData.SetVegetationCollectionActive), Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameMain), "Start", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameMain), "OnDestroy", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameData), nameof(GameData.Destroy), Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(Player), nameof(Player.Create), typeof(GameData), typeof(int));
            yield return PatchHelpers.DeclaredGetter(typeof(Player), nameof(Player.effect));
            yield return PatchHelpers.DeclaredMethod(typeof(Player), nameof(Player.Free), Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(PlayerEffect), "Start", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(PlayerEffect), "OnDestroy", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(VFSailEffect), "Update", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(VFWarpEffect), "Update", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameMain), nameof(GameMain.Begin), Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameLoader), "FixedUpdate", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameLoader), "LoadFailed", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(GameLoader), "LoadFailedMBCallback", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(UIRoot), "OnGameLoadFailed", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(VFPreload), nameof(VFPreload.Restart), Type.EmptyTypes);
            var restart = PatchHelpers.DeclaredMethod(typeof(VFPreload), "RestartThread", Type.EmptyTypes);
            yield return restart;
            var state = restart.GetCustomAttribute<System.Runtime.CompilerServices.IteratorStateMachineAttribute>();
            if (state == null) throw new InvalidDataException("Missing menu preload state machine.");
            yield return PatchHelpers.DeclaredMethod(state.StateMachineType, "MoveNext", Type.EmptyTypes);
            yield return PatchHelpers.DeclaredMethod(typeof(DSPGame), nameof(DSPGame.StartGame), typeof(string));
            yield return ScanMethod;
            yield return PatchHelpers.DeclaredMethod(typeof(GalaxyData), nameof(GalaxyData.ExportRuntimeData));
            yield return PatchHelpers.DeclaredMethod(typeof(PlanetData), nameof(PlanetData.ImportScannedData));
            yield return PatchHelpers.DeclaredMethod(typeof(PlanetData), nameof(PlanetData.ExportScannedData));
            yield return PatchHelpers.DeclaredMethod(typeof(PlanetData), nameof(PlanetData.RegenerateRawDataImmediately));
            foreach (var generator in UpgradeScanPatches.Methods()) yield return generator;
            yield return PatchHelpers.DeclaredMethod(typeof(PlanetData), nameof(PlanetData.ValidateScanningStatus));
            yield return PatchHelpers.DeclaredMethod(typeof(VeinGroup), nameof(VeinGroup.Export));
            yield return PatchHelpers.DeclaredMethod(typeof(VeinGroup), nameof(VeinGroup.Import));
            yield return PatchHelpers.DeclaredMethod(typeof(DFRelayComponent), nameof(DFRelayComponent.Import));
            yield return PatchHelpers.DeclaredMethod(typeof(DFTinderComponent), nameof(DFTinderComponent.Import));
            yield return PatchHelpers.DeclaredMethod(typeof(EnemyDFHiveSystem), nameof(EnemyDFHiveSystem.Import));
            yield return PatchHelpers.DeclaredMethod(typeof(GameHistoryData), nameof(GameHistoryData.SetAfterGameDataReady));
            yield return PatchHelpers.DeclaredMethod(typeof(GalacticTransport), nameof(GalacticTransport.CalculateAstro2AstroKey));
        }

        internal static string Fingerprint()
        {
            var text = new StringBuilder();
            foreach (MethodInfo method in Methods())
            {
                var result = MethodFingerprint.Compute(method);
                if (!result.Valid) throw new InvalidDataException("Unsupported method " + result.Key + " " + result.Error);
                text.Append(result.Key).Append('|').Append(result.Digest).Append('\n');
            }
            void Fields(Type t, params string[] fields)
            {
                var result = MethodFingerprint.ComputeFieldShape(t, fields);
                if (!result.Valid) throw new InvalidDataException("Unsupported layout " + result.Key);
                text.Append(result.Key).Append('|').Append(result.Digest).Append('\n');
            }
            Fields(typeof(PlanetData), "id", "factoryIndex", "scanned", "scanning", "landPercent",
                "birthPoint", "birthResourcePoint0", "birthResourcePoint1", "veinBiasVector", "veinGroups", "vegeCollectionActive");
            Fields(typeof(VeinGroup), "pos", "type", "count", "amount");
            Fields(typeof(PlayerEffect), "player", "sailEffect", "warpEffect");
            Fields(typeof(VFSailEffect), "gameData", "player", "univsim");
            Fields(typeof(VFWarpEffect), "gameData", "player", "univsim");
            Fields(typeof(SpaceSector), "dfHives", "dfHivesByAstro", "enemyPool", "enemyCursor");
            Fields(typeof(EnemyDFHiveSystem), "hiveAstroId", "hiveOrbitIndex", "nextSibling", "tindersArrivingInTransit",
                "units", "hatredAstros", "tinders", "relays");
            Fields(typeof(DFRelayComponent), "hiveAstroId", "searchAstroId", "targetAstroId", "dstMarkerAstroId",
                "searchLPos", "targetLPos", "baseId", "stage", "carrierDatas");
            Fields(typeof(DFTinderComponent), "originHiveAstroId", "targetHiveAstroId", "stage", "direction");
            return MethodFingerprint.Sha256(text.ToString());
        }

        internal static void Verify(bool observing)
        {
            foreach (var method in Methods())
                if (method == null || Array.Exists(OptionalPatchGroups.ForeignOwners(method),
                    owner => !observing || owner != MigrationSession.Owner))
                    throw new InvalidDataException("A native migration dependency is unavailable or patched.");
            if (Fingerprint() != Baseline29659)
                throw new InvalidDataException("The migration profile does not match DSP 29659.");
        }
    }
}
