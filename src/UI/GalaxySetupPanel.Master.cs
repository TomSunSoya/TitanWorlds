using System;
using System.Collections.Generic;
using System.Globalization;
using TitanWorlds.Api;
using TitanWorlds.Configuration;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private static readonly MasterSpectrum[] BaseSpectra =
        {
            MasterSpectrum.Vanilla, MasterSpectrum.M, MasterSpectrum.K, MasterSpectrum.G, MasterSpectrum.F
        };
        private static readonly MasterSpectrum[] GalacticSpectra = { MasterSpectrum.A, MasterSpectrum.B, MasterSpectrum.O };
        private static readonly Color ChartBackground = new Color(0.025f, 0.047f, 0.068f);

        private readonly Dictionary<string, string> _masterNumberText = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _masterNumberErrors = new Dictionary<string, string>();
        private int _masterHostIndex;
        private int _masterOrbitIndex;
        private P2Profile _ordinaryLayoutBeforeVaried;
        private P2Profile _variedOutsideLayout;
        private const string OutsideMasterKeyPrefix = "outside.";
        private bool _loadedMasterLayout;
        private bool _hasCustomStellarSettings;
        private bool _showMasterDetails;
        private bool _birthCountsCustomized;
        private BirthWeightOverrides _birthWeights;

        // Per-draft UI state. The existing profile format stores the distributions, not edit flags.
        internal struct BirthWeightOverrides
        {
            private bool _rocky, _giant;

            internal static BirthWeightOverrides FromDraft(NewGameSettings draft)
            {
                var birth = MasterBirthLayout(draft);
                var outside = draft.Layout?.PlanetaryLayout;
                if (birth == null || outside == null) return default;
                return new BirthWeightOverrides
                {
                    _rocky = !GenerationPresets.SameWeights(birth.RockySizes, outside.RockySizes),
                    _giant = !GenerationPresets.SameWeights(birth.GiantSizes, outside.GiantSizes)
                };
            }

            internal void MarkEdited(NewGameSettings draft, WeightedCount counts)
            {
                if (draft.Mode != GenerationMode.Master) return;
                var birth = MasterBirthLayout(draft);
                if (birth == null) return;
                if (counts == birth.RockySizes) _rocky = true;
                if (counts == birth.GiantSizes) _giant = true;
            }

            internal void Sync(PlanetaryLayout outside, PlanetaryLayout birth)
            {
                if (!_rocky) birth.RockySizes = outside.RockySizes.Clone();
                if (!_giant) birth.GiantSizes = outside.GiantSizes.Clone();
            }

            internal void Sync(NewGameSettings draft)
            {
                var outside = draft?.Layout?.PlanetaryLayout;
                var birth = MasterBirthLayout(draft);
                if (outside == null || birth == null || !outside.UsesBirthSize || !birth.UsesBirthSize) return;
                Sync(outside, birth);
            }
        }
        private bool ShowsOutsideLayout => ShowsOutsideLayoutFor(_draft);

        internal static bool ShowsOutsideLayoutFor(NewGameSettings draft) =>
            draft?.Layout?.PlanetaryLayout != null || draft?.AstrophysicalRules == true || draft?.Master?.UsesVariedSurface == true;

        // Wide spacing is opt-in: only a previous central wide design carries it over.
        internal static bool KeepsWideSpacing(MasterDesign previous) => previous?.IsCentral == true && previous.UsesWideSystems;

        internal static bool ShowsWideSpacingCardSeparately(NewGameSettings draft, bool hasSunProvider) =>
            draft?.Mode == GenerationMode.Master && draft.Master?.UsesGalaxyMultiplicity == true &&
            draft.Master.IsCentral && draft.Edits?.Stellar(1) != null &&
            (hasSunProvider || draft.Master.UsesWideSystems);

        // The shared luminosity line applies only to a central system that did not resolve as wide.
        internal static bool ShowsSharedLuminosity(CentralMultiStarContract central) => central != null && !central.IsWide;

        private string MasterStartMessage(GalaxyPreview preview)
        {
            string reason = preview.MasterStartBlockReason;
            if (string.IsNullOrEmpty(reason)) return Summary(preview);
            return _zh ? ChineseMasterStartReason(reason) : reason;
        }

        internal static string ChineseMasterStartReason(string reason) => reason switch
        {
            MasterRuntimePolicy.ExperimentDisabled => "旧版宽距多星需要在 [Experimental] 中启用 EnableMovingStarSystems。",
            MasterRuntimePolicy.PeaceRequired => "旧版宽距多星仅支持和平模式。请在原版黑雾设置中关闭黑雾。",
            CentralMultiStarRuntime.LegacyPeaceRequired => "此旧版中心多星契约仅支持和平模式。请在原版黑雾设置中关闭黑雾。",
            WideSystems.NeedsProviderForNewGame => "宽距多星系统需要提供恒星的模组。请关闭此选项或安装该模组。",
            _ => reason
        };

        private void ResetMasterEditor()
        {
            _masterHostIndex = 0;
            _masterOrbitIndex = 0;
            _masterNumberText.Clear();
            _masterNumberErrors.Clear();
            _expandedPlanetaryWeights.Clear();
        }

        private string ActiveInputError() =>
            FindActiveInputError(_draft, ShowsOutsideLayout, _numberErrors, _masterNumberErrors, _zh);

        internal static string FindActiveInputError(NewGameSettings draft, bool showsOutsideLayout,
            Dictionary<Number, string> numberErrors, Dictionary<string, string> masterNumberErrors, bool zh)
        {
            bool master = draft?.Mode == GenerationMode.Master;
            bool planetary = draft?.Layout?.PlanetaryLayout != null;
            bool expanded = draft?.Expanded == true || master;
            foreach (var entry in numberErrors)
            {
                if (entry.Key != Number.Seed && entry.Key != Number.Stars &&
                    (draft?.VirtualAnchor == true || !expanded || planetary)) continue;
                if (master && showsOutsideLayout && entry.Key != Number.Seed && entry.Key != Number.Stars)
                    continue;
                if (master && entry.Key != Number.Seed && entry.Key != Number.Stars)
                    return entry.Value + (zh ? " 请在专家模式中修正其余恒星的布局。" : " Fix the outside layout in Expert mode.");
                if (draft?.Mode == GenerationMode.Simple && (entry.Key == Number.GasGiants || entry.Key == Number.ParentLimit))
                    return entry.Value + (zh ? " 请切换到专家模式调整。" : " Edit this in Expert mode.");
                return entry.Value;
            }
            if (master || planetary && draft?.Mode == GenerationMode.Expert && expanded)
                foreach (var entry in masterNumberErrors)
                {
                    bool outsidePlanetary = entry.Key.StartsWith(PlanetaryOutsideKey, StringComparison.Ordinal);
                    bool birthPlanetary = entry.Key.StartsWith(PlanetaryBirthKey, StringComparison.Ordinal);
                    if (outsidePlanetary || birthPlanetary)
                    {
                        if (planetary && (outsidePlanetary || master)) return entry.Value;
                        continue;
                    }
                    if (!master || planetary && (entry.Key.StartsWith(OutsideMasterKeyPrefix, StringComparison.Ordinal) ||
                        entry.Key.StartsWith("star.1.", StringComparison.Ordinal))) continue;
                    if (!showsOutsideLayout && entry.Key.StartsWith(OutsideMasterKeyPrefix, StringComparison.Ordinal))
                        continue;
                    return entry.Value;
                }
            return null;
        }

        internal static void ApplyPresetInputs(NewGameSettings draft, GenerationPreset preset,
            Dictionary<Number, string> numberText, Dictionary<Number, string> numberErrors,
            Dictionary<string, string> masterText, Dictionary<string, string> masterErrors)
        {
            GenerationPresets.Apply(draft, preset);
            ClearLayoutNumberInputs(numberText, numberErrors);
            ClearOutsideMasterInputs(masterText, masterErrors);
        }

        internal static void ToggleAstrophysicalRulesInputs(NewGameSettings draft,
            Dictionary<string, string> masterText, Dictionary<string, string> masterErrors)
        {
            bool previousOutside = ShowsOutsideLayoutFor(draft);
            draft.AstrophysicalRules = !(draft.AstrophysicalRules == true);
            if (previousOutside != ShowsOutsideLayoutFor(draft))
                ClearOutsideMasterInputs(masterText, masterErrors);
        }

        internal static void CommitLayoutNumberEdit(Number number, int parsed, Action<int> set, bool sharesOutsideLayout,
            Dictionary<Number, string> numberErrors, Dictionary<string, string> masterText,
            Dictionary<string, string> masterErrors)
        {
            numberErrors.Remove(number);
            set(parsed);
            if (sharesOutsideLayout && Array.IndexOf(LayoutNumbers, number) >= 0)
                ClearOutsideMasterInputs(masterText, masterErrors);
        }

        internal static void CommitMasterNumberEdit(string key, double parsed, Action<double> set,
            bool sharesOutsideLayout, Dictionary<string, string> masterErrors,
            Dictionary<Number, string> numberText, Dictionary<Number, string> numberErrors)
        {
            masterErrors.Remove(key);
            set(parsed);
            if (sharesOutsideLayout && key.StartsWith(OutsideMasterKeyPrefix, StringComparison.Ordinal))
                ClearLayoutNumberInputs(numberText, numberErrors);
        }

        internal static void ClearLayoutNumberInputs(Dictionary<Number, string> numberText,
            Dictionary<Number, string> numberErrors)
        {
            foreach (Number number in LayoutNumbers)
            {
                numberText.Remove(number);
                numberErrors.Remove(number);
            }
        }

        internal static void ClearOutsideMasterInputs(Dictionary<string, string> masterText,
            Dictionary<string, string> masterErrors)
        {
            RemovePrefixedKeys(masterText, OutsideMasterKeyPrefix);
            RemovePrefixedKeys(masterErrors, OutsideMasterKeyPrefix);
        }

        private static void RemovePrefixedKeys(Dictionary<string, string> entries, string prefix)
        {
            if (entries.Count == 0) return;
            var remove = new List<string>();
            foreach (string key in entries.Keys)
                if (key.StartsWith(prefix, StringComparison.Ordinal)) remove.Add(key);
            foreach (string key in remove) entries.Remove(key);
        }

        private void RenderMasterSettings(Transform content)
        {
            MasterDesign design = _draft.Master;
            if (CanDesign)
            {
                _controls.StyledButton(content, L("Open galaxy designer", "打开星图设计器") +
                    L($"   ·   {_draft.Edits?.Hosts.Count ?? 0} edited", $"   ·   已编辑 {_draft.Edits?.Hosts.Count ?? 0} 系"),
                    EnterDesigner, height: 40, primary: true);
                _controls.StyledButton(content, L("Preview official system templates…", "预览官方星系模板…"),
                    BrowseTemplates, accentOverride: DesignerInk.Amber);
            }
            RectTransform templateCard = _controls.Card(content, "Starting system template card",
                _draft.Edits == null ? L("Starting system template", "出生星系模板") : L("Default template", "默认规则模板"));
            RectTransform templates = null;
            string[] labels = { L("Single star", "单星"), L("Central binary", "中心双星"),
                L("Central triple", "中心三星"), L("Central quadruple (2+2)", "中心四星（2+2）") };
            for (int i = 0; i < labels.Length; i++)
            {
                if (i % 2 == 0) templates = SetupControls.Row(templateCard);
                int count = i + 1;
                string label = labels[i];
                _controls.StyledButton(templates, label, () =>
                {
                    CancelHunt();
                    if (design.Stars.Length == count) return;
                    if (!_hasCustomStellarSettings && _masterNumberErrors.Count == 0)
                        ReplaceMasterTemplate(count);
                    else
                        Ask(L("Replace the current starting system with ", "将当前出生星系替换为") +
                            Quote(label) + "?", () => ReplaceMasterTemplate(count));
                }, active: design.Stars.Length == count);
            }
            if (design.UsesGalaxyMultiplicity)
            {
                int maximum = design.Stars.Length;
                Paragraph(templateCard, _draft.Edits != null ?
                    L($"Default cap {maximum}. Stellar overrides take priority.", $"默认上限 {maximum} 星，单独指定的恒星数量优先生效。") :
                    maximum == 1 ? L("Every system has one star.", "全银河均为单星系。") :
                    _zh
                        ? $"出生系有 {maximum} 颗恒星，其他星系有 1–{maximum} 颗。"
                        : $"{maximum} stars in the starting system, 1–{maximum} in other systems.");
            }
            else
            {
                Paragraph(templateCard, L("This older design applies only to the starting system.",
                    "这份旧版设计只作用于出生系。"));
                if (_draft.Layout.UsesSizeMultipliers)
                    _controls.StyledButton(templateCard, L("Convert draft for Save as", "转换草稿后另存为"), UpgradeCentralDraft);
            }

            RectTransform seeds = _controls.Card(content, "Master seed and scale card", L("Seed & scale", "种子与星系数量"));
            if (_draft.Edits == null) RenderSeedAndStarFields(seeds, L("Number of systems", "星系数量"));
            else
            {
                Paragraph(seeds, L($"Seed {_draft.Seed} · {_draft.StarCount} systems. Clear edits to change galaxy or hunt seeds.",
                    $"种子 {_draft.Seed} · {_draft.StarCount} 系。清除逐系设计后可更改银河或刷种。"));
                _controls.StyledButton(seeds, L("Clear all designs", "清除全部逐系设计"), ConfirmClearDesigns);
                RenderAstrophysicalRules(seeds);
                RenderBirthSize(seeds);
            }
            RectTransform details = _controls.Card(content, "Master advanced card");
            _controls.StyledButton(details, _showMasterDetails ? L("▾ Detailed settings", "▾ 详细设置") : L("▸ Detailed settings", "▸ 详细设置"), () =>
            {
                _showMasterDetails = !_showMasterDetails;
                RedrawMasterSettings();
            }, active: _showMasterDetails);
            if (!_showMasterDetails) return;

            bool planetary = _draft.Layout.PlanetaryLayout != null;
            if (ShowsOutsideLayout && !planetary)
                Paragraph(details, L("Rocky primary maximum · starting system ", "岩质主行星最大尺寸 · 出生系 ") +
                    SizeMultiplierLabel(design.Stars[0].Layout.TerrestrialSizeSteps) +
                    L(" · all other systems ", " · 其余所有星系 ") + SizeMultiplierLabel(_draft.Layout.TerrestrialSizeSteps));
            else if (!planetary) Paragraph(details, L("Stars in starting system", "出生星系恒星数") + "  " + design.Stars.Length + "   ·   " +
                L("Outside layout", "其余恒星布局") + "  " + _draft.Layout.BodiesPerSystem +
                L(" bodies per system", " 天体／星系"));

            if (_draft.Edits?.Stellar(1) == null)
            {
                if (design.IsCentral || design.Stars.Length == 1) RenderCentralMembers(content, design);
                if (design.IsCentral) RenderMasterOrbits(content, design);
            }
            else
            {
                Paragraph(content, L("Edit the starting stars in the galaxy designer.", "出生系恒星已由星图设计器接管。"));
                if (ShowsWideSpacingCardSeparately(_draft, WideSystems.HasSunProvider))
                {
                    RectTransform spacing = _controls.Card(content, "Multi-star spacing card", L("Multi-star spacing", "多星间距模式"));
                    RenderWideSpacingChoice(spacing, design);
                }
            }

            RectTransform birth = _controls.Card(content, "Starting system planets card", L("Starting system's planets", "出生星系行星"),
                paddingH: 7);
            if (_draft.Edits?.For(1)?.Planets != null)
                Paragraph(birth, L("Edit these planets in the galaxy designer.", "出生系行星已由星图设计器接管。"));
            else if (planetary) RenderPlanetaryLayout(birth, design.Stars[0].Layout.PlanetaryLayout, birth: true);
            else RenderMasterLayout(birth, "star.1.", design.Stars[0].Layout, ShowsOutsideLayout);
            if (ShowsOutsideLayout)
            {
                RectTransform outside = _controls.Card(content, "Other system planets card", L("Planets in all other systems", "其余星系行星"),
                    paddingH: 7);
                if (planetary) RenderPlanetaryLayout(outside, _draft.Layout.PlanetaryLayout, birth: false);
                else RenderMasterLayout(outside, "outside.", _draft.Layout, true);
            }
        }

        private void ReplaceMasterTemplate(int count)
        {
            MasterDesign previous = _draft.Master;
            MasterDesign replacement = MasterDesign.CreateVariedSurfaceTemplate(count);
            replacement.UsesWideSystems = replacement.IsCentral && KeepsWideSpacing(previous);
            SwitchVariedOutsideLayout(replacement.UsesVariedSurface);
            if (previous?.Stars[0].Layout is P2Profile birth && birth.UsesSizeMultipliers)
            {
                birth = birth.Clone();
                if (_draft.Layout.PlanetaryLayout == null && replacement.UsesVariedSurface && !previous.UsesVariedSurface && !_birthCountsCustomized &&
                    HasOrdinaryBodyDefaults(birth))
                    MasterDesign.ApplyVariedSurfaceDefaults(birth);
                if (_draft.Layout.PlanetaryLayout == null && !replacement.UsesVariedSurface && previous.UsesVariedSurface && !_birthCountsCustomized &&
                    birth.BodiesPerSystem == 15 && birth.MoonsPerSystem == 6)
                {
                    P2Profile ordinary = P2Profile.CreateNewGeneration();
                    birth.BodiesPerSystem = ordinary.BodiesPerSystem;
                    birth.MoonsPerSystem = ordinary.MoonsPerSystem;
                }
                replacement.Stars[0].Layout = birth;
            }
            PrepareMasterBirthLayout(_draft, replacement);
            foreach (MasterStar member in replacement.Stars)
                member.Layout.GeneratorVersionStamp = _draft.Layout.GeneratorVersionStamp;
            ResetMasterEditor();
            _hasCustomStellarSettings = false;
            _draft.Master = replacement;
            _legacyDesignDetails = null;
            _selectedProfile = null;
            _selectedRevision = null;
            _profileName = "";
            SchedulePreview();
            RenderTab();
        }

        internal static void PrepareMasterBirthLayout(NewGameSettings draft, MasterDesign master)
        {
            PlanetaryLayout outside = draft.Layout.PlanetaryLayout;
            if (outside == null) return;
            P2Profile host = master.Stars[0].Layout;
            bool first = host.PlanetaryLayout == null;
            host.PlanetaryLayout ??= PlanetaryLayout.CreateBirth(outside);
            var birth = host.PlanetaryLayout;
            if (!outside.UsesBirthSize || !birth.UsesBirthSize) return;
            birth.BirthSizeSteps = outside.BirthSizeSteps;
            if (first)
            {
                birth.RockySizes = outside.RockySizes.Clone();
                birth.GiantSizes = outside.GiantSizes.Clone();
            }
        }

        private static bool HasOrdinaryBodyDefaults(P2Profile layout)
        {
            P2Profile ordinary = P2Profile.CreateNewGeneration();
            return layout.BodiesPerSystem == ordinary.BodiesPerSystem && layout.MoonsPerSystem == ordinary.MoonsPerSystem;
        }

        private void SwitchVariedOutsideLayout(bool active)
        {
            if (_draft.Layout.PlanetaryLayout != null) return;
            if (active && _ordinaryLayoutBeforeVaried == null)
            {
                _ordinaryLayoutBeforeVaried = _draft.Layout;
                if (_variedOutsideLayout == null)
                {
                    _variedOutsideLayout = _draft.Layout.Clone();
                    if (!_loadedMasterLayout && !_numberText.ContainsKey(Number.Bodies) &&
                        !_numberText.ContainsKey(Number.Moons) && HasOrdinaryBodyDefaults(_variedOutsideLayout))
                        MasterDesign.ApplyVariedSurfaceDefaults(_variedOutsideLayout);
                }
                _draft.Layout = _variedOutsideLayout;
            }
            else if (!active && _ordinaryLayoutBeforeVaried != null)
            {
                _draft.Layout = _ordinaryLayoutBeforeVaried;
                _ordinaryLayoutBeforeVaried = null;
            }
        }

        private void UpgradeCentralDraft()
        {
            _draft.Master.UsesGalaxyMultiplicity = true;
            _draft.Master.AutoFitCentralOrbits = _draft.Master.IsCentral;
            _selectedProfile = null;
            _selectedRevision = null;
            _profileName = "";
            SchedulePreview();
            RenderTab();
            SetNotice(L("The converted draft is ready. Use Save as to create a separate configuration.",
                "草稿已转换。使用另存为即可创建独立配置。"));
        }

        private void RenderWideSpacingChoice(Transform content, MasterDesign design)
        {
            var wide = SetupControls.Row(content);
            MasterChoice(wide, L("Wide multi-star systems", "宽距多星系统"), design.UsesWideSystems,
                () => design.UsesWideSystems = true);
            MasterChoice(wide, L("Compact multi-star systems", "紧凑多星系统"), !design.UsesWideSystems,
                () => design.UsesWideSystems = false);
            Paragraph(content, design.UsesWideSystems
                ? L("Each star gets its own room for a Dyson sphere and Dark Fog hives; spacing is the smallest the rooms allow. A system that does not fit is refused; change the seed or the layout.",
                    "每颗恒星保留自己的空间，用于戴森球和黑雾巢穴；间距取空间所允许的最小值。放不下的星系将被拒绝；请更换种子或调整布局。")
                : L("Stars of a system sit close together and share one Dyson sphere.", "同一星系的恒星彼此靠近，共用一个戴森球。"));
        }

        private void RenderMasterOrbits(Transform content, MasterDesign design)
        {
            content = _controls.Card(content, "Stellar hierarchy editor card", L("Stellar hierarchy orbits", "恒星层级轨道"));
            if (design.UsesGalaxyMultiplicity && (WideSystems.HasSunProvider || design.UsesWideSystems))
                RenderWideSpacingChoice(content, design);
            if (design.UsesGalaxyMultiplicity)
            {
                var fitting = SetupControls.Row(content);
                MasterChoice(fitting, L("Fit minimum spacing", "自动调整最小间距"), design.AutoFitCentralOrbits,
                    () => design.AutoFitCentralOrbits = true);
                MasterChoice(fitting, L("Use exact spacing", "使用指定间距"), !design.AutoFitCentralOrbits,
                    () => design.AutoFitCentralOrbits = false);
            }
            var row = SetupControls.Row(content);
            for (int i = 0; i < design.Orbits.Length; i++)
            {
                int index = i;
                _controls.StyledButton(row, NodeName(design.Orbits[index].Id), () =>
                {
                    _masterOrbitIndex = index;
                    RedrawMasterSettings();
                }, active: index == _masterOrbitIndex);
            }

            MasterOrbit orbit = design.Orbits[_masterOrbitIndex];
            string key = "orbit." + orbit.Id + ".";
            Paragraph(content, NodeName(orbit.Id) + "  →  " + NodeName(orbit.LeftId) + " + " + NodeName(orbit.RightId));
            MasterNumberField(content, key + "separation", OrbitField(orbit, L("Separation (AU)", "间距（AU）")),
                MasterDesign.CentralMinSeparationAu, design.UsesGalaxyMultiplicity ? MasterDesign.GalacticMaxSeparationAu :
                    MasterDesign.CentralMaxSeparationAu, orbit.SeparationAu,
                value => orbit.SeparationAu = value, step: 0.01);
            MasterNumberField(content, key + "period", OrbitField(orbit, L("Orbital period multiplier", "公转周期倍率")),
                MasterDesign.CentralMinPeriodMultiplier, MasterDesign.CentralMaxPeriodMultiplier, orbit.PeriodMultiplier,
                value => orbit.PeriodMultiplier = value, step: 0.1);
            MasterNumberField(content, key + "inclination", OrbitField(orbit, L("Inclination (°)", "倾角（°）")),
                -MasterDesign.MaxInclinationDegrees, MasterDesign.MaxInclinationDegrees, orbit.InclinationDegrees,
                value => orbit.InclinationDegrees = value);
            MasterNumberField(content, key + "phase", OrbitField(orbit, L("Phase (°)", "相位（°）")),
                0, MasterDesign.FullCircleDegrees, orbit.PhaseDegrees, value => orbit.PhaseDegrees = value, upperExclusive: true);
        }

        private void RenderCentralMembers(Transform content, MasterDesign design)
        {
            content = _controls.Card(content, "Central stellar members editor card", L("Central stars", "中心恒星成员"));
            var hosts = SetupControls.Row(content);
            for (int i = 0; i < design.Stars.Length; i++)
            {
                int index = i;
                int id = design.Stars[index].Id;
                string text = ((char)('A' + id - 1)).ToString() + (id == 1 ? L(" · Birth star", " · 出生星") : "");
                _controls.StyledButton(hosts, text, () =>
                {
                    _masterHostIndex = index;
                    RedrawMasterSettings();
                }, id == 1 ? 122 : 0, active: index == _masterHostIndex);
            }

            MasterStar star = design.Stars[_masterHostIndex];
            if (star.Id == 1)
            {
                Paragraph(content, L("A keeps the native birth star's type and appearance.", "A 保留原版出生星的星型和外观。"));
                return;
            }

            RectTransform choices = SetupControls.Row(content);
            foreach (MasterSpectrum spectrum in BaseSpectra)
            {
                MasterChoice(choices, spectrum == MasterSpectrum.Vanilla ? L("Random main sequence", "随机主序") : spectrum.ToString(),
                    star.StellarType == MasterStellarType.Vanilla && star.Spectrum == spectrum,
                    () => { star.StellarType = MasterStellarType.Vanilla; star.Spectrum = spectrum; },
                    spectrum == MasterSpectrum.Vanilla ? 152 : 0, SpectrumColor(spectrum));
            }
            if (design.UsesGalaxyMultiplicity)
            {
                choices = SetupControls.Row(content);
                foreach (MasterSpectrum spectrum in GalacticSpectra)
                    MasterChoice(choices, spectrum.ToString(), star.StellarType == MasterStellarType.Vanilla && star.Spectrum == spectrum,
                        () => { star.StellarType = MasterStellarType.Vanilla; star.Spectrum = spectrum; }, accent: SpectrumColor(spectrum));
            }
            RectTransform special = SetupControls.Row(content);
            MemberTypeChoice(special, star, MasterStellarType.WhiteDwarf, L("White dwarf", "白矮星"));
            if (design.UsesGalaxyMultiplicity)
            {
                MemberTypeChoice(special, star, MasterStellarType.BlueGiant, L("Blue giant", "蓝巨星"));
                MemberTypeChoice(special, star, MasterStellarType.RedGiant, L("Red giant", "红巨星"));
                special = SetupControls.Row(content);
                MemberTypeChoice(special, star, MasterStellarType.NeutronStar, L("Neutron star", "中子星"));
                MemberTypeChoice(special, star, MasterStellarType.BlackHole, L("Black hole", "黑洞"));
            }
        }

        private void MemberTypeChoice(Transform row, MasterStar star, MasterStellarType type, string label) =>
            MasterChoice(row, label, star.StellarType == type,
                () => { star.StellarType = type; star.Spectrum = MasterSpectrum.Vanilla; },
                accent: type switch
                {
                    MasterStellarType.WhiteDwarf => new Color32(215, 232, 255, 255),
                    MasterStellarType.BlueGiant => SpectrumColor(MasterSpectrum.B),
                    MasterStellarType.RedGiant => SpectrumColor(MasterSpectrum.M),
                    MasterStellarType.NeutronStar => new Color32(224, 194, 251, 255),
                    _ => new Color32(182, 169, 217, 255)
                });

        private static Color SpectrumColor(MasterSpectrum spectrum) => spectrum switch
        {
            MasterSpectrum.M => new Color32(254, 146, 128, 255),
            MasterSpectrum.K => new Color32(251, 179, 125, 255),
            MasterSpectrum.G => new Color32(247, 219, 143, 255),
            MasterSpectrum.F => new Color32(251, 237, 198, 255),
            MasterSpectrum.A => new Color32(214, 229, 255, 255),
            MasterSpectrum.B => new Color32(161, 201, 255, 255),
            MasterSpectrum.O => new Color32(160, 171, 255, 255),
            _ => DspTheme.Muted
        };

        private void RenderMasterLayout(Transform content, string key, P2Profile layout, bool varied)
        {
            MasterNumberField(content, key + "bodies", L("Total bodies", "总天体数"),
                P2Profile.MinimumBodies, P2Profile.MaximumBodies, layout.BodiesPerSystem,
                value => { layout.BodiesPerSystem = (int)value; if (key == "star.1.") _birthCountsCustomized = true; }, whole: true);
            MasterNumberField(content, key + "moons", L("Moons", "卫星数"), 1,
                P2Profile.MaximumBodies - P2Profile.MinimumGasGiants - 1, layout.MoonsPerSystem,
                value => { layout.MoonsPerSystem = (int)value; if (key == "star.1.") _birthCountsCustomized = true; }, whole: true);
            MasterNumberField(content, key + "parentLimit", L("Moons per parent limit", "单个父体卫星上限"),
                1, P2Profile.MaximumMoonsPerParent, layout.MaxMoonsPerParent,
                value => layout.MaxMoonsPerParent = (int)value, whole: true);
            MasterNumberField(content, key + "gas", L("Gas / ice giants", "气态／冰巨星数"),
                P2Profile.MinimumGasGiants, P2Profile.MaximumGasGiants, layout.GasGiantsPerSystem,
                value => layout.GasGiantsPerSystem = (int)value, whole: true);

            RenderLayoutSizeChoices(content, layout, RedrawMasterSettings, varied);
        }

        private void MasterChoice(Transform row, string label, bool selected, Action edit, float width = 0, Color? accent = null)
        {
            Button button = _controls.StyledButton(row, selected && accent.HasValue ? "✓ " + label : label, () =>
            {
                if (selected) return;
                _hasCustomStellarSettings = true;
                edit();
                SchedulePreview();
                RedrawMasterSettings();
            }, width, active: selected, accentOverride: accent);
            if (!selected && accent.HasValue)
                button.GetComponentInChildren<Text>().color = accent.Value;
        }

        private void MasterNumberField(Transform content, string key, string label, double min, double max,
            double value, Action<double> set, bool whole = false, bool upperExclusive = false, double step = 1)
        {
            string range = upperExclusive ? Format(min) + " ≤ x < " + Format(max) : Format(min) + "–" + Format(max);
            if (!_masterNumberText.TryGetValue(key, out string shown)) shown = Format(value);
            double committed = value;
            DraftStepper(content, label, range, shown, 20, whole ? 84 : 112, text =>
            {
                string previousError = ActiveInputError();
                bool changed = false;
                _masterNumberText[key] = text;
                const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
                if (double.TryParse(text, style, CultureInfo.InvariantCulture, out double parsed) &&
                    parsed >= min && (upperExclusive ? parsed < max : parsed <= max) && (!whole || parsed == Math.Truncate(parsed)))
                {
                    changed = parsed != committed;
                    if (changed && key.StartsWith("orbit.", StringComparison.Ordinal))
                        _hasCustomStellarSettings = true;
                    CommitMasterNumberEdit(key, parsed, set, _ordinaryLayoutBeforeVaried == null,
                        _masterNumberErrors, _numberText, _numberErrors);
                    committed = parsed;
                }
                else
                {
                    string requirement = whole ? L(" requires a whole number in ", " 请输入范围内的整数 ") :
                        L(" requires a value in ", " 请输入范围内的数值 ");
                    _masterNumberErrors[key] = label + requirement + range + ".";
                }
                RefreshNumericPreview(previousError, changed);
            }, direction =>
            {
                double next = Math.Round(committed + direction * step, 12);
                if (upperExclusive && next >= max) return Format(committed);
                return Format(Math.Max(min, Math.Min(max, next)));
            });
            MasterFieldError(content, key);
        }

        private void DraftStepper(Transform content, string label, string range, string shown, int charLimit,
            float inputWidth, Action<string> edit, Func<int, string> stepText, Action<string> commit = null)
        {
            SetupInputField input = null;
            _controls.StepperRow(content, label, range, shown, charLimit, inputWidth, edit, commit,
                () => Step(-1), () => Step(1), true, true, out input);
            TrackInputCancellation(input);

            void Step(int direction)
            {
                string next = stepText(direction);
                if (next != input.text) input.SetTextWithoutNotify(next);
                else if (commit == null) return;
                (commit ?? edit)(next);
            }
        }

        private void RefreshNumericPreview(string previousError, bool changed)
        {
            CancelHunt();
            RefreshInlineErrors();
            if (changed || !string.Equals(previousError, ActiveInputError(), StringComparison.Ordinal)) SchedulePreview();
        }

        private readonly List<(Text Label, Func<string> Error)> _inlineErrors = new List<(Text, Func<string>)>();

        private void MasterFieldError(Transform content, string key) =>
            InlineError(content, () => _masterNumberErrors.TryGetValue(key, out string error) ? error : null);

        private void InlineError(Transform parent, Func<string> error)
        {
            Text label = _controls.Label(parent, "", 14, DspTheme.Amber);
            label.verticalOverflow = VerticalWrapMode.Overflow;
            _inlineErrors.Add((label, error));
            ShowInlineError(label, error());
        }

        private static void ShowInlineError(Text label, string message)
        {
            bool visible = !string.IsNullOrEmpty(message);
            if (visible) label.text = message;
            if (label.gameObject.activeSelf != visible) label.gameObject.SetActive(visible);
        }

        private void RefreshInlineErrors()
        {
            for (int i = _inlineErrors.Count - 1; i >= 0; --i)
            {
                var field = _inlineErrors[i];
                if (field.Label == null || !field.Label.transform.IsChildOf(_leftScroll.content))
                    _inlineErrors.RemoveAt(i);
                else ShowInlineError(field.Label, field.Error());
            }
        }

        private void RedrawMasterSettings() => RenderTab();

        private string OrbitField(MasterOrbit orbit, string text) => NodeName(orbit.Id) + " · " + text;
        private string NodeName(int id) => id <= MasterDesign.MaxStars
            ? L("Star ", "恒星 ") + (char)('A' + id - 1)
            : L("Group ", "轨道组 ") + id;

        private static string Format(double value) => value.ToString("0.############", CultureInfo.InvariantCulture);

        private string CentralMemberType(CentralStarMember member) => StellarLabel(member.Type, member.Spectr);

        private string StellarLabel(EStarType type, ESpectrType spectrum)
        {
            switch (type)
            {
                case EStarType.GiantStar:
                    string giant = spectrum switch
                    {
                        ESpectrType.M or ESpectrType.K => L("red giant", "红巨星"),
                        ESpectrType.G or ESpectrType.F => L("yellow giant", "黄巨星"),
                        ESpectrType.A => L("white giant", "白巨星"),
                        ESpectrType.B or ESpectrType.O => L("blue giant", "蓝巨星"),
                        _ => L("giant", "巨星")
                    };
                    return _zh ? $"{spectrum} 型{giant}" : $"{spectrum} {giant}";
                case EStarType.WhiteDwarf: return L("white dwarf", "白矮星");
                case EStarType.NeutronStar: return L("neutron star", "中子星");
                case EStarType.BlackHole: return L("black hole", "黑洞");
                default: return _zh ? $"{spectrum} 型主序星" : $"{spectrum} main sequence";
            }
        }

        private string CentralSummary(CentralMultiStarContract central)
        {
            string types = string.Join(L(", ", "、"), Array.ConvertAll(central.Members, CentralMemberType));
            return _zh
                ? $"出生星系：中心 {central.Members.Length} 星（{types}）"
                : $"Starting system: central {central.Members.Length} stars ({types})";
        }

        private void RenderMasterPreview(Transform content, GalaxyPreview result)
        {
            CentralMultiStarContract central = result.Central;
            if (central == null) return;
            RenderCentralMembersPreview(content, L("Starting system members", "出生系成员"), central, result.CopyMaster());
        }

        private void RenderGalacticSystemPreview(Transform content, GalaxyPreview result, int hostId)
        {
            GalacticSystemContract row = result.Galactic.ForHost(hostId);
            if (row?.Central != null)
            {
                RenderCentralMembersPreview(content, row.IsBirth ? L("Starting system members", "出生系成员")
                    : L("System members", "本系成员"), row.Central, row.IsBirth ? result.CopyMaster() : null);
            }
        }

        private void RenderCentralMembersPreview(Transform content, string title, CentralMultiStarContract central,
            MasterDesign requested = null)
        {
            var card = _controls.Card(content, "Preview stellar members card", title);
            if (ShowsSharedLuminosity(central))
                Paragraph(card, L("Shared Dyson luminosity ", "共享戴森光度 ") +
                    central.DysonLumino.ToString("0.000", CultureInfo.InvariantCulture), DspTheme.Cyan);
            for (int i = 0; i < central.Members.Length; i++)
            {
                CentralStarMember member = central.Members[i];
                var line = SetupControls.Row(card);
                SetupControls.Size(line, 24);
                Color tint = OrbitChart.ColorFor(i);
                _controls.Badge(line, ((char)('A' + i)).ToString(), DspTheme.CardSelectedFill, tint, tint);
                _controls.Label(line, CentralMemberType(member), 14, DspTheme.Ink);
                _controls.Badge(line, L("Dyson ", "戴森 ") + member.DysonLumino.ToString("0.000", CultureInfo.InvariantCulture),
                    DspTheme.CardFill, DspTheme.CardBorder, DspTheme.Muted, 22);
            }
            RenderResolvedHierarchy(content, central, requested);
        }

        private void RenderResolvedHierarchy(Transform content, CentralMultiStarContract central, MasterDesign requested)
        {
            content = _controls.Card(content, "Resolved stellar hierarchy card", L("Resolved hierarchy & orbits", "实际恒星层级与轨道"));
            RenderOrbitChart(content, central);
            if (central.IsWide && RaisedToMinimum(central, requested))
                Paragraph(content, L("Spacing below the stars' rooms was raised to the minimum.",
                    "低于恒星空间所需的间距已提高到最小值。"), DspTheme.Cyan);
            foreach (MasterOrbit orbit in central.Orbits)
            {
                Paragraph(content, NodeName(orbit.Id) + "  →  " + NodeName(orbit.LeftId) + " + " + NodeName(orbit.RightId) +
                    "   ·   " + Format(orbit.SeparationAu) + " AU   ·   " + Format(Math.Round(orbit.PeriodSeconds, 2)) + " s   ·   " +
                    L("Inclination", "倾角") + " " + Format(orbit.InclinationDegrees) + "°   ·   " +
                    L("Phase", "相位") + " " + Format(orbit.PhaseDegrees) + "°");
            }

        }

        private static bool RaisedToMinimum(CentralMultiStarContract central, MasterDesign requested)
        {
            if (requested?.Orbits == null || requested.Orbits.Length != central.Orbits.Length) return false;
            for (int i = 0; i < central.Orbits.Length; i++)
                if (central.Orbits[i].SeparationAu > requested.Orbits[i].SeparationAu + 1e-9) return true;
            return false;
        }

        private void RenderOrbitChart(Transform content, CentralMultiStarContract central)
        {
            var scopes = SetupControls.Row(content);
            RectTransform chart = SetupControls.Node(content, "Stellar orbital layout");
            SetupControls.Size(chart, 220);
            _controls.Frame(chart, ChartBackground, DspTheme.CardBorder).raycastTarget = false;
            RectTransform plot = SetupControls.Node(chart, "Orbit trajectories");
            SetupControls.Fill(plot, 14, 10, 14, 10);
            OrbitChart graphic = plot.gameObject.AddComponent<OrbitChart>();
            graphic.raycastTarget = false;
            double shortest = double.PositiveInfinity;
            double longest = 0;
            foreach (MasterOrbit orbit in central.Orbits)
            {
                shortest = Math.Min(shortest, orbit.PeriodSeconds);
                longest = Math.Max(longest, orbit.PeriodSeconds);
            }
            // Limit the plotted interval when the inner and outer timescales are far apart.
            // This keeps the fast component's path resolved at the fixed UI resolution.
            double duration = Math.Min(longest, 8 * shortest);
            const int samples = 256;
            int memberCount = central.Members.Length;
            var points = new Vector2[memberCount][];
            for (int star = 0; star < memberCount; star++) points[star] = new Vector2[samples + 1];
            var positions = new MasterVector[memberCount];
            for (int s = 0; s <= samples; s++)
            {
                central.WritePositions((long)Math.Round(s * duration * 60 / samples), positions);
                for (int star = 0; star < memberCount; star++)
                    points[star][s] = new Vector2((float)positions[star].X, (float)positions[star].Z);
            }
            Text axis = _controls.Label(content, "", 14, DspTheme.Muted);
            var pairs = new List<string>();
            foreach (MasterOrbit orbit in central.Orbits)
                if (orbit.LeftId <= memberCount && orbit.RightId <= memberCount)
                    pairs.Add($"{(char)('A' + orbit.LeftId - 1)}–{(char)('A' + orbit.RightId - 1)}");
            Button stars = null, system = null;
            stars = _controls.StyledButton(scopes, L("Stellar orbits", "恒星轨道"), () => View(false));
            system = _controls.StyledButton(scopes, L("Full system", "全局范围"), () => View(true));
            View(false);

            void View(bool full)
            {
                graphic.SetPoints(points, (float)central.CriticalRadiusAu, (float)central.InnermostOrbitAu,
                    central.IsWide ? 0 : (float)central.MinimumDysonAu, central.IsWide ? 0 : (float)central.MaximumDysonAu,
                    full, central.IsWide ? central.RoomsAu : null);
                stars.interactable = full;
                system.interactable = !full;
                axis.text = "X–Z · ±" + Au(graphic.Extent) +
                    (pairs.Count > 0 ? "   ·   " + string.Join(" / ", pairs.ToArray()) : "") +
                    L("   ·   ◇ Starting phase", "   ·   ◇ 开局相位");
            }

            var boundaries = SetupControls.Row(content);
            SetupControls.Size(boundaries, 22);
            if (central.IsWide)
            {
                var rooms = new List<string>();
                for (int i = 0; i < central.RoomsAu.Length; i++)
                    rooms.Add((char)('A' + i) + " " + Format(Math.Round(central.RoomsAu[i], 2)));
                OrbitLegend(boundaries, L("Room ", "空间 ") + string.Join(" / ", rooms.ToArray()) + " AU", OrbitChart.CriticalColor);
            }
            else OrbitLegend(boundaries, L("Critical orbit ", "临界轨道 ") + Au(central.CriticalRadiusAu), OrbitChart.CriticalColor);
            OrbitLegend(boundaries, L("Innermost planet ", "最内行星轨道 ") + Au(central.InnermostOrbitAu), OrbitChart.PlanetColor);
            if (central.IsWide) return;
            var dysonLegend = SetupControls.Row(content);
            SetupControls.Size(dysonLegend, 22);
            OrbitLegend(dysonLegend, central.MaximumDysonAu > 0 && central.MaximumDysonAu >= central.MinimumDysonAu
                ? L("Dyson range ", "戴森半径 ") + Au(central.MinimumDysonAu) + "–" + Au(central.MaximumDysonAu)
                : L("No usable Dyson radius", "没有可用戴森半径"),
                OrbitChart.DysonColor);
        }

        private void OrbitLegend(Transform row, string label, Color color) =>
            _controls.Badge(row, label, DspTheme.WindowFill, color, color);

        private static string Au(double value) => Format(Math.Round(value, 4)) + " AU";
    }
}
