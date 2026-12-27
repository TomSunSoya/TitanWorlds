using System;
using System.Linq;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private bool _transferMoon, _themePicker, _veinEditor;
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
            int theme = CurrentDesignerPreview == null ? 0 :
                AutoThemeId(_previews, _draft.Edits?.For(_designHost)?.Planets, _designHost, _bodyKey);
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
            if (body.ThemeId != 0) parts.Add($"T{body.ThemeId}");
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

        private void MutateTree(Action<PlanetTree> action) => ChangeTree(tree =>
        {
            action(tree);
            return _selection;
        });

        private void ChangeTree(Func<PlanetTree, DesignerTarget> command)
        {
            if (!InDesigner || _confirmedAction != null || _system == null || _system.Mismatch || _system.Host != _designHost) return;
            try
            {
                var next = _draft.Edits?.Clone() ?? new GalaxyEdits(_draft.Seed, _draft.StarCount);
                var edit = next.For(_designHost);
                if (edit?.Planets == null)
                {
                    var preview = FindSystem(CurrentDesignerPreview, _designHost);
                    if (preview == null || !ReferenceEquals(_system.Result, preview) || _system.Tree != null) return;
                    if (edit == null)
                        next.Hosts.Add(_designHost, edit = new HostEdit { HostId = _designHost, NativeSeed = preview.NativeSeed });
                    edit.Planets = PlanetTree.Capture(preview);
                }
                var target = command(edit.Planets);
                edit.Validate(_draft.StarCount);
                ApplyDesign(next, select: target);
            }
            catch (TitanWorldsGenerationException e)
            {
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
            ApplyDesign(next, select: DesignerTarget.Star(_designHost));
        }

        private string DestinationReason(DesignerBodyRow candidate)
        {
            var moon = _system.Tree.Find(_bodyKey);
            return DesignerEditing.Destination(_system.Tree, _bodyKey, candidate.Target.Id) switch
            {
                MoonDestination.Allowed => L("Available", "可选择"),
                MoonDestination.Current => L("Current parent", "当前母体"),
                MoonDestination.Locked => L("Group locked", "整组已锁定"),
                MoonDestination.TooSmall => L("Too small", "母体过小") +
                    $" · {SizeMultiplierLabel(candidate.Steps)} < {SizeMultiplierLabel(moon.Steps)}",
                MoonDestination.Full => L("All 8 moon slots are occupied", "卫星槽位已满 8/8"),
                MoonDestination.BirthOrbit => L("Add a third primary first", "请先添加第三颗主行星"),
                _ => L("Protected body", "受保护的天体")
            };
        }

        private void SelectParent(DesignerTarget target)
        {
            if (!_transferMoon || _confirmedAction != null || _system.Tree == null || _system.Mismatch) return;
            var source = _system.Find(_selection);
            var candidate = _system.Find(target);
            if (source == null || candidate == null || candidate.IsMoon) return;
            if (DesignerEditing.Destination(_system.Tree, source.Target.Id, target.Id) != MoonDestination.Allowed)
            {
                SetNotice(DestinationReason(candidate), true);
                return;
            }
            Ask(L($"Move moon {source.Address} to planet {candidate.Address} in #{_designHost}? Its size and resource settings will be kept.",
                $"将 #{_designHost} 的卫星 {source.Address} 移至主行星 {candidate.Address}？尺寸与矿种设置将保留。"), () =>
            {
                if (!_transferMoon || !_selection.Equals(source.Target) ||
                    DesignerEditing.Destination(_draft.Edits?.For(_designHost)?.Planets, source.Target.Id, target.Id)
                    != MoonDestination.Allowed) return;
                _revealSelection = _resetProperties = true;
                MutateTree(tree => tree.Reparent(source.Target.Id, target.Id));
            });
        }

        private void ParentPicker(Transform content)
        {
            _studio.Button(content, L("Cancel move", "取消迁移"), CancelParent);
            DesignerParagraph(content, L("Pick a highlighted primary in the tree, diagram or list.",
                "在天体树、轨道图或下列选项中选择高亮母体。"));
            foreach (var row in _system.Rows)
            {
                if (row.IsMoon) continue;
                bool ok = _destinations.Contains(row.Target.Id);
                string caption = (ok ? "✓  " : "") + BodyTitle(row) + "  " + SizeMultiplierLabel(row.Steps) +
                    "\n" + DestinationReason(row);
                _studio.Button(content, caption, () => SelectParent(row.Target), height: 54, active: ok,
                    accentOverride: DesignerInk.Good, left: true).interactable = ok;
            }
        }

        private void CancelParent()
        {
            _transferMoon = false;
            SetNotice(null);
            _resetProperties = true;
            RenderTab();
        }

        private void ChangeRole(DesignBody body, string address)
        {
            void Apply()
            {
                _themePicker = _veinEditor = false;
                MutateTree(t =>
                {
                    var node = t.Find(body.Key);
                    node.Giant = !node.Giant;
                    node.ClearIncompatibleForRole();
                });
            }
            if (!DesignerEditing.ChangeClearsSettings(body)) { Apply(); return; }
            var lost = new System.Collections.Generic.List<string>();
            if (body.ThemeId > 0) lost.Add(L("theme", "指定主题"));
            if (body.IncludeVeins != 0 || body.ExcludeVeins != 0) lost.Add(L("vein overrides", "矿脉覆写"));
            if (body.Rotation is BodyRotationChoice.TidalLocked or BodyRotationChoice.TidalLocked2 or BodyRotationChoice.TidalLocked4)
                lost.Add(L("tidal lock or resonance", "潮汐锁定或共振"));
            Ask(L($"Change #{_designHost} / {address} and clear {string.Join(", ", lost)}?",
                $"切换 #{_designHost} / {address} 的类别并清除{string.Join("、", lost)}？"), Apply);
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

        private void AddPrimaryOrbit()
        {
            if (!_system.CanAddPrimary) return;
            ChangeTree(tree => _system.AddPrimary(tree, _selection));
        }

        private void ConfirmBodyRemoval(DesignerTarget target)
        {
            var row = _system.Find(target);
            if (!_system.CanRemove(row)) return;
            string affected = string.Join(", ", _system.Rows.Where(r => r.Parent == row.Target.Id).Select(r => r.Address));
            string suffix = affected.Length == 0 ? "" : L($" and moons {affected}", $" 及卫星 {affected}");
            string title = row.IsMoon ? BodyTitle(row) : L($"orbit {row.Address} and its planet", $"轨道 {row.Address} 上的行星");
            Ask(L($"Remove #{_designHost} / {title}{suffix}?", $"删除 #{_designHost} / {title}{suffix}？"), () =>
            {
                var current = _system?.Find(target);
                if (current == null || (row.Node == null ? current.Result != row.Result : current.Node != row.Node)) return;
                ChangeTree(tree => _system.RemoveBody(tree, current, _selection));
            });
        }

        private void RenderPrimaryOrbits(Transform content)
        {
            if (_system.Rows.Count == 0) return;
            var card = _studio.Card(content, "Primary orbits", spacing: 4);
            var header = _studio.Row(card);
            int count = _system.PrimaryCount;
            _studio.Line(header, L("Planet orbits", "主行星轨道") + $"  {count}/{PlanetaryLayout.MaximumPrimaries}",
                16, DesignerInk.Amber, 34);
            _studio.Button(header, L("+ Add orbit", "+ 新增轨道"), AddPrimaryOrbit, 108, active: true)
                .interactable = _system.CanAddPrimary && (_system.Tree != null || CurrentDesignerPreview != null);
            if (!_system.CanAddPrimary)
                DesignerParagraph(card, L("Limit: 16 planet orbits or 32 bodies.", "本系最多 16 条主轨道、32 个天体。"), DesignerInk.Warning);
            if (_system.Tree == null)
                DesignerParagraph(card, L("Adding or removing an orbit captures this layout.", "增删轨道会固定当前行星布局。"));
            foreach (var planet in _system.Rows)
            {
                if (planet.IsMoon) continue;
                var row = _studio.Row(card);
                int moons = _system.Rows.Count(r => r.Parent == planet.Target.Id);
                string caption = BodyTitle(planet) + "  " + SizeMultiplierLabel(planet.Steps) +
                    L($"  ·  Moons {moons}", $"  ·  卫星 {moons}");
                _studio.Button(row, caption, () => SelectDesignerObject(planet.Target), left: true);
                bool remove = _system.CanRemove(planet);
                _studio.Button(row, remove ? L("Remove", "删除") : L("Protected", "保护"),
                    () => ConfirmBodyRemoval(planet.Target), 78, active: remove, accentOverride: DesignerInk.Danger)
                    .interactable = remove;
            }
        }

        private void RenderMoonList(Transform content, DesignerBodyRow primary)
        {
            int key = primary.Target.Id;
            var moons = _system.Rows.Where(r => r.Parent == key).ToList();
            var card = _studio.Card(content, "Moons of " + primary.Address, spacing: 4);
            var header = _studio.Row(card);
            _studio.Line(header, L("Moons", "卫星列表") + $"  {moons.Count}/{PlanetaryLayout.MaximumMoonsPerParent}",
                16, DesignerInk.Amber, 34);
            bool needsThird = _designHost == 1 && primary.Ordinal == 1 && _system.PrimaryCount == 2;
            bool full = moons.Count >= PlanetaryLayout.MaximumMoonsPerParent;
            bool atLimit = _system.Rows.Count >= PlanetaryLayout.MaximumBodies;
            _studio.Button(header, L("+ Moon", "+ 添加卫星"), () =>
                ChangeTree(t => _system.AddMoon(t, primary.Target)), 108, active: true).interactable =
                !needsThird && !full && !atLimit && primary.Node?.GroupLocked != true &&
                (_system.Tree != null || CurrentDesignerPreview != null);
            if (needsThird || full || atLimit)
                DesignerParagraph(card, needsThird ? L("Add a third primary before assigning moons to orbit I.", "先添加第三颗主行星，才能给首轨添加卫星。") :
                    full ? L("All 8 moon slots are occupied.", "卫星槽位已满 8/8。") :
                    L("This system has reached 32 bodies.", "本系天体已满 32 个。"), DesignerInk.Warning);
            else if (moons.Count == 0)
                DesignerParagraph(card, L("No moons yet.", "当前主行星暂无卫星。"));
            for (int i = 0; i < moons.Count; i += 2)
            {
                var line = _studio.Row(card);
                for (int j = i; j < Math.Min(i + 2, moons.Count); j++)
                {
                    var moon = moons[j];
                    string text = moon.Address + "  " + SizeMultiplierLabel(moon.Steps) +
                        (moon.Birth ? L("  Home", "  出生星") : "") +
                        (moon.Node?.HasOverrides == true ? " ◆" : "");
                    _studio.Button(line, text, () => SelectDesignerObject(moon.Target),
                        active: moon.Birth, accentOverride: DesignerInk.Gold);
                }
            }
        }

        private void RenderPlanetDesigner(Transform content, HostEdit edit, SystemPreview system)
        {
            var tree = edit?.Planets;
            var selected = _system.Find(_selection);
            if (selected == null) return;
            if (selected.IsMoon && !_transferMoon)
            {
                var parent = _system.Rows.First(r => !r.IsMoon && r.Target.Id == selected.Parent);
                _studio.Button(content, L("← Parent ", "← 返回母行星 ") + parent.Address,
                    () => SelectDesignerObject(parent.Target), active: true);
            }
            if (tree == null)
            {
                DesignerParagraph(content, L("Inherited from the current preview. Editing captures this layout. Reordering can change IDs, terrain and resources.",
                    "当前继承规则。编辑会固定本系行星树，调序可能改变编号、地形和资源。"));
                _studio.Button(content, L("Edit these planets", "编辑当前行星布局"), () =>
                    ChangeTree(t => _system.CaptureSelection(t, _selection)), primary: true, height: 40)
                    .interactable = system != null && CurrentDesignerPreview != null;
                if (!selected.IsMoon) RenderMoonList(content, selected);
                _studio.Button(content, selected.IsMoon ? L("Remove moon", "删除卫星") : L("Remove planet", "删除行星"),
                    () => ConfirmBodyRemoval(selected.Target), active: true, accentOverride: DesignerInk.Danger)
                    .interactable = _system.CanRemove(selected) && system != null && CurrentDesignerPreview != null;
                return;
            }
            if (_transferMoon)
            {
                ParentPicker(content);
                return;
            }
            bool birth = _designHost == 1;
            var primaries = tree.Children(0);
            DesignBody item = tree.Find(_bodyKey);
            if (item == null) return;
            bool moon = item.Parent != 0;
            bool protectedGroup = tree.Protected(item);
            bool home = item.Key == tree.BirthKey;
            int primaryIndex = primaries.FindIndex(n => n.Key == (moon ? item.Parent : item.Key));
            bool core = birth && !moon && primaryIndex < 2;
            var siblings = tree.Children(item.Parent);
            int slot = siblings.IndexOf(item);
            string address = selected.Address;
            string kind = home ? L("Birth world", "出生星") : moon ? L("Moon", "卫星") :
                item.Giant ? L("Giant", "巨行星") : L("Rocky", "岩质行星");
            var panel = _studio.Card(content, "Planet properties", address + "   " + kind);
            int key = item.Key;
            void Change(Action<DesignBody> action) => MutateTree(t => action(t.Find(key)));
            var sizes = _studio.Row(panel);
            _studio.Button(sizes, "−", () => Change(n => n.Steps--), 38).interactable =
                !protectedGroup && !item.Fixed && item.Steps > 2 && (item.Giant || tree.Children(key).All(m => m.Steps < item.Steps));
            int radius = item.Steps * (item.Giant ? 400 : 100);
            _studio.Line(sizes, SizeMultiplierLabel(item.Steps) + " · " + radius + " m", 16, DesignerInk.Amber, 34, TextAnchor.MiddleCenter);
            _studio.Button(sizes, "+", () => Change(n => n.Steps++), 38).interactable =
                !protectedGroup && !item.Fixed && item.Steps < 10 &&
                (!moon || primaries[primaryIndex].Giant || item.Steps < primaries[primaryIndex].Steps);
            _studio.Button(sizes, item.Fixed ? L("Unlock", "解锁") : L("Fix size", "锁定尺寸"),
                () => Change(n => n.Fixed = !n.Fixed), 84, active: item.Fixed).interactable = !protectedGroup;

            var actions = _studio.Row(panel);
            _studio.Button(actions, L("Reroll", "重抽尺寸"), () => RerollBodies(key, false))
                .interactable = !protectedGroup && !item.Fixed && !home;
            if (!moon)
            {
                _studio.Button(actions, L("Reroll group", "重抽整组"), () => RerollBodies(key, true)).interactable = !protectedGroup;
                _studio.Button(actions, item.GroupLocked ? L("Unlock group", "解锁整组") : L("Lock group", "锁定整组"),
                    () => Change(n => n.GroupLocked = !n.GroupLocked), active: item.GroupLocked);
            }
            else
            {
                _studio.Button(actions, L("Change parent", "更换母体"), () =>
                {
                    _transferMoon = true;
                    _resetProperties = true;
                    _orbitScope = OrbitScope.System;
                    _orbitCamera.Reset();
                    RenderTab();
                }, active: _transferMoon).interactable = !home && !protectedGroup;
            }

            if (home)
                DesignerParagraph(panel, L("Birth moon 103 stays on the second primary.", "出生星 103 固定在第二颗主行星。"), DesignerInk.Warning);
            if (protectedGroup || item.Fixed)
                DesignerParagraph(panel, protectedGroup ? L("The group lock protects the primary and all its moons.", "组锁保护母体和直属卫星。") :
                    L("Size is fixed. Orbits, themes and terrain may change.", "锁定尺寸阻止调节和重抽，轨道、主题和地形仍可能变化。"));
            var order = _studio.Row(panel);
            bool canMove = !protectedGroup && !home && !core;
            _studio.Button(order, L("↑ Earlier", "↑ 前移"), () => MutateTree(t => t.Move(key, -1)))
                .interactable = canMove && slot > 0 && !(birth && !moon && slot == 2) &&
                    siblings[slot - 1].Key != tree.BirthKey && !tree.Protected(siblings[slot - 1]);
            _studio.Button(order, L("↓ Later", "↓ 后移"), () => MutateTree(t => t.Move(key, 1)))
                .interactable = canMove && slot + 1 < siblings.Count && !tree.Protected(siblings[slot + 1]);
            if (!moon)
            {
                var roles = _studio.Row(panel);
                _studio.Button(roles, item.Giant ? L("To rocky", "改为岩质") : L("To giant", "改为巨行星"),
                    () => ChangeRole(item, address)).interactable = canMove && !item.Fixed &&
                    (!item.Giant || tree.Children(key).All(child => child.Steps <= item.Steps));
                _studio.Button(roles, L("Planet orbits", "主行星轨道"), () =>
                    SelectDesignerObject(DesignerTarget.Star(_designHost)));
                RenderMoonList(content, selected);
            }

            var themeCard = _studio.Card(content, "Planet theme", L("Planet theme", "行星主题"), spacing: 4);
            if (item.ThemeId > 0)
                DesignerParagraph(themeCard, GameIntegration.ThemeCatalog.DisplayName(item.ThemeId, _zh) + $" (#{item.ThemeId})", DesignerInk.Amber);
            else
            {
                _autoThemeLabel = _controls.Label(themeCard, L("Auto", "自动"), 17, DesignerInk.Text);
                RefreshAutoThemeLabel();
            }
            var themeToggle = _studio.Row(themeCard);
            _studio.Button(themeToggle, _themePicker ? L("Hide themes ▴", "收起主题 ▴") : L("Choose theme ▾", "选择主题 ▾"), () =>
            {
                _themePicker = !_themePicker;
                RenderTab();
            }, height: 28, active: _themePicker).interactable = !protectedGroup;
            _studio.Button(themeToggle, L("Auto", "恢复自动"), () =>
            {
                _themePicker = false;
                Change(n => n.ThemeId = 0);
            }, width: 84, height: 28).interactable = !protectedGroup && item.ThemeId != 0;
            if (_themePicker && !protectedGroup)
            {
                var options = GameIntegration.ThemeCatalog.EligibleThemes(item.Giant, home);
                var search = _studio.Search(themeCard, "", L("Filter by name, type or #ID", "按名称、类型或 #编号筛选"), null);
                TrackInputCancellation(search);
                var results = SetupControls.Column(themeCard, "Eligible themes", 4);
                search.onValueChanged.AddListener(Filter);
                Filter("");
                void Filter(string query)
                {
                    ClearChildren(results);
                    int shown = 0;
                    RectTransform gridRow = null;
                    foreach (var opt in options)
                    {
                        string tag = GameIntegration.ThemeCatalog.Tag(opt, _zh);
                        string caption = string.IsNullOrEmpty(tag) ? opt.DisplayName : $"{opt.DisplayName} · {tag}";
                        if (!DesignerSearch.MatchesName(caption, opt.Id, query)) continue;
                        if (shown++ % 2 == 0) gridRow = _studio.Row(results, 44);
                        int chosenId = opt.Id;
                        _studio.Button(gridRow, caption, () =>
                        {
                            _themePicker = false;
                            Change(n => n.ThemeId = chosenId);
                        }, height: 44, active: item.ThemeId == chosenId).interactable = item.ThemeId != chosenId;
                    }
                    if (shown == 0) DesignerParagraph(results, L("No matching theme.", "没有匹配主题。"));
                }
            }
            if (home)
                DesignerParagraph(themeCard, L("Starter landing and Iron/Copper clusters remain intact. Waterworld is disabled for the birth world.",
                    "出生点与开局铁/铜矿簇保持不变；出生星禁用海洋世界主题。"), DesignerInk.Amber);

            var rotationCard = _studio.Card(content, "Rotation traits", L("Rotation traits", "旋转特性"), spacing: 4);
            var rotRow1 = _studio.Row(rotationCard);
            foreach (var choice in new[] { BodyRotationChoice.Auto, BodyRotationChoice.Normal, BodyRotationChoice.LaySide, BodyRotationChoice.ClockwiseRotate })
            {
                var picked = choice;
                _studio.Button(rotRow1, RotationLabel(picked, _zh), () => Change(n => n.Rotation = picked),
                    height: 28, active: item.Rotation == picked).interactable = !protectedGroup && item.Rotation != picked;
            }
            if (!item.Giant)
            {
                var rotRow2 = _studio.Row(rotationCard, 40);
                foreach (var choice in new[] { BodyRotationChoice.TidalLocked, BodyRotationChoice.TidalLocked2, BodyRotationChoice.TidalLocked4 })
                {
                    var picked = choice;
                    _studio.Button(rotRow2, RotationLabel(picked, _zh), () => Change(n => n.Rotation = picked),
                        height: 28, active: item.Rotation == picked).interactable = !protectedGroup && item.Rotation != picked;
                }
            }
            if (!moon && item.Rotation == BodyRotationChoice.TidalLocked)
                DesignerParagraph(rotationCard, L("The same face stays toward the star.", "同一面持续朝向恒星。"));
            if (moon && (item.Rotation == BodyRotationChoice.TidalLocked ||
                         item.Rotation == BodyRotationChoice.TidalLocked2 ||
                         item.Rotation == BodyRotationChoice.TidalLocked4))
                DesignerParagraph(rotationCard, L("Locks to the parent planet's solar year for persistent day/night alignment with the star.",
                    "按母行星绕恒星公转周期同步，保持与恒星的昼夜锁定关系。"), DesignerInk.Amber);

            if (!item.Giant)
            {
                int incCount = CountBits(item.IncludeVeins);
                int excCount = CountBits(item.ExcludeVeins);
                string veinSummary = incCount == 0 && excCount == 0
                    ? L("Default", "默认")
                    : L($"Include {incCount} · Exclude {excCount}", $"必出 {incCount} · 禁用 {excCount}");
                var veinCard = _studio.Card(content, "Vein types", L("Vein types", "矿脉种类") + " · " + veinSummary, spacing: 4);
                var veinActions = _studio.Row(veinCard);
                _studio.Button(veinActions, _veinEditor ? L("Hide vein types ▴", "收起矿脉种类 ▴") : L("Edit vein types ▾", "编辑矿脉种类 ▾"), () =>
                {
                    _veinEditor = !_veinEditor;
                    RenderTab();
                }, height: 28, active: _veinEditor).interactable = !protectedGroup;
                _studio.Button(veinActions, L("Reset", "恢复默认"), () => Change(n =>
                {
                    n.IncludeVeins = 0;
                    n.ExcludeVeins = 0;
                }), width: 84, height: 28).interactable = !protectedGroup && (item.IncludeVeins != 0 || item.ExcludeVeins != 0);
                if (_veinEditor && !protectedGroup)
                {
                    DesignerParagraph(veinCard, L("Click a mineral to cycle Default, Include and Exclude.",
                        "点击矿物，依次切换默认、必出和禁用。"));
                    RectTransform gridRow = null;
                    for (int t = 1; t < (int)EVeinType.Max; t++)
                    {
                        if ((t - 1) % 2 == 0) gridRow = _studio.Row(veinCard, 44);
                        var veinType = (EVeinType)t;
                        uint bit = 1u << t;
                        bool included = (item.IncludeVeins & bit) != 0;
                        bool excluded = (item.ExcludeVeins & bit) != 0;
                        string state = included ? L("+ Include", "+ 必出") : excluded ? L("× Exclude", "× 禁用") : L("Default", "默认");
                        Color? accent = included ? DesignerInk.Good : excluded ? DesignerInk.Danger : (Color?)null;
                        _studio.Button(gridRow, VeinLabel(veinType, _zh) + "\n" + state, () => Change(n => CycleVeinState(n, veinType)),
                            height: 44, active: included || excluded, accentOverride: accent);
                    }
                }
                if (home)
                    DesignerParagraph(veinCard, L("The birth world always keeps its starter Iron and Copper clusters; excluding them suppresses only extra random clusters.",
                        "出生星始终保留开局铁矿与铜矿簇；禁用仅屏蔽额外随机矿簇。"), DesignerInk.Amber);
                DesignerParagraph(veinCard, L("Veins generate natively on first scan or landing and preserve large-planet area scaling.",
                    "矿脉在首次扫描或降落时由原生算法生成，并保留大行星面积缩放。"), DesignerInk.Secondary);
            }
            var toolbar = _studio.Row(content);
            _studio.Button(toolbar, L("+ Add orbit", "+ 新增轨道"), AddPrimaryOrbit)
                .interactable = _system.CanAddPrimary && (_system.Tree != null || CurrentDesignerPreview != null);
            _studio.Button(toolbar, L("Reroll unlocked", "重抽未锁定"), () => RerollBodies(0, true));
            if (!_system.CanAddPrimary)
                DesignerParagraph(content, L("Limit: 16 primaries and 32 bodies in total.", "上限为 16 颗主行星、32 个天体。"), DesignerInk.Warning);
            _studio.Button(content, L("Reset planets", "恢复行星"), () =>
                Ask(L($"Reset all planets and moons in #{_designHost}? Stellar choices stay.",
                    $"恢复 #{_designHost} 的全部行星与卫星？保留恒星设置。"), () => ResetPart(true)));
            _studio.Button(content, moon ? L("Remove moon", "删除卫星") : L("Remove planet", "删除行星"),
                () => ConfirmBodyRemoval(selected.Target), active: true, accentOverride: DesignerInk.Danger)
                .interactable = _system.CanRemove(selected);
        }
    }
}
