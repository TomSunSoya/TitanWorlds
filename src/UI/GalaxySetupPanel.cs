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

        private enum Tab { Settings, Preview, Profiles }
        internal enum Number { Seed, Stars, Bodies, Moons, GasGiants, ParentLimit }

        private float _lastOverlayWidth = -1f;
        private float _lastOverlayHeight = -1f;

        private readonly UIGalaxySelect _owner;
        private readonly SetupControls _controls;
        private readonly Func<NewGameSettings> _initialSettings;
        private readonly Func<FrozenNewGameSettings, PreviewWork, GalaxySnapshot> _generate;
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
        private readonly ScrollRect _scroll;
        private readonly Button[] _tabs = new Button[3];
        private readonly Button _startButton;
        private readonly Text _status;
        private readonly Text _notice;
        private readonly RectTransform _confirm;
        private readonly Text _confirmPrompt;
        private readonly Button _confirmButton;

        private NewGameSettings _draft;
        private Tab _tab;
        private int _systemIndex;
        private string _selectedProfile;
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
            Func<FrozenNewGameSettings, PreviewWork, GalaxySnapshot> generate, Func<FrozenNewGameSettings, bool> start)
        {
            _owner = owner;
            _initialSettings = initialSettings;
            _generate = generate;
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
                SetupControls.Background(_overlay, new Color(0.009f, 0.022f, 0.034f, 0.83f));

                _window = SetupControls.Column(_overlay, "Titan Worlds");
                SetupControls.Background(_window, SetupControls.Panel);
                _window.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(20, 20, 16, 14);

                RectTransform titleRow = SetupControls.Row(_window);
                Text title = _controls.Label(titleRow, "Titan Worlds  ·  " + L("New galaxy", "新星系"), 20);
                title.verticalOverflow = VerticalWrapMode.Overflow;
                SetupControls.Size(title.rectTransform, 34);
                _controls.Button(titleRow, L("Back", "返回"), Close, 90);

                RectTransform tabs = SetupControls.Row(_window);
                _tabs[0] = _controls.Button(tabs, L("Settings", "生成设置"), () => SwitchTab(Tab.Settings));
                _tabs[1] = _controls.Button(tabs, L("Preview", "预览"), () => SwitchTab(Tab.Preview));
                _tabs[2] = _controls.Button(tabs, L("Profiles", "用户配置"), () => SwitchTab(Tab.Profiles));

                _scroll = SetupControls.Scroll(_window);

                _notice = _controls.Label(_window, "", 16, SetupControls.Accent);
                _notice.gameObject.SetActive(false);
                _confirm = SetupControls.Column(_window, "Confirm profile operation", 5);
                _confirmPrompt = _controls.Label(_confirm, "", 16, SetupControls.Warning);
                RectTransform confirmationActions = SetupControls.Row(_confirm);
                _confirmButton = _controls.Button(confirmationActions, L("Confirm", "确认"), Confirm);
                _controls.Button(confirmationActions, L("Cancel", "取消"), CancelConfirmation);
                _confirm.gameObject.SetActive(false);

                RectTransform footer = SetupControls.Row(_window);
                SetupControls.Size(footer, 51);
                _status = _controls.Label(footer, "", 16, SetupControls.Muted);
                SetupControls.Size(_status.rectTransform, 51);
                _startButton = _controls.Button(footer, L("Start new game", "开始新游戏"), Start, 142);
                SetupControls.Emphasize(_startButton);

                RectTransform back = owner.backBtnRect;
                _launcher = (RectTransform)_controls.Button(back.parent, "Titan Worlds", Open).transform;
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
                throw;
            }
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
                GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                if (_inputCancelledFrame == Time.frameCount ||
                    (selected != null && selected.transform.IsChildOf(_overlay) && selected.GetComponent<InputField>() != null))
                    return true; // The native field restores the pre-edit text and deselects itself on Escape.
                if (_confirmedAction != null) CancelConfirmation();
                else Close();
                return true;
            }

            UpdateWindowSize();
            // Take a debounced request on the main thread, then yield one frame so the
            // pending message is rendered before entering the vanilla generator.
            if (_requestForNextFrame != null)
            {
                PreviewRequest request = _requestForNextFrame;
                _requestForNextFrame = null;
                ComputePreview(request);
            }
            else if (_previews.TryTake(Time.unscaledTimeAsDouble, out PreviewRequest request))
            {
                _requestForNextFrame = request;
                if (_previewScheduledAt.HasValue) _previewDequeuedAt = Stopwatch.GetTimestamp();
                RenderStatus();
            }
            return true;
        }

        internal void Close()
        {
            if (!IsOpen) return;
            ClearSelection(_overlay);
            ClearConfirmation();
            _requestForNextFrame = null;
            _previewScheduledAt = null;
            _previews.Cancel();
            _overlay.gameObject.SetActive(false);
        }

        public void Dispose()
        {
            try { Close(); }
            finally
            {
                LogPreviewTimings(null);
                Destroy(_launcher);
                Destroy(_overlay);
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
                    _hasCustomStellarSettings = _draft.Master != null;
                }
                _overlay.gameObject.SetActive(true);
                UpdateWindowSize();
                SetNotice(null);
                SchedulePreview();
                SwitchTab(Tab.Settings);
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
            float scale = Mathf.Clamp(Mathf.Min((size.x - 16f) / 610f, (size.y - 16f) / 460f), 0.45f, 1f);
            _window.localScale = new Vector3(scale, scale, 1f);
            _window.sizeDelta = new Vector2(Mathf.Min(940f, (size.x - 16f) / scale),
                Mathf.Min(770f, (size.y - 16f) / scale));
        }

        private void PositionLauncher(RectTransform back)
        {
            Vector3 upperEdge = back.TransformPoint(new Vector3(back.rect.center.x, back.rect.yMax));
            Vector3 target = back.parent.InverseTransformPoint(upperEdge) + LauncherOffset;
            Vector3 current = _launcher.localPosition;
            if (current.x != target.x || current.y != target.y || current.z != target.z)
                _launcher.localPosition = target;
        }

        private void SwitchTab(Tab tab)
        {
            ClearSelection(_overlay);
            ClearConfirmation();
            SetNotice(null);
            _tab = tab;
            RenderTab();
            RenderStatus();
        }

        private void RenderTab()
        {
            for (int i = 0; i < _tabs.Length; i++) SetupControls.Choice(_tabs[i], i == (int)_tab);
            foreach (Transform child in _scroll.content) Destroy(child);
            switch (_tab)
            {
                case Tab.Settings: RenderSettings(_scroll.content); break;
                case Tab.Preview: RenderPreview(_scroll.content); break;
                case Tab.Profiles: RenderProfiles(_scroll.content); break;
            }
            _scroll.StopMovement();
            _scroll.verticalNormalizedPosition = 1;
        }

        private void RenderSettings(Transform content)
        {
            RenderLegacyPrompt(content);
            RenderModeSelector(content);

            if (_draft.Mode == GenerationMode.Simple) RenderVirtualAnchorSettings(content);
            if (_draft.Mode == GenerationMode.Master)
            {
                RenderMasterSettings(content);
                return;
            }
            if (!_draft.VirtualAnchor) RenderPresets(content);

            RenderSeedAndStarFields(content, _draft.VirtualAnchor
                ? L("Systems including the rogue start", "系统数（含流浪出生系统）")
                : L("Stars in galaxy", "星系恒星数"));

            if (_draft.VirtualAnchor) return;
            if (!_draft.Expanded)
            {
                Paragraph(content, L("Vanilla generates the body counts, sizes and orbits. Select an expanded preset to edit these values.",
                    "天体数量、尺寸和轨道由原版生成。选择扩展预设即可调整这些参数。"));
                return;
            }
            RenderAstrophysicalRules(content);
            RenderExpandedSettings(content);
        }

        private void RenderAstrophysicalRules(Transform content)
        {
            bool enabled = _draft.AstrophysicalRules == true;
            Button toggle = _controls.Button(content, AstrophysicalRulesLabel(enabled), () =>
            {
                ToggleAstrophysicalRulesInputs(_draft, _masterNumberText, _masterNumberErrors);
                SchedulePreview();
                RenderTab();
            });
            SetupControls.Choice(toggle, enabled);
            toggle.interactable = _draft.Layout.UsesSizeMultipliers;
        }

        private string AstrophysicalRulesLabel(bool enabled) =>
            L("Astrophysical rules", "天体物理规则") + " · " + (enabled ? L("On", "开启") : L("Off", "关闭"));

        private void RenderLegacyPrompt(Transform content)
        {
            LegacyGlobalProfileSelection legacy = LegacyGlobalProfileSelectionPatch.ForSelector(_owner);
            if (legacy?.NeedsChoice != true) return;
            Paragraph(content, legacy.Message(_zh), SetupControls.Warning);
            _controls.Button(content, L("Ignore old selection for this game", "仅本局忽略旧选择"), () =>
            {
                legacy.Ignore();
                TitanWorldsPlugin.SafeLogInfo("TW_LEGACY_PROFILE_IGNORED name=" + legacy.Name);
                RenderTab();
                SetNotice(L("Legacy selection ignored for this game. The profile file was kept.",
                    "本局已忽略旧选择，配置文件已保留。"));
                RenderStatus();
            });
        }

        private void RenderModeSelector(Transform content)
        {
            RectTransform modes = SetupControls.Row(content);
            foreach (GenerationMode mode in Modes)
            {
                string label = mode == GenerationMode.Master ? L("Master", "大师") :
                    mode == GenerationMode.Simple ? L("Simple", "简单") : L("Expert", "专家");
                Button button = _controls.Button(modes, label, () =>
                {
                    if (mode == GenerationMode.Master && _draft.Master == null)
                    {
                        _draft.Master = MasterDesign.CreateGalacticTemplate(MasterDesign.MinStars);
                        if (_draft.Layout.PlanetaryLayout != null)
                            _draft.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(_draft.Layout.PlanetaryLayout.RandomizeAllSizes);
                    }
                    SwitchVariedOutsideLayout(mode == GenerationMode.Master && _draft.Master?.UsesVariedSurface == true);
                    if (_draft.Mode != mode)
                    {
                        ClearPlanetaryInputs(PlanetaryOutsideKey);
                        ClearPlanetaryInputs(PlanetaryBirthKey);
                    }
                    _draft.Mode = mode;
                    _systemIndex = 0;
                    SchedulePreview();
                    RenderTab();
                });
                SetupControls.Choice(button, _draft.Mode == mode);
                button.interactable = !_draft.VirtualAnchor || mode == GenerationMode.Simple;
            }
        }

        private void RenderPresets(Transform content)
        {
            Heading(content, L("Presets", "内置预设"));
            RectTransform presets = SetupControls.Row(content);
            Preset(presets, GenerationPreset.Vanilla, L("Vanilla equivalent", "原版等价"));
            Preset(presets, GenerationPreset.MorePlanets, L("More planets", "更多行星"));
            Preset(presets, GenerationPreset.LargeWorlds, L("Large worlds", "大型世界"));
            Preset(presets, GenerationPreset.MoonRich, L("Moon-rich", "卫星丰富"));
            Preset(presets, GenerationPreset.Mixed, L("Mixed", "混合配置"));
        }

        private void RenderSeedAndStarFields(Transform content, string starCountLabel)
        {
            NumberField(content, Number.Seed, L("Galaxy seed", "星系种子"), 0, NewGameSettings.MaxSeed,
                _draft.Seed, value => _draft.Seed = value, L("Random", "随机"), ChangeSeed);
            NumberField(content, Number.Stars, starCountLabel,
                NewGameSettings.MinStarCount, NewGameSettings.MaxStarCount, _draft.StarCount,
                value => _draft.StarCount = value);
        }

        private void RenderExpandedSettings(Transform content)
        {
            P2Profile layout = _draft.Layout;
            if (layout.PlanetaryLayout != null)
            {
                if (layout.PlanetaryLayout.RandomizeAllSizes)
                {
                    Heading(content, L("Planet counts and sizes", "行星数量与尺寸"));
                    Paragraph(content, L("Counts and moon placement apply outside the starting system. Use Master to set them for the starting system.",
                        "数量和卫星分配仅作用于出生系以外的星系。大师模式可单独设置出生系。"));
                    Paragraph(content, L("Rocky and giant size weights apply galaxy-wide. The starting moon stays at 1×.",
                        "岩质天体和巨行星的尺寸权重适用于全银河。出生卫星固定为 1×。"));
                }
                else
                {
                    Heading(content, L("Planets outside the starting system", "出生系以外的行星"));
                    Paragraph(content, L("Use Master to edit the starting system.", "大师模式可编辑出生系。"));
                }
                if (_draft.Mode == GenerationMode.Simple) RenderSimplePlanetarySummary(content, layout.PlanetaryLayout);
                else RenderPlanetaryLayout(content, layout.PlanetaryLayout, birth: false);
                return;
            }
            NumberField(content, Number.Bodies, L("Total bodies per system", "每系总天体数"),
                P2Profile.MinimumBodies, P2Profile.MaximumBodies, layout.BodiesPerSystem,
                value => layout.BodiesPerSystem = value);
            Paragraph(content, L("Total includes rocky primaries, gas giants, ice giants and moons. Counts are fixed per system.",
                "总数包含岩质主行星、气态巨星、冰巨星和卫星。每个恒星系统使用固定数量。"));
            RenderLayoutSizeChoices(content, layout, RenderTab, _draft.AstrophysicalRules == true);
            NumberField(content, Number.Moons, L("Moons per system", "每系卫星数"), 1,
                P2Profile.MaximumBodies - P2Profile.MinimumGasGiants - 1, layout.MoonsPerSystem,
                value => layout.MoonsPerSystem = value);
            if (_draft.Mode == GenerationMode.Simple)
            {
                Paragraph(content, L("Gas / ice giants per system", "每系气态／冰巨星数") + "  " + layout.GasGiantsPerSystem +
                    "   ·   " + L("Giant size", "巨星尺寸") + "  " + SizeMultiplierLabel(layout.GiantSizeSteps) +
                    "   ·   " + L("Moons per parent limit", "单个父体卫星上限") + "  " + layout.MaxMoonsPerParent);
                return;
            }

            NumberField(content, Number.GasGiants, L("Gas / ice giants per system", "每系气态／冰巨星数"),
                P2Profile.MinimumGasGiants, P2Profile.MaximumGasGiants, layout.GasGiantsPerSystem,
                value => layout.GasGiantsPerSystem = value);
            NumberField(content, Number.ParentLimit, L("Moons per parent limit", "单个父体卫星上限"),
                1, P2Profile.MaximumMoonsPerParent, layout.MaxMoonsPerParent,
                value => layout.MaxMoonsPerParent = value);
        }

        private void Preset(Transform row, GenerationPreset preset, string label)
        {
            _controls.Button(row, label, () =>
            {
                ApplyPresetInputs(_draft, preset, _numberText, _numberErrors, _masterNumberText, _masterNumberErrors);
                _expandedPlanetaryWeights.Clear();
                _legacyDesignDetails = null;
                _selectedProfile = null;
                _profileName = "";
                SchedulePreview();
                RenderTab();
            });
        }

        private void ChangeSeed()
        {
            _draft.Seed = _random.Next(NewGameSettings.MaxSeed + 1);
            _numberText.Remove(Number.Seed);
            _numberErrors.Remove(Number.Seed);
            SchedulePreview();
            RenderTab();
        }

        private void NumberField(Transform parent, Number number, string label, int min, int max,
            int value, Action<int> set, string sideAction = null, Action action = null)
        {
            string range = min + "–" + max;
            if (!_numberText.TryGetValue(number, out string shown)) shown = value.ToString(CultureInfo.InvariantCulture);
            RectTransform row = BuildNumberRow(parent, label, range, shown, 12, 122, text =>
            {
                _numberText[number] = text;
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) &&
                    parsed >= min && parsed <= max)
                {
                    CommitLayoutNumberEdit(number, parsed, set, _ordinaryLayoutBeforeVaried == null,
                        _numberErrors, _masterNumberText, _masterNumberErrors);
                }
                else
                {
                    _numberErrors[number] = _zh ? label + "：请输入 " + range + " 的整数。" :
                        label + " requires a whole number from " + min + " to " + max + ".";
                }
                SchedulePreview();
            });
            if (action != null) _controls.Button(row, sideAction, action, 86);
        }

        private RectTransform BuildNumberRow(Transform parent, string label, string range, string shown,
            int characterLimit, float inputWidth, Action<string> onChange)
        {
            RectTransform row = SetupControls.Row(parent);
            Text caption = _controls.Label(row, label + "  (" + range + ")");
            SetupControls.Size(caption.rectTransform, 34);
            InputField input = _controls.Input(row, shown, range, characterLimit, onChange);
            TrackInputCancellation(input);
            SetupControls.Size((RectTransform)input.transform, 34, inputWidth);
            return row;
        }

        private void SchedulePreview()
        {
            _requestForNextFrame = null;
            _previewFailure = null;
            _previewScheduledAt = TitanWorldsPlugin.PreviewTimingEnabled ? (long?)Stopwatch.GetTimestamp() : null;
            _previews.Cancel();
            if (ActiveInputError() == null) _previews.Schedule(_draft, Time.unscaledTimeAsDouble);
            RenderStatus();
        }

        internal void RefreshAfterDarkFogChange()
        {
            if (!IsOpen) return;
            SchedulePreview();
            RenderTab();
        }

        private void ComputePreview(PreviewRequest request)
        {
            long? scheduledAt = _previewScheduledAt;
            _previewScheduledAt = null;
            var work = scheduledAt.HasValue ? new PreviewWork() : null;
            long startedAt = work == null ? 0 : Stopwatch.GetTimestamp();
            long displayTicks = 0;
            bool succeeded = false;
            try
            {
                GalaxySnapshot snapshot = _generate(request.Settings, work);
                long displayStarted = work == null ? 0 : Stopwatch.GetTimestamp();
                GalaxyPreview result;
                try { result = GalaxyPreview.FromSnapshot(snapshot); }
                finally { if (work != null) displayTicks = Stopwatch.GetTimestamp() - displayStarted; }
                succeeded = _previews.Complete(request, result);
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_PREVIEW_FAILED " + error);
                string reason = request.Settings.Mode == GenerationMode.Master && error is TitanWorldsGenerationException validation &&
                    (validation.Stage == "Master design" || request.Settings.CopyMaster()?.IsCentral == true)
                    ? validation.Reason
                    : L("Preview failed. Change settings or retry.", "预览失败。请调整设置或重试。");
                _previews.Fail(request, reason);
            }

            long controlsStarted = work == null ? 0 : Stopwatch.GetTimestamp();
            bool refreshed = false;
            try
            {
                if (_tab == Tab.Preview) RenderTab();
                RenderStatus();
                refreshed = true;
            }
            finally
            {
                if (work != null)
                {
                    try
                    {
                        RecordPreviewTimings(request, scheduledAt.Value, startedAt, work, displayTicks, controlsStarted,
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

        private void RecordPreviewTimings(PreviewRequest request, long scheduledAt, long startedAt,
            PreviewWork work, long displayTicks, long controlsStarted, bool succeeded)
        {
            long finishedAt = Stopwatch.GetTimestamp();
            _timingsToLog = PreviewTimings.Measure(scheduledAt, _previewDequeuedAt, startedAt,
                work.TopologyTicks, work.ValidationTicks, displayTicks, finishedAt - controlsStarted,
                finishedAt, Stopwatch.Frequency);
            _previewFrame = Time.frameCount;
            _timingContext = FormattableString.Invariant($"frame={_previewFrame} status={(succeeded ? "success" : "failed")} seed={request.Settings.Seed} stars={request.Settings.StarCount} actualStars={_previews.Result?.StarCount ?? 0} expanded={request.Settings.Expanded} tab={_tab}");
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
            if (_starting || _confirmedAction != null || !_previews.TryGetStart(out FrozenNewGameSettings frozen)) return;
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
                _previewFailure = L("Could not start. Check the settings or try again.", "无法开始新游戏。请检查设置或重试。");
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
            bool canStart = _previews.TryGetStart(out FrozenNewGameSettings frozen);
            LegacyGlobalProfileSelection legacy = canStart ? LegacyGlobalProfileSelectionPatch.ForSelector(_owner) : null;
            bool needsLegacyChoice = legacy != null && !legacy.AllowsPanelStart(frozen);
            _startButton.interactable = !_starting && _confirmedAction == null && canStart && !needsLegacyChoice;
            _status.color = SetupControls.Muted;
            string inputError = ActiveInputError();
            if (inputError != null)
            {
                _status.text = inputError;
                if (_draft.Mode == GenerationMode.Master && !_showMasterDetails &&
                    !_numberErrors.ContainsKey(Number.Seed) && !_numberErrors.ContainsKey(Number.Stars))
                    _status.text += L(" Open Detailed settings.", " 请打开详细设置。");
                _status.color = SetupControls.Warning;
                return;
            }
            if (_previewFailure != null)
            {
                _status.text = _previewFailure;
                _status.color = SetupControls.Warning;
                return;
            }
            if (needsLegacyChoice)
            {
                _status.text = L("Choose a multiplier preset or ignore the old selection in Settings.",
                    "请在设置里选择倍率预设，或仅本局忽略旧选择。");
                _status.color = SetupControls.Warning;
                return;
            }
            switch (_previews.Status)
            {
                case PreviewStatus.Pending: _status.text = L("Waiting for edits…", "等待输入结束…"); break;
                case PreviewStatus.Computing: _status.text = L("Computing preview…", "正在计算预览…"); break;
                case PreviewStatus.Succeeded:
                    _status.text = !canStart ? MasterStartMessage(_previews.Result) :
                        _tab == Tab.Preview ? "" : L($"{_previews.Result.StarCount} systems · {_previews.Result.TotalBodies} bodies",
                            $"{_previews.Result.StarCount} 个星系 · {_previews.Result.TotalBodies} 个天体");
                    _status.color = canStart ? SetupControls.Accent : SetupControls.Warning;
                    break;
                case PreviewStatus.Failed:
                    _status.text = FriendlyValidation(_previews.Error);
                    _status.color = SetupControls.Warning;
                    break;
                default: _status.text = ""; break;
            }
        }

        private void RenderPreview(Transform content)
        {
            GalaxyPreview result = _previews.Result;
            if (result == null)
            {
                Paragraph(content, L("A preview will appear here when the settings pass validation.", "设置通过校验后，预览会显示在这里。"));
                _controls.Button(content, L("Refresh preview", "重新计算预览"), () =>
                {
                    SchedulePreview();
                    RenderTab();
                });
                return;
            }

            Heading(content, Summary(result));
            if (result.VirtualAnchor) RenderVirtualAnchorPreview(content);
            if (result.Expanded) Paragraph(content, AstrophysicalRulesLabel(result.UsesAstrophysicalRules));
            RenderCategorySizes(content, result);
            MasterDesign master = result.CopyMaster();
            if (master != null && result.Galactic == null) RenderMasterPreview(content, result);
            if (result.Systems.Count == 0) return;
            SystemPreview system = RenderSystemPager(content, result, master != null);
            if (result.Galactic != null) RenderGalacticSystemPreview(content, result, system.StarId);
            if (result.UsesAstrophysicalRules || result.UsesNaturalLayout || master?.UsesVariedSurface == true)
                RenderRockySizeDistribution(content, system);
            if (system.Astrophysical != null) RenderStellarEvolution(content, system);
            RenderSystemBodies(content, result, system);
        }

        private SystemPreview RenderSystemPager(Transform content, GalaxyPreview result, bool hasMaster)
        {
            _systemIndex = Mathf.Clamp(_systemIndex, 0, result.Systems.Count - 1);
            SystemPreview system = result.Systems[_systemIndex];
            RectTransform pager = SetupControls.Row(content);
            _controls.Button(pager, L("Previous system", "上一恒星系"), () => ShowSystem(_systemIndex - 1), 136)
                .interactable = _systemIndex > 0;
            string systemType = hasMaster ? L("Host star", "宿主恒星") : L("System", "恒星系");
            Text systemLabel = _controls.Label(pager, result.VirtualAnchor && system.StarId == 1
                ? L("Rogue system · virtual anchor", "流浪系统 · 虚拟锚点")
                : systemType + " " + system.StarId + " / " + result.Systems.Count);
            SetupControls.Size(systemLabel.rectTransform, 34);
            systemLabel.alignment = TextAnchor.MiddleCenter;
            _controls.Button(pager, L("Next system", "下一恒星系"), () => ShowSystem(_systemIndex + 1), 136)
                .interactable = _systemIndex < result.Systems.Count - 1;
            return system;
        }

        private void RenderSystemBodies(Transform content, GalaxyPreview result, SystemPreview system)
        {
            Heading(content, L($"Generated layout · {system.Bodies.Count} bodies", $"实际布局 · {system.Bodies.Count} 个天体"));
            Paragraph(content, L($"{system.RockyPrimaries} rocky primaries · {system.Giants} gas / ice giants · {system.Moons} moons",
                $"{system.RockyPrimaries} 颗岩质主行星 · {system.Giants} 颗气态／冰巨星 · {system.Moons} 颗卫星"));
            Paragraph(content, result.VirtualAnchor && system.StarId == 1
                ? L("Moon distances are relative to their parent. Other orbits retain a stationary virtual anchor for ownership and navigation.",
                    "卫星距离相对于父天体。其他轨道保留静止虚拟锚点，用于归属和导航。")
                : result.Galactic != null && result.Galactic.ForHost(system.StarId).Count > 1
                    ? L("Primary orbits are measured from the system's barycenter. Moon orbits are measured from their parent.",
                        "主行星轨道以星系重心为起点，卫星轨道以父天体为起点。")
                    : L("Moon orbit distances are relative to their parent. Primary orbit distances are relative to their star.",
                        "卫星轨道距离相对于父天体。主行星轨道距离相对于恒星。"));
            foreach (OrbitPreview body in system.Bodies)
            {
                string bodyType = BodySizeLabel(body.SizeCategory, body.IsMoon);
                int childMoons = system.MoonsOf(body.Id);
                string moons = body.IsMoon ? "  ·  " + L("Parent #", "父天体 #") + body.ParentId +
                    "  ·  " + L("Inclination ", "倾角 ") + body.Inclination.ToString("0.##", CultureInfo.InvariantCulture) + "°" :
                    childMoons > 0 ? "  ·  " + L($"Moons {childMoons}", $"卫星 {childMoons}") : "";
                string birth = body.IsBirth ? "  ·  " + L("Starting world", "出生天体") : "";
                string wind = result.UsesAstrophysicalRules && !body.IsGas
                    ? "  ·  " + L("Wind", "风能") + " " + body.WindStrength.ToString("0.##%", CultureInfo.InvariantCulture)
                    : "";
                Paragraph(content, "#" + body.Id + "  " + bodyType + "  ·  " + L("Radius", "半径") + " " +
                    body.Radius.ToString("0.##", CultureInfo.InvariantCulture) +
                    (body.SizeMultiplier.HasValue ? " (" + body.SizeMultiplier.Value.ToString("0.#", CultureInfo.InvariantCulture) + "×)" : "") +
                    "  ·  " + L("Orbit", "轨道") + " " + body.OrbitIndex +
                    "  (" + body.OrbitRadius.ToString("0.###", CultureInfo.InvariantCulture) + ")" + moons + birth + wind);
            }
        }

        private void ShowSystem(int index)
        {
            _systemIndex = index;
            RenderTab();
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
            Heading(content, L("Saved new-game configurations", "已保存的新游戏配置"));
            if (_legacyDesignDetails != null) Paragraph(content, _legacyDesignDetails, SetupControls.Warning);
            Paragraph(content, L("Presets are read-only. Use Save as to keep an edited preset or imported configuration.",
                "内置预设为只读。编辑预设或导入配置后，可使用另存为。"));
            if (_draft.VirtualAnchor) Paragraph(content, VirtualAnchorProfileNotice(), SetupControls.Warning);
            string selected = _selectedProfile;
            if (selected != null) Paragraph(content, L("Selected", "已选择") + "  ·  " + selected, SetupControls.Accent);
            InputField profileName = _controls.Input(content, _profileName, L("Profile name", "配置名称"), 64, text =>
            {
                CancelConfirmation();
                _profileName = text;
            });
            TrackInputCancellation(profileName);
            RenderProfileActions(content, selected);
            RenderSavedProfileList(content);
        }

        private void RenderProfileActions(Transform content, string selected)
        {
            RectTransform write = SetupControls.Row(content);
            _controls.Button(write, L("Save as", "另存为"), () => RunProfileAction(SaveAs)).interactable = !_draft.VirtualAnchor;
            _controls.Button(write, L("Save changes", "保存修改"), () => RunProfileAction(() => AskOverwrite(selected)))
                .interactable = selected != null && !_draft.VirtualAnchor;
            _controls.Button(write, L("Rename", "重命名"), () => RunProfileAction(() =>
            {
                string newName = _profileName.Trim();
                _profiles.Rename(selected, newName);
                _selectedProfile = newName;
                _profileName = newName;
                ProfileDone(L("Profile renamed.", "配置已重命名。"));
            })).interactable = selected != null;
            _controls.Button(write, L("Delete", "删除"), () => RunProfileAction(() =>
            {
                UserProfileRevision revision = _profiles.GetRevision(selected);
                Ask(L("Delete profile ", "删除配置 ") + Quote(selected) + "?", () =>
                {
                    _profiles.Delete(selected, revision);
                    _selectedProfile = null;
                    _profileName = "";
                    ProfileDone(L("Profile deleted. Your current draft is still open.", "配置已删除，当前草稿仍保留。"));
                });
            })).interactable = selected != null;

            RectTransform transfer = SetupControls.Row(content);
            _controls.Button(transfer, L("Import JSON from clipboard", "从剪贴板导入 JSON"), () => RunProfileAction(() =>
            {
                NewGameSettings imported = UserProfileJson.Parse(GUIUtility.systemCopyBuffer);
                LoadDraft(imported, null);
                ProfileDone(L("Imported into the current draft. Use Save as to keep it.", "已导入当前草稿。使用另存为即可保留。"));
            }));
            _controls.Button(transfer, L("Copy JSON to clipboard", "复制 JSON 到剪贴板"), () => RunProfileAction(() =>
            {
                GUIUtility.systemCopyBuffer = UserProfileJson.Serialize(CheckedDraft());
                SetNotice(L("Configuration JSON copied to the clipboard.", "配置 JSON 已复制到剪贴板。"));
            })).interactable = !_draft.VirtualAnchor;
        }

        private void RenderSavedProfileList(Transform content)
        {
            Heading(content, L("Open a saved configuration", "打开已保存的配置"));
            try
            {
                IReadOnlyList<string> names = _profiles.List();
                if (names.Count == 0) Paragraph(content, L("No saved user profiles yet.", "还没有已保存的用户配置。"));
                foreach (string name in names)
                {
                    _controls.Button(content, name, () => RunProfileAction(() =>
                    {
                        LoadDraft(_profiles.Load(name), name);
                        ProfileDone(L("Loaded ", "已加载 ") + Quote(name));
                    }));
                }
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SETUP_PROFILE_LIST_FAILED " + error);
                Paragraph(content, L("Could not list profiles. Check that the profile folder is accessible.",
                    "无法读取配置列表。请检查配置目录的访问权限。"), SetupControls.Warning);
            }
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

        private void AskOverwrite(string name)
        {
            CheckedDraft();
            UserProfileRevision revision = _profiles.GetRevision(name);
            Ask(L("Overwrite ", "覆盖配置 ") + Quote(name) + "?", () => Save(name, revision));
        }

        private void Save(string name, UserProfileRevision revision = null)
        {
            _profiles.Save(name, CheckedDraft(), revision);
            _selectedProfile = name;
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

        private void LoadDraft(NewGameSettings settings, string selected)
        {
            RefuseLegacyDesign(settings);
            _draft = settings;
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
            _profileName = selected ?? "";
            _systemIndex = 0;
            SchedulePreview();
        }

        private void ProfileDone(string notice)
        {
            _legacyDesignDetails = null;
            RenderTab();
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
                    _legacyDesignDetails = legacy.Details;
                    RenderTab();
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
                return L("The profile changed or was removed. Reopen the profile list and confirm the operation again.",
                    "配置已更改或移除。请重新打开配置列表，核对后再确认。");
            if (error is ArgumentException)
                return L("Check the profile name and correct any highlighted settings before trying again.",
                    "请检查配置名称，并修正提示的设置后重试。");
            return L("Profile operation failed. Check file access or choose a different name, then try again.",
                "配置操作失败。请检查文件权限或使用其他名称后重试。");
        }

        private void Ask(string prompt, Action action)
        {
            _confirmedAction = action;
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
        }

        private void SetNotice(string text, bool error = false)
        {
            _notice.text = text ?? "";
            _notice.color = error ? SetupControls.Warning : SetupControls.Accent;
            _notice.gameObject.SetActive(!string.IsNullOrEmpty(text));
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

        private static void Destroy(Component component)
        {
            if (component == null) return;
            component.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(component.gameObject);
        }
    }
}
