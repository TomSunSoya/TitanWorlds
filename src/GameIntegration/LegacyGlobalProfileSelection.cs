using System.Runtime.CompilerServices;
using TitanWorlds.Models;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// The native selector previews before the Titan Worlds panel is attached. Hold the
    /// decision on its original descriptor, which also travels through the goal picker.
    /// The profile file and command line remain available to the next selector session.
    /// </summary>
    internal sealed class LegacyGlobalProfileSelection
    {
        private static readonly ConditionalWeakTable<object, LegacyGlobalProfileSelection> Pending =
            new ConditionalWeakTable<object, LegacyGlobalProfileSelection>();

        private readonly string _generator;
        private bool _ignored;
        private bool _panelStarting;

        private LegacyGlobalProfileSelection(P2Profile profile)
        {
            Name = profile.Name;
            _generator = profile.GeneratorVersionStamp;
        }

        internal string Name { get; }
        internal bool NeedsChoice => !_ignored;

        internal static LegacyGlobalProfileSelection ForDescriptor(object descriptor)
        {
            if (descriptor == null) return null;
            return Pending.TryGetValue(descriptor, out LegacyGlobalProfileSelection selection) ? selection : null;
        }

        internal static bool SuspendGlobalSelection(object descriptor, P2Profile profile, string context,
            bool marked, out LegacyGlobalProfileSelection newlyPending)
        {
            newlyPending = null;
            if (marked) return false;
            LegacyGlobalProfileSelection current = ForDescriptor(descriptor);
            if (profile == null || profile.UsesSizeMultipliers)
            {
                if (current != null) Pending.Remove(descriptor);
                return false;
            }
            if (current != null && current.Name == profile.Name && current._generator == profile.GeneratorVersionStamp)
                return current._ignored || context == GenerationContext.Preview;
            if (context != GenerationContext.Preview) return false;
            if (current != null) Pending.Remove(descriptor);
            newlyPending = new LegacyGlobalProfileSelection(profile);
            Pending.Add(descriptor, newlyPending);
            return true;
        }

        internal void Ignore() => _ignored = true;

        internal static bool HasPanelOverride(FrozenNewGameSettings settings) =>
            settings.Mode == GenerationMode.Master || settings.VirtualAnchor ||
            (settings.Expanded && settings.UsesSizeMultipliers);

        internal bool AllowsPanelStart(FrozenNewGameSettings settings) =>
            !NeedsChoice || HasPanelOverride(settings);

        internal void BeginPanelStart() => _panelStarting = true;

        internal void EndPanelStart() => _panelStarting = false;

        internal bool AllowsNativeStart => !NeedsChoice || _panelStarting;

        internal string Message(bool zh) => zh
            ? $"旧版全局配置「{Name}」已暂停。请打开 Titan Worlds，选择倍率预设，或点击「仅本局忽略旧选择」。"
            : $"Legacy global profile '{Name}' is paused. Open Titan Worlds and choose a multiplier preset or Ignore old selection for this game.";

    }

    internal static class LegacyGlobalProfileSelectionPatch
    {
        internal static LegacyGlobalProfileSelection ForSelector(UIGalaxySelect selector) =>
            LegacyGlobalProfileSelection.ForDescriptor(selector.GoalSetting.gameDesc);

        internal static bool AllowNativeStart(UIGalaxySelect __instance)
        {
            if (!GalaxySetupHooks.AllowNativeStart(__instance)) return false;
            LegacyGlobalProfileSelection selection = ForSelector(__instance);
            if (__instance.uiCombat.active || selection == null || selection.AllowsNativeStart) return true;
            TitanWorldsRuntime.Enqueue(selection.Message(Localization.CurrentLanguageLCID == 2052));
            return false;
        }
    }
}
