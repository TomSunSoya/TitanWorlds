using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.UI;

namespace TitanWorlds.GameIntegration
{
    // The same descriptor travels from the preview to the goal picker, optional
    // combat cutscene and GameData.NewGame. A weak association keeps the selection
    // scoped to that object even when Unity starts the game several frames later.
    internal static class GalaxySetupHooks
    {
        internal sealed class Setup
        {
            internal GalaxySetupPanel Panel;
            internal FrozenNewGameSettings Previewed;
            internal GameDesc PreviewDescriptor;
            // UIGalaxySelect owns one mutable descriptor from _OnOpen until close.
            internal GameDesc PreviewSource;
            internal bool Starting;
            // The preview the panel would start now; null while the draft is edited or the panel is closed.
            internal Func<FrozenNewGameSettings> PanelStart;

            /// <summary>The one validity check of export and start: this setup's preview is the panel's current one.</summary>
            internal bool PreviewIsCurrent => Previewed != null && PreviewDescriptor != null &&
                ReferenceEquals(PanelStart?.Invoke(), Previewed);

            internal bool InvalidateEnvironmentPreview()
            {
                if (PreviewDescriptor == null || PreviewSource == null ||
                    NewGameDescriptor.SameEnvironmentSetup(PreviewDescriptor, PreviewSource)) return false;
                ForgetPreview();
                return true;
            }

            internal void ForgetPreview()
            {
                Previewed = null;
                PreviewDescriptor = null;
                PreviewSource = null;
            }
        }

        internal sealed class Selection
        {
            internal Selection(FrozenNewGameSettings settings, PreviewWork work = null, bool fastProbe = false,
                bool allowDeferredAnalysis = false)
            {
                Settings = settings;
                Work = work;
                FastProbe = fastProbe;
                AllowDeferredAnalysis = allowDeferredAnalysis;
            }
            internal readonly FrozenNewGameSettings Settings;
            internal readonly PreviewWork Work;
            internal readonly bool FastProbe;
            internal readonly bool AllowDeferredAnalysis;
            internal P2Contract DeferredContract;
            internal GalaxySnapshot Preview;
        }

        private static readonly ConditionalWeakTable<GameDesc, Selection> Selections =
            new ConditionalWeakTable<GameDesc, Selection>();
        private static readonly Dictionary<UIGalaxySelect, Setup> Panels = new Dictionary<UIGalaxySelect, Setup>();
        private static readonly ConditionalWeakTable<UIGoalSetting, GoalDescriptorHandoff<GameDesc>> GoalHandoffs =
            new ConditionalWeakTable<UIGoalSetting, GoalDescriptorHandoff<GameDesc>>();
        private static readonly FieldInfo NativeDescriptor = typeof(UIGalaxySelect).GetField("gameDesc",
            BindingFlags.Instance | BindingFlags.NonPublic);

        internal static bool TryGetSelection(GameDesc descriptor, out Selection selection)
        {
            return Selections.TryGetValue(descriptor, out selection);
        }

        // The open setup panel with a current preview; the Nebula sync sends it from a lobby.
        internal static Setup PreviewedSetup() => PreviewedSetup(Panels.Values);

        internal static Setup PreviewedSetup(IEnumerable<Setup> setups)
        {
            foreach (Setup setup in setups)
                if (setup.PreviewIsCurrent) return setup;
            return null;
        }

        /// <summary>True on a Nebula client: the game's own Start joins the host's world, so the panel never starts one itself.</summary>
        internal static bool StartsThroughLobby => HostWorldSync.IsClient;

        internal static Selection PanelPreviewFor(GameDesc descriptor, string context)
        {
            return descriptor != null && context == GenerationContext.Preview &&
                Selections.TryGetValue(descriptor, out Selection selection) ? selection : null;
        }

        internal static void Open(UIGalaxySelect __instance)
        {
            Close(__instance);
            try
            {
                var setup = new Setup();
                setup.Panel = new GalaxySetupPanel(__instance,
                    () => InitialSettings(ReadDescriptor(__instance)),
                    (request, work) => Preview(__instance, setup, request, work),
                    settings => Start(__instance, setup, settings),
                    settings => Probe(__instance, settings));
                setup.PanelStart = () => setup.Panel.TryGetStart(out FrozenNewGameSettings start) ? start : null;
                setup.Panel.Closed = setup.ForgetPreview;
                Panels.Add(__instance, setup);
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_OPEN_FAILED " + error);
            }
        }

