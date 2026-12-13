using System;
using System.Reflection;
using System.Reflection.Emit;
using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    internal static class NewGameDescriptor
    {
        // 29151 has neither field. Bind once so the same DLL also reads the
        // native 29659 switches without reflection or boxing in the tick loop.
        private static readonly Func<GameDesc, bool> ReadEnvironmentDamage = BindFlag("isEnvDamageMode");
        private static readonly Func<GameDesc, bool> ReadDamageToEnvironment = BindFlag("isDamageEnvMode");

        private static Func<GameDesc, bool> BindFlag(string name)
        {
            var field = typeof(GameDesc).GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field == null) return null;
            if (field.FieldType != typeof(bool)) throw new InvalidOperationException("Unexpected GameDesc." + name + " type.");
            var getter = new DynamicMethod("TW_Read_" + name, typeof(bool), new[] { typeof(GameDesc) });
            var il = getter.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            return (Func<GameDesc, bool>)getter.CreateDelegate(typeof(Func<GameDesc, bool>));
        }

        internal static bool EnvironmentDamage(GameDesc desc) =>
            desc != null && ReadEnvironmentDamage != null && ReadEnvironmentDamage(desc);

        internal static bool SameEnvironmentSetup(GameDesc frozen, GameDesc current) =>
            EnvironmentDamage(frozen) == EnvironmentDamage(current) &&
            (ReadDamageToEnvironment == null || ReadDamageToEnvironment(frozen) == ReadDamageToEnvironment(current));

        internal static bool SameCombatSetup(GameDesc frozen, GameDesc current) =>
            frozen.isCombatMode == current.isCombatMode &&
            SameEnvironmentSetup(frozen, current) &&
            (!current.isCombatMode || frozen.combatSettings == current.combatSettings);

        internal static GameDesc Freeze(GameDesc original, FrozenNewGameSettings settings, int algorithm)
        {
            var frozen = new GameDesc();
            original.CopyTo(frozen);
            // CopyTo omits both seed and goal level. The goal picker sets the latter.
            frozen.galaxyAlgo = settings.VirtualAnchor ? VirtualAnchorContract.CustomGalaxyAlgorithm : algorithm;
            frozen.galaxySeed = settings.Seed;
            frozen.starCount = settings.StarCount;
            if (!frozen.isCombatMode) frozen.combatSettings.SetDefault();
            return frozen;
        }
    }
}
