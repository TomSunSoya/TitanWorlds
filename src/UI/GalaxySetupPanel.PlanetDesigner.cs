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
        private bool _planetTab, _transferMoon;
        private int _bodyKey;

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
                    () => Change(n => n.Giant = !n.Giant)).interactable = canMove && !item.Fixed &&
                    (!item.Giant || tree.Children(key).All(child => child.Steps <= item.Steps));
                _controls.StyledButton(roles, L("+ Moon", "+ 添加卫星"), () =>
                    MutateTree(t => _bodyKey = t.Add(key, false, 2).Key)).interactable =
                    !protectedGroup && tree.Nodes.Count < 32 && tree.Children(key).Count < 8 &&
                    !(birth && primaryIndex == 0 && primaries.Count == 2);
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
                _controls.StyledButton(list, prefix + label + "   " + text + "   " + SizeMultiplierLabel(n.Steps) + state, () =>
                {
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
