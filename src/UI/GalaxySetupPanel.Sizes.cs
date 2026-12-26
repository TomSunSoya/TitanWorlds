using System;
using System.Globalization;
using System.Text;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private string _legacyDesignDetails;
        private Text _birthGiantHint;

        private static PlanetaryLayout MasterBirthLayout(NewGameSettings draft) => draft.Master?.Stars?.Length > 0
            ? draft.Master.Stars[0]?.Layout?.PlanetaryLayout : null;

        private static PlanetaryLayout BirthLayout(NewGameSettings draft) =>
            draft.Mode == GenerationMode.Master ? MasterBirthLayout(draft) : draft.Layout?.PlanetaryLayout;

        internal static PlanetaryLayout ActiveBirthLayout(NewGameSettings draft) =>
            !draft.VirtualAnchor && (draft.Expanded || draft.Mode == GenerationMode.Master) ? BirthLayout(draft) : null;

        internal static bool SetBirthSize(NewGameSettings draft, int steps)
        {
            PlanetaryLayout active = ActiveBirthLayout(draft);
            if (active?.UsesBirthSize != true || steps < SizeChoices.MinimumHalfSteps || steps > SizeChoices.MaximumHalfSteps)
                return false;
            PlanetaryLayout other = draft.Mode == GenerationMode.Master
                ? draft.Layout?.PlanetaryLayout : MasterBirthLayout(draft);
            bool changed = active.BirthSizeSteps != steps || (other?.UsesBirthSize == true && other.BirthSizeSteps != steps);
            active.BirthSizeSteps = steps;
            if (other?.UsesBirthSize == true) other.BirthSizeSteps = steps;
            return changed;
        }

        private static string BirthSizeValue(int steps) => SizeMultiplierLabel(steps) + " · " +
            SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, steps).ToString("N0", CultureInfo.InvariantCulture) + " m";

        private void RenderBirthSize(Transform parent)
        {
            _birthGiantHint = null;
            PlanetaryLayout layout = ActiveBirthLayout(_draft);
            if (layout == null) return;
            if (_draft.Edits?.For(1)?.Planets is PlanetTree tree)
            {
                Paragraph(parent, L("Designer birth size · ", "设计器出生尺寸 · ") + BirthSizeValue(tree.Find(tree.BirthKey).Steps));
                _controls.StyledButton(parent, L("Edit birth world 103", "编辑出生星 103"), () =>
                {
                    EnterDesigner();
                    if (!InDesigner) return;
                    SelectDesignHost(1);
                    SelectDesignerObject(DesignerTarget.Body(1, tree.BirthKey));
                });
                return;
            }
            if (!layout.UsesBirthSize)
            {
                _controls.Label(parent, L("Birth world size · 1× (legacy layout)", "出生行星尺寸 · 1×（旧版布局配置）"), 14, DspTheme.Muted);
                return;
            }

            int steps = layout.BirthSizeSteps;
            RectTransform header = SetupControls.Row(parent);
            header.name = "Birth world size";
            SetupControls.Size(header, 28);
            header.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            Text title = _controls.Label(header, L("Birth world size", "出生行星尺寸"), 16);
            SetupControls.Size(title.rectTransform, 28);
            _controls.StyledButton(header, "−", () => Select(steps - 1), 30, 28).interactable = steps > SizeChoices.MinimumHalfSteps;
            DspTheme.SizeBadgeColors(SizeChoices.Multiplier(steps), out Color fill, out Color border, out Color ink);
            _controls.Badge(header, BirthSizeValue(steps), fill, border, ink, 24, 110);
            _controls.StyledButton(header, "+", () => Select(steps + 1), 30, 28).interactable = steps < SizeChoices.MaximumHalfSteps;

            RectTransform chips = SetupControls.Row(parent);
            chips.name = "Birth size choices";
            SetupControls.Size(chips, 26);
            for (int step = SizeChoices.MinimumHalfSteps; step <= SizeChoices.MaximumHalfSteps; step += 2)
            {
                int choice = step;
                _controls.StyledButton(chips, SizeMultiplierLabel(choice), () => Select(choice), height: 26, active: steps == choice);
            }
            if (steps >= 9)
            {
                _birthGiantHint = _controls.Label(parent, "", 14);
                RefreshBirthGiantHint(layout);
            }

            void Select(int value)
            {
                if (!SetBirthSize(_draft, value)) return;
                SchedulePreview();
                RenderTab();
            }
        }

        internal static bool CanFloorBirthGiant(PlanetaryLayout layout)
        {
            double birthRadius = SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, layout.BirthSizeSteps);
            for (int step = layout.GiantSizes.Minimum; step <= layout.GiantSizes.Maximum; step++)
                if (layout.GiantSizes.Allows(step) && SizeChoices.EffectiveRadius(PlanetSizeCategory.GasGiant, step) >= birthRadius)
                    return true;
            return false;
        }

        private void RefreshBirthGiantHint(PlanetaryLayout layout)
        {
            bool canFloor = CanFloorBirthGiant(layout);
            _birthGiantHint.color = canFloor ? DspTheme.Muted : DspTheme.Amber;
            _birthGiantHint.text = canFloor
                ? L("Starting giant auto-floors to ≥1.5× (1,200 m).", "出生母巨星将自动不小于 1.5×（1,200 m）")
                : L("Giants are locked to 1× (800 m); starting giant stays 1×.", "当前巨星锁定 1×（800 m），将保留 1× 母巨星");
        }

        private sealed class LegacyDesignException : InvalidOperationException
        {
            internal LegacyDesignException(string message, string details) : base(message) { Details = details; }
            internal string Details { get; }
        }

        private void RenderLayoutSizeChoices(Transform content, P2Profile layout, Action redraw, bool varied = false)
        {
            string title = varied ? L("Rocky primary maximum size", "岩质主行星最大尺寸") :
                L("Rocky primary size", "岩质主行星尺寸");
            RenderSizeChoices(content, title, layout.TerrestrialSizeSteps,
                PlanetSizeCategory.Rocky, value => layout.TerrestrialSizeSteps = value, redraw);
            RenderSizeChoices(content, L("Gas / ice giant size", "气态／冰巨星尺寸"), layout.GiantSizeSteps,
                PlanetSizeCategory.GasGiant, value => layout.GiantSizeSteps = value, redraw);
        }

        private void RenderSizeChoices(Transform content, string title, int selected,
            PlanetSizeCategory category, Action<int> set, Action redraw)
        {
            string selectedRadius = "  ·  " + L("radius ", "半径 ") + RadiusText(category, selected) + " m";
            Heading(content, title + "  ·  " + SizeMultiplierLabel(selected) + selectedRadius);
            RectTransform row = null;
            int[] choices = SizeChoices.SupportedHalfSteps;
            for (int index = 0; index < choices.Length; index++)
            {
                if (index == 0 || index == 5) row = SetupControls.Row(content);
                int step = choices[index];
                string label = SizeMultiplierLabel(step);
                _controls.StyledButton(row, label, () =>
                {
                    if (selected == step) return;
                    set(step);
                    SchedulePreview();
                    redraw();
                }, active: selected == step);
            }
        }

        private static string SizeMultiplierLabel(int step) =>
            SizeChoices.Multiplier(step).ToString("0.#", CultureInfo.InvariantCulture) + "×";

        private static string RadiusText(PlanetSizeCategory category, int step) =>
            SizeChoices.EffectiveRadius(category, step).ToString("0.##", CultureInfo.InvariantCulture);

        private string BodySizeLabel(PlanetSizeCategory category, bool isMoon)
        {
            if (category == PlanetSizeCategory.GasGiant) return L("Gas giant", "气态巨星");
            if (category == PlanetSizeCategory.IceGiant) return L("Ice giant", "冰巨星");
            if (category == PlanetSizeCategory.Rocky)
                return isMoon ? L("Rocky moon", "岩质卫星") : L("Rocky primary", "岩质主行星");
            return L("Unclassified body", "未分类天体");
        }

        private void RenderCategorySizes(Transform content, GalaxyPreview preview)
        {
            var card = _controls.Card(content, "Galaxy size distribution card", L("Actual sizes by category", "实际天体尺寸分布"));
            PlanetSizeCategory? category = null;
            bool isMoon = false;
            RectTransform row = null;
            int count = 0;
            foreach (CategoryRadiusCount size in preview.CategorySizes)
            {
                if (size.Category != category || size.IsMoon != isMoon)
                {
                    category = size.Category;
                    isMoon = size.IsMoon;
                    count = 0;
                    _controls.Label(card, BodySizeLabel(size.Category, size.IsMoon), 14, DspTheme.Muted);
                }
                if (count++ % 4 == 0)
                {
                    row = SetupControls.Row(card);
                    SetupControls.Size(row, 22);
                }
                bool known = OrbitPreview.HasValidRadius(size.Radius);
                double? multiplier = known && size.Category != PlanetSizeCategory.Unknown
                    ? size.Radius / SizeChoices.EffectiveRadius(size.Category, SizeChoices.MinimumHalfSteps)
                    : (double?)null;
                string amount = multiplier.HasValue ? PreviewHighlights.FormatMultiplier(multiplier, size.Radius)
                    : known ? L("R ", "半径 ") + size.Radius.ToString("0.##", CultureInfo.InvariantCulture)
                    : L("Unknown", "尺寸未知");
                DspTheme.SizeBadgeColors(multiplier, out Color fill, out Color border, out Color ink);
                _controls.Badge(row, amount + " · " + size.Count, fill, border, ink);
            }
            if (category == null) Paragraph(card, L("No bodies in this preview.", "此预览没有天体。"));
        }

        private void RenderRockySizeDistribution(Transform content, SystemPreview system)
        {
            var card = _controls.Card(content, "System rocky size distribution card", paddingV: 7);
            Paragraph(card, FormatRockySizeDistribution(system, _zh), DspTheme.Muted);
        }

        internal static string FormatRockySizeDistribution(SystemPreview system, bool zh)
        {
            var counts = new int[SizeChoices.MaximumHalfSteps + 1];
            bool any = false;
            foreach (OrbitPreview body in system.Bodies)
                if (!body.IsMoon && !body.IsBirth && body.SizeCategory == PlanetSizeCategory.Rocky &&
                    SizeChoices.TryGetHalfSteps(body.SizeCategory, Math.Round(body.Radius, 3), out int steps))
                {
                    counts[steps]++;
                    any = true;
                }
            var summary = new StringBuilder(zh ? "本系岩质主行星" : "Rocky primaries in this system");
            if (!any) return summary.Append(zh ? "  ·  无" : "  ·  none").ToString();
            foreach (int steps in SizeChoices.SupportedHalfSteps)
                if (counts[steps] > 0)
                    summary.Append("  ·  ").Append(SizeMultiplierLabel(steps)).Append(" × ").Append(counts[steps]);
            return summary.ToString();
        }

        private void RenderStellarEvolution(Transform content, SystemPreview system)
        {
            StarContract star = system.Astrophysical;
            if (star == null) return;
            StellarEvolution flags = star.Evolution;
            RectTransform card = null;
            void Tag(string label, string detail, Color tint)
            {
                card ??= _controls.Card(content, "Stellar evolution card", L("Stellar evolution & reserves", "恒星演化与保底稀矿"));
                var row = SetupControls.Row(card);
                SetupControls.Size(row, 22);
                _controls.Badge(row, label, DspTheme.CardSelectedFill, tint, tint);
                Paragraph(card, detail);
            }
            if ((flags & StellarEvolution.Remnant) != 0)
                Tag(L("Stellar remnant", "恒星遗骸"), L("Black hole or neutron star · stripped worlds and unipolar magnets",
                    "黑洞或中子星 · 环境剥离与单极磁石"), DspTheme.Amber);
            else if ((flags & StellarEvolution.Exposed) != 0)
                Tag(L("Exposed worlds", "环境剥离"), L("White dwarf or giant star · fewer ecological water worlds",
                    "白矮星或巨星 · 生态水世界减少"), DspTheme.Cyan);
            if ((flags & StellarEvolution.GiantCompanion) != 0)
                Tag(L("Giant companion", "巨星伴星"), L("Chance of spiniform, silicon or titanium clusters",
                    "可能富集刺笋结晶、硅或钛矿簇"), DspTheme.Cyan);

            for (int i = 0; star.Bodies != null && i < star.Bodies.Length; i++)
            {
                BodyContract body = star.Bodies[i];
                if (body == null || body.Index < 0 || body.Index >= system.Bodies.Count) continue;
                if (body.EvolutionVeins == null) continue;
                var names = new System.Collections.Generic.List<string>();
                foreach (EvolutionVeinGoal goal in body.EvolutionVeins)
                {
                    if (!goal.Guaranteed) continue;
                    names.Add(goal.Type switch
                    {
                        EVeinType.Mag => L("Unipolar magnet", "单极磁石"),
                        EVeinType.Diamond => L("Kimberlite ore", "金伯利矿石"),
                        EVeinType.Fractal => L("Fractal silicon", "分形硅石"),
                        EVeinType.Grat => L("Optical grating crystal", "光栅石"),
                        _ => goal.Type.ToString()
                    });
                }
                if (names.Count > 0)
                    Tag(L("Rare reserve · ", "保底稀矿 · ") + PreviewLocation(system.StarId, system.Bodies[body.Index].Id),
                        string.Join(L(", ", "、"), names), DspTheme.Cyan);
            }
            if (star.UnavailableReserves != StellarEvolution.None)
                Tag(L("No reserve site", "无保底矿地"), L("No eligible dry reserve site in this system.",
                    "本系无合适陆地可分配保底矿。"), DspTheme.Amber);
        }

        private void RefuseLegacyDesign(NewGameSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var details = new StringBuilder();
            AppendLegacyLayout(details, L("Galaxy / outside layout", "全局／组外布局"), settings.Layout);
            if (settings.Master != null)
                foreach (MasterStar star in settings.Master.Stars)
                    AppendLegacyLayout(details, L("Host ", "宿主 ") + NodeName(star.Id), star.Layout);
            if (details.Length == 0) return;
            string message = L("Legacy sizes cannot be imported into this editor yet. The original file and current draft are unchanged. See the old values below.",
                "此编辑器暂不转换旧版尺寸。原配置文件与当前草稿均未改变。旧值列在下方。");
            string explanation = L("Legacy design retained without conversion. To use the new sizes, create a new design and Save as under another name. No old world or profile is overwritten.",
                "旧设计保留原值，未执行转换。使用新尺寸请新建配置，并以其他名称另存为；旧世界与配置不会被覆盖。");
            throw new LegacyDesignException(message, explanation + "\n" + details);
        }

        private void AppendLegacyLayout(StringBuilder text, string label, P2Profile layout)
        {
            if (layout == null || layout.UsesSizeMultipliers) return;
            text.Append(label).Append(": ").Append(L("rocky primary radius ", "岩质主行星半径 "))
                .Append(layout.TerrestrialRadius).Append("; ").Append(L("gas / ice radius ", "气态／冰巨星半径 "))
                .Append(layout.GasGiantScale * 80).Append("; ").Append(L("rocky moon radius ", "岩质卫星半径 "))
                .Append(layout.MoonRadius).Append("; ").Append(L("starting world radius ", "出生天体半径 "))
                .Append(layout.BirthPlanetRadius).AppendLine();
        }
    }
}
