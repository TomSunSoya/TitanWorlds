using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Widen the audited astro-scan windows to all supported native planet slots.
    /// A failed combat consumer prevents expanded combat generation. Independent
    /// consumers still install and report their own result.
    /// </summary>
    internal static class CountConsumerPatches
    {
        internal sealed class Result
        {
            public string Name;
            public int Expected;
            public int Matched;
            public bool Applied;
            public bool RequiredForCombat;
            public bool ColliderMask;
            public string Detail;
        }

        private const string HarmonyId = "net.titanworlds.plugin.countconsumers";
        private const int LastPlanetSlot = PlanetaryLayout.MaximumBodies;
        private const int ExclusiveLimit = LastPlanetSlot + 1;
        private const int LegacyColliderMask = 0xF;
        private const int ExpandedColliderMask = 0x7F;
        private static Harmony _harmony;
        internal static string CombatBlockReason { get; private set; }
        internal static string NaturalLayoutBlockReason { get; private set; }
        private static string _colliderBlockReason;

        internal static List<Result> Install()
        {
            Uninstall();
            var results = new List<Result>();
            var harmony = new Harmony(HarmonyId);
            _harmony = harmony;
            Patch(harmony, results, "StationComponent.InternalTickRemote",
                typeof(StationComponent), "InternalTickRemote", 2, 10, ExclusiveLimit);
            Patch(harmony, results, "DysonSphere.RocketGameTick",
                typeof(DysonSphere), "RocketGameTick", 1, 10, ExclusiveLimit);
            Patch(harmony, results, "DFRelayComponent.SetCarrierRealized",
                typeof(DFRelayComponent), "SetCarrierRealized", 1, 10, ExclusiveLimit, combat: true);
            Patch(harmony, results, "UISpaceGuide.CheckVisible",
                typeof(UISpaceGuide), "CheckVisible", 1, 10, ExclusiveLimit);
            Patch(harmony, results, "GeneralProjectile.TickSkillLogic",
                typeof(GeneralProjectile), "TickSkillLogic", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "GeneralExpImpProjectile.TickSkillLogic",
                typeof(GeneralExpImpProjectile), "TickSkillLogic", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "SpaceLaserOneShot.TickSkillLogic",
                typeof(SpaceLaserOneShot), "TickSkillLogic", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "GameLogic.DysonSphereRocketParallel",
                typeof(GameLogic), "_dyson_sphere_rocket_parallel", 1, 10, ExclusiveLimit);
            Patch(harmony, results, "Bomb_EMCapsule.TickSkillLogic",
                typeof(Bomb_EMCapsule), "TickSkillLogic", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "Bomb_Explosive.TickSkillLogic",
                typeof(Bomb_Explosive), "TickSkillLogic", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "Bomb_Liquid.TickSkillLogic",
                typeof(Bomb_Liquid), "TickSkillLogic", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "GeneralMissile.TickSkillLogic",
                typeof(GeneralMissile), "TickSkillLogic", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "TrashSystem.Gravity",
                typeof(TrashSystem), "Gravity", 1, 8, LastPlanetSlot);
            Patch(harmony, results, "PlayerAction_Combat.CalculateBombCurvePoints",
                typeof(PlayerAction_Combat), "CalculateBombCurvePoints", 1, 8, LastPlanetSlot, combat: true);
            Patch(harmony, results, "PlayerAction_Combat.CanAttackHatredTarget",
                typeof(PlayerAction_Combat), "CanAttackHatredTarget", 1, 8, ExclusiveLimit, combat: true);
            Patch(harmony, results, "PlayerAction_Combat.SearchTarget",
                typeof(PlayerAction_Combat), "SearchTarget", 1, 8, ExclusiveLimit, combat: true);
            Patch(harmony, results, "PlayerAction_Combat.SearchTargetManually",
                typeof(PlayerAction_Combat), "SearchTargetManually", 1, 8, ExclusiveLimit, combat: true);
            Patch(harmony, results, "UISpaceGuide.OnLateUpdate",
                typeof(UISpaceGuide), "_OnLateUpdate", 2, 10, LastPlanetSlot);
            Patch(harmony, results, "SectorPhysics.HashPhysBlock",
                typeof(SectorPhysics), "HashPhysBlock", 1, LegacyColliderMask, ExpandedColliderMask, colliderMask: true);
            Patch(harmony, results, "SectorPhysics.PossibleAstroIdByHash",
                typeof(SectorPhysics), "PossibleAstroIdByHash", 1, LegacyColliderMask, ExpandedColliderMask, colliderMask: true);
            KeepLeaves.Apply(harmony);
            CombatBlockReason = DescribeCombatFailure(results);
            NaturalLayoutBlockReason = DescribeFailure(results, false,
                "Natural system layouts require these native capacity patches: ");
            _colliderBlockReason = DescribeFailure(results.FindAll(result => result.ColliderMask), false,
                "Systems with more than 15 bodies require both sector collider patches: ");
            return results;
        }

        internal static string DescribeCombatFailure(IEnumerable<Result> results) => DescribeFailure(results, true,
            "Expanded Dark Fog requires these native scan patches: ");

        private static string DescribeFailure(IEnumerable<Result> results, bool combatOnly, string prefix)
        {
            var failed = new List<string>();
            foreach (Result result in results)
                if ((!combatOnly || result.RequiredForCombat) && !result.Applied)
                    failed.Add(result.Name + " (" + result.Detail + ")");
            return failed.Count == 0 ? null : prefix + string.Join(", ", failed) + ".";
        }

        internal static void Uninstall()
        {
            Harmony harmony = _harmony;
            _harmony = null;
            CombatBlockReason = null;
            NaturalLayoutBlockReason = null;
            _colliderBlockReason = null;
            try { harmony?.UnpatchSelf(); }
            finally { WidenTranspiler.Clear(); }
        }

        // Built per use: the block reasons are read without Harmony, e.g. by a Nebula client's import.
        private static HarmonyMethod WidenHook => new HarmonyMethod(
            typeof(WidenTranspiler).GetMethod("Transform", BindingFlags.Public | BindingFlags.Static));

        private static void Patch(Harmony harmony, List<Result> results, string name, Type type,
            string method, int expected, int oldValue, int newValue, bool combat = false, bool colliderMask = false)
        {
            var result = new Result { Name = name, Expected = expected, RequiredForCombat = combat, ColliderMask = colliderMask };
            results.Add(result);
            MethodInfo target = FindMethod(type, method);
            if (target == null)
            {
                result.Detail = "method not found";
                return;
            }
            WidenTranspiler.Record(target, expected, oldValue, newValue, colliderMask);
            var table = WidenTranspiler.GetTable(target);
            try
            {
                harmony.Patch(target, transpiler: WidenHook);
                result.Matched = table.Matched;
                if (table.Matched != expected)
                {
                    result.Detail = "expected " + expected + " window pattern(s), found " + table.Matched;
                    harmony.Unpatch(target, HarmonyPatchType.All, HarmonyId);
                    return;
                }
                result.Applied = true;
                result.Detail = "widened " + oldValue + " -> " + newValue;
            }
            catch (Exception error)
            {
                result.Matched = table.Matched;
                result.Detail = error.GetType().Name + ": " + error.Message;
                try { harmony.Unpatch(target, HarmonyPatchType.All, HarmonyId); }
                catch (Exception cleanup)
                {
                    result.Detail += "; could not remove patch: " + cleanup.GetType().Name;
                }
            }
        }

        private static MethodInfo FindMethod(Type type, string name)
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.Name == name) return method;
            }
            return null;
        }

        // Sector collider chunks are rebuilt for both new game and cold import.
        // The wider mask preserves native addresses for slots 0..15 and
        // distinguishes older expanded layouts' slots 16..18 as well as newer ones.
        private static int ColliderSlotMask() => P2Runtime.CurrentContract != null
            ? ExpandedColliderMask : LegacyColliderMask;

        internal static string CapacityBlockReason(P2Contract contract)
        {
            if (contract.UsesNaturalLayout) return NaturalLayoutBlockReason;
            if (_colliderBlockReason != null)
                for (int i = 0; i < contract.Input.RequestedStarCount; i++)
                    if (contract.LayoutFor(i).BodiesPerSystem > LegacyColliderMask) return _colliderBlockReason;
            return null;
        }

        /// <summary>
        /// Transpiler that rewrites one exact instruction idiom:
        ///   ldc.i4 8/10 ; add ; ... ; blt/ble/jump
        /// The method identity and replacement count are asserted by the caller. Only
        /// constants immediately followed by IL 'add' and a comparison branch within
        /// the next few instructions are candidates.
        /// </summary>
        private static class WidenTranspiler
        {
            private static readonly Dictionary<int, Table> Tables = new Dictionary<int, Table>();
            private static readonly object Lock = new object();

            internal sealed class Table
            {
                public int Expected;
                public int OldValue;
                public int NewValue;
                public int Matched;
                public bool ColliderMask;
            }

            internal static void Record(MethodInfo target, int expected, int oldValue, int newValue, bool colliderMask)
            {
                lock (Lock)
                {
                    var table = new Table
                    {
                        Expected = expected,
                        OldValue = oldValue,
                        NewValue = newValue,
                        Matched = 0,
                        ColliderMask = colliderMask
                    };
                    Tables[target.MetadataToken] = table;
                }
            }

            internal static Table GetTable(MethodInfo target)
            {
                lock (Lock)
                {
                    Table table;
                    return Tables.TryGetValue(target.MetadataToken, out table) ? table : null;
                }
            }

            internal static void Clear()
            {
                lock (Lock) Tables.Clear();
            }

            public static IEnumerable<CodeInstruction> Transform(IEnumerable<CodeInstruction> instructions,
                MethodBase __originalMethod)
            {
                var list = new List<CodeInstruction>(instructions);
                Table table = null;
                if (__originalMethod != null)
                {
                    lock (Lock) Tables.TryGetValue(__originalMethod.MetadataToken, out table);
                }
                if (table == null) return list;
                var matches = new List<int>();
                for (int i = 0; i + 1 < list.Count; i++)
                {
                    int value;
                    if (!TryConstant(list[i], out value) || value != table.OldValue) continue;
                    if (table.ColliderMask ? list[i + 1].opcode != OpCodes.And :
                        list[i + 1].opcode != OpCodes.Add || !HasComparisonBranchWithin(list, i + 2, 8)) continue;
                    matches.Add(i);
                }
                table.Matched = matches.Count;
                if (matches.Count == table.Expected)
                    foreach (int index in matches)
                    {
                        if (table.ColliderMask)
                        {
                            list[index].opcode = OpCodes.Call;
                            list[index].operand = PatchHelpers.DeclaredMethod(typeof(CountConsumerPatches), nameof(ColliderSlotMask));
                        }
                        else
                        {
                            list[index].opcode = OpCodes.Ldc_I4_S;
                            list[index].operand = (sbyte)table.NewValue;
                        }
                    }
                return list;
            }

            private static bool TryConstant(CodeInstruction instruction, out int value)
            {
                value = 0;
                if (instruction.opcode == OpCodes.Ldc_I4_8) { value = 8; return true; }
                if (instruction.opcode == OpCodes.Ldc_I4_S)
                {
                    value = (sbyte)instruction.operand;
                    return true;
                }
                if (instruction.opcode == OpCodes.Ldc_I4)
                {
                    value = (int)instruction.operand;
                    return true;
                }
                return false;
            }

            private static bool HasComparisonBranchWithin(List<CodeInstruction> list, int start, int window)
            {
                int end = Math.Min(list.Count, start + window);
                for (int i = start; i < end; i++)
                {
                    var op = list[i].opcode;
                    if (op == OpCodes.Blt || op == OpCodes.Blt_S || op == OpCodes.Ble || op == OpCodes.Ble_S)
                        return true;
                }
                return false;
            }
        }
    }
}



