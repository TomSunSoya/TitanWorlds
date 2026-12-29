using System;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private DesignerTrialWindow _trialWindow;
        private DesignerOrigin _trialOrigin;
        private DesignerTrial _trial;
        private GalaxySetupHooks.Setup _scratch;
        private double _trialDue;
        private int _trialPage;
        private GameDesc _trialEnvironment;
        private bool _trialBefore;

        private void BrowseTemplates() => OpenTrial(0);
        private void BrowseCopy() => OpenTrial(_designHost);

        private void OpenTrial(int source)
        {
            if (!IsOpen || _trialWindow != null || _starting || _confirmedAction != null || _transferMoon) return;
            if (_draft.VirtualAnchor || _hunt.IsRunning || _pendingHuntJump.HasValue || !TitanWorldsPlugin.StaticBuildVerified)
            {
                SetNotice(L("Finish seed search, turn off Rogue start and check game compatibility first.",
                    "请先结束刷种、关闭流浪开局，并核对游戏兼容性。"), true);
                return;
            }
            if (source != 0 && (!InDesigner ||
                DesignerCopy.SourceBlock(_draft, CurrentDesignerPreview, source) != CopyBlock.None)) return;
            try
            {
                ClearSelection(_overlay);
                string error = ActiveInputError();
                if (error != null) { SetNotice(error, true); return; }
                _trialOrigin = new DesignerOrigin(_draft, _previews.Result, source,
                    _profiles, _selectedProfile, _selectedRevision);
                var native = GalaxySetupHooks.ReadDescriptor(_owner);
                _trialEnvironment = NewGameDescriptor.Freeze(native, _draft.Freeze(), UniverseGen.algoVersion);
                _trialEnvironment.savedThemeIds = (int[])native.savedThemeIds?.Clone();
                _studio ??= new DesignerControls(_controls);
                _trialPage = 0;
                _trialWindow = new DesignerTrialWindow(_overlay, _controls, _studio, _zh, source,
                    () => CloseTrial(), ApplyTrial, PickTrialTarget, DescribeTrialTarget);
                _trialWindow.Resize(_overlay.rect.size);
                _window.gameObject.SetActive(false);
                if (_desk != null) _desk.Root.gameObject.SetActive(false);
                DrawTrialOptions();
                ResetTrialDisplay();
            }
            catch (Exception error)
            {
                CloseTrial();
                SetNotice(ProfileError(error), true);
            }
        }

        // The native selector owns these settings independently of the mod draft.
        internal static bool SameTrialEnvironment(GameDesc expected, GameDesc actual) =>
            expected != null && actual != null && NewGameDescriptor.SameCombatSetup(expected, actual) &&
            expected.isPeaceMode == actual.isPeaceMode && expected.isSandboxMode == actual.isSandboxMode &&
            expected.resourceMultiplier == actual.resourceMultiplier &&
            (expected.savedThemeIds == null ? actual.savedThemeIds == null :
                actual.savedThemeIds != null && expected.savedThemeIds.SequenceEqual(actual.savedThemeIds));

        private bool TrialStillCurrent()
        {
            if (_trialWindow != null && IsOpen && !_starting && !_hunt.IsRunning && ActiveInputError() == null &&
                (_trialOrigin.Source == 0 || InDesigner && _trialOrigin.Source == _designHost &&
                    ReferenceEquals(_trialOrigin.Preview, CurrentDesignerPreview)) &&
                SameTrialEnvironment(_trialEnvironment, GalaxySetupHooks.ReadDescriptor(_owner)) &&
                _trialOrigin.Current(_draft, _previews.Result, _selectedProfile, _selectedRevision)) return true;
            TrialError(L("Settings changed. Cancel and open a new preview.",
                "设置已变化。请取消并重新打开预览。"));
            return false;
        }

        private void QueueTrial(DesignerTemplate? template, int destination)
        {
            if (_trialWindow == null) return;
            DiscardTrial();
            try
            {
                if (!TrialStillCurrent()) return;
                _trial = template.HasValue ? _trialOrigin.Template(template.Value) : _trialOrigin.Copy(destination);
                // Deliberately unregistered. A non-null Setup requests full validation
                // and deferred analysis, but has no PanelStart, goal or lobby handoff.
                _scratch = new GalaxySetupHooks.Setup();
                _trialDue = Time.unscaledTimeAsDouble + 0.25;
                DrawTrialOptions();
                ResetTrialDisplay();
            }
            catch (Exception error) { TrialError(error); }
        }

        private void TickTrial()
        {
            _trialWindow.Resize(_overlay.rect.size);
            var active = _trial;
            if (active == null || !active.Computing || active.Request.Analysis?.Ready == false ||
                Time.unscaledTimeAsDouble < _trialDue) return;
            try
            {
                if (!TrialStillCurrent()) return;
                active.Advance(request =>
                {
                    P2Runtime.RequireAdoptableSettings(request.Settings);
                    return GalaxySetupHooks.Preview(_owner, _scratch, request, null);
                });
                if (!ReferenceEquals(active, _trial) || !active.Ready || !TrialStillCurrent()) return;
                if (!ScratchMatches(active))
                {
                    TrialError(L("Preview expired. Select again.", "预览已失效，请重新选择。"));
                    return;
                }
                ShowTrialResult();
            }
            catch (Exception error)
            {
                if (ReferenceEquals(active, _trial)) TrialError(error);
            }
        }

        private bool ScratchMatches(DesignerTrial active) =>
            _scratch != null && ReferenceEquals(_scratch.Previewed, active.Request.Settings) &&
            ReferenceEquals(_scratch.PreviewSource, GalaxySetupHooks.ReadDescriptor(_owner)) &&
            !string.IsNullOrEmpty(active.Request.Settings.CentralPreviewFingerprint) &&
            SameTrialEnvironment(_trialEnvironment, _scratch.PreviewDescriptor);

        private void ApplyTrial()
        {
            var active = _trial;
            if (active?.CanApply != true || _trialBefore) return;
            NewGameSettings accepted;
            try
            {
                if (!TrialStillCurrent()) return;
                if (!ScratchMatches(active))
                {
                    TrialError(L("Preview expired. Select again.", "预览已失效，请重新选择。"));
                    return;
                }
                P2Runtime.RequireAdoptableSettings(active.Request.Settings);
                accepted = active.Take(_draft, _previews.Result, _selectedProfile, _selectedRevision);
                if (accepted == null)
                {
                    TrialError(L("Draft changed. Preview again.", "草稿已变化，请重新预览。"));
                    return;
                }
            }
            catch (Exception error) { TrialError(error); return; }

            CloseTrial();
            if (active.Template.HasValue)
            {
                if (_showProfiles) ShowProfiles(false);
                LoadDraft(accepted, null);
                ClearProfilePreview();
                ToggleDesigner();
                SetNotice(L("Template loaded into an unsaved draft. Your files are unchanged.",
                    "模板已载入未保存草稿，原配置文件保持不变。"));
                return;
            }

            _inGalaxy = false;
            _orbitScope = OrbitScope.System;
            _treeOffset = 0;
            _copiedTarget = accepted.Edits.For(active.Destination);
            ApplyDesign(accepted.Edits, select: DesignerTarget.Star(active.Destination));
            SetNotice(L($"Copied to #{active.Destination}. Undo restores the previous design.",
                $"已复制到 #{active.Destination}。撤销一次即可恢复。"));
        }

        private void TrialError(Exception error)
        {
            TitanWorldsPlugin.SafeLogWarning("TW_DESIGN_TRIAL_FAILED " + error);
            string message = error is UserProfileChangedException ? ProfileError(error) :
                error is TitanWorldsGenerationException validation ? FriendlyValidation(validation.Reason) :
                L("Could not verify this design. Select another option or cancel.",
                    "未能验证当前设计，请选择其他方案或取消。");
            TrialError(message);
        }

        private void TrialError(string message)
        {
            DiscardTrial();
            if (_trialWindow == null) return;
            _trialWindow.Message(L("Preview unavailable. See details or select again.",
                "预览不可用。请查看右侧说明，或重新选择。"));
            _trialWindow.Note.text = L("Your draft has not changed.", "当前草稿未改变。");
            _trialWindow.Note.color = DesignerInk.Warning;
            ClearChildren(_trialWindow.Details.content);
            DesignerParagraph(_trialWindow.Details.content, message, DesignerInk.Warning);
        }

        private void DiscardTrial()
        {
            _trial?.Dispose();
            _trial = null;
            _scratch?.ForgetPreview();
            _scratch = null;
            _trialBefore = false;
            _trialModel = null;
            _trialTracks = null;
            _trialWindow?.Chart.Release();
        }

        private void CloseTrial(bool restore = true)
        {
            if (_trialWindow == null && _trialOrigin == null) return;
            DiscardTrial();
            _trialEnvironment = null;
            _trialOrigin = null;
            if (_trialWindow == null) return;
            ClearSelection(_trialWindow.Root);
            Destroy(_trialWindow.Root);
            _trialWindow = null;
            if (restore && IsOpen)
            {
                SwitchDesignerWindow();
                RenderStatus();
            }
        }
    }
}
