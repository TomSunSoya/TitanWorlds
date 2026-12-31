using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.GameIntegration;
using TitanWorlds.Plugin;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // The unloaded menu has no GameMain.data. During a detached scan, all
    // five generators must read the saved descriptor, including oil and the
    // secondary solid-reference pass. Never swap the game's global data.
    internal sealed class UpgradeScanPatches : IDisposable
    {
        internal const string Owner = TitanWorldsPlugin.Guid + ".upgrade.scans";
        [ThreadStatic] private static GameDesc descriptor;
        [ThreadStatic] private static PlanetData scanning;
        internal static bool Blocked { get; private set; }
        private readonly Harmony harmony = new Harmony(Owner);
        private readonly MethodInfo[] targets = Methods().ToArray();
        private bool disposed;

        internal static IEnumerable<MethodInfo> Methods()
        {
            foreach (var type in new[] { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm7), typeof(PlanetAlgorithm11),
                typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13) })
                yield return PatchHelpers.DeclaredMethod(type, nameof(PlanetAlgorithm.GenerateVeins), Type.EmptyTypes);
        }

        internal static GameDesc For(PlanetData planet) =>
            scanning != null && planet != null && planet.id == scanning.id &&
            ReferenceEquals(planet.galaxy, scanning.galaxy) ? descriptor : null;

        internal static void Regenerate(PlanetData copy, GameDesc saved)
        {
            Require(scanning == null && copy?.galaxy != null && saved != null, "Invalid private scan context.");
            scanning = copy;
            descriptor = saved;
            try { copy.RegenerateRawDataImmediately(); }
            finally { descriptor = null; scanning = null; }
        }

        private static GameDesc FromData(PlanetData planet) => For(planet) ?? GameMain.data.gameDesc;
        private static GameDesc FromGame(PlanetData planet) => For(planet) ?? DSPGame.GameDesc;

        internal static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var data = PatchHelpers.DeclaredField(typeof(GameMain), nameof(GameMain.data));
            var desc = PatchHelpers.DeclaredField(typeof(GameData), nameof(GameData.gameDesc));
            var global = PatchHelpers.DeclaredField(typeof(DSPGame), nameof(DSPGame.GameDesc));
            var labels = PatchHelpers.DeclaredField(typeof(CodeInstruction), "labels");
            var planet = PatchHelpers.DeclaredField(typeof(PlanetAlgorithm), "planet");
            var fromData = PatchHelpers.DeclaredMethod(typeof(UpgradeScanPatches), nameof(FromData));
            var fromGame = PatchHelpers.DeclaredMethod(typeof(UpgradeScanPatches), nameof(FromGame));
            int reads = 0, globals = 0;
            for (int i = 0; i < code.Count; i++)
            {
                bool local = code[i].LoadsField(data);
                if (!local && !code[i].LoadsField(global)) continue;
                Require(code[i].opcode == OpCodes.Ldsfld, "Unexpected scan resource access.");
                if (local)
                {
                    Require(i + 1 < code.Count && code[i + 1].opcode == OpCodes.Ldfld &&
                        code[i + 1].LoadsField(desc) && ((System.Collections.IList)labels.GetValue(code[i + 1])).Count == 0 &&
                        code[i + 1].blocks.Count == 0,
                        "Unexpected scan descriptor access.");
                    code.RemoveAt(i + 1);
                    reads++;
                }
                else globals++;
                // Retain the original branch labels and exception block markers.
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.Insert(i + 1, new CodeInstruction(OpCodes.Ldfld, planet));
                code.Insert(i + 2, new CodeInstruction(OpCodes.Call, local ? fromData : fromGame));
                i += 2;
            }
            Require(reads == 2 && globals == 2, "Unexpected scan resource read count.");
            return code;
        }

        private UpgradeScanPatches() { }

        internal static UpgradeScanPatches Install()
        {
            Require(!Blocked, "Unresolved private scan cleanup.");
            MigrationCompatibility.Verify(false);
            var group = new UpgradeScanPatches();
            var hook = PatchHelpers.Hook(typeof(UpgradeScanPatches), nameof(Route));
            try
            {
                foreach (var method in group.targets)
                    group.harmony.Patch(method, transpiler: hook);
                group.Verify();
                return group;
            }
            catch { group.Dispose(); throw; }
        }

        internal void Verify()
        {
            var hook = PatchHelpers.DeclaredMethod(typeof(UpgradeScanPatches), nameof(Route));
            foreach (var method in targets)
            {
                var info = Harmony.GetPatchInfo(method);
                Require(info != null && OptionalPatchGroups.ForeignOwners(method).SequenceEqual(new[] { Owner }) &&
                    info.Transpilers.Count(p => p.owner == Owner) == 1 &&
                    info.Transpilers.Any(p => p.owner == Owner && p.PatchMethod == hook),
                    "Missing or conflicting private scan hooks.");
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            for (int i = targets.Length - 1; i >= 0; i--)
            {
                try
                {
                    var method = targets[i];
                    if (Harmony.GetPatchInfo(method)?.Owners.Contains(Owner) != true) continue;
                    harmony.Unpatch(method, HarmonyPatchType.All, Owner);
                    if (Harmony.GetPatchInfo(method)?.Owners.Contains(Owner) == true) Blocked = true;
                }
                catch { Blocked = true; }
            }
            if (Blocked) TitanWorldsPlugin.SafeLogError("TW_UPGRADE_SCAN_CLEANUP_FAILED");
            Require(!Blocked, "Private scan hooks could not be removed.");
        }
    }
}