        internal static bool Update(UIGalaxySelect __instance)
        {
            if (!Panels.TryGetValue(__instance, out Setup setup)) return true;
            try
            {
                if (setup.Panel.IsOpen && setup.InvalidateEnvironmentPreview())
                    setup.Panel.RefreshAfterDarkFogChange();
                return !setup.Panel.Tick();
            }
            catch (Exception error)
            {
                Close(__instance);
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_UPDATE_FAILED " + error);
                return false;
            }
        }

        internal static bool AllowNativeStart(UIGalaxySelect __instance)
        {
            return !Panels.TryGetValue(__instance, out Setup setup) || setup.Starting ||
                (!setup.Panel.IsOpen && !__instance.GoalSetting.active);
        }

        internal static bool AllowStarmapUpdate(UIGalaxySelect __instance)
        {
            return !Panels.TryGetValue(__instance, out Setup setup) || !setup.Panel.IsOpen;
        }

        internal static void DarkFogChanged(UIGalaxySelect __instance)
        {
            if (!Panels.TryGetValue(__instance, out Setup setup)) return;
            setup.ForgetPreview();
            setup.Panel.RefreshAfterDarkFogChange();
        }

        internal static void CombatParametersChanged(UICombatSettingsDF __instance)
        {
            foreach (var entry in Panels)
            {
                UIGalaxySelect owner = entry.Key;
                GameDesc frozen = entry.Value.PreviewDescriptor;
                if (!ReferenceEquals(owner.uiCombat, __instance) || frozen == null ||
                    NewGameDescriptor.SameCombatSetup(frozen, ReadDescriptor(owner))) continue;
                DarkFogChanged(owner);
                break;
            }
        }

        internal static void Close(UIGalaxySelect __instance)
        {
            if (!Panels.TryGetValue(__instance, out Setup setup)) return;
            Panels.Remove(__instance);
            try
            {
                try { CloseGoal(__instance.GoalSetting); }
                finally { setup.Panel.Dispose(); }
            }
            catch (Exception error) { TitanWorldsPlugin.SafeLogWarning("TW_SETUP_CLOSE_FAILED " + error); }
        }

        internal static void DisposeAll()
        {
            foreach (UIGalaxySelect owner in new List<UIGalaxySelect>(Panels.Keys)) Close(owner);
            Selections.Clear();
        }

        internal static void CloseGoal(UIGoalSetting __instance)
        {
            if (ReferenceEquals(__instance, null) || !GoalHandoffs.TryGetValue(__instance, out var handoff)) return;
            GoalHandoffs.Remove(__instance);
            __instance.gameDesc = handoff.Restore(__instance.gameDesc);
            // The cinematic demo closes the selector before DSPGame starts the real
            // world. Once dispatched, the descriptor must retain its weak selection.
            if (!handoff.Dispatched) AbandonStart(handoff.Descriptor);
        }

        // A start that was never dispatched leaves neither a selection nor a world for Nebula clients.
        internal static void AbandonStart(GameDesc descriptor)
        {
            Selections.Remove(descriptor);
            HostWorldSync.CancelStart(descriptor);
        }

        internal static bool BeginGoalDispatch(UIGoalSetting __instance, out GoalDescriptorHandoff<GameDesc> __state)
        {
            __state = null;
            if (!GoalHandoffs.TryGetValue(__instance, out var handoff)) return true;
            if (!__instance.active || !__instance.galaxySelect.active || !handoff.TryDispatch(__instance.gameDesc)) return false;
            __state = handoff;
            return true;
        }

        internal static void EndGoalDispatch(Exception __exception, GoalDescriptorHandoff<GameDesc> __state)
        {
            if (__exception != null) __state?.DispatchFailed();
        }

        // Skip Prologue can reuse the same descriptor for a second NewGame call.
        // Keep every successful panel choice alive with that weak key, including vanilla.
        internal static void DiscardFailedSelection(GameDesc descriptor)
        {
            if (descriptor != null) Selections.Remove(descriptor);
        }

        internal static GameDesc ReadDescriptor(UIGalaxySelect owner)
        {
            return (GameDesc)NativeDescriptor.GetValue(owner);
        }

        private static NewGameSettings InitialSettings(GameDesc desc)
        {
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            settings.Seed = desc.galaxySeed;
            settings.StarCount = desc.starCount;
            return settings;
        }

        internal static GalaxySnapshot Preview(UIGalaxySelect owner, Setup setup, PreviewRequest request,
            PreviewWork work) =>
            GeneratePreviewForRequest(ReadDescriptor(owner), request.Settings, setup, work, UniverseGen.CreateGalaxy, request);

        internal static GalaxySnapshot Probe(UIGalaxySelect owner, FrozenNewGameSettings settings) =>
            GeneratePreview(ReadDescriptor(owner), settings, null, null, UniverseGen.CreateGalaxy);

