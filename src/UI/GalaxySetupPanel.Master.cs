using System;
using System.Collections.Generic;
using System.Globalization;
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
        private bool ShowsOutsideLayout => ShowsOutsideLayoutFor(_draft);

        internal static bool ShowsOutsideLayoutFor(NewGameSettings draft) =>
            draft?.Layout?.PlanetaryLayout != null || draft?.AstrophysicalRules == true || draft?.Master?.UsesVariedSurface == true;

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
            Heading(content, L("Starting system design", "出生星系设计"));
            RectTransform templates = SetupControls.Row(content);
            string[] labels = { L("Single star", "单星"), L("Central binary", "中心双星"),
                L("Central triple", "中心三星"), L("Central quadruple (2+2)", "中心四星（双双星）") };
            for (int i = 0; i < labels.Length; i++)
            {
                int count = i + 1;
                string label = labels[i];
                Button button = _controls.Button(templates, label, () =>
                {
                    if (design.Stars.Length == count) return;
                    if (!_hasCustomStellarSettings && _masterNumberErrors.Count == 0)
                        ReplaceMasterTemplate(count);
                    else
                        Ask(L("Replace the current starting system with ", "将当前出生星系替换为") +
                            Quote(label) + "?", () => ReplaceMasterTemplate(count));
                });
                if (design.Stars.Length == count) SetupControls.Emphasize(button);
            }
            if (design.UsesGalaxyMultiplicity)
            {
                int maximum = design.Stars.Length;
                Paragraph(content, maximum == 1 ? L("Every system has one star.", "全银河均为单星系。") :
                    _zh
                        ? $"出生系有 {maximum} 颗恒星，其他星系有 1–{maximum} 颗。"
                        : $"{maximum} stars in the starting system, 1–{maximum} in other systems.");
            }
            else
            {
                Paragraph(content, L("This older design applies only to the starting system.",
                    "这份旧版设计只作用于出生系。"));
                if (_draft.Layout.UsesSizeMultipliers)
                    _controls.Button(content, L("Convert draft for Save as", "转换草稿后另存为"), UpgradeCentralDraft);
            }

            RenderSeedAndStarFields(content, L("Number of systems", "星系数量"));
            _controls.Button(content, _showMasterDetails ? L("Hide details", "收起详细设置") : L("Detailed settings", "详细设置"), () =>
            {
                _showMasterDetails = !_showMasterDetails;
                RenderTab();
                RenderStatus();
            });
            if (!_showMasterDetails) return;

            RenderAstrophysicalRules(content);
            bool planetary = _draft.Layout.PlanetaryLayout != null;
            if (ShowsOutsideLayout && !planetary)
                Paragraph(content, L("Rocky primary maximum · starting system ", "岩质主行星最大尺寸 · 出生系 ") +
                    SizeMultiplierLabel(design.Stars[0].Layout.TerrestrialSizeSteps) +
                    L(" · all other systems ", " · 其余所有星系 ") + SizeMultiplierLabel(_draft.Layout.TerrestrialSizeSteps));
            else if (!planetary) Paragraph(content, L("Stars in starting system", "出生星系恒星数") + "  " + design.Stars.Length + "   ·   " +
                L("Outside layout", "其余恒星布局") + "  " + _draft.Layout.BodiesPerSystem +
                L(" bodies per system", " 天体／星系"));

            if (design.IsCentral)
            {
                RenderCentralMembers(content, design);
                RenderMasterOrbits(content, design);
            }

            Heading(content, L("Starting system's planets", "出生星系行星"));
            if (planetary) RenderPlanetaryLayout(content, design.Stars[0].Layout.PlanetaryLayout, birth: true);
            else RenderMasterLayout(content, "star.1.", design.Stars[0].Layout, ShowsOutsideLayout);
            if (ShowsOutsideLayout)
            {
                Heading(content, L("Planets in all other systems", "其余所有星系的行星"));
                if (planetary) RenderPlanetaryLayout(content, _draft.Layout.PlanetaryLayout, birth: false);
                else RenderMasterLayout(content, "outside.", _draft.Layout, true);
            }
        }

        private void ReplaceMasterTemplate(int count)
        {
            MasterDesign previous = _draft.Master;
            MasterDesign replacement = MasterDesign.CreateVariedSurfaceTemplate(count);
            SwitchVariedOutsideLayout(replacement.UsesVariedSurface);
            if (previous?.Stars[0].Layout is P2Profile birth && birth.UsesSizeMultipliers)
            {
                birth = birth.Clone();
                if (_draft.Layout.PlanetaryLayout != null)
                    birth.PlanetaryLayout ??= PlanetaryLayout.CreateBirth(_draft.Layout.PlanetaryLayout.RandomizeAllSizes);
                else if (replacement.UsesVariedSurface && !previous.UsesVariedSurface && !_birthCountsCustomized &&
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
            foreach (MasterStar member in replacement.Stars)
                member.Layout.GeneratorVersionStamp = _draft.Layout.GeneratorVersionStamp;
            ResetMasterEditor();
            _hasCustomStellarSettings = false;
            _draft.Master = replacement;
            _legacyDesignDetails = null;
            _selectedProfile = null;
            _profileName = "";
            _systemIndex = 0;
            SchedulePreview();
            RenderTab();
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
            _profileName = "";
            SchedulePreview();
            RenderTab();
            SetNotice(L("The converted draft is ready. Use Save as to create a separate configuration.",
                "草稿已转换。使用另存为即可创建独立配置。"));
        }

        private void RenderMasterOrbits(Transform content, MasterDesign design)
        {
            Heading(content, L("Stellar hierarchy", "恒星层级"));
            if (design.UsesGalaxyMultiplicity)
            {
                var fitting = SetupControls.Row(content);
                MasterChoice(fitting, L("Fit minimum spacing", "自动调整最小间距"), design.AutoFitCentralOrbits,
                    () => design.AutoFitCentralOrbits = true, 175);
                MasterChoice(fitting, L("Use exact spacing", "使用指定间距"), !design.AutoFitCentralOrbits,
                    () => design.AutoFitCentralOrbits = false, 175);
            }
            var row = SetupControls.Row(content);
            for (int i = 0; i < design.Orbits.Length; i++)
            {
                int index = i;
                Button button = _controls.Button(row, NodeName(design.Orbits[index].Id), () =>
                {
                    _masterOrbitIndex = index;
                    RedrawMasterSettings();
                });
                SetupControls.Choice(button, index == _masterOrbitIndex);
            }

            MasterOrbit orbit = design.Orbits[_masterOrbitIndex];
            string key = "orbit." + orbit.Id + ".";
            Paragraph(content, NodeName(orbit.Id) + "  →  " + NodeName(orbit.LeftId) + " + " + NodeName(orbit.RightId));
            MasterNumberField(content, key + "separation", OrbitField(orbit, L("Separation (AU)", "间距（AU）")),
                MasterDesign.CentralMinSeparationAu, design.UsesGalaxyMultiplicity ? MasterDesign.GalacticMaxSeparationAu :
                    MasterDesign.CentralMaxSeparationAu, orbit.SeparationAu,
                value => orbit.SeparationAu = value);
            MasterNumberField(content, key + "period", OrbitField(orbit, L("Orbital period multiplier", "公转周期倍率")),
                MasterDesign.CentralMinPeriodMultiplier, MasterDesign.CentralMaxPeriodMultiplier, orbit.PeriodMultiplier,
                value => orbit.PeriodMultiplier = value);
            MasterNumberField(content, key + "inclination", OrbitField(orbit, L("Inclination (°)", "倾角（°）")),
                -MasterDesign.MaxInclinationDegrees, MasterDesign.MaxInclinationDegrees, orbit.InclinationDegrees,
                value => orbit.InclinationDegrees = value);
            MasterNumberField(content, key + "phase", OrbitField(orbit, L("Phase (°)", "相位（°）")),
                0, MasterDesign.FullCircleDegrees, orbit.PhaseDegrees, value => orbit.PhaseDegrees = value, upperExclusive: true);
        }

        private void RenderCentralMembers(Transform content, MasterDesign design)
        {
            Heading(content, L("Central stars", "中心恒星"));
            var hosts = SetupControls.Row(content);
            for (int i = 0; i < design.Stars.Length; i++)
            {
                int index = i;
                int id = design.Stars[index].Id;
                string text = NodeName(id) + (id == 1 ? L(" · Birth star", " · 出生星") : "");
                Button button = _controls.Button(hosts, text, () =>
                {
                    _masterHostIndex = index;
                    RedrawMasterSettings();
                });
                SetupControls.Choice(button, index == _masterHostIndex);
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
                    spectrum == MasterSpectrum.Vanilla ? 137 : 48);
            }
            if (design.UsesGalaxyMultiplicity)
            {
                foreach (MasterSpectrum spectrum in GalacticSpectra)
                    MasterChoice(choices, spectrum.ToString(), star.StellarType == MasterStellarType.Vanilla && star.Spectrum == spectrum,
                        () => { star.StellarType = MasterStellarType.Vanilla; star.Spectrum = spectrum; }, 48);
            }
            RectTransform special = SetupControls.Row(content);
            MemberTypeChoice(special, star, MasterStellarType.WhiteDwarf, L("White dwarf", "白矮星"));
            if (design.UsesGalaxyMultiplicity)
            {
                MemberTypeChoice(special, star, MasterStellarType.BlueGiant, L("Blue giant", "蓝巨星"));
                MemberTypeChoice(special, star, MasterStellarType.RedGiant, L("Red giant", "红巨星"));
                MemberTypeChoice(special, star, MasterStellarType.NeutronStar, L("Neutron star", "中子星"));
                MemberTypeChoice(special, star, MasterStellarType.BlackHole, L("Black hole", "黑洞"));
            }
        }

        private void MemberTypeChoice(Transform row, MasterStar star, MasterStellarType type, string label) =>
            MasterChoice(row, label, star.StellarType == type,
                () => { star.StellarType = type; star.Spectrum = MasterSpectrum.Vanilla; }, 106);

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

        private void MasterChoice(Transform row, string label, bool selected, Action edit, float width)
        {
            Button button = _controls.Button(row, label, () =>
            {
                if (selected) return;
                _hasCustomStellarSettings = true;
                edit();
                SchedulePreview();
                RedrawMasterSettings();
            }, width);
            SetupControls.Choice(button, selected);
        }

        private void MasterNumberField(Transform content, string key, string label, double min, double max,
            double value, Action<double> set, bool whole = false, bool upperExclusive = false)
        {
            string range = upperExclusive ? Format(min) + " ≤ x < " + Format(max) : Format(min) + "–" + Format(max);
            if (!_masterNumberText.TryGetValue(key, out string shown)) shown = Format(value);
            BuildNumberRow(content, label, range, shown, 20, 138, text =>
            {
                _masterNumberText[key] = text;
                const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
                if (double.TryParse(text, style, CultureInfo.InvariantCulture, out double parsed) &&
                    parsed >= min && (upperExclusive ? parsed < max : parsed <= max) && (!whole || parsed == Math.Truncate(parsed)))
                {
                    if (parsed != value && key.StartsWith("orbit.", StringComparison.Ordinal))
                        _hasCustomStellarSettings = true;
                    CommitMasterNumberEdit(key, parsed, set, _ordinaryLayoutBeforeVaried == null,
                        _masterNumberErrors, _numberText, _numberErrors);
                }
                else
                {
                    string requirement = whole ? L(" requires a whole number in ", " 请输入范围内的整数 ") :
                        L(" requires a value in ", " 请输入范围内的数值 ");
                    _masterNumberErrors[key] = label + requirement + range + ".";
                }
                SchedulePreview();
            });
        }

        private void RedrawMasterSettings()
        {
            float position = _scroll.verticalNormalizedPosition;
            RenderTab();
            Canvas.ForceUpdateCanvases();
            _scroll.verticalNormalizedPosition = position;
        }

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
            if (central == null)
            {
                Heading(content, L("Starting system · Single star", "出生星系 · 单星"));
                return;
            }

            Heading(content, CentralSummary(central));
            Paragraph(content, _zh
                ? $"{result.Systems[0].Bodies.Count} 个天体绕公共重心运行"
                : $"{result.Systems[0].Bodies.Count} bodies orbit the common center");
            RenderResolvedHierarchy(content, central);
        }

        private void RenderGalacticSystemPreview(Transform content, GalaxyPreview result, int hostId)
        {
            GalacticSystemContract row = result.Galactic.ForHost(hostId);
            CentralMultiStarContract central = row.Central;
            double dyson = central?.DysonLumino ?? row.PrimaryDysonLumino;
            Heading(content, row.IsBirth ? L("Starting system members", "出生系成员") : L("System members", "本系成员"));
            Paragraph(content, L("Dyson luminosity ", "戴森光度 ") + dyson.ToString("0.000", CultureInfo.InvariantCulture));
            if (central == null)
            {
                Paragraph(content, "A  ·  " + StellarLabel(row.PrimaryType, row.PrimarySpectrum));
                return;
            }
            for (int i = 0; i < central.Members.Length; i++)
            {
                CentralStarMember member = central.Members[i];
                Paragraph(content, (char)('A' + i) + "  ·  " + CentralMemberType(member) + "  ·  " +
                    L("Dyson luminosity ", "戴森光度 ") + member.DysonLumino.ToString("0.000", CultureInfo.InvariantCulture));
            }
            RenderResolvedHierarchy(content, central);
        }

        private void RenderResolvedHierarchy(Transform content, CentralMultiStarContract central)
        {
            foreach (MasterOrbit orbit in central.Orbits)
            {
                Paragraph(content, NodeName(orbit.Id) + "  →  " + NodeName(orbit.LeftId) + " + " + NodeName(orbit.RightId) +
                    "   ·   " + Format(orbit.SeparationAu) + " AU   ·   " + Format(Math.Round(orbit.PeriodSeconds, 2)) + " s   ·   " +
                    L("Inclination", "倾角") + " " + Format(orbit.InclinationDegrees) + "°   ·   " +
                    L("Phase", "相位") + " " + Format(orbit.PhaseDegrees) + "°");
            }

            RenderOrbitChart(content, central);
        }

        private void RenderOrbitChart(Transform content, CentralMultiStarContract central)
        {
            Paragraph(content, L("X–Z projection on a common AU scale. The cross marks the barycenter; bright dots mark the starting phase.",
                "X–Z 平面按同一 AU 尺度绘制。十字为重心，亮点为开局相位。"));
            RectTransform chart = SetupControls.Node(content, "Stellar orbital layout");
            SetupControls.Size(chart, 235);
            SetupControls.Background(chart, ChartBackground).raycastTarget = false;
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
            graphic.SetPoints(points, (float)central.CriticalRadiusAu, (float)central.InnermostOrbitAu,
                (float)central.MinimumDysonAu, (float)central.MaximumDysonAu);

            var labels = SetupControls.Row(content);
            for (int i = 0; i < central.Members.Length; i++)
                _controls.Label(labels, (char)('A' + i) + " · " + CentralMemberType(central.Members[i]), 15, OrbitChart.ColorFor(i));
            var boundaries = SetupControls.Row(content);
            _controls.Label(boundaries, L("Critical orbit ", "临界轨道 ") + Au(central.CriticalRadiusAu), 15, OrbitChart.CriticalColor);
            _controls.Label(boundaries, L("Innermost planet ", "最内行星轨道 ") + Au(central.InnermostOrbitAu), 15, OrbitChart.PlanetColor);
            Paragraph(content, L("Legal Dyson radius ", "戴森合法半径 ") + Au(central.MinimumDysonAu) + "–" + Au(central.MaximumDysonAu),
                OrbitChart.DysonColor);
        }

        private static string Au(double value) => Format(Math.Round(value, 4)) + " AU";
    }
}
