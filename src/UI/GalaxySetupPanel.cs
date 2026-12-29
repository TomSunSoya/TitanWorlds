using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using TitanWorlds.Configuration;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel : IDisposable
    {
        private static readonly GenerationMode[] Modes = { GenerationMode.Simple, GenerationMode.Expert, GenerationMode.Master };
        private static readonly Number[] LayoutNumbers = { Number.Bodies, Number.Moons, Number.GasGiants, Number.ParentLimit };
        private static readonly Vector3 LauncherOffset = new Vector3(0, 7);
        private static readonly (string Pattern, string Chinese)[] ValidationTranslations =
        {
            ("at least one terrestrial planet", "请增加总天体数，或减少卫星或气巨星数量，确保至少有一个陆地主行星。"),
            ("nine main-orbit slots", "主行星不能超过 9 个。请增加卫星数或减少总天体数。"),
            ("per-parent capacity", "卫星数超过父体可容纳的总量。请降低卫星数或提高单个父体卫星上限。"),
            ("No weighted combination can place", "请留出一个内侧岩质主行星、第 2 轨道的一颗巨星，以及出生卫星的位置。"),
            ("No weighted combination fits", "当前数量、巨星比例或父体卫星容量无法组成有效星系。请调整范围、权重或容量。"),
            ("No usable Dyson interval", "当前布局没有可用的戴森半径区间。请缩短恒星间距，或将最内行星移远。"),
            ("does not clear the central stars", "最内行星离中心恒星过近，未留出物理包络和临界轨道所需的净空。"),
            ("three times", "外层轨道至少需要达到内层轨道间距的三倍。"),
            ("existing star or orbit", "请选择实际存在的恒星或轨道组编号。"),
            ("only one parent", "每颗恒星或每个轨道组只能归属于一个父组。"),
            ("exactly one root", "层级必须有且只有一个最外层轨道组。"),
            ("without cycles", "所有恒星和轨道组必须处于同一层级中，且不能循环引用。"),
            ("outer orbit must be wider", "请加大外层轨道与内层轨道之间的间距。"),
            ("beyond 50 AU", "某颗恒星可能离重心超过 50 AU，请缩小轨道间距或调整质量权重。"),
            ("did not produce the requested M-class star", "原版生成器未生成所选的 M 型恒星。请更换种子或选择原版光谱。")
        };

        internal enum Number { Seed, Stars, Bodies, Moons, GasGiants, ParentLimit }

        private float _lastOverlayWidth = -1f;
        private float _lastOverlayHeight = -1f;

        private readonly UIGalaxySelect _owner;
        private readonly SetupControls _controls;
        private readonly Func<NewGameSettings> _initialSettings;
        private readonly Func<PreviewRequest, PreviewWork, GalaxySnapshot> _generate;
        private readonly Func<FrozenNewGameSettings, GalaxySnapshot> _probe;
        private readonly Func<FrozenNewGameSettings, bool> _start;
        private readonly UserProfileStore _profiles;
        private readonly PreviewRequests _previews = new PreviewRequests();
        private readonly System.Random _random = new System.Random();
        private readonly Dictionary<Number, string> _numberText = new Dictionary<Number, string>();
        private readonly Dictionary<Number, string> _numberErrors = new Dictionary<Number, string>();
        private readonly bool _zh;
        private readonly RectTransform _launcher;
        private readonly RectTransform _overlay;
        private readonly RectTransform _window;
        private readonly RectTransform _header;
        private readonly RectTransform _splitPanes;
        private readonly RectTransform _profilePanes;
        private readonly ScrollRect _leftScroll;
        private readonly ScrollRect _rightScroll;
        private readonly CanvasGroup _previewContentState;
        private bool _hasRenderedPreview;
        private readonly RectTransform _rightHighlights;
        private readonly RectTransform _rightBar;
        private readonly ScrollRect _profileListScroll;
        private readonly ScrollRect _profileEditorScroll;
        private readonly Button _startButton;
        private readonly Button _retryButton;
        private readonly Text _status;
        private readonly RectTransform _noticeStrip;
        private readonly Text _notice;
        private readonly RectTransform _confirm;
        private readonly Text _confirmPrompt;
        private readonly Button _confirmButton;

        private NewGameSettings _draft;
        private bool _showProfiles;
        private string _selectedProfile;
        private UserProfileRevision _selectedRevision, _browsedRevision;
        private NewGameSettings _browsedSettings;
        private string _browsedProfile;
        private GenerationPreset? _browsedPreset;
        private string _profileName = "";
        private string _previewFailure;
        private Action _confirmedAction;
        private PreviewRequest _requestForNextFrame;
        private long? _previewScheduledAt;
        private long _previewDequeuedAt;
        private PreviewTimings _timingsToLog;
        private string _timingContext;
        private int _previewFrame;
        private bool _starting;
        private int _inputCancelledFrame = -1;

        internal GalaxySetupPanel(UIGalaxySelect owner, Func<NewGameSettings> initialSettings,
            Func<PreviewRequest, PreviewWork, GalaxySnapshot> generate, Func<FrozenNewGameSettings, bool> start,
            Func<FrozenNewGameSettings, GalaxySnapshot> probe)
        {
            _owner = owner;
            _initialSettings = initialSettings;
            _generate = generate;
            _probe = probe ?? throw new ArgumentNullException(nameof(probe));
            _start = start;
            _zh = Localization.CurrentLanguageLCID == 2052;
            _controls = new SetupControls(owner);
            _profiles = new UserProfileStore(Path.Combine(ProfileStore.ConfigDirectory, "user-profiles"));

            Canvas sourceCanvas = owner.startButtonRect.GetComponentInParent<Canvas>().rootCanvas;
            _overlay = SetupControls.Node(sourceCanvas.transform, "Titan Worlds setup modal");
            try
            {
                _overlay.gameObject.SetActive(false);
                SetupControls.Fill(_overlay);
                Canvas canvas = _overlay.gameObject.AddComponent<Canvas>();
                canvas.overrideSorting = true;
                canvas.sortingLayerID = sourceCanvas.sortingLayerID;
                canvas.sortingOrder = 30000;
                _overlay.gameObject.AddComponent<GraphicRaycaster>();
                SetupControls.Background(_overlay, DesignerInk.Backdrop).raycastTarget = true;

                _window = SetupControls.Column(_overlay, "Titan Worlds");
                _window.anchorMin = _window.anchorMax = new Vector2(0.5f, 0.5f);
                _window.anchoredPosition = Vector2.zero;
                _controls.Frame(_window, DspTheme.WindowFill, DspTheme.WindowBorder, chamfered: true);
                _window.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(16, 16, 12, 12);

                _header = SetupControls.Row(_window);
                _header.name = "Setup header";
                SetupControls.Size(_header, 40);

                _splitPanes = BuildSplit("Settings and live preview");
                _leftScroll = SetupControls.Scroll(BuildPane(_splitPanes, "Generation settings", 0.44f));
                RectTransform right = BuildPane(_splitPanes, "Live preview", 0.56f);
                _rightHighlights = SetupControls.Column(right, "Pinned seed highlights", 0);
                _rightBar = SetupControls.Column(right, "Preview navigation", 10);
                _rightScroll = SetupControls.Scroll(right);
                _rightScroll.onValueChanged.AddListener(_ => RefreshSystemRows());
                _previewContentState = _rightScroll.content.gameObject.AddComponent<CanvasGroup>();

                _profilePanes = BuildSplit("User profiles");
                _profileListScroll = SetupControls.Scroll(BuildPane(_profilePanes, "Saved profiles", 0.42f));
                _profileEditorScroll = SetupControls.Scroll(BuildPane(_profilePanes, "Profile editor", 0.58f));
                _profilePanes.gameObject.SetActive(false);

                RectTransform notice = _controls.Card(_window, "Inline notice", accentColor: DspTheme.ActiveBorder, paddingV: 6);
                _noticeStrip = (RectTransform)notice.parent;
                _notice = _controls.Label(notice, "", 16);
                _noticeStrip.gameObject.SetActive(false);

                RectTransform confirm = _controls.Card(_window, "Confirm profile operation", accentColor: DspTheme.AmberBorder,
                    paddingV: 5, spacing: 4);
                _confirm = (RectTransform)confirm.parent;
                RectTransform confirmationActions = SetupControls.Row(confirm);
                LayoutElement confirmationHeight = confirmationActions.GetComponent<LayoutElement>();
                confirmationHeight.preferredHeight = -1;
                confirmationActions.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
                _confirmPrompt = _controls.Label(confirmationActions, "", 16, DspTheme.Amber);
                _confirmPrompt.verticalOverflow = VerticalWrapMode.Overflow;
                _confirmPrompt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
                _confirmButton = _controls.StyledButton(confirmationActions, L("Confirm", "确认"), Confirm, 104,
                    active: true, accentOverride: DspTheme.Amber);
                _controls.StyledButton(confirmationActions, L("Cancel", "取消"), CancelConfirmation, 84);
                _confirm.gameObject.SetActive(false);

                RectTransform footer = SetupControls.Row(_window);
                SetupControls.Size(footer, 44);
                _status = _controls.Label(footer, "", 16, DspTheme.Muted);
                SetupControls.Size(_status.rectTransform, 44);
                _retryButton = _controls.StyledButton(footer, L("Retry", "重试"), SchedulePreview, 88, height: 36,
                    accentOverride: DspTheme.Amber, active: true);
                _retryButton.gameObject.SetActive(false);
                _startButton = _controls.StyledButton(footer, L("Start new game ▶", "开始新游戏 ▶"), Start, 192,
                    height: 44, primary: true, accentOverride: DspTheme.Cyan);

                RectTransform back = owner.backBtnRect;
                _launcher = (RectTransform)_controls.StyledButton(back.parent, "Titan Worlds", Open, 160,
                    height: 35, active: true, accentOverride: DspTheme.Cyan).transform;
                _launcher.anchorMin = back.anchorMin;
                _launcher.anchorMax = _launcher.anchorMin;
                _launcher.pivot = new Vector2(0.5f, 0);
                _launcher.sizeDelta = new Vector2(160, 35);
                _launcher.GetComponent<LayoutElement>().ignoreLayout = true;
                PositionLauncher(back);
            }
            catch
            {
                Destroy(_launcher);
                Destroy(_overlay);
                _controls.Dispose();
                throw;
            }
        }

        private RectTransform BuildSplit(string name)
        {
            RectTransform split = SetupControls.Row(_window);
            split.name = name;
            split.GetComponent<HorizontalLayoutGroup>().spacing = 12;
            LayoutElement height = split.GetComponent<LayoutElement>();
            height.minHeight = height.preferredHeight = 72;
            height.flexibleHeight = 1;
            return split;
        }

        private RectTransform BuildPane(Transform parent, string name, float widthShare)
        {
            RectTransform pane = SetupControls.Column(parent, name, 6);
            pane.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(6, 6, 6, 6);
            _controls.Frame(pane, DspTheme.CardFill, DspTheme.CardBorder, chamfered: true);
            var width = pane.gameObject.AddComponent<LayoutElement>();
            width.minWidth = width.preferredWidth = 0;
            width.flexibleWidth = widthShare;
            return pane;
        }

        internal bool IsOpen => _overlay != null && _overlay.gameObject.activeSelf;

        /// <summary>Returns true while the modal owns input, including the frame in which Escape closes it.</summary>
        internal bool Tick()
        {
            if (_timingsToLog != null && Time.frameCount != _previewFrame)
                LogPreviewTimings(unchecked(Time.frameCount - _previewFrame) == 1
                    ? (double?)Time.unscaledDeltaTime * 1000 : null);
            if (!IsOpen)
            {
                bool launcherVisible = !_owner.uiCombat.active && !_owner.GoalSetting.active;
                if (_launcher.gameObject.activeSelf != launcherVisible) _launcher.gameObject.SetActive(launcherVisible);
                PositionLauncher(_owner.backBtnRect);
                return false;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                VFInput.UseEscape();
                if (_trialWindow != null) { CloseTrial(); return true; }
                if (CancelHunt()) return true;
                GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                if (_inputCancelledFrame == Time.frameCount ||
                    (selected != null && selected.transform.IsChildOf(_overlay) && selected.GetComponent<InputField>() != null))
                    return true; // The native field restores the pre-edit text and deselects itself on Escape.
                if (_confirmedAction != null) CancelConfirmation();
                else if (_showProfiles) ShowProfiles(false);
                else if (EscapeDesigner()) return true;
                else Close();
                return true;
            }

            if (_trialWindow != null) { TickTrial(); return true; }
            UpdateWindowSize();
            RefreshSystemRows();
            ReflowHunter();
            if (_hunt.IsRunning)
            {
                TickHunt();
                return true;
            }
            // Take a debounced request on the main thread, then yield one frame so the
            // pending message is rendered before entering the vanilla generator.
            if (_requestForNextFrame != null)
            {
                PreviewRequest request = _requestForNextFrame;
                if (request.Analysis?.Ready == false) return true;
                _requestForNextFrame = null;
                ComputePreview(request);
            }
            else if (_previews.TryTake(Time.unscaledTimeAsDouble, out PreviewRequest request))
            {
                _requestForNextFrame = request;
                if (_previewScheduledAt.HasValue) _previewDequeuedAt = Stopwatch.GetTimestamp();
                RenderStatus();
                // A previous-result banner is identical for Pending and Computing.
                if (!_hasRenderedPreview) RebuildPreview();
            }
            return true;
        }

        /// <summary>Raised when the panel closes, so its owner forgets the preview.</summary>
        internal Action Closed;

        /// <summary>The settings a press of Start would use now; null while closed, computing or failed.</summary>
        internal bool TryGetStart(out FrozenNewGameSettings settings)
        {
            settings = null;
            return IsOpen && _trialWindow == null && !_showProfiles && _confirmedAction == null &&
                !_transferMoon && !_hunt.IsRunning && _previewFailure == null &&
                (!InDesigner || CurrentDesignerPreview != null && _system != null && !_system.Mismatch) &&
                _previews.TryGetStart(out settings);
        }

        internal void Close()
        {
            if (!IsOpen) return;
            CloseTrial(false);
            Closed?.Invoke();
            CancelHunt();
            _pendingHuntJump = null;
            _revealOnReturn = false;
            ClearSelection(_overlay);
            ClearConfirmation();
            _requestForNextFrame = null;
            _previewScheduledAt = null;
            _previews.Cancel();
            _nav.ClearTarget();
            ClearChildren(_rightHighlights);
            ClearChildren(_rightBar);
            _systemRows = null;
            if (_rightScroll != null && _rightScroll.content != null) ClearChildren(_rightScroll.content);
            _hasRenderedPreview = false;
            _designing = false;
            _selection = _selection.Persistent;
            ReleaseDesignerPreview();
            _desk?.Hide();
            _overlay.gameObject.SetActive(false);
        }

        public void Dispose()
        {
            try { Close(); }
            finally
            {
                // Close can return early if the native selector already hid its overlay.
                CloseTrial(false);
                _previews.Cancel();
                _requestForNextFrame = null;
                _systemRows = null;
                LogPreviewTimings(null);
                Destroy(_launcher);
                Destroy(_overlay);
                _controls.Dispose();
            }
        }

        private void Open()
        {
            if (IsOpen || _owner.uiCombat.active || _owner.GoalSetting.active) return;
            ClearSelection(_owner.transform);
            try
            {
                if (_draft == null)
                {
                    _draft = _initialSettings();
                    _birthWeights = BirthWeightOverrides.FromDraft(_draft);
                    _hasCustomStellarSettings = _draft.Master != null;
                }
                _overlay.gameObject.SetActive(true);
                _showProfiles = false;
                _splitPanes.gameObject.SetActive(true);
                _profilePanes.gameObject.SetActive(false);
                _nav.Reset();
                UpdateWindowSize();
                SetNotice(null);
                SchedulePreview();
                RenderTab();
                RestoreScroll(_leftScroll, 0);
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_OPEN_FAILED " + error);
                Close();
                TitanWorldsRuntime.Enqueue(L("Titan Worlds settings could not open. Reopen the new-game screen and try again.",
                    "无法打开 Titan Worlds 设置。请重新打开新游戏界面并重试。"));
            }
        }

        private void UpdateWindowSize()
        {
            Vector2 size = _overlay.rect.size;
            if (size.x == _lastOverlayWidth && size.y == _lastOverlayHeight) return;
            _lastOverlayWidth = size.x;
            _lastOverlayHeight = size.y;
            float width = Mathf.Max(1f, size.x - 24f);
            float height = Mathf.Max(1f, size.y - 24f);
            int previousColumns = WeightColumns;
            float scale = Mathf.Clamp(Mathf.Min(width / 1180f, height / 760f), 0.52f, 1f);
            _window.localScale = new Vector3(scale, scale, 1f);
            _window.sizeDelta = new Vector2(Mathf.Min(1480f, width / scale), Mathf.Min(920f, height / scale));
            if (InDesigner && _desk != null && _desk.Resize(size, _drawerOpen)) RenderTab();
            if (previousColumns != WeightColumns && _inlineErrors.Count > 0 && !_showProfiles) RenderTab();
        }

        private void PositionLauncher(RectTransform back)
        {
            Vector3 upperEdge = back.TransformPoint(new Vector3(back.rect.center.x, back.rect.yMax));
            Vector3 target = back.parent.InverseTransformPoint(upperEdge) + LauncherOffset;
            Vector3 current = _launcher.localPosition;
            if (current.x != target.x || current.y != target.y || current.z != target.z)
                _launcher.localPosition = target;
        }

        private void ShowProfiles(bool shown)
        {
            if (_showProfiles == shown) return;
            if (shown) CancelHunt();
            ClearSelection(_overlay);
            ClearConfirmation();
            SetNotice(null);
            _showProfiles = shown;
            ClearProfilePreview();
            _splitPanes.gameObject.SetActive(!shown);
            _profilePanes.gameObject.SetActive(shown);
            RenderTab();
            if (!shown)
            {
                RebuildPreview(resetScroll: _revealOnReturn);
                _revealOnReturn = false;
            }
            RenderStatus();
        }

        private void RenderTab()
        {
            _autoThemeLabel = null;
            SwitchDesignerWindow();
            if (InDesigner)
            {
                _hunterDrawer = null;
                _huntActionButton = null;
                _huntStatusLabel = null;
                _systemRows = null;
                _presetChoices = null;
                RenderDesignerWorkspace();
                return;
            }
            RenderHeader();
            if (_showProfiles)
            {
                float listOffset = _profileListScroll.content.anchoredPosition.y;
                float editorOffset = _profileEditorScroll.content.anchoredPosition.y;
                ClearChildren(_profileListScroll.content);
                ClearChildren(_profileEditorScroll.content);
                RenderSavedProfileList(_profileListScroll.content);
                RenderProfiles(_profileEditorScroll.content);
                RestoreScroll(_profileListScroll, listOffset);
                RestoreScroll(_profileEditorScroll, editorOffset);
            }
            else
            {
                float offset = _leftScroll.content.anchoredPosition.y;
                _inlineErrors.Clear();
                _hunterDrawer = null;
                _huntActionButton = null;
                _huntStatusLabel = null;
                ClearChildren(_leftScroll.content);
                RenderSettings(_leftScroll.content);
                RestoreScroll(_leftScroll, offset);
            }
        }

        private static void RestoreScroll(ScrollRect scroll, float offset)
        {
            scroll.StopMovement();
            if (offset <= 0)
            {
                scroll.content.anchoredPosition = Vector2.zero;
                return;
            }
            Canvas.ForceUpdateCanvases();
            float max = Mathf.Max(0, scroll.content.rect.height - scroll.viewport.rect.height);
            scroll.content.anchoredPosition = new Vector2(0, Mathf.Clamp(offset, 0, max));
        }

        private void RenderHeader()
        {
            ClearChildren(_header);
            Text title = _controls.Label(_header, _showProfiles ? L("TITAN WORLDS · Profiles", "TITAN WORLDS · 用户配置") :
                L("TITAN WORLDS · New Galaxy", "TITAN WORLDS · 新星系配置"), 20);
            FlexibleHeaderSlot(title.rectTransform);
            RectTransform modes = SetupControls.Row(_header);
            SetupControls.Size(modes, 40, _draft.VirtualAnchor ? 364 : 402);
            foreach (GenerationMode mode in Modes)
                _controls.StyledButton(modes, ModeLabel(mode), () => ChangeMode(mode), 80,
                    active: mode == _draft.Mode).interactable = !_draft.VirtualAnchor || mode == GenerationMode.Simple;
            if (_draft.VirtualAnchor)
            {
                Text hint = _controls.Label(modes, L("Rogue start\nSimple only", "流浪开局\n仅限简单模式"), 13, DspTheme.Amber);
                SetupControls.Size(hint.rectTransform, 36, 100);
            }
            else
                _controls.StyledButton(modes, L("Designer", "星系设计器"), EnterDesigner, 128,
                    accentOverride: DesignerInk.Amber, active: true);
            RectTransform actions = SetupControls.Row(_header);
            modes.gameObject.SetActive(!_showProfiles);
            // Reserve space for the profile badge and all actions on the minimum canvas.
            SetupControls.Size(actions, 40, (_showProfiles ? 392 : 346) + (_selectedProfile != null ? 150 : 0));
            actions.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleRight;
            if (_selectedProfile != null)
                _controls.Badge(actions, CompactProfileName(_selectedProfile), DspTheme.CardSelectedFill, DspTheme.CardBorder,
                    DspTheme.Cyan, height: 24, minWidth: 126);
            _controls.StyledButton(actions, _showProfiles ? L("← Back to editor", "← 返回编辑") : L("Profiles", "用户配置"),
                () => ShowProfiles(!_showProfiles), _showProfiles ? 150 : 104);
            _controls.StyledButton(actions, L("Compatibility", "兼容性"), CompatibilityUi.Open, 112);
            _controls.StyledButton(actions, L("Close", "关闭面板"), Close, 98);
        }

        private static string CompactProfileName(string name)
        {
            const int budget = 15;
            int end = 0;
            int units = 0;
            TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(name);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                units += element.Length == 1 && element[0] <= 0x7f ? 1 : 2;
                if (units > budget) return name.Substring(0, end) + "…";
                end += element.Length;
            }
            return name;
        }

        private static void FlexibleHeaderSlot(RectTransform rect)
        {
            SetupControls.Size(rect, 40);
            LayoutElement layout = rect.GetComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = 0;
            layout.flexibleWidth = 1;
        }

        private string ModeLabel(GenerationMode mode) => mode switch
        {
            GenerationMode.Master => L("Master", "大师"),
            GenerationMode.Expert => L("Expert", "专家"),
            _ => L("Simple", "简单")
        };

        private void ChangeMode(GenerationMode mode)
        {
            if (_draft.VirtualAnchor && mode != GenerationMode.Simple) return;
            CancelHunt();
            if (_draft.Edits != null && _draft.Mode != mode)
            {
                Ask(DiscardDesignPrompt(_draft.Expanded, _zh), () =>
                {
                    _draft.Edits = null;
                    ClearDesigner();
                    ChangeMode(mode);
                });
                return;
            }
            if (_draft.Mode != mode) ClearDesigner();
            if (_draft.Mode == mode)
            {
                ShowProfiles(false);
                return;
            }
            ClearSelection(_overlay);
            ClearConfirmation();
            SetNotice(null);
            if (mode == GenerationMode.Master)
            {
                _draft.Master ??= MasterDesign.CreateGalacticTemplate(MasterDesign.MinStars);
                PrepareMasterBirthLayout(_draft, _draft.Master);
                _birthWeights.Sync(_draft);
            }
            SwitchVariedOutsideLayout(mode == GenerationMode.Master && _draft.Master?.UsesVariedSurface == true);
            ClearPlanetaryInputs(PlanetaryOutsideKey);
            ClearPlanetaryInputs(PlanetaryBirthKey);
            _draft.Mode = mode;
            ClampStars();
            _nav.Reset();
            ResetPreviewScroll();
            SchedulePreview();
            if (_showProfiles) ShowProfiles(false);
            else RenderTab();
            RestoreScroll(_leftScroll, 0);
        }

        internal static string DiscardDesignPrompt(bool expanded, bool zh) => expanded ?
            (zh ? "切换模式并放弃当前草稿的逐系设计？仍使用扩展生成规则，存档会保留副档。" :
                "Switch modes and discard this draft's system edits? Expanded rules and save sidecars will remain enabled.") :
            (zh ? "切换模式并放弃当前草稿的逐系设计？将按原版规则生成银河。" :
                "Switch modes and discard this draft's system edits? The galaxy will use vanilla generation.");

        private void SchedulePreview()
        {
            CancelHunt();
            ResetPreviewRequest();
            if (ActiveInputError() == null) _previews.Schedule(_draft, Time.unscaledTimeAsDouble);
            RefreshPresetSelection();
            RenderStatus();
            RebuildPreview();
        }

        private void ResetPreviewRequest()
        {
            _pendingFocus = null;
            CloseTrial();
            _designerErrorHost = 0;
            _chartFeedback = null;
            if (!_designing)
            {
                _savedRules = false;
                _savedEdits = null;
            }
            _pendingHuntJump = null;
            _revealOnReturn = false;
            _nav.OnPresetOrSeedChanged();
            _requestForNextFrame = null;
            _previewFailure = null;
            _previewScheduledAt = TitanWorldsPlugin.PreviewTimingEnabled ? (long?)Stopwatch.GetTimestamp() : null;
            _previews.Cancel();
            RefreshAutoThemeLabel();
        }

        internal void RefreshAfterDarkFogChange()
        {
            if (!IsOpen) return;
            SchedulePreview();
            RenderTab();
        }

        private void ComputePreview(PreviewRequest request)
        {
            if (!_previews.IsComputing(request)) return;
            if (_previewScheduledAt.HasValue)
            {
                request.Timing = new PreviewWork { ScheduledAt = _previewScheduledAt.Value, StartedAt = Stopwatch.GetTimestamp() };
                _previewScheduledAt = null;
            }
            PreviewWork work = request.Timing;
            long displayTicks = 0;
            bool succeeded = false;
            try
            {
                if (request.Analysis != null)
                {
                    if (work != null)
                    {
                        work.SuspendedTicks = Stopwatch.GetTimestamp() - work.SuspendedAt;
                        work.BackgroundVerificationTicks = request.Analysis.VerificationTicks;
                        displayTicks = request.Analysis.DisplayTicks;
                    }
                    succeeded = _previews.CompleteAnalysis(request);
                }
                else
                {
                    GalaxySnapshot snapshot = _generate(request, work);
                    if (!_previews.IsComputing(request))
                    {
                        request.Release();
                        return;
                    }
                    if (request.Analysis != null)
                    {
                        if (work != null) work.SuspendedAt = Stopwatch.GetTimestamp();
                        _requestForNextFrame = request;
                        return;
                    }
                    long displayStarted = work == null ? 0 : Stopwatch.GetTimestamp();
                    GalaxyPreview result;
                    try { result = GalaxyPreview.FromSnapshot(snapshot); }
                    finally { if (work != null) displayTicks = Stopwatch.GetTimestamp() - displayStarted; }
                    succeeded = _previews.Complete(request, result);
                }
                if (succeeded && _designing)
                {
                    AcceptDesignerPreview(_previews.Result);
                }
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_PREVIEW_FAILED " + error);
                _designerErrorHost = DesignerEditing.ErrorHost((error as TitanWorldsGenerationException)?.DataPath,
                    _draft.StarCount);
                string reason = request.Settings.Mode == GenerationMode.Master && error is TitanWorldsGenerationException validation &&
                    (validation.Stage == "Master design" || request.Settings.HasEdits || request.Settings.CopyMaster()?.IsCentral == true)
                    ? validation.Reason
                    : L("Preview failed. Change settings or retry.", "预览失败。请调整设置或重试。");
                if (!_previews.Fail(request, reason) && succeeded)
                {
                    _previewFailure = reason;
                    succeeded = false;
                }
            }

            long controlsStarted = work == null ? 0 : Stopwatch.GetTimestamp();
            bool refreshed = false;
            try
            {
                if (succeeded && _pendingHuntJump.HasValue && ReferenceEquals(request, _pendingHuntJump.Value.Request))
                {
                    var target = _pendingHuntJump.Value;
                    SetNotice(L($"Matched seed {request.Settings.Seed} in {target.Attempts} attempts.",
                        $"已命中种子 {request.Settings.Seed}，共扫描 {target.Attempts} 次。"));
                    if (!JumpToHighlight(target.Star, target.Body))
                    {
                        SetNotice(L("The matched system could not be found in the full preview.",
                            "完整预览中未找到命中的星系。"), true);
                        RebuildPreview();
                    }
                }
                else RebuildPreview();
                _pendingHuntJump = null;
                RenderStatus();
                refreshed = true;
            }
            finally
            {
                if (work != null)
                {
                    try
                    {
                        RecordPreviewTimings(request, work, displayTicks, controlsStarted,
                            succeeded && refreshed);
                    }
                    catch (Exception timingError)
                    {
                        _timingsToLog = null;
                        _timingContext = null;
                        TitanWorldsPlugin.SafeLogWarning("TW_PREVIEW_TIMING_FAILED " + timingError);
                    }
                }
            }
        }

        private void RecordPreviewTimings(PreviewRequest request, PreviewWork work,
            long displayTicks, long controlsStarted, bool succeeded)
        {
            long finishedAt = Stopwatch.GetTimestamp();
            _timingsToLog = PreviewTimings.MeasurePhases(work.ScheduledAt, _previewDequeuedAt, work.StartedAt,
                work.TopologyTicks, work.ValidationTicks, displayTicks, finishedAt - controlsStarted,
                finishedAt, Stopwatch.Frequency, work.SuspendedTicks);
            _previewFrame = Time.frameCount;
            _timingContext = FormattableString.Invariant($"frame={_previewFrame} status={(succeeded ? "success" : "failed")} seed={request.Settings.Seed} stars={request.Settings.StarCount} actualStars={_previews.Result?.StarCount ?? 0} expanded={request.Settings.Expanded} tab={(_showProfiles ? "Profiles" : _nav.SubView.ToString())}");
            if (work.SuspendedTicks != 0)
            {
                double scale = 1000.0 / Stopwatch.Frequency;
                double generate = (work.SuspendedAt - work.StartedAt) * scale;
                double apply = (finishedAt - work.SuspendedAt - work.SuspendedTicks) * scale;
                _timingContext += FormattableString.Invariant($" generationMainMs={generate:F3} applyMainMs={apply:F3} backgroundVerifyMs={work.BackgroundVerificationTicks * scale:F3} suspendedMs={work.SuspendedTicks * scale:F3}");
            }
        }

        private void LogPreviewTimings(double? frameMilliseconds)
        {
            if (_timingsToLog == null) return;
            var timing = _timingsToLog.WithUnityFrame(frameMilliseconds);
            _timingsToLog = null;
            TitanWorldsPlugin.SafeLogInfo("TW_PREVIEW_TIMING " + _timingContext + " " + timing.ToLogFields());
            _timingContext = null;
        }

        private void Start()
        {
            if (_trialWindow != null || _previewFailure != null) return;
            if (InDesigner && (_transferMoon || CurrentDesignerPreview == null || _system == null || _system.Mismatch)) return;
            if (_hunt.IsRunning || _starting || _confirmedAction != null || _showProfiles || GalaxySetupHooks.StartsThroughLobby ||
                !_previews.TryGetStart(out FrozenNewGameSettings frozen)) return;
            LegacyGlobalProfileSelection legacy = LegacyGlobalProfileSelectionPatch.ForSelector(_owner);
            if (legacy != null && !legacy.AllowsPanelStart(frozen)) return;
            _starting = true;
            _startButton.interactable = false;
            legacy?.BeginPanelStart();
            try
            {
                if (_start(frozen))
                {
                    if (legacy?.NeedsChoice == true)
                        TitanWorldsPlugin.SafeLogInfo($"TW_LEGACY_PROFILE_REPLACED name={legacy.Name} seed={frozen.Seed} stars={frozen.StarCount}");
                    Close();
                }
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_START_FAILED " + error);
                _previews.Cancel();
                RefreshAutoThemeLabel();
                _nav.ClearTarget();
                _previewFailure = L("Could not start. Check the settings or try again.", "无法开始新游戏。请检查设置或重试。");
                RebuildPreview();
            }
            finally
            {
                legacy?.EndPanelStart();
                _starting = false;
                if (IsOpen) RenderStatus();
            }
        }

        private void RenderStatus()
        {
            if (_hunt.IsRunning)
            {
                _startButton.interactable = false;
                _retryButton.gameObject.SetActive(false);
                UpdateHuntProgress();
                return;
            }
            RenderSetupStatus();
            UpdateDesignerStatus();
        }

        private void RenderSetupStatus()
        {
            if (_huntActionButton != null) _huntActionButton.interactable = CanHunt;
            bool canStart = _previews.TryGetStart(out FrozenNewGameSettings frozen) &&
                _previewFailure == null && _trialWindow == null;
            LegacyGlobalProfileSelection legacy = canStart ? LegacyGlobalProfileSelectionPatch.ForSelector(_owner) : null;
            bool needsLegacyChoice = legacy != null && !legacy.AllowsPanelStart(frozen);
            _startButton.interactable = !_starting && _confirmedAction == null && canStart && !needsLegacyChoice &&
                !GalaxySetupHooks.StartsThroughLobby;
            string inputError = ActiveInputError();
            _status.color = DspTheme.Muted;
            _retryButton.gameObject.SetActive(inputError == null &&
                (_previewFailure != null || _previews.Status == PreviewStatus.Failed));
            if (_showProfiles)
            {
                _startButton.interactable = false;
                _retryButton.gameObject.SetActive(false);
                _status.text = L("Return to the editor to preview your draft and start.", "返回编辑即可预览当前草稿并开局。");
                return;
            }
            if (GalaxySetupHooks.StartsThroughLobby)
            {
                _status.text = L("In a Nebula lobby, close this and use the game's Start: it joins the host's world.", "在 Nebula 大厅中，请关闭此窗口并使用游戏的开始按钮加入主机的世界。");
                return;
            }
            if (inputError != null)
            {
                bool shownAtField = _inlineErrors.Exists(field => field.Label != null &&
                    field.Label.gameObject.activeInHierarchy && field.Label.text == inputError);
                _status.text = shownAtField ? L("Preview paused · check the marked field.", "预览已暂停 · 请检查标注的输入项。") : inputError;
                if (_draft.Mode == GenerationMode.Master && !_showMasterDetails &&
                    !_numberErrors.ContainsKey(Number.Seed) && !_numberErrors.ContainsKey(Number.Stars))
                    _status.text += L(" Open Detailed settings.", " 请打开详细设置。");
                _status.color = DspTheme.Amber;
                return;
            }
            if (_previewFailure != null)
            {
                _status.text = _previewFailure;
                _status.color = DspTheme.Amber;
                return;
            }
            if (needsLegacyChoice)
            {
                _status.text = L("Choose a multiplier preset or ignore the old selection in Settings.",
                    "请在设置里选择倍率预设，或仅本局忽略旧选择。");
                _status.color = DspTheme.Amber;
                return;
            }
            switch (_previews.Status)
            {
                case PreviewStatus.Pending: _status.text = L("Preview pending · waiting for edits…", "预览等待中 · 等待输入结束…"); break;
                case PreviewStatus.Computing: _status.text = L("Computing preview…", "正在计算预览…"); break;
                case PreviewStatus.Succeeded:
                    _status.text = !canStart ? MasterStartMessage(_previews.Result) :
                        L($"● Preview ready · {_previews.Result.StarCount} systems · {_previews.Result.TotalBodies} bodies",
                            $"● 预览就绪 · {_previews.Result.StarCount} 个星系 · {_previews.Result.TotalBodies} 个天体");
                    _status.color = canStart ? DspTheme.Success : DspTheme.Amber;
                    break;
                case PreviewStatus.Failed:
                    _status.text = L("Preview failed · ", "预览失败 · ") + FriendlyValidation(_previews.Error);
                    _status.color = DspTheme.Amber;
                    break;
                default: _status.text = L("No current preview", "尚无当前预览"); break;
            }
        }

        private string Summary(GalaxyPreview result)
        {
            if (result.VirtualAnchor)
                return _zh
                    ? $"{result.StarCount - 1} 颗可见恒星 + 1 个流浪系统 · {result.TotalBodies} 个天体"
                    : $"{result.StarCount - 1} visible stars + 1 rogue system · {result.TotalBodies} bodies";
            if (result.Galactic != null)
            {
                int[] n = result.MultiplicityCounts;
                return _zh
                    ? $"{result.StarCount} 个星系 · {result.PhysicalStars} 颗恒星 · {result.TotalBodies} 个行星天体\n{n[0]} 单星 / {n[1]} 双星 / {n[2]} 三星 / {n[3]} 四星"
                    : $"{result.StarCount} systems · {result.PhysicalStars} stars · {result.TotalBodies} planetary bodies\n{n[0]} single / {n[1]} binary / {n[2]} triple / {n[3]} quadruple";
            }
            string starting = result.Central == null ? "" : CentralSummary(result.Central) + " · ";
            string galaxy = result.Central == null
                ? L($"{result.StarCount} galaxy stars", $"银河 {result.StarCount} 颗恒星")
                : L($"{result.StarCount} galaxy systems", $"银河 {result.StarCount} 个星系");
            return starting + galaxy + (_zh ? $" · {result.TotalBodies} 个天体\n{result.TerrestrialPrimaries} 岩质主行星 / {result.GasGiantBodies} 气态巨星 / {result.IceGiantBodies} 冰巨星 / {result.Moons} 卫星" :
                $" · {result.TotalBodies} bodies\n{result.TerrestrialPrimaries} rocky primaries / {result.GasGiantBodies} gas giants / {result.IceGiantBodies} ice giants / {result.Moons} moons");
        }

        private void RenderProfiles(Transform content)
        {
            if (_browsedSettings != null)
            {
                string title = _browsedPreset.HasValue ? PresetName(_browsedPreset.Value) : _browsedProfile;
                RectTransform detail = _controls.Card(content, "Profile details", title);
                if (_browsedPreset.HasValue) Paragraph(detail, PresetDescription(_browsedPreset.Value, _browsedSettings));
                RenderProfileSummary(detail, _browsedSettings);
                _controls.StyledButton(detail, L("Load into current draft", "载入当前草稿"), () => Ask(
                    L("Replace the entire current draft with ", "将当前整份草稿替换为") + Quote(title) + "?", () =>
                {
                    if (_browsedProfile != null) _profiles.CheckVersion(_browsedProfile, _browsedRevision);
                    LoadDraft(_browsedSettings, _browsedProfile, _browsedRevision);
                    ProfileDone(L("Loaded ", "已加载 ") + Quote(title));
                }), primary: true);
                return;
            }
            RectTransform summary = _controls.Card(content, "Current draft", L("Current draft", "当前草稿"));
            RenderProfileSummary(summary, _draft);
            if (_legacyDesignDetails != null)
            {
                RectTransform legacy = _controls.Card(content, "Legacy radius profile",
                    L("Legacy radius profile", "旧版半径配置"), DspTheme.AmberBorder);
                Paragraph(legacy, _legacyDesignDetails, DspTheme.Amber);
            }
            if (_draft.VirtualAnchor)
            {
                RectTransform restriction = _controls.Card(content, "Rogue start storage",
                    L("Rogue start storage", "流浪开局保存限制"), DspTheme.AmberBorder);
                Paragraph(restriction, VirtualAnchorProfileNotice(), DspTheme.Amber);
            }

            RectTransform editing = _controls.Card(content, "Profile actions", L("Name and actions", "名称与操作"));
            string selected = _selectedProfile;
            if (selected != null) Paragraph(editing, L("Selected", "已选择") + "  ·  " + selected, DspTheme.Cyan);
            InputField profileName = _controls.Input(editing, _profileName, L("Profile name", "配置名称"), 64, text =>
            {
                CancelConfirmation();
                _profileName = text;
            });
            TrackInputCancellation(profileName);
            RenderProfileActions(editing, selected);
        }

        private void RenderProfileSummary(Transform content, NewGameSettings settings)
        {
            Paragraph(content, ModeLabel(settings.Mode) + "  ·  " + L($"Seed {settings.Seed}  ·  {settings.StarCount} systems",
                $"种子 {settings.Seed}  ·  {settings.StarCount} 个星系"), DspTheme.Ink);
            if (settings.VirtualAnchor)
            {
                Paragraph(content, L("Rogue start · vanilla body layout", "流浪开局 · 原版天体布局"));
                return;
            }

            PlanetTree tree = settings.Edits?.For(1)?.Planets;
            if (settings.Edits != null)
            {
                Paragraph(content, L($"Designed systems ({settings.Edits.Hosts.Count}) · ", $"手工设计 {settings.Edits.Hosts.Count} 系 · ") +
                    string.Join(", ", settings.Edits.Hosts.Keys), DspTheme.Cyan);
                Paragraph(content, L("The complete profile includes this galaxy's seed and system edits. Older plugins cannot load these worlds.",
                    "整份配置包含本银河的种子和逐系设计。旧插件不能读取用此配置新建的世界。"), DspTheme.Amber);
            }
            if (tree != null)
                Paragraph(content, L("Birth size · ", "出生尺寸 · ") + BirthSizeValue(tree.Find(tree.BirthKey).Steps), DspTheme.Cyan);
            else if (BirthLayout(settings) is PlanetaryLayout chosen && chosen.UsesBirthSize && chosen.BirthSizeSteps > SizeChoices.MinimumHalfSteps)
                Paragraph(content, L("Birth world size · ", "出生行星尺寸 · ") + BirthSizeValue(chosen.BirthSizeSteps), DspTheme.Cyan);

            if (settings.Mode == GenerationMode.Master)
            {
                int members = settings.Edits?.Stellar(1)?.Members.Length ?? settings.Master?.Stars?.Length ?? 0;
                Paragraph(content, L($"Starting system: {members} stellar members", $"出生系：{members} 个恒星成员"));
                PlanetaryLayout birth = settings.Master?.Stars[0].Layout.PlanetaryLayout;
                if (tree != null) Paragraph(content, L($"Designed bodies · {tree.Nodes.Count}", $"手工设计天体 · {tree.Nodes.Count}"));
                else if (birth != null) RenderSimplePlanetarySummary(content, birth);
            }
            if (!settings.Expanded && settings.Mode != GenerationMode.Master)
                Paragraph(content, L("Vanilla-equivalent body layout", "原版等价天体布局"));
            else if (settings.Expanded || ShowsOutsideLayoutFor(settings))
            {
                Paragraph(content, L("Outside the starting system", "其余星系"), DspTheme.Cyan);
                if (settings.Layout.PlanetaryLayout is PlanetaryLayout layout) RenderSimplePlanetarySummary(content, layout);
                else
                {
                    P2Profile outside = settings.Layout;
                    Paragraph(content, L($"{outside.BodiesPerSystem} bodies · {outside.GasGiantsPerSystem} giants · {outside.MoonsPerSystem} moons per system",
                        $"每系 {outside.BodiesPerSystem} 个天体 · {outside.GasGiantsPerSystem} 个巨星 · {outside.MoonsPerSystem} 颗卫星"));
                }
            }
            Paragraph(content, AstrophysicalRulesLabel((settings.Expanded || settings.Mode == GenerationMode.Master) &&
                settings.AstrophysicalRules == true));
        }

        private void RenderProfileActions(Transform content, string selected)
        {
            RectTransform write = SetupControls.Row(content);
            _controls.StyledButton(write, L("Save as", "另存为"), () => RunProfileAction(SaveAs)).interactable = !_draft.VirtualAnchor;
            _controls.StyledButton(write, L("Save changes", "保存修改"), () => RunProfileAction(() => AskOverwrite(selected)))
                .interactable = selected != null && !_draft.VirtualAnchor;
            _controls.StyledButton(write, L("Rename", "重命名"), () => RunProfileAction(() =>
            {
                string newName = _profileName.Trim();
                if (string.Equals(selected, newName, StringComparison.Ordinal)) return;
                UserProfileRevision revision = ProfileRevision(selected);
                Ask(L("Rename ", "重命名配置 ") + Quote(selected) + L(" to ", " 为 ") + Quote(newName) + "?", () =>
                {
                    _selectedRevision = _profiles.RenameVersioned(selected, newName, revision);
                    _selectedProfile = newName;
                    _profileName = newName;
                    ProfileDone(L("Profile renamed.", "配置已重命名。"));
                });
            })).interactable = selected != null;
            _controls.StyledButton(write, L("Delete", "删除"), () => RunProfileAction(() =>
            {
                UserProfileRevision revision = ProfileRevision(selected);
                Ask(L("Delete profile ", "删除配置 ") + Quote(selected) + "?", () =>
                {
                    _profiles.Delete(selected, revision);
                    _selectedProfile = null;
                    _selectedRevision = null;
                    _savedRules = false;
                    _savedEdits = null;
                    _profileName = "";
                    ProfileDone(L("Profile deleted. Your current draft is still open.", "配置已删除，当前草稿仍保留。"));
                });
            }), accentOverride: DspTheme.Amber).interactable = selected != null;

            RectTransform transfer = SetupControls.Row(content);
            _controls.StyledButton(transfer, L("Import JSON from clipboard", "从剪贴板导入 JSON"), () => RunProfileAction(() =>
            {
                NewGameSettings imported = UserProfileJson.Parse(GUIUtility.systemCopyBuffer);
                RefuseLegacyDesign(imported);
                int count = imported.Edits?.Hosts.Count ?? 0;
                Ask(L($"Replace the entire draft? Seed {imported.Seed} · {imported.StarCount} systems · {count} designed.",
                    $"替换当前整份草稿？种子 {imported.Seed} · {imported.StarCount} 系 · 已设计 {count} 系。"), () =>
                {
                    LoadDraft(imported, null);
                    ProfileDone(L("Imported into the current draft. Use Save as to keep it.", "已导入当前草稿。使用另存为即可保留。"));
                });
            }));
            _controls.StyledButton(transfer, L("Copy JSON to clipboard", "复制 JSON 到剪贴板"), () => RunProfileAction(() =>
            {
                GUIUtility.systemCopyBuffer = UserProfileJson.Serialize(CheckedDraft());
                SetNotice(L("Configuration JSON copied to the clipboard.", "配置 JSON 已复制到剪贴板。"));
            })).interactable = !_draft.VirtualAnchor;
        }

        private void RenderSavedProfileList(Transform content)
        {
            _controls.StyledButton(content, L("Current draft", "当前草稿"),
                () => BrowseProfile(null), active: _browsedSettings == null);
            _controls.StyledButton(content, L("Official system templates…", "官方星系模板…"), BrowseTemplates,
                accentOverride: DesignerInk.Amber).interactable = !_draft.VirtualAnchor;
            RectTransform builtIn = _controls.Card(content, "Built-in preset list", L("Built-in presets", "内置预设"));
            foreach (GenerationPreset preset in GameplayPresets)
            {
                _controls.StyledButton(builtIn, PresetName(preset), () =>
                {
                    var settings = _draft.Clone();
                    settings.Edits = null;
                    settings.Mode = settings.Mode == GenerationMode.Expert ? GenerationMode.Expert : GenerationMode.Simple;
                    settings.VirtualAnchor = false;
                    GenerationPresets.Apply(settings, preset);
                    BrowseProfile(settings, preset: preset);
                }, active: _browsedPreset == preset);
            }
            content = _controls.Card(content, "Saved profile list", L("Saved user profiles", "已保存的用户配置"));
            try
            {
                IReadOnlyList<string> names = _profiles.List();
                if (names.Count == 0) Paragraph(content, L("No saved user profiles yet.", "还没有已保存的用户配置。"));
                foreach (string name in names)
                {
                    _controls.StyledButton(content, name, () => RunProfileAction(() =>
                    {
                        NewGameSettings settings = _profiles.LoadVersioned(name, out var revision);
                        RefuseLegacyDesign(settings);
                        BrowseProfile(settings, name, revision: revision);
                    }), active: string.Equals(name, _browsedProfile, StringComparison.OrdinalIgnoreCase));
                }
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_PROFILE_LIST_FAILED " + error);
                Paragraph(content, L("Could not list profiles. Check that the profile folder is accessible.",
                    "无法读取配置列表。请检查配置目录的访问权限。"), SetupControls.Warning);
            }
        }

        private void BrowseProfile(NewGameSettings settings, string profile = null, GenerationPreset? preset = null,
            UserProfileRevision revision = null)
        {
            ClearConfirmation();
            SetNotice(null);
            _legacyDesignDetails = null;
            _browsedSettings = settings;
            _browsedProfile = profile;
            _browsedRevision = revision;
            _browsedPreset = preset;
            RenderTab();
            RestoreScroll(_profileEditorScroll, 0);
            RenderStatus();
        }

        private void ClearProfilePreview()
        {
            _browsedSettings = null;
            _browsedProfile = null;
            _browsedRevision = null;
            _browsedPreset = null;
        }

        private void SaveAs()
        {
            string name = _profileName.Trim();
            foreach (string existing in _profiles.List())
            {
                if (!string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)) continue;
                AskOverwrite(existing);
                return;
            }
            Save(name);
        }

        private UserProfileRevision ProfileRevision(string name)
        {
            if (!string.Equals(name, _selectedProfile, StringComparison.OrdinalIgnoreCase))
                return _profiles.GetRevision(name);
            _profiles.CheckVersion(_selectedProfile, _selectedRevision);
            return _selectedRevision;
        }

        private void AskOverwrite(string name)
        {
            CheckedDraft();
            UserProfileRevision revision = ProfileRevision(name);
            Ask(L("Overwrite ", "覆盖配置 ") + Quote(name) + "?", () => Save(name, revision));
        }

        private void Save(string name, UserProfileRevision revision = null)
        {
            _selectedRevision = _profiles.SaveVersioned(name, CheckedDraft(), revision);
            _selectedProfile = name;
            _savedRules = true;
            _savedEdits = _draft.Edits;
            _profileName = name;
            ProfileDone(L("Saved ", "已保存 ") + Quote(name));
        }

        private NewGameSettings CheckedDraft()
        {
            string inputError = ActiveInputError();
            if (inputError != null) throw new ArgumentException(inputError);
            _draft.Validate();
            return _draft;
        }

        private void LoadDraft(NewGameSettings settings, string selected, UserProfileRevision revision = null)
        {
            CancelHunt();
            RefuseLegacyDesign(settings);
            ClearDesigner();
            _draft = settings;
            _birthWeights = BirthWeightOverrides.FromDraft(_draft);
            _showMasterDetails = false;
            _variedOutsideLayout = null;
            _ordinaryLayoutBeforeVaried = null;
            _loadedMasterLayout = settings.Mode == GenerationMode.Master;
            _hasCustomStellarSettings = settings.Master != null;
            _birthCountsCustomized = _loadedMasterLayout;
            if (settings.Layout.PlanetaryLayout == null && settings.Master?.UsesVariedSurface == true)
            {
                _variedOutsideLayout = settings.Layout;
                _ordinaryLayoutBeforeVaried = P2Profile.CreateNewGeneration();
                _ordinaryLayoutBeforeVaried.GeneratorVersionStamp = settings.Layout.GeneratorVersionStamp;
            }
            _legacyDesignDetails = null;
            _numberText.Clear();
            _numberErrors.Clear();
            ResetMasterEditor();
            _selectedProfile = selected;
            _selectedRevision = revision;
            _profileName = selected ?? "";
            _nav.Reset();
            SchedulePreview();
            _savedRules = selected != null;
            _savedEdits = _savedRules ? _draft.Edits : null;
        }

        private void ProfileDone(string notice)
        {
            _legacyDesignDetails = null;
            ClearProfilePreview();
            RenderTab();
            RenderStatus();
            SetNotice(notice);
        }

        private void RunProfileAction(Action action)
        {
            CancelConfirmation();
            try { action(); }
            catch (Exception error)
            {
                if (error is LegacyDesignException legacy)
                {
                    ClearProfilePreview();
                    _legacyDesignDetails = legacy.Details;
                    RenderTab();
                    RenderStatus();
                }
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_PROFILE_FAILED " + error);
                SetNotice(ProfileError(error), true);
            }
        }

        private string ProfileError(Exception error)
        {
            if (error is LegacyDesignException legacy) return legacy.Message;
            if (error is TitanWorldsGenerationException validation)
                return FriendlyValidation(validation.Reason) + " " +
                    L("Correct the setting or use a valid Titan Worlds export.", "请修正该设置，或使用有效的 Titan Worlds 导出配置。");
            if (error is UserProfileFormatException format)
            {
                switch (format.Error)
                {
                    case UserProfileFormatError.Empty:
                        return L("No configuration JSON found. Copy a Titan Worlds export and try again.",
                            "没有找到配置 JSON。请复制 Titan Worlds 导出的内容后重试。");
                    case UserProfileFormatError.TooLarge:
                        return L("The configuration is too large. Copy a Titan Worlds export, or move the oversized file out of the profile folder.",
                            "配置过长。请复制 Titan Worlds 导出的内容，或将过大的文件移出用户配置目录。");
                    case UserProfileFormatError.UnsupportedVersion:
                        return L("This configuration version is unsupported. Re-export it with the matching version of Titan Worlds.",
                            "不支持此配置版本。请使用匹配的 Titan Worlds 版本重新导出。");
                    case UserProfileFormatError.WideMasterRetired:
                        return L("Wide multi-star new-game designs are retired. Choose a central multi-star template in Master mode.",
                            "宽距多星已停用。请在大师模式选择中心多星模板。");
                    case UserProfileFormatError.InvalidField:
                        return _zh
                            ? $"配置字段 {format.Field} 缺失或无效。请复制完整导出内容后重试。"
                            : $"Configuration field {format.Field} is missing or invalid. Copy the complete export and try again.";
                    default:
                        return L("Could not read the configuration. Copy the complete, unedited Titan Worlds JSON export and try again.",
                            "无法读取配置。请复制未经修改的完整 Titan Worlds JSON 导出内容后重试。");
                }
            }
            if (error is UserProfileChangedException || error is FileNotFoundException || error is DirectoryNotFoundException)
                return L("Profile changed or removed. Save this draft under a new name or reload the file.",
                    "配置已更改或移除。请将当前草稿另存为新名称，或重新载入文件。");
            if (error is ArgumentException)
                return L("Check the profile name and correct any highlighted settings before trying again.",
                    "请检查配置名称，并修正提示的设置后重试。");
            return L("Profile operation failed. Check file access or choose a different name, then try again.",
                "配置操作失败。请检查文件权限或使用其他名称后重试。");
        }

        private void Ask(string prompt, Action action)
        {
            var edits = _draft.Edits;
            int host = _designHost;
            bool designing = _designing;
            _confirmedAction = () =>
            {
                if (!ReferenceEquals(edits, _draft.Edits) || host != _designHost || designing != _designing) return;
                action();
            };
            _confirmPrompt.text = prompt;
            _confirm.gameObject.SetActive(true);
            _confirmButton.interactable = true;
            RenderStatus();
        }

        private void Confirm()
        {
            Action action = _confirmedAction;
            if (action != null) RunProfileAction(action);
        }

        private void CancelConfirmation()
        {
            ClearConfirmation();
            RenderStatus();
        }

        private void ClearConfirmation()
        {
            _confirmedAction = null;
            _confirm.gameObject.SetActive(false);
            _desk?.Confirm(null);
        }

        private void SetNotice(string text, bool error = false)
        {
            _notice.text = text ?? "";
            _notice.color = error ? DspTheme.Amber : DspTheme.Cyan;
            if (!string.IsNullOrEmpty(text))
                _controls.Frame(_noticeStrip, DspTheme.CardFill, error ? DspTheme.AmberBorder : DspTheme.ActiveBorder,
                    chamfered: true);
            _noticeStrip.gameObject.SetActive(!string.IsNullOrEmpty(text));
            if (InDesigner && !_renderingDesigner) UpdateDesignerStatus();
        }

        private void TrackInputCancellation(InputField input)
        {
            input.onEndEdit.AddListener(_ =>
            {
                if (input.wasCanceled) _inputCancelledFrame = Time.frameCount;
            });
        }

        private void Heading(Transform parent, string text) => _controls.Label(parent, text, 18, SetupControls.Accent);
        private void Paragraph(Transform parent, string text, Color? color = null) =>
            _controls.Label(parent, text, 17, color ?? SetupControls.Muted);

        private string FriendlyValidation(string message)
        {
            if (!_zh || message == null) return message;
            foreach ((string pattern, string chinese) in ValidationTranslations)
                if (message.Contains(pattern)) return chinese;
            return message;
        }

        private string L(string english, string chinese) => _zh ? chinese : english;
        private static string Quote(string value) => "“" + value + "”";

        private static void ClearSelection(Transform root)
        {
            EventSystem system = EventSystem.current;
            GameObject selected = system != null ? system.currentSelectedGameObject : null;
            if (selected != null && selected.transform.IsChildOf(root)) system.SetSelectedGameObject(null);
        }

        private static void ClearChildren(Transform root)
        {
            ClearSelection(root);
            for (int i = root.childCount - 1; i >= 0; i--)
            {
                Transform child = root.GetChild(i);
                Destroy(child);
                child.SetParent(null, false);
            }
        }

        private static void Destroy(Component component)
        {
            if (component == null) return;
            component.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(component.gameObject);
        }
    }
}
