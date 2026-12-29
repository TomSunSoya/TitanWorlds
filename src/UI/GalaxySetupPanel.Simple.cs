using System;
using System.Collections.Generic;
using System.Globalization;
using TitanWorlds.Configuration;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private static readonly GenerationPreset[] GameplayPresets =
        {
            GenerationPreset.LargeWorlds, GenerationPreset.MoonRich, GenerationPreset.MorePlanets,
            GenerationPreset.Mixed, GenerationPreset.Vanilla
        };

        private bool _showSimpleAdvanced;
        private RectTransform _presetChoices;
        private GenerationPreset? _visiblePreset;
        private GenerationMode _presetChoicesMode;
        private bool _presetChoicesVirtualAnchor;

        private void RenderSettings(Transform content)
        {
            _presetChoices = null;
            if (LegacyGlobalProfileSelectionPatch.ForSelector(_owner)?.NeedsChoice == true)
            {
                RectTransform legacy = _controls.Card(content, "Legacy profile choice",
                    L("Old profile selection", "旧版配置选择"), DspTheme.AmberBorder);
                RenderLegacyPrompt(legacy);
            }

            switch (_draft.Mode)
            {
                case GenerationMode.Master:
                    RenderMasterSettings(content);
                    break;
                case GenerationMode.Expert:
                    RenderExpertSettings(content);
                    break;
                default:
                    RenderSimpleSettings(content);
                    break;
            }
        }

        private void RenderSimpleSettings(Transform content)
        {
            RectTransform presets = _controls.Card(content, "Gameplay presets", L("Gameplay presets", "玩法预设"));
            RenderPresets(presets);

            RectTransform scale = _controls.Card(content, "Seed and galaxy scale", L("Seed & scale", "种子与规模"));
            RenderSeedAndStarFields(scale, _draft.VirtualAnchor
                ? L("Systems incl. rogue start", "星系数量（含流浪开局）")
                : L("Number of systems", "星系数量"));

            RectTransform advanced = _controls.Card(content, "Advanced and experimental");
            bool isOpen = _showSimpleAdvanced || _draft.VirtualAnchor;
            _controls.StyledButton(advanced, (isOpen ? "▾ " : "▸ ") +
                L("Advanced & experimental", "高级与实验选项"),
                () =>
                {
                    _showSimpleAdvanced = !isOpen;
                    RenderTab();
                }, active: isOpen).interactable = !_draft.VirtualAnchor;

            if (!isOpen) return;
            RenderVirtualAnchorSettings(advanced);
            RenderModeShortcuts(advanced, includeMaster: true);

            if (!_draft.Expanded || _draft.VirtualAnchor) return;
            if (_draft.Layout.PlanetaryLayout == null)
                RenderExpandedSettings(content);
            else
            {
                RectTransform summary = _controls.Card(content, "Current draft layout",
                    L("Outer system layout", "外围星系布局"));
                RenderSimplePlanetarySummary(summary, _draft.Layout.PlanetaryLayout);
            }
        }

        private void RenderExpertSettings(Transform content)
        {
            RectTransform setup = _controls.Card(content, "Expert quick settings",
                L("Gameplay presets", "玩法预设"));
            RenderPresets(setup);
            RectTransform scale = _controls.Card(content, "Seed and galaxy scale", L("Seed & scale", "种子与规模"));
            RenderSeedAndStarFields(scale, L("Number of systems", "星系数量"));

            if (!_draft.Expanded)
            {
                RectTransform locked = _controls.Card(content, "Vanilla layout",
                    L("Vanilla equivalent", "原版等价"));
                Paragraph(locked, L("Vanilla generates body counts, sizes and orbits. Pick an expanded preset above to edit them.",
                    "天体数量、尺寸和轨道由原版生成。选择上方任一扩展预设即可编辑。"));
                return;
            }

            RenderExpandedSettings(content);
        }

        private void RenderAstrophysicalRules(Transform content)
        {
            bool enabled = _draft.AstrophysicalRules == true;
            bool allowed = !_draft.VirtualAnchor && _draft.Layout.UsesSizeMultipliers &&
                (_draft.Expanded || _draft.Mode == GenerationMode.Master);
            _controls.ToggleRow(content, L("Astrophysical rules", "天体物理规则"),
                allowed
                    ? L("Stars shape environments and rare reserves.", "恒星影响环境和稀有矿藏。")
                    : L("Requires an expanded multiplier layout.", "仅在扩展倍率布局中生效。"),
                enabled && allowed, allowed, () =>
                {
                    ToggleAstrophysicalRulesInputs(_draft, _masterNumberText, _masterNumberErrors);
                    SchedulePreview();
                    RenderTab();
                });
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

        private void RenderPresets(Transform content)
        {
            _presetChoicesMode = _draft.Mode;
            _presetChoicesVirtualAnchor = _draft.VirtualAnchor;
            _presetChoices = SetupControls.Column(content, "Preset choices", 6);
            RenderPresetChoices();
        }

        private void RefreshPresetSelection()
        {
            if (_presetChoices == null || !_presetChoices.gameObject.activeInHierarchy ||
                _presetChoicesMode != _draft.Mode || _presetChoicesVirtualAnchor != _draft.VirtualAnchor)
                return;
            GenerationPreset? match = GenerationPresets.Match(_draft);
            if (match == _visiblePreset) return;
            ClearChildren(_presetChoices);
            RenderPresetChoices();
        }

        private void RenderPresetChoices()
        {
            _visiblePreset = GenerationPresets.Match(_draft);
            if (_draft.Mode == GenerationMode.Simple)
            {
                if (_draft.VirtualAnchor)
                {
                    Paragraph(_presetChoices, L("Rogue start uses vanilla layouts. Turn it off to change presets.",
                        "流浪开局沿用原版天体布局。关闭流浪开局后可切换玩法预设。"), DspTheme.Amber);
                }
                else if (!_visiblePreset.HasValue)
                {
                    RectTransform custom = _controls.Card(_presetChoices, "Customized draft",
                        accentColor: DspTheme.ActiveBorder,
                        paddingH: 9, paddingV: 6, spacing: 5);
                    Paragraph(custom, _selectedProfile == null ? L("Customized draft", "当前为自定义配置") :
                        L("Loaded profile · ", "已加载配置：") + Quote(_selectedProfile), DspTheme.Cyan);
                    Paragraph(custom, L("Applying a preset changes this draft only. Saved profiles are unchanged.",
                        "点击下方任一预设只会更新当前草稿，不会覆盖已保存的配置。"));
                    RenderModeShortcuts(custom, includeMaster: false);
                }

                foreach (GenerationPreset preset in GameplayPresets)
                {
                    _controls.PresetCard(_presetChoices, PresetName(preset), PresetDescription(preset),
                        active: preset == _visiblePreset,
                        dimWhenInactive: _visiblePreset.HasValue || _draft.VirtualAnchor,
                        pressed: () => ApplyPreset(preset)).interactable = !_draft.VirtualAnchor;
                }
                return;
            }

            RectTransform row = null;
            for (int i = 0; i < GameplayPresets.Length; i++)
            {
                if (i == 0 || i == 3) row = SetupControls.Row(_presetChoices);
                GenerationPreset preset = GameplayPresets[i];
                _controls.StyledButton(row, PresetName(preset), () => ApplyPreset(preset), height: 30,
                    active: preset == _visiblePreset);
            }
        }

        private void RenderModeShortcuts(Transform content, bool includeMaster)
        {
            RectTransform row = SetupControls.Row(content);
            bool allowAdvanced = !_draft.VirtualAnchor;
            _controls.StyledButton(row, L("Expert mode", "专家模式"), () => ChangeMode(GenerationMode.Expert))
                .interactable = allowAdvanced;
            if (includeMaster)
                _controls.StyledButton(row, L("Master mode", "大师模式"), () => ChangeMode(GenerationMode.Master))
                    .interactable = allowAdvanced;
            _controls.StyledButton(row, L("Profiles", "用户配置"), () => ShowProfiles(true));
        }

        private string PresetName(GenerationPreset preset) => preset switch
        {
            GenerationPreset.LargeWorlds => L("Large worlds", "大型世界"),
            GenerationPreset.MoonRich => L("Moon-rich", "卫星丰富"),
            GenerationPreset.MorePlanets => L("More planets", "更多行星"),
            GenerationPreset.Mixed => L("Mixed", "混合配置"),
            _ => L("Vanilla equivalent", "原版等价")
        };

        private string PresetDescription(GenerationPreset preset, NewGameSettings settings = null)
        {
            PlanetaryLayout layout = (settings ?? _draft).Layout.PlanetaryLayout;
            bool natural = layout != null;
            bool galaxyWideSizes = layout?.RandomizeAllSizes == true;
            string birthSize = SizeMultiplierLabel(layout?.BirthSizeSteps ?? SizeChoices.MinimumHalfSteps);
            return preset switch
            {
                GenerationPreset.LargeWorlds when !natural => L(
                    $"Raises rocky primary sizes. Your starting moon is {birthSize}.",
                    $"全银河提高岩质主行星的尺寸上限。出生卫星为 {birthSize}。"),
                GenerationPreset.LargeWorlds when galaxyWideSizes => L(
                    $"Favors large worlds throughout the galaxy. Your starting moon is {birthSize}.",
                    $"全银河更常见大星球。出生卫星为 {birthSize}。"),
                GenerationPreset.LargeWorlds => L(
                    $"Favors large worlds in outer systems. Your starting moon is {birthSize}.",
                    $"外围星系更常见大星球。出生卫星为 {birthSize}。"),
                GenerationPreset.MoonRich when !natural => L(
                    "Gives every system 13 moons to find parents with more satellites.",
                    "每个星系固定生成 13 颗卫星，适合寻找带多颗卫星的父体。"),
                GenerationPreset.MoonRich => L(
                    "Adds more moons and raises parent moon capacity in outer systems.",
                    "外围星系有更多卫星，单个父体也可容纳更多卫星。"),
                GenerationPreset.MorePlanets when !natural => L(
                    "Sets nine primary planets in every system for a denser layout.",
                    "每个星系固定生成 9 颗主行星，适合偏好密集布局的开局。"),
                GenerationPreset.MorePlanets => L(
                    "Increases primary planet counts in outer systems for more worlds to explore.",
                    "提高外围系统的主行星数量，适合挑选天体较多的星系。"),
                GenerationPreset.Mixed when !natural => L(
                    "Pairs two giants with larger primary worlds in every system.",
                    "每个星系固定配置两颗巨星及更大的主行星，兼顾不同天体类型。"),
                GenerationPreset.Mixed when galaxyWideSizes => L(
                    "Varies giant counts in outer systems and body sizes galaxy-wide for exploration.",
                    "外围系统混合不同巨星数量，天体尺寸在全银河变化，兼顾多样性与探索。"),
                GenerationPreset.Mixed => L(
                    "Mixes giant counts and body sizes across outer systems for exploration.",
                    "在外围系统混合不同巨星数量和天体尺寸，兼顾多样性与探索。"),
                _ => L("Keeps the stock galaxy layout for a vanilla-style start.",
                    "全银河沿用原版天体布局，适合原版方式开局。")
            };
        }

        private void ApplyPreset(GenerationPreset preset)
        {
            if (_draft.VirtualAnchor) return;
            CancelHunt();
            var current = GenerationPresets.Match(_draft);
            if (NeedsPresetConfirmation(current, _numberErrors, _masterNumberErrors))
                Ask(L("Replace your edited layout and weights with ", "将当前编辑的布局和权重替换为") +
                    Quote(PresetName(preset)) + L("? Your seed and system count will be kept.", "？种子和星系数量将保留。"),
                    () => ReplacePreset(preset));
            else if (current != preset)
            {
                ClearConfirmation();
                ReplacePreset(preset);
            }
        }

        internal static bool NeedsPresetConfirmation(GenerationPreset? current,
            Dictionary<Number, string> numericErrors, Dictionary<string, string> masterErrors)
        {
            if (!current.HasValue || Array.Exists(LayoutNumbers, numericErrors.ContainsKey)) return true;
            foreach (string key in masterErrors.Keys)
                if (key.StartsWith(OutsideMasterKeyPrefix, StringComparison.Ordinal)) return true;
            return false;
        }

        private void ReplacePreset(GenerationPreset preset)
        {
            string previousInputError = ActiveInputError();
            bool changed = GenerationPresets.Match(_draft) != preset;
            ApplyPresetInputs(_draft, preset, _numberText, _numberErrors, _masterNumberText, _masterNumberErrors);
            changed |= ClampStars();
            _expandedPlanetaryWeights.Clear();
            _legacyDesignDetails = null;
            _selectedProfile = null;
            _selectedRevision = null;
            _profileName = "";
            _nav.Reset();
            if (changed || previousInputError != ActiveInputError()) SchedulePreview();
            else RebuildPreview(resetScroll: true);
            RenderTab();
        }

        private bool ClampStars() => ClampStars(_draft, _numberText, _numberErrors);

        /// <summary>Pull the draft's system count back under its limit after a mode, preset or anchor change.</summary>
        internal static bool ClampStars(NewGameSettings draft, Dictionary<Number, string> numberText,
            Dictionary<Number, string> numberErrors)
        {
            if (draft.StarCount <= draft.StarLimit) return false;
            draft.StarCount = draft.StarLimit;
            numberText.Remove(Number.Stars);
            numberErrors.Remove(Number.Stars);
            return true;
        }

        private void RenderSeedAndStarFields(Transform content, string starCountLabel)
        {
            const int firstSeed = 0, lastSeed = NewGameSettings.MaxSeed;
            string seedLabel = L("Galaxy seed", "星系种子");
            string seedRange = firstSeed + "–" + lastSeed;
            RectTransform seedRow = SetupControls.Row(content);
            Text seedCaption = _controls.Label(seedRow, seedLabel, 16);
            SetupControls.Size(seedCaption.rectTransform, 34);
            InputField seed = _controls.Input(seedRow, NumberText(Number.Seed, _draft.Seed), seedRange, 8,
                text => EditNumber(Number.Seed, seedLabel, firstSeed, lastSeed, text, () => _draft.Seed, value => _draft.Seed = value));
            TrackInputCancellation(seed);
            seed.onValidateInput = (_, __, ch) => ch >= '0' && ch <= '9' ? ch : '\0';
            InlineError(content, () => _numberErrors.TryGetValue(Number.Seed, out string error) ? error : null);
            SetupControls.Size((RectTransform)seed.transform, 34, 118);
            _controls.StyledButton(seedRow, L("Random", "随机"), ChangeSeed, 78, 34);

            int firstStar = NewGameSettings.MinStarCount, lastStar = _draft.StarLimit;
            _controls.SliderStepperRow(content, starCountLabel + " (" + firstStar + "–" + lastStar + ")",
                firstStar, lastStar, _draft.StarCount, NumberText(Number.Stars, _draft.StarCount),
                value => EditStars(value.ToString(CultureInfo.InvariantCulture)),
                EditStars, null, null, null, out _, out SetupInputField stars);
            TrackInputCancellation(stars);
            InlineError(content, () => _numberErrors.TryGetValue(Number.Stars, out string error) ? error : null);
            RenderAstrophysicalRules(content);
            RenderBirthSize(content);
            if (!_draft.VirtualAnchor) RenderSeedHunter(content);

            void EditStars(string text) => EditNumber(Number.Stars, starCountLabel, firstStar, lastStar,
                text, () => _draft.StarCount, value => _draft.StarCount = value);
        }

        private void RenderExpandedSettings(Transform content)
        {
            P2Profile layout = _draft.Layout;
            if (layout.PlanetaryLayout != null)
            {
                RectTransform scope = _controls.Card(content, "Natural layout scope", L("Editing scope", "布局作用范围"));
                Paragraph(scope, L("Counts and moon placement apply to outer systems. Use Master to edit the starting system.",
                    "数量和卫星分配只作用于外围星系。大师模式可编辑出生系。"));
                string birthSize = SizeMultiplierLabel(layout.PlanetaryLayout.BirthSizeSteps);
                Paragraph(scope, layout.PlanetaryLayout.OrderParentSizes
                    ? L($"Rocky and giant size weights apply galaxy-wide. Larger rocky draws take primary slots first. Your starting moon is {birthSize}.",
                        $"岩质天体和巨星的尺寸权重适用于全银河。较大的岩质天体优先占用主行星位置。出生卫星为 {birthSize}。")
                    : layout.PlanetaryLayout.RandomizeAllSizes
                    ? L($"Rocky and giant size weights apply galaxy-wide. Your starting moon is {birthSize}.",
                        $"岩质天体和巨星的尺寸权重适用于全银河。出生卫星为 {birthSize}。")
                    : L("Size choices in this earlier natural layout apply to outer systems only.",
                        "此早期自然布局的尺寸选项只作用于外围星系。"));
                RenderPlanetaryLayout(content, layout.PlanetaryLayout, birth: false);
                return;
            }

            RectTransform counts = _controls.Card(content, "P2 body counts", L("Body counts", "天体数量"));
            Paragraph(counts, L("Fixed per system, including the starting system. The total includes primaries, giants and moons.",
                "每个星系固定数量，包含出生系。总数包括岩质主行星、巨星和卫星。"));
            NumberField(counts, Number.Bodies, L("Total bodies per system", "每系总天体数"),
                P2Profile.MinimumBodies, P2Profile.MaximumBodies, () => layout.BodiesPerSystem,
                value => layout.BodiesPerSystem = value);
            NumberField(counts, Number.Moons, L("Moons per system", "每系卫星数"), 1,
                P2Profile.MaximumBodies - P2Profile.MinimumGasGiants - 1, () => layout.MoonsPerSystem,
                value => layout.MoonsPerSystem = value);
            if (_draft.Mode == GenerationMode.Simple)
            {
                Paragraph(counts, L($"Giants per system: {layout.GasGiantsPerSystem} · Moons per parent limit: {layout.MaxMoonsPerParent}",
                    $"每系巨星 {layout.GasGiantsPerSystem} 颗 · 单个父体卫星上限 {layout.MaxMoonsPerParent} 颗"));
            }
            else
            {
                NumberField(counts, Number.GasGiants, L("Gas / ice giants per system", "每系气态／冰巨星数"),
                    P2Profile.MinimumGasGiants, P2Profile.MaximumGasGiants, () => layout.GasGiantsPerSystem,
                    value => layout.GasGiantsPerSystem = value);
                NumberField(counts, Number.ParentLimit, L("Moons per parent limit", "单个父体卫星上限"),
                    1, P2Profile.MaximumMoonsPerParent, () => layout.MaxMoonsPerParent,
                    value => layout.MaxMoonsPerParent = value);
            }

            RectTransform sizes = _controls.Card(content, "P2 size choices", L("Body sizes", "天体尺寸"));
            RenderLayoutSizeChoices(sizes, layout, RenderTab, _draft.AstrophysicalRules == true);
        }

        private void ChangeSeed()
        {
            int next = _random.Next(NewGameSettings.MaxSeed + 1);
            if (next == _draft.Seed) next = (next + 1) % (NewGameSettings.MaxSeed + 1);
            _draft.Seed = next;
            _numberText.Remove(Number.Seed);
            _numberErrors.Remove(Number.Seed);
            SchedulePreview();
            RenderTab();
        }

        private string NumberText(Number number, int value) => _numberText.TryGetValue(number, out string shown)
            ? shown : value.ToString(CultureInfo.InvariantCulture);

        private void NumberField(Transform parent, Number number, string label, int min, int max,
            Func<int> get, Action<int> set)
        {
            SetupInputField input = null;
            _controls.StepperRow(parent, label, min + "–" + max, NumberText(number, get()), 12, 86,
                Edited, null, () => Step(-1), () => Step(1), min < max, min < max, out input);
            TrackInputCancellation(input);
            InlineError(parent, () => _numberErrors.TryGetValue(number, out string error) ? error : null);

            void Edited(string text) => EditNumber(number, label, min, max, text, get, set);

            void Step(int delta)
            {
                int next = Math.Max(min, Math.Min(max, get() + delta));
                string text = next.ToString(CultureInfo.InvariantCulture);
                input.SetTextWithoutNotify(text);
                Edited(text);
            }
        }

        private void EditNumber(Number number, string label, int min, int max, string text,
            Func<int> get, Action<int> set)
        {
            _numberText[number] = text;
            string previousInputError = ActiveInputError();
            bool changed = false;
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) &&
                parsed >= min && parsed <= max)
            {
                changed = get() != parsed;
                CommitLayoutNumberEdit(number, parsed, set, _ordinaryLayoutBeforeVaried == null,
                    _numberErrors, _masterNumberText, _masterNumberErrors);
            }
            else _numberErrors[number] = SyntaxError(label, min, max, _zh);
            RefreshNumericPreview(previousInputError, changed);
        }
    }
}
