using System;
using System.Collections.Generic;
using System.Globalization;
using TitanWorlds.Models;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private const string PlanetaryOutsideKey = "outside.planetary.";
        private const string PlanetaryBirthKey = "star.1.planetary.";
        private readonly HashSet<string> _expandedPlanetaryWeights = new HashSet<string>(StringComparer.Ordinal);

        private void RenderPlanetaryLayout(Transform content, PlanetaryLayout layout, bool birth)
        {
            string key = birth ? PlanetaryBirthKey : PlanetaryOutsideKey;
            if (birth)
                Paragraph(content, L("The 1× birth moon occupies one slot on the giant in orbit 2 and counts toward the moon total.",
                    "1× 出生卫星占用第 2 轨道巨星的一个位置，并计入卫星总数。"));
            else
                Paragraph(content, L("Each system draws a feasible combination with up to 32 bodies.",
                    "每个星系抽取一组可行数量，最多 32 个天体。"));
            RenderCountChoice(content, key + "primaries.", L("Primary planets (includes giants)", "主行星数（含巨星）"),
                layout.Primaries, birth ? 2 : 1, PlanetaryLayout.MaximumPrimaries, birth);
            RenderCountChoice(content, key + "giants.", L("Gas / ice giants", "气态／冰巨星数"),
                layout.Giants, birth ? 1 : 0, PlanetaryLayout.MaximumPrimaries, birth);
            RenderCountChoice(content, key + "moons.", L("Moons", "卫星数"),
                layout.Moons, birth ? 1 : 0, PlanetaryLayout.MaximumBodies - 1, birth);

            RenderPlanetarySize(content, key + "rockySize.", layout.RandomizeAllSizes
                ? L("Rocky planet and moon sizes", "岩质行星与卫星尺寸") : L("Rocky primary size", "岩质主行星尺寸"),
                layout.RockySizes, PlanetSizeCategory.Rocky, birth, layout.RandomizeAllSizes);
            RenderPlanetarySize(content, key + "giantSize.", L("Gas / ice giant size", "气态／冰巨星尺寸"),
                layout.GiantSizes, PlanetSizeCategory.GasGiant, birth, layout.RandomizeAllSizes);

            Heading(content, L("Moon placement", "卫星分配"));
            Paragraph(content, L("Parent weights are relative. Capacity sets the maximum moons on one parent.",
                "父体权重控制相对分配频率。上限是单颗父体可容纳的卫星数。"));
            RenderMoonParent(content, key + "rockyMoon.", L("Rocky parent", "岩质父体"), layout.RockyMoons);
            RenderMoonParent(content, key + "giantMoon.", L("Giant parent", "巨星父体"), layout.GiantMoons, birth ? 1 : 0);
        }

        private void RenderCountChoice(Transform content, string key, string title, WeightedCount counts,
            int minimum, int maximum, bool exactOnly)
        {
            content = SetupControls.Column(content, key);
            Heading(content, title);
            bool exact = counts.Minimum == counts.Maximum;
            if (!exactOnly)
                RenderPlanetaryChoice(content, key, exact, L("Fixed count", "固定数量"), L("Weighted range", "加权范围"),
                    makeExact => SetCountMode(counts, makeExact, minimum, maximum));
            if (exact || exactOnly)
            {
                PlanetaryNumber(content, key + "exact", L("Count", "数量"), minimum, maximum, counts.Minimum,
                    value => { SetExact(counts, value); return true; });
                return;
            }

            RectTransform weights = _expandedPlanetaryWeights.Contains(key) ? SetupControls.Column(content, "Weights") : null;
            string rangeError = L("Enter a range where the minimum is below the maximum and at least one weight is positive.",
                "范围下限须小于上限，且至少有一个正权重。");
            void BoundField(string suffix, string label, int lower, int upper, int current, bool editingMinimum)
            {
                string fieldKey = key + suffix;
                string limits = lower + "–" + upper;
                if (!_masterNumberText.TryGetValue(fieldKey, out string shown))
                    shown = current.ToString(CultureInfo.InvariantCulture);
                void HandleEdit(string text, bool commit)
                {
                    if (ApplyPlanetaryBoundsEdit(key, editingMinimum, text, commit, minimum, maximum, counts,
                        _masterNumberText, _masterNumberErrors, label, rangeError, _zh, out bool changed) &&
                        changed && weights != null)
                    {
                        ClearPlanetaryInputs(key + "weight.");
                        foreach (Transform child in weights) Destroy(child);
                        RenderCountWeights(weights, key, counts, counts.Minimum, counts.Maximum,
                            value => value.ToString(CultureInfo.InvariantCulture));
                    }
                    SchedulePreview();
                }
                RectTransform row = BuildNumberRow(content, label, limits, shown, 12, 122, text => HandleEdit(text, false));
                row.GetComponentInChildren<InputField>().onEndEdit.AddListener(text => HandleEdit(text, true));
            }
            BoundField("minimum", L("Minimum", "下限"), minimum, maximum - 1, counts.Minimum, editingMinimum: true);
            BoundField("maximum", L("Maximum", "上限"), minimum + 1, maximum, counts.Maximum, editingMinimum: false);
            RenderWeightToggle(content, key);
            if (weights != null)
            {
                weights.SetAsLastSibling();
                RenderCountWeights(weights, key, counts, counts.Minimum, counts.Maximum, value => value.ToString(CultureInfo.InvariantCulture));
            }
        }

        private void RenderPlanetarySize(Transform content, string key, string title, WeightedCount sizes,
            PlanetSizeCategory category, bool exactOnly, bool randomOnly)
        {
            content = SetupControls.Column(content, key);
            if (randomOnly)
            {
                Heading(content, title);
                RenderWeightToggle(content, key);
                if (_expandedPlanetaryWeights.Contains(key))
                    RenderCountWeights(content, key, sizes, SizeChoices.MinimumHalfSteps, SizeChoices.MaximumHalfSteps,
                        SizeMultiplierLabel, minimumEnabled: 2);
                else Paragraph(content, SizeDescription(sizes));
                return;
            }
            if (exactOnly)
            {
                RenderSizeChoices(content, title, sizes.Minimum, category, value => SetExact(sizes, value), RedrawMasterSettings);
                return;
            }
            bool exact = sizes.Minimum == sizes.Maximum;
            Heading(content, title);
            RenderPlanetaryChoice(content, key, exact, L("Fixed multiplier", "固定倍率"), L("Weighted multipliers", "加权倍率"),
                makeExact =>
                {
                    if (makeExact) SetExact(sizes, FirstEnabled(sizes));
                    else
                    {
                        int step = sizes.Minimum;
                        int[] weights = new int[SizeChoices.MaximumHalfSteps - SizeChoices.MinimumHalfSteps + 1];
                        weights[step - SizeChoices.MinimumHalfSteps] = 3;
                        int neighbor = step < SizeChoices.MaximumHalfSteps ? step + 1 : step - 1;
                        weights[neighbor - SizeChoices.MinimumHalfSteps] = 1;
                        sizes.Minimum = SizeChoices.MinimumHalfSteps;
                        sizes.Maximum = SizeChoices.MaximumHalfSteps;
                        sizes.Weights = weights;
                    }
                });
            if (exact)
            {
                RenderSizeChoices(content, L("Selected size", "所选尺寸"),
                    sizes.Minimum, category, value => SetExact(sizes, value), RedrawMasterSettings);
                return;
            }

            RenderWeightToggle(content, key);
            if (_expandedPlanetaryWeights.Contains(key))
                RenderCountWeights(content, key, sizes, SizeChoices.MinimumHalfSteps, SizeChoices.MaximumHalfSteps,
                    SizeMultiplierLabel);
            else Paragraph(content, SizeDescription(sizes));
        }

        private void RenderWeightToggle(Transform content, string key)
        {
            bool visible = _expandedPlanetaryWeights.Contains(key);
            _controls.Button(content, visible ? L("Hide weights", "收起权重") : L("Edit relative weights", "编辑相对权重"), () =>
            {
                if (!_expandedPlanetaryWeights.Remove(key)) _expandedPlanetaryWeights.Add(key);
                ClearPlanetaryInputs(key + "weight.");
                SchedulePreview();
                RedrawMasterSettings();
            });
        }

        private void RenderCountWeights(Transform content, string key, WeightedCount counts,
            int minimum, int maximum, Func<int, string> label, int minimumEnabled = 1)
        {
            Paragraph(content, L("Higher weights make a value more likely. Zero excludes it.", "权重越高越常见，0 表示不抽取该值。"));
            string zeroWeightError = minimumEnabled == 2 ? L("Enable at least two sizes.", "至少启用两档尺寸。") :
                L("Keep at least one positive weight.", "至少保留一个正权重。");
            string limits = "0–" + WeightedCount.MaximumWeight;
            for (int value = minimum; value <= maximum; value++)
            {
                int item = value;
                string fieldKey = key + "weight." + item;
                string itemLabel = label(item);
                if (!_masterNumberText.TryGetValue(fieldKey, out string shown))
                    shown = counts.Weight(item).ToString(CultureInfo.InvariantCulture);
                BuildNumberRow(content, itemLabel, limits, shown, 12, 122, text =>
                {
                    ApplyPlanetaryWeightEdit(key, minimum, maximum, item, text, counts,
                        _masterNumberText, _masterNumberErrors, itemLabel, zeroWeightError, _zh, minimumEnabled);
                    SchedulePreview();
                });
            }
        }

        private void RenderPlanetaryChoice(Transform content, string key, bool exact, string exactLabel,
            string rangeLabel, Action<bool> change)
        {
            RectTransform row = SetupControls.Row(content);
            void Select(bool makeExact)
            {
                change(makeExact);
                ClearPlanetaryInputs(key);
                SchedulePreview();
                RedrawMasterSettings();
            }
            SetupControls.Choice(_controls.Button(row, exactLabel, () => Select(true)), exact);
            SetupControls.Choice(_controls.Button(row, rangeLabel, () => Select(false)), !exact);
        }

        private void RenderMoonParent(Transform content, string key, string parent, MoonPreference preference, int minimum = 0)
        {
            content = SetupControls.Column(content, key);
            PlanetaryNumber(content, key + "capacity", parent + L(" capacity", "卫星上限"), minimum,
                PlanetaryLayout.MaximumMoonsPerParent, preference.Capacity,
                value => { preference.Capacity = value; return true; });
            PlanetaryNumber(content, key + "affinity", parent + L(" weight", "权重"), 0, WeightedCount.MaximumWeight,
                preference.Affinity, value => { preference.Affinity = value; return true; });
        }

        private void PlanetaryNumber(Transform content, string key, string label, int min, int max,
            int value, Func<int, bool> change, string domainError = null)
        {
            string limits = min + "–" + max;
            if (!_masterNumberText.TryGetValue(key, out string shown)) shown = value.ToString(CultureInfo.InvariantCulture);
            BuildNumberRow(content, label, limits, shown, 12, 122, text =>
            {
                _masterNumberText[key] = text;
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < min || number > max)
                    _masterNumberErrors[key] = SyntaxError(label, min, max, _zh);
                else if (!change(number)) _masterNumberErrors[key] = domainError;
                else _masterNumberErrors.Remove(key);
                SchedulePreview();
            });
        }

        private static string SyntaxError(string label, int min, int max, bool zh)
        {
            string limits = min + "–" + max;
            return zh ? label + "：请输入 " + limits + " 的整数。" :
                label + " requires a whole number from " + min + " to " + max + ".";
        }

        private static string PendingRangeMessage(bool zh) =>
            zh ? "完成范围编辑后刷新预览。" : "Finish editing the range to refresh the preview.";

        internal static bool ApplyPlanetaryBoundsEdit(string key, bool editingMinimum, string text, bool commit,
            int minimum, int maximum, WeightedCount counts, Dictionary<string, string> numberText,
            Dictionary<string, string> numberErrors, string editedLabel, string rangeError, bool zh, out bool changed)
        {
            changed = false;
            string minKey = key + "minimum";
            string maxKey = key + "maximum";
            string editedKey = editingMinimum ? minKey : maxKey;
            string otherKey = editingMinimum ? maxKey : minKey;
            int editedMin = editingMinimum ? minimum : minimum + 1;
            int editedMax = editingMinimum ? maximum - 1 : maximum;
            int otherMin = editingMinimum ? minimum + 1 : minimum;
            int otherMax = editingMinimum ? maximum : maximum - 1;
            numberText[editedKey] = text;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ||
                parsed < editedMin || parsed > editedMax)
            {
                numberErrors[editedKey] = SyntaxError(editedLabel, editedMin, editedMax, zh);
                return false;
            }
            if (!commit)
            {
                numberErrors[editedKey] = PendingRangeMessage(zh);
                return false;
            }

            int otherValue = editingMinimum ? counts.Maximum : counts.Minimum;
            bool otherParsedValid = false;
            if (numberText.TryGetValue(otherKey, out string otherText) &&
                int.TryParse(otherText, NumberStyles.None, CultureInfo.InvariantCulture, out int otherParsed) &&
                otherParsed >= otherMin && otherParsed <= otherMax)
            {
                otherValue = otherParsed;
                otherParsedValid = true;
            }
            int low = editingMinimum ? parsed : otherValue;
            int high = editingMinimum ? otherValue : parsed;
            bool same = low == counts.Minimum && high == counts.Maximum;
            if (low >= high || (!same && !UpdateCountBounds(counts, low, high)))
            {
                numberErrors[editedKey] = rangeError;
                return false;
            }
            changed = !same;
            numberErrors.Remove(editedKey);
            if (otherParsedValid) numberErrors.Remove(otherKey);
            return true;
        }

        internal static bool ApplyPlanetaryWeightEdit(string key, int minimum, int maximum, int choice, string text,
            WeightedCount counts, Dictionary<string, string> numberText, Dictionary<string, string> numberErrors,
            string editedLabel, string zeroWeightError, bool zh, int minimumEnabled = 1)
        {
            string weightPrefix = key + "weight.";
            string editedKey = weightPrefix + choice;
            numberText[editedKey] = text;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ||
                parsed < 0 || parsed > WeightedCount.MaximumWeight)
            {
                numberErrors[editedKey] = SyntaxError(editedLabel, 0, WeightedCount.MaximumWeight, zh);
                return false;
            }
            var weights = new int[maximum - minimum + 1];
            int enabled = 0;
            var parsedKeys = new List<string>();
            for (int value = minimum; value <= maximum; value++)
            {
                string cellKey = weightPrefix + value;
                int next;
                if (value == choice)
                {
                    next = parsed;
                    parsedKeys.Add(cellKey);
                }
                else if (numberText.TryGetValue(cellKey, out string pendingText) &&
                         int.TryParse(pendingText, NumberStyles.None, CultureInfo.InvariantCulture, out int pending) &&
                         pending >= 0 && pending <= WeightedCount.MaximumWeight)
                {
                    next = pending;
                    parsedKeys.Add(cellKey);
                }
                else next = counts.Weight(value);
                weights[value - minimum] = next;
                if (next > 0) enabled++;
            }
            if (enabled < minimumEnabled)
            {
                numberErrors[editedKey] = zeroWeightError;
                return false;
            }
            counts.Minimum = minimum;
            counts.Maximum = maximum;
            counts.Weights = weights;
            foreach (string resolvedKey in parsedKeys) numberErrors.Remove(resolvedKey);
            return true;
        }

        private void ClearPlanetaryInputs(string prefix)
        {
            RemovePrefixedKeys(_masterNumberText, prefix);
            RemovePrefixedKeys(_masterNumberErrors, prefix);
        }

        private static void SetCountMode(WeightedCount counts, bool exact, int minimum, int maximum)
        {
            if (exact) SetExact(counts, FirstEnabled(counts));
            else UpdateCountBounds(counts, Math.Max(minimum, Math.Min(counts.Minimum, maximum - 1)),
                Math.Min(maximum, counts.Minimum + 1));
        }

        private static void SetExact(WeightedCount counts, int value)
        {
            counts.Minimum = counts.Maximum = value;
            counts.Weights = null;
        }

        private static int FirstEnabled(WeightedCount counts)
        {
            for (int i = counts.Minimum; i <= counts.Maximum; i++)
                if (counts.Allows(i)) return i;
            return counts.Minimum;
        }

        internal static bool UpdateCountBounds(WeightedCount counts, int minimum, int maximum)
        {
            int[] weights = null;
            if (counts.Weights != null)
            {
                weights = new int[maximum - minimum + 1];
                bool any = false;
                for (int value = minimum; value <= maximum; value++)
                {
                    int weight = value < counts.Minimum || value > counts.Maximum ? 1 : counts.Weight(value);
                    weights[value - minimum] = weight;
                    any |= weight > 0;
                }
                if (!any) return false;
            }
            counts.Minimum = minimum;
            counts.Maximum = maximum;
            counts.Weights = weights;
            return true;
        }

        internal static bool ChangePlanetaryWeight(WeightedCount counts, int minimum, int maximum, int choice, int weight)
        {
            var weights = new int[maximum - minimum + 1];
            bool any = false;
            for (int value = minimum; value <= maximum; value++)
            {
                int next = value == choice ? weight : counts.Weight(value);
                weights[value - minimum] = next;
                any |= next > 0;
            }
            if (!any) return false;
            counts.Minimum = minimum;
            counts.Maximum = maximum;
            counts.Weights = weights;
            return true;
        }

        private static string CountDescription(WeightedCount counts) => counts.Minimum == counts.Maximum
            ? counts.Minimum.ToString(CultureInfo.InvariantCulture) : counts.Minimum + "–" + counts.Maximum;

        private static string SizeDescription(WeightedCount sizes)
        {
            var enabled = new List<string>();
            for (int value = sizes.Minimum; value <= sizes.Maximum; value++)
                if (sizes.Allows(value)) enabled.Add(SizeMultiplierLabel(value));
            return string.Join(" / ", enabled);
        }

        private void RenderSimplePlanetarySummary(Transform content, PlanetaryLayout layout)
        {
            Paragraph(content, L($"Primary planets {CountDescription(layout.Primaries)} (includes {CountDescription(layout.Giants)} giants) · moons {CountDescription(layout.Moons)}",
                $"主行星 {CountDescription(layout.Primaries)}（含巨星 {CountDescription(layout.Giants)}）· 卫星 {CountDescription(layout.Moons)}"));
            Paragraph(content, (layout.RandomizeAllSizes ? L("Rocky planet and moon sizes ", "岩质行星与卫星尺寸 ") :
                L("Rocky primary sizes ", "岩质主行星尺寸 ")) + SizeDescription(layout.RockySizes));
            Paragraph(content, L("Gas / ice giant sizes ", "气态／冰巨星尺寸 ") + SizeDescription(layout.GiantSizes));
        }
    }
}
