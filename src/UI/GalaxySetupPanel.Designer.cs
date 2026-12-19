using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private bool _designing;
        private int _designHost = 1, _designMember;
        private GalaxyPreview _designSource;
        private readonly DesignerStarMap.View _view = new DesignerStarMap.View();
        private readonly List<GalaxyEdits> _undo = new List<GalaxyEdits>();
        private readonly List<GalaxyEdits> _redo = new List<GalaxyEdits>();

        private bool CanDesign => _draft.Mode == GenerationMode.Master &&
            _draft.Master?.UsesGalaxyMultiplicity == true && _draft.Layout.PlanetaryLayout?.UsesBirthSize == true;

        private void ClearDesigner()
        {
            _designing = false;
            _designSource = null;
            _designMember = 0;
            _designHost = 1;
            _undo.Clear();
            _redo.Clear();
        }

        private void ToggleDesigner()
        {
            if (!CanDesign || _hunt.IsRunning) return;
            if (!_designing)
            {
                if (_previews.Result == null && _draft.Edits == null)
                {
                    SetNotice(L("Wait for a valid preview before editing.", "请先完成一次有效预览。"), true);
                    return;
                }
                _designSource = _previews.Result;
                if (_designSource == null)
                    foreach (int host in _draft.Edits.Hosts.Keys) { _designHost = host; break; }
                else if (_designHost > _designSource.StarCount) _designHost = 1;
            }
            _designing = !_designing;
            SetNotice(null);
            RenderTab();
            RebuildPreview(resetScroll: true);
            RestoreScroll(_leftScroll, 0);
        }

        private void SelectDesignHost(int id)
        {
            if (!_designing || _showProfiles || _confirmedAction != null || id < 1 || id > _draft.StarCount) return;
            _designHost = id;
            _designMember = 0;
            RenderTab();
            RebuildPreview(resetScroll: true);
            RestoreScroll(_leftScroll, 0);
        }

        private void RenderDesignerMap(Transform content, GalaxyPreview preview)
        {
            var system = preview.Systems[_designHost - 1];
            var card = _controls.Card(content, "Galaxy map", L("Galaxy map", "银河星图") +
                $"   ·   #{system.StarId}   {system.Name}   {system.DistanceLy:0.00} ly", paddingV: 6);
            var background = SetupControls.Node(card, "Galaxy backdrop");
            SetupControls.Size(background, 352);
            SetupControls.Background(background, new Color(0.016f, 0.039f, 0.068f, 0.96f));
            var map = SetupControls.Node(background, "Select a host");
            SetupControls.Fill(map);
            map.gameObject.AddComponent<DesignerStarMap>().Bind(preview, _draft.Edits, _view, _designHost, id =>
            {
                if (_previews.Status == PreviewStatus.Succeeded && ReferenceEquals(_previews.Result, preview))
                    SelectDesignHost(id);
            });
            Paragraph(card, L("Drag to rotate · click again to cycle overlaps · gold ring = home · green diamond = edited",
                "拖动旋转 · 重复点选切换重叠星点 · 金环为出生系 · 绿色菱形为已编辑"));
            Paragraph(card, SystemSpectrum(preview, system) + "  ·  " +
                L($"{system.MemberCount} stars / {system.Bodies.Count} bodies", $"{system.MemberCount} 颗恒星 / {system.Bodies.Count} 个行星天体"), DspTheme.Cyan);
            if (system.MemberCount > 1) RenderGalacticSystemPreview(content, preview, system.StarId);
            var hosts = _controls.Card(content, "Map host list", L("Select by system number", "按星系编号选择"));
            RectTransform row = null;
            foreach (SystemPreview item in preview.Systems)
            {
                if ((item.StarId - 1) % 8 == 0) row = SetupControls.Row(hosts);
                int id = item.StarId;
                _controls.StyledButton(row, (_draft.Edits?.For(id) == null ? "" : "◆") + id,
                    () => SelectDesignHost(id), active: id == _designHost);
            }
        }

        private void ApplyDesign(GalaxyEdits next, bool remember = true)
        {
            if (remember)
            {
                _undo.Add(_draft.Edits);
                if (_undo.Count > 30) _undo.RemoveAt(0);
                _redo.Clear();
            }
            _draft.Edits = next?.Hosts.Count > 0 ? next : null;
            _selectedProfile = null;
            SetNotice(null);
            SchedulePreview();
            RenderTab();
        }

        private void TravelDesign(List<GalaxyEdits> source, List<GalaxyEdits> target)
        {
            if (source.Count == 0) return;
            target.Add(_draft.Edits);
            GalaxyEdits next = source[source.Count - 1];
            source.RemoveAt(source.Count - 1);
            ApplyDesign(next, false);
        }

        private void EditHost(Action<HostEdit> update)
        {
            var next = _draft.Edits?.Clone() ?? new GalaxyEdits(_draft.Seed, _draft.StarCount);
            HostEdit edit = next.For(_designHost);
            if (edit == null)
            {
                if (_designSource == null) return;
                SystemPreview system = _designSource.Systems[_designHost - 1];
                edit = new HostEdit { HostId = system.StarId, NativeSeed = system.NativeSeed };
                edit.Resize(system.MemberCount);
                if (_designHost == 1)
                    for (int i = 1; i < edit.Members.Length && i < _draft.Master.Stars.Length; i++)
                    {
                        MasterStar star = _draft.Master.Stars[i];
                        if (star.StellarType == MasterStellarType.Vanilla)
                            edit.Members[i] = (StarChoice)star.Spectrum;
                        else if (Enum.TryParse(star.StellarType.ToString(), out StarChoice choice)) edit.Members[i] = choice;
                    }
                next.Hosts.Add(edit.HostId, edit);
            }
            update(edit);
            ApplyDesign(next);
        }

        private void RestoreHost()
        {
            var next = _draft.Edits?.Clone();
            next?.Hosts.Remove(_designHost);
            _designMember = 0;
            ApplyDesign(next);
        }

        private void RenderDesigner(Transform content)
        {
            var tools = SetupControls.Row(content);
            _controls.StyledButton(tools, L("‹ Rules", "‹ 返回规则"), ToggleDesigner);
            _controls.StyledButton(tools, L("Undo", "撤销"), () => TravelDesign(_undo, _redo)).interactable = _undo.Count > 0;
            _controls.StyledButton(tools, L("Redo", "重做"), () => TravelDesign(_redo, _undo)).interactable = _redo.Count > 0;

            var edit = _draft.Edits?.For(_designHost);
            SystemPreview system = _designSource?.Systems[_designHost - 1];
            var group = _controls.Card(content, "Selected system", L($"System #{_designHost}", $"星系 #{_designHost}") +
                (_designHost == 1 ? L(" · Birth", " · 出生") : "") +
                (edit != null ? L(" · Edited", " · 已编辑") : L(" · Inherited", " · 继承")));
            var pager = SetupControls.Row(group);
            _controls.StyledButton(pager, L("‹ Previous", "‹ 上一系"), () => SelectDesignHost(_designHost - 1))
                .interactable = system != null && _designHost > 1;
            _controls.StyledButton(pager, L("Next ›", "下一系 ›"), () => SelectDesignHost(_designHost + 1))
                .interactable = system != null && _designHost < _draft.StarCount;
            _controls.StyledButton(pager, L("Reset system", "恢复本系"), () =>
                Ask(L("Remove this system's edits?", "移除本星系的全部手工设置？"), RestoreHost)).interactable = edit != null;
            if (_draft.Edits != null)
            {
                var links = SetupControls.Row(group);
                int n = 0;
                foreach (int id in _draft.Edits.Hosts.Keys)
                {
                    if (n++ > 0 && n % 6 == 1) links = SetupControls.Row(group);
                    _controls.StyledButton(links, "#" + id, () => SelectDesignHost(id), active: id == _designHost);
                }
            }
            if (system == null && edit == null) return;
            int count = edit?.Members.Length ?? system.MemberCount;
            _designMember = Math.Min(_designMember, count - 1);
            Heading(group, L("Stars in this system", "本系恒星数量"));
            RectTransform choices = SetupControls.Row(group);
            for (int i = 1; i <= 4; i++)
            {
                int requested = i;
                _controls.StyledButton(choices, i.ToString(), () =>
                {
                    if (requested < count)
                        Ask(L("Remove the outer members and their settings?", "移除多出的成员及其设置？"),
                            () => EditHost(h => h.Resize(requested)));
                    else EditHost(h => h.Resize(requested));
                }, active: count == i);
            }
            var tabs = SetupControls.Row(group);
            for (int i = 0; i < count; i++)
            {
                int member = i;
                _controls.StyledButton(tabs, i == 0 ? L("A · Primary", "A · 主星") :
                    ((char)('A' + member)) + L(" · Star", " · 伴星"), () => { _designMember = member; RenderTab(); },
                    active: member == _designMember);
            }
            int slot = _designMember;
            StarChoice selected = edit?.Members[slot] ?? StarChoice.Auto;
            var types = _controls.Card(content, "Stellar choices", L("Stellar type", "恒星类型"));
            void Choice(Transform row, StarChoice value, string label)
            {
                _controls.StyledButton(row, label, () => EditHost(h =>
                {
                    h.Members[slot] = value;
                    h.Rolls[slot] = 0;
                }), active: selected == value);
            }
            Choice(types, StarChoice.Auto, slot == 0 ? L("Keep native primary", "保留原生主星") : L("Automatic companion", "自动选择伴星"));
            RectTransform main = SetupControls.Row(types);
            for (int i = 1; i <= 7; i++) Choice(main, (StarChoice)i, ((StarChoice)i).ToString());
            var giants = SetupControls.Row(types);
            Choice(giants, StarChoice.RedGiant, L("Red giant", "红巨星"));
            Choice(giants, StarChoice.BlueGiant, L("Blue giant", "蓝巨星"));
            var compact = SetupControls.Row(types);
            Choice(compact, StarChoice.WhiteDwarf, L("White dwarf", "白矮星"));
            Choice(compact, StarChoice.NeutronStar, L("Neutron star", "中子星"));
            Choice(compact, StarChoice.BlackHole, L("Black hole", "黑洞"));
            if (selected != StarChoice.Auto)
                _controls.StyledButton(types, L("Reroll same type", "重抽同型参数") + "  ·  " + edit.Rolls[slot],
                    () => EditHost(h => h.Rolls[slot]++)).interactable = edit.Rolls[slot] < int.MaxValue;
            if (_designHost == 1 && edit?.HasPrimary == true)
                Paragraph(types, L("Experimental birth star. Landing, resources and the opening flight still need in-game verification.",
                    "实验性出生主星，落地、资源和开场飞行仍待实机验证。"), DspTheme.Amber);
        }
    }
}