        // Keep exact 5 parameters (no overload) for reflection callers such as ApiProbe, WideProbe and NebulaProbe.
        internal static GalaxySnapshot GeneratePreview(GameDesc original, FrozenNewGameSettings settings,
            Setup authorize, PreviewWork work, Func<GameDesc, GalaxyData> createGalaxy) =>
            GeneratePreviewForRequest(original, settings, authorize, work, createGalaxy, null);

        internal static GalaxySnapshot GeneratePreviewForRequest(GameDesc original, FrozenNewGameSettings settings,
            Setup authorize, PreviewWork work, Func<GameDesc, GalaxyData> createGalaxy, PreviewRequest request)
        {
            authorize?.ForgetPreview();
            GameDesc frozen = NewGameDescriptor.Freeze(original, settings, UniverseGen.algoVersion);

            var working = new GameDesc();
            frozen.CopyTo(working);
            working.galaxySeed = frozen.galaxySeed;
            var selection = new Selection(settings, work, fastProbe: authorize == null,
                allowDeferredAnalysis: authorize != null && request != null);
            Selections.Add(working, selection);
            int scope = GenerationContext.Push(GenerationContext.Preview);
            try
            {
                GalaxyData galaxy = createGalaxy(working);
                galaxy.Free();
                if (selection.Preview == null) throw new InvalidOperationException("The preview could not be validated.");
            }
            finally
            {
                GenerationContext.Pop(scope);
                Selections.Remove(working);
            }

            if (authorize != null)
            {
                // Track environmental changes during verification, but do not
                // grant the goal-picker handoff until the UI accepts this request.
                authorize.PreviewDescriptor = frozen;
                authorize.PreviewSource = original;
                if (selection.DeferredContract == null) authorize.Previewed = settings;
                else request.BeginAnalysis(selection.Preview, selection.DeferredContract, () =>
                {
                    if (!ReferenceEquals(authorize.PreviewDescriptor, frozen) ||
                        !NewGameDescriptor.SameCombatSetup(frozen, original))
                        throw new InvalidOperationException("The native settings changed while previewing.");
                    authorize.Previewed = settings;
                });
            }
            return selection.Preview;
        }

        /// <summary>Records the start for Nebula clients and lets the native start through; any failure forgets the record.</summary>
        internal static void RunStart(Setup setup, FrozenNewGameSettings settings, GameDesc descriptor, Action dispatch)
        {
            try
            {
                setup.Starting = true;
                HostWorldSync.NoteStart(settings, descriptor);
                dispatch();
            }
            catch
            {
                HostWorldSync.CancelStart(descriptor);
                throw;
            }
            finally
            {
                setup.Starting = false;
            }
        }

        private static bool Start(UIGalaxySelect owner, Setup setup, FrozenNewGameSettings settings)
        {
            if (StartsThroughLobby) return false;
            // The press adds the dialog checks, which only matter at this moment.
            if (!ReferenceEquals(settings, setup.Previewed) || !setup.PreviewIsCurrent ||
                !owner.active || owner.uiCombat.active || owner.GoalSetting.active)
            {
                throw new InvalidOperationException("Preview the current settings before starting a new game.");
            }
            GameDesc descriptor = setup.PreviewDescriptor;
            GameDesc current = ReadDescriptor(owner);
            if (!NewGameDescriptor.SameCombatSetup(descriptor, current))
            {
                DarkFogChanged(owner);
                return false;
            }
            if (settings.RequiresMovingStars)
                MasterRuntimePolicy.RequireAvailable(TitanWorldsPlugin.MovingStarSystemsEnabled, descriptor.isPeaceMode);
            UIGoalSetting goal = owner.GoalSetting;
            RunStart(setup, settings, descriptor, () =>
            {
                try
                {
                    Selections.Add(descriptor, new Selection(settings));
                    // Nebula's lobby opens no goal screen: ApplySetting starts the game at once, from the selector's descriptor.
                    NativeDescriptor.SetValue(owner, descriptor);
                    owner.ApplySetting();
                    if (goal.active)
                    {
                        GoalHandoffs.Add(goal, new GoalDescriptorHandoff<GameDesc>(goal.gameDesc, descriptor));
                        goal.gameDesc = descriptor;
                    }
                    else if (!ReferenceEquals(DSPGame.GameDesc, descriptor))
                    {
                        throw new InvalidOperationException("The game could not open the goal selection screen.");
                    }
                }
                catch
                {
                    Selections.Remove(descriptor);
                    if (goal.active) goal._Close();
                    throw;
                }
                finally
                {
                    NativeDescriptor.SetValue(owner, current);
                }
            });
            setup.ForgetPreview();
            return true;
        }
    }
}
