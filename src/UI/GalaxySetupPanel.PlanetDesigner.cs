using System;
using System.Globalization;
using System.Linq;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private bool _planetTab, _transferMoon, _themePicker, _veinEditor;
        private int _bodyKey;
        private UnityEngine.UI.Text _autoThemeLabel;

        // The previous snapshot is retained for comparisons, but its body indices
        // and themes may no longer describe the edited tree.
        internal static int AutoThemeId(PreviewRequests previews, PlanetTree tree, int host, int key)
        {
            if (previews.Status != PreviewStatus.Succeeded || tree == null ||
                host < 1 || host > previews.Result.Systems.Count) return 0;
            var system = previews.Result.Systems[host - 1];
            if (system.StarId != host) return 0;
            var order = tree.EmissionOrder(host == 1);
            int index = order.FindIndex(n => n.Key == key);
            if (index < 0 || index >= system.Bodies.Count || order[index].ThemeId != 0) return 0;
            var body = system.Bodies[index];
            return body.IsGas == order[index].Giant ? body.ThemeId : 0;
        }

        private void RefreshAutoThemeLabel()
        {
            if (_autoThemeLabel == null) return;
            int theme = AutoThemeId(_previews, _draft.Edits?.For(_designHost)?.Planets, _designHost, _bodyKey);
            _autoThemeLabel.text = L("Auto", "自动") +
                (theme > 0 ? " · " + GameIntegration.ThemeCatalog.DisplayName(theme, _zh) : "");
        }

        internal static string RotationLabel(BodyRotationChoice choice, bool zh) => choice switch
        {
            BodyRotationChoice.Auto => zh ? "自动" : "Auto",
            BodyRotationChoice.Normal => zh ? "普通自转" : "Normal",
            BodyRotationChoice.TidalLocked => zh ? "1:1 潮汐锁定" : "1:1 Tidal lock",
            BodyRotationChoice.TidalLocked2 => zh ? "1:2 轨道共振" : "1:2 Resonance",
            BodyRotationChoice.TidalLocked4 => zh ? "1:4 轨道共振" : "1:4 Resonance",
            BodyRotationChoice.LaySide => zh ? "横躺自转" : "Horizontal",
            BodyRotationChoice.ClockwiseRotate => zh ? "逆向自转" : "Retrograde",
            _ => choice.ToString()
        };

        internal static string VeinLabel(EVeinType type, bool zh) => type switch
        {
            EVeinType.Iron => zh ? "铁矿" : "Iron",
            EVeinType.Copper => zh ? "铜矿" : "Copper",
            EVeinType.Silicium => zh ? "硅矿" : "Silicon",
            EVeinType.Titanium => zh ? "钛矿" : "Titanium",
            EVeinType.Stone => zh ? "石矿" : "Stone",
            EVeinType.Coal => zh ? "煤矿" : "Coal",
            EVeinType.Oil => zh ? "原油" : "Crude oil",
            EVeinType.Fireice => zh ? "可燃冰" : "Fire ice",
            EVeinType.Diamond => zh ? "金伯利矿" : "Kimberlite",
            EVeinType.Fractal => zh ? "分形硅石" : "Fractal silicon",
            EVeinType.Crysrub => zh ? "有机晶体" : "Organic crystal",
            EVeinType.Grat => zh ? "光栅石" : "Optical grating",
            EVeinType.Bamboo => zh ? "刺笋结晶" : "Spiniform",
            EVeinType.Mag => zh ? "单极磁石" : "Unipolar magnet",
            _ => type.ToString()
        };

        internal static void CycleVeinState(DesignBody body, EVeinType type)
        {
            if (body == null || type <= EVeinType.None || type >= EVeinType.Max) return;
            uint bit = 1u << (int)type;
            if ((body.IncludeVeins & bit) != 0)
            {
                body.IncludeVeins &= ~bit;
                body.ExcludeVeins |= bit;
            }
            else if ((body.ExcludeVeins & bit) != 0)
            {
                body.ExcludeVeins &= ~bit;
            }
            else
            {
                body.IncludeVeins |= bit;
            }
        }

        private static int CountBits(uint mask)
        {
            int count = 0;
            while (mask != 0) { mask &= mask - 1; count++; }
            return count;
        }

        internal static string BodyOverrideBadge(DesignBody body, bool zh)
        {
            if (body == null || !body.HasOverrides) return "";
            var parts = new System.Collections.Generic.List<string>(3);
            if (body.ThemeId != 0) parts.Add(zh ? $"T{body.ThemeId}" : $"T{body.ThemeId}");
            if (body.Rotation != BodyRotationChoice.Auto) parts.Add(RotationLabel(body.Rotation, zh));
            int inc = CountBits(body.IncludeVeins);
            int exc = CountBits(body.ExcludeVeins);
            if (inc > 0 || exc > 0) parts.Add($"+{inc}/−{exc}");
            return parts.Count == 0 ? "" : " · " + string.Join(" · ", parts);
        }

        internal static string SingularitySummary(StarmapSingularityFlags flags, bool zh)
        {
            flags &= ~StarmapSingularityFlags.MultipleSatellites;
            if (flags == StarmapSingularityFlags.None) return "";
            var parts = new System.Collections.Generic.List<string>(2);
            if ((flags & StarmapSingularityFlags.TidalLocked1To1) != 0) parts.Add(zh ? "1:1潮汐" : "1:1 Tidal");
            if ((flags & StarmapSingularityFlags.TidalLocked2) != 0) parts.Add(zh ? "1:2共振" : "1:2 Res");
            if ((flags & StarmapSingularityFlags.TidalLocked4) != 0) parts.Add(zh ? "1:4共振" : "1:4 Res");
            if ((flags & StarmapSingularityFlags.LaySide) != 0) parts.Add(zh ? "横躺" : "LaySide");
            if ((flags & StarmapSingularityFlags.ClockwiseRotate) != 0) parts.Add(zh ? "逆向" : "Retrograde");
            return string.Join("/", parts);
        }

        private void MutateTree(Action<PlanetTree> action)
        {
            int oldKey = _bodyKey;
            try
            {
                var next = _draft.Edits?.Clone() ?? new GalaxyEdits(_draft.Seed, _draft.StarCount);
                var edit = next.For(_designHost);
                if (edit == null)
                {
                    if (_designSource == null) return;
                    var system = _designSource.Systems[_designHost - 1];
                    next.Hosts.Add(_designHost, edit = new HostEdit { HostId = _designHost, NativeSeed = system.NativeSeed });
                }
                if (edit.Planets == null)
                {
                    if (_designSource == null || !ReferenceEquals(_designSource, _previews.Result)) return;
                    edit.Planets = PlanetTree.Capture(_designSource.Systems[_designHost - 1]);
                }
                action(edit.Planets);
                edit.Validate(_draft.StarCount);
                _transferMoon = false;
                ApplyDesign(next);
            }
            catch (TitanWorldsGenerationException e)
            {
                _bodyKey = oldKey;
                SetNotice(FriendlyValidation(e.Reason), true);
            }
        }

        private void ResetPart(bool planets)
        {
            var next = _draft.Edits.Clone();
            var edit = next.For(_designHost);
            if (planets) edit.Planets = null;
            else { edit.Members = Array.Empty<StarChoice>(); edit.Rolls = Array.Empty<int>(); }
            if (edit.Planets == null && edit.Members.Length == 0) next.Hosts.Remove(_designHost);
            _bodyKey = _designMember = 0;
            _transferMoon = false;
            ApplyDesign(next);
        }

        private void RerollBodies(int key, bool group)
        {
            PlanetaryLayout weights = (_designHost == 1 ? _draft.Master.Stars[0].Layout : _draft.Layout).PlanetaryLayout;
            MutateTree(tree =>
            {
                bool changed = false;
                foreach (var node in tree.EmissionOrder(_designHost == 1))
                    if (key == 0 || node.Key == key || group && node.Parent == key)
                        changed |= tree.Reroll(node, weights, _draft.Seed, _designHost);
                if (!changed)
                    throw new TitanWorldsGenerationException("Designer", "size",
                        L("No other enabled size fits the selected bodies.", "当前权重和母体限制下没有其他可用尺寸。"));
            });
        }

        private void RenderPlanetDesigner(Transform content, HostEdit edit, SystemPreview system)
        {
            var tree = edit?.Planets;
            if (tree == null)
            {
                Paragraph(content, L("Copy the latest preview into an editable layout. Changing the order may change IDs, terrain and resources.",
                    "从最新预览生成可编辑的行星树。调整顺序可能改变编号、地形和资源。"));
                _controls.StyledButton(content, L("Edit these planets", "编辑当前行星布局"), () => MutateTree(t => _bodyKey = t.Nodes[0].Key),
                    primary: true).interactable = system != null && ReferenceEquals(_designSource, _previews.Result);
                return;
            }
            bool birth = _designHost == 1;
            var primaries = tree.Children(0);
            DesignBody item = tree.Find(_bodyKey) ?? primaries[0];
            _bodyKey = item.Key;
            bool moon = item.Parent != 0;
            bool protectedGroup = tree.Protected(item);
            bool home = item.Key == tree.BirthKey;
            int primaryIndex = primaries.FindIndex(n => n.Key == (moon ? item.Parent : item.Key));
            bool core = birth && !moon && primaryIndex < 2;
            var siblings = tree.Children(item.Parent);
            int slot = siblings.IndexOf(item);
            string address = (primaryIndex + 1).ToString() + (moon ? "-" + (slot + 1) : "");
            string kind = home ? L("Birth world", "出生星") : moon ? L("Moon", "卫星") :
                item.Giant ? L("Giant", "巨行星") : L("Rocky", "岩质行星");
            var panel = _controls.Card(content, "Planet properties", address + "   " + kind);
            int key = item.Key;
            void Change(Action<DesignBody> action) => MutateTree(t => action(t.Find(key)));
            var sizes = SetupControls.Row(panel);
            _controls.StyledButton(sizes, "−", () => Change(n => n.Steps--), 38).interactable =
                !protectedGroup && !item.Fixed && item.Steps > 2 && (item.Giant || tree.Children(key).All(m => m.Steps < item.Steps));
            int radius = item.Steps * (item.Giant ? 400 : 100);
            _controls.Label(sizes, SizeMultiplierLabel(item.Steps) + " · " + radius + " m", 16, DspTheme.Cyan);
            _controls.StyledButton(sizes, "+", () => Change(n => n.Steps++), 38).interactable =
                !protectedGroup && !item.Fixed && item.Steps < 10 &&
                (!moon || primaries[primaryIndex].Giant || item.Steps < primaries[primaryIndex].Steps);
            _controls.StyledButton(sizes, item.Fixed ? L("Unlock", "解锁") : L("Fix size", "锁定尺寸"),
                () => Change(n => n.Fixed = !n.Fixed), 84, active: item.Fixed).interactable = !protectedGroup;

            var actions = SetupControls.Row(panel);
            _controls.StyledButton(actions, L("Reroll", "重抽尺寸"), () => RerollBodies(key, false))
                .interactable = !protectedGroup && !item.Fixed && !home;
            if (!moon)
            {
                _controls.StyledButton(actions, L("Reroll group", "重抽整组"), () => RerollBodies(key, true)).interactable = !protectedGroup;
                _controls.StyledButton(actions, item.GroupLocked ? L("Unlock group", "解锁整组") : L("Lock group", "锁定整组"),
                    () => Change(n => n.GroupLocked = !n.GroupLocked), active: item.GroupLocked);
            }
            else
            {
                _controls.StyledButton(actions, L("Change parent", "更换母体"), () =>
                {
                    _transferMoon = !_transferMoon;
                    RenderTab();
                }, active: _transferMoon).interactable = !home && !protectedGroup;
            }

            if (_transferMoon && moon && !home && !protectedGroup)
            {
                for (int i = 0; i < primaries.Count; i++)
                {
                    var planet = primaries[i];
                    if (planet.Key == item.Parent || planet.GroupLocked || (!planet.Giant && planet.Steps < item.Steps) ||
                        tree.Children(planet.Key).Count >= 8 || birth && i == 0 && primaries.Count == 2) continue;
                    _controls.StyledButton(panel, L($"Move to orbit {i + 1}", $"移到第 {i + 1} 轨母体"),
                        () => MutateTree(t => t.Reparent(key, planet.Key)));
                }
            }
            var order = SetupControls.Row(panel);
            bool canMove = !protectedGroup && !home && !core;
            _controls.StyledButton(order, L("↑ Earlier", "↑ 前移"), () => MutateTree(t => t.Move(key, -1)))
                .interactable = canMove && slot > 0 && !(birth && !moon && slot == 2) &&
                    siblings[slot - 1].Key != tree.BirthKey && !tree.Protected(siblings[slot - 1]);
            _controls.StyledButton(order, L("↓ Later", "↓ 后移"), () => MutateTree(t => t.Move(key, 1)))
                .interactable = canMove && slot + 1 < siblings.Count && !tree.Protected(siblings[slot + 1]);
            _controls.StyledButton(order, L("Remove", "删除"), () =>
            {
                int count = tree.Children(key).Count;
                Ask(L($"Delete {address} and its {count} moons?", $"删除 {address} 及其 {count} 颗卫星？"),
                    () => MutateTree(t => { t.Remove(key); _bodyKey = item.Parent; }));
            }).interactable = canMove && (moon || primaries.Count > 1) &&
                !(birth && !moon && primaries.Count == 3 && tree.Children(primaries[0].Key).Count != 0);
            if (!moon)
            {
                var roles = SetupControls.Row(panel);
                _controls.StyledButton(roles, item.Giant ? L("To rocky", "改为岩质") : L("To giant", "改为巨行星"),
                    () => Change(n => { n.Giant = !n.Giant; n.ClearIncompatibleForRole(); })).interactable = canMove && !item.Fixed &&
                    (!item.Giant || tree.Children(key).All(child => child.Steps <= item.Steps));
                _controls.StyledButton(roles, L("+ Moon", "+ 添加卫星"), () =>
                    MutateTree(t => _bodyKey = t.Add(key, false, 2).Key)).interactable =
                    !protectedGroup && tree.Nodes.Count < 32 && tree.Children(key).Count < 8 &&
                    !(birth && primaryIndex == 0 && primaries.Count == 2);
            }

            var themeCard = _controls.Card(content, "Planet theme", L("Planet theme", "行星主题"), spacing: 4);
            if (item.ThemeId > 0)
                Paragraph(themeCard, GameIntegration.ThemeCatalog.DisplayName(item.ThemeId, _zh) + $" (#{item.ThemeId})", DspTheme.Cyan);
            else
            {
                _autoThemeLabel = _controls.Label(themeCard, L("Auto", "自动"), 17, DspTheme.Ink);
                RefreshAutoThemeLabel();
            }
            var themeToggle = SetupControls.Row(themeCard);
            _controls.StyledButton(themeToggle, _themePicker ? L("Hide themes ▴", "收起主题 ▴") : L("Choose theme ▾", "选择主题 ▾"), () =>
            {
                _themePicker = !_themePicker;
                RenderTab();
            }, height: 28, active: _themePicker).interactable = !protectedGroup;
            _controls.StyledButton(themeToggle, L("Auto", "恢复自动"), () =>
            {
                _themePicker = false;
                Change(n => n.ThemeId = 0);
            }, width: 84, height: 28).interactable = !protectedGroup && item.ThemeId != 0;
            if (_themePicker && !protectedGroup)
            {
                var options = GameIntegration.ThemeCatalog.EligibleThemes(item.Giant, home);
                RectTransform gridRow = null;
                for (int i = 0; i < options.Count; i++)
                {
                    if (i % 2 == 0) gridRow = SetupControls.Row(themeCard);
                    var opt = options[i];
                    string tag = GameIntegration.ThemeCatalog.Tag(opt, _zh);
                    string caption = string.IsNullOrEmpty(tag) ? opt.DisplayName : $"{opt.DisplayName} · {tag}";
                    int chosenId = opt.Id;
                    _controls.StyledButton(gridRow, caption, () =>
                    {
                        _themePicker = false;
                        Change(n => n.ThemeId = chosenId);
                    }, height: 26, active: item.ThemeId == chosenId).interactable = item.ThemeId != chosenId;
                }
            }
            if (home && item.ThemeId > 0 && item.ThemeId != 1)
                Paragraph(themeCard, L("Starter landing and Iron/Copper clusters remain intact. Waterworld is disabled for the birth world.",
                    "出生点与开局铁/铜矿簇保持不变；出生星禁用海洋世界主题。"), DspTheme.Cyan);

            var rotationCard = _controls.Card(content, "Rotation traits", L("Rotation traits", "旋转特性"), spacing: 4);
            var rotRow1 = SetupControls.Row(rotationCard);
            foreach (var choice in new[] { BodyRotationChoice.Auto, BodyRotationChoice.Normal, BodyRotationChoice.LaySide, BodyRotationChoice.ClockwiseRotate })
            {
                var picked = choice;
                _controls.StyledButton(rotRow1, RotationLabel(picked, _zh), () => Change(n => n.Rotation = picked),
                    height: 28, active: item.Rotation == picked).interactable = !protectedGroup && item.Rotation != picked;
            }
            if (!item.Giant)
            {
                var rotRow2 = SetupControls.Row(rotationCard);
                foreach (var choice in new[] { BodyRotationChoice.TidalLocked, BodyRotationChoice.TidalLocked2, BodyRotationChoice.TidalLocked4 })
                {
                    var picked = choice;
                    _controls.StyledButton(rotRow2, RotationLabel(picked, _zh), () => Change(n => n.Rotation = picked),
                        height: 28, active: item.Rotation == picked).interactable = !protectedGroup && item.Rotation != picked;
                }
            }
            if (moon && (item.Rotation == BodyRotationChoice.TidalLocked ||
                         item.Rotation == BodyRotationChoice.TidalLocked2 ||
                         item.Rotation == BodyRotationChoice.TidalLocked4))
                Paragraph(rotationCard, L("Locks to the parent planet's solar year for persistent day/night alignment with the star.",
                    "按母行星绕恒星公转周期同步，保持与恒星的昼夜锁定关系。"), DspTheme.Cyan);

            if (!item.Giant)
            {
                int incCount = CountBits(item.IncludeVeins);
                int excCount = CountBits(item.ExcludeVeins);
                string veinSummary = incCount == 0 && excCount == 0
                    ? L("Default", "默认")
                    : L($"Include {incCount} · Exclude {excCount}", $"必出 {incCount} · 禁用 {excCount}");
                var veinCard = _controls.Card(content, "Vein types", L("Vein types", "矿脉种类") + " · " + veinSummary, spacing: 4);
                var veinActions = SetupControls.Row(veinCard);
                _controls.StyledButton(veinActions, _veinEditor ? L("Hide vein types ▴", "收起矿脉种类 ▴") : L("Edit vein types ▾", "编辑矿脉种类 ▾"), () =>
                {
                    _veinEditor = !_veinEditor;
                    RenderTab();
                }, height: 28, active: _veinEditor).interactable = !protectedGroup;
                _controls.StyledButton(veinActions, L("Reset", "恢复默认"), () => Change(n =>
                {
                    n.IncludeVeins = 0;
                    n.ExcludeVeins = 0;
                }), width: 84, height: 28).interactable = !protectedGroup && (item.IncludeVeins != 0 || item.ExcludeVeins != 0);
                if (_veinEditor && !protectedGroup)
                {
                    RectTransform gridRow = null;
                    for (int t = 1; t < (int)EVeinType.Max; t++)
                    {
                        if ((t - 1) % 2 == 0) gridRow = SetupControls.Row(veinCard);
                        var veinType = (EVeinType)t;
                        uint bit = 1u << t;
                        bool included = (item.IncludeVeins & bit) != 0;
                        bool excluded = (item.ExcludeVeins & bit) != 0;
                        string prefix = included ? "+ " : excluded ? "× " : "";
                        Color? accent = included ? DspTheme.Success : excluded ? DspTheme.Danger : (Color?)null;
                        _controls.StyledButton(gridRow, prefix + VeinLabel(veinType, _zh),
                            () => Change(n => CycleVeinState(n, veinType)),
                            height: 26, active: included || excluded, accentOverride: accent);
                    }
                }
                if (home)
                    Paragraph(veinCard, L("The birth world always keeps its starter Iron and Copper clusters; excluding them suppresses only extra random clusters.",
                        "出生星始终保留开局铁矿与铜矿簇；禁用仅屏蔽额外随机矿簇。"), DspTheme.Cyan);
                Paragraph(veinCard, L("Veins generate natively on first scan or landing and preserve large-planet area scaling.",
                    "矿脉在首次扫描或降落时由原生算法生成，并保留大行星面积缩放。"), DspTheme.Muted);
            }
            var toolbar = SetupControls.Row(content);
            _controls.StyledButton(toolbar, L("+ Primary", "+ 主行星"), () => MutateTree(t => _bodyKey = t.Add(0, false, 2).Key))
                .interactable = primaries.Count < 16 && tree.Nodes.Count < 32;
            _controls.StyledButton(toolbar, L("Reroll all", "重抽未锁定"), () => RerollBodies(0, true));
            _controls.StyledButton(toolbar, L("Reset planets", "恢复行星"), () =>
                Ask(L("Return to generated planets?", "放弃行星树，恢复规则生成？"), () => ResetPart(true)));

            var list = _controls.Card(content, "Planet tree", L($"Bodies · {tree.Nodes.Count}/32", $"天体 · {tree.Nodes.Count}/32"), spacing: 3);
            void Row(DesignBody n, string label)
            {
                string prefix = n.Key == tree.BirthKey ? "★ " : n.Parent != 0 ? "↳ " : "";
                string text = n.Key == tree.BirthKey ? L("Birth", "出生星") : n.Parent != 0 ? L("Moon", "卫星") :
                    n.Giant ? L("Giant", "巨行星") : L("Rocky", "岩质行星");
                string state = tree.Protected(n) ? L(" · Group locked", " · 整组锁定") : n.Fixed ? L(" · Fixed", " · 已锁定") : "";
                _controls.StyledButton(list, prefix + label + "   " + text + "   " + SizeMultiplierLabel(n.Steps) + state + BodyOverrideBadge(n, _zh), () =>
                {
                    if (_bodyKey != n.Key) _themePicker = _veinEditor = false;
                    _bodyKey = n.Key;
                    _transferMoon = false;
                    RenderTab();
                    RestoreScroll(_leftScroll, 0);
                }, height: 28, active: key == n.Key);
            }
            for (int i = 0; i < primaries.Count; i++)
            {
                Row(primaries[i], (i + 1).ToString(CultureInfo.InvariantCulture));
                int number = 0;
                foreach (var child in tree.Children(primaries[i].Key)) Row(child, (i + 1) + "-" + (++number));
            }
            Paragraph(content, L("Locks protect design values. Orbit, theme and terrain may still change.",
                "锁定仅保护设计值，实际轨道、主题和地形仍可能变化。"), DspTheme.Muted);
        }
    }
}
