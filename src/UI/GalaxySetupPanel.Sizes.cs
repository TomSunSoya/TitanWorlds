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
            string selectedRadius = _draft.Mode == GenerationMode.Simple ? "" :
                "  ·  " + L("radius ", "半径 ") + RadiusText(category, selected);
            Heading(content, title + "  ·  " + SizeMultiplierLabel(selected) + selectedRadius);
            // Three columns keep all nine choices usable on the existing narrow
            // panel. This deliberately does not alter the shared input controls.
            RectTransform row = null;
            int[] choices = SizeChoices.SupportedHalfSteps;
            for (int index = 0; index < choices.Length; index++)
            {
                if (index % 3 == 0) row = SetupControls.Row(content);
                int step = choices[index];
                string label = SizeMultiplierLabel(step);
                Button choice = _controls.Button(row, label, () =>
                {
                    set(step);
                    SchedulePreview();
                    redraw();
                });
                SetupControls.Choice(choice, selected == step);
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
            Heading(content, L("Sizes by actual generated category", "按实际生成类别统计尺寸"));
            foreach (CategoryRadiusCount size in preview.CategorySizes)
            {
                string amount = SizeChoices.TryGetHalfSteps(size.Category, size.Radius, out int step)
                    ? SizeMultiplierLabel(step)
                    : L("radius ", "半径 ") + size.Radius.ToString("0.##", CultureInfo.InvariantCulture);
                Paragraph(content, BodySizeLabel(size.Category, size.IsMoon) + " " + amount + "  ·  " +
                    size.Count + L(" bodies", " 颗"));
            }
        }

        private void RenderRockySizeDistribution(Transform content, SystemPreview system) =>
            Paragraph(content, FormatRockySizeDistribution(system, _zh));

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
            StellarEvolution flags = star.Evolution;
            if ((flags & StellarEvolution.Remnant) != 0)
                Paragraph(content, L("Black hole or neutron star · stripped worlds and unipolar magnets",
                    "黑洞或中子星 · 环境剥离与单极磁石"));
            else if ((flags & StellarEvolution.Exposed) != 0)
                Paragraph(content, L("White dwarf or giant star · fewer ecological water worlds",
                    "白矮星或巨星 · 生态水世界减少"));
            if ((flags & StellarEvolution.GiantCompanion) != 0)
                Paragraph(content, L("Giant companion · chance of spiniform, silicon or titanium clusters",
                    "巨星伴星 · 可能富集刺笋结晶、硅或钛矿簇"));

            foreach (BodyContract body in star.Bodies)
            {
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
                    Paragraph(content, L("Reserve on #", "保底矿星 #") + system.Bodies[body.Index].Id +
                        "  ·  " + string.Join(L(", ", "、"), names));
            }
            if (star.UnavailableReserves != StellarEvolution.None)
                Paragraph(content, L("No eligible dry reserve site in this system.", "本系无合适陆地可分配保底矿。"),
                    SetupControls.Warning);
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
