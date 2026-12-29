using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private enum DesignerDetail { Closed, Orbits, Changes, Limits, Status }
        private DesignerControls _studio;
        private DesignerWindow _desk;
        private DesignerSystem _system;
        private DesignerMap _galaxyMap;
        private readonly HashSet<int> _destinations = new HashSet<int>();
        private readonly HashSet<int> _visibleHosts = new HashSet<int>();
        private readonly List<int> _hostMatches = new List<int>();
        private int _galaxyPage;
        private const int HostsPerPage = 10;
        private bool _resetProperties, _revealSelection;
        private DesignerDetail _designerDetail;
        private CentralMultiStarContract _sampledCentral;
        private StellarTracks _stellarTracks;
        private Text _resolvedReading;
        private GalaxyEdits _savedEdits;
        private bool _savedRules;
        private Text _systemName;
        private Button _previousHost, _nextHost;
        private Button _copySystem;
        private string _chartFeedback;
        private float _treeOffset, _galaxyOffset;
        private bool _renderingDesigner;

        private void DesignerParagraph(Transform parent, string text, Color? color = null) =>
            _studio.Label(parent, text, 16, color ?? DesignerInk.Secondary);

        private void ReleaseDesignerPreview()
        {
            _pendingFocus = null;
            _desk?.Chart.Release();
            _system = null;
            _systemName = null;
            _previousHost = _nextHost = null;
            _copySystem = null;
            _copiedTarget = null;
            _autoThemeLabel = _resolvedReading = null;
            _designSource = null;
            _changes = null;
            _previewedEdits = null;
            _galaxyMap = null;
            _stellarTracks = null;
            _sampledCentral = null;
            _chartFeedback = null;
            _designerDetail = DesignerDetail.Closed;
            _treeOffset = _galaxyOffset = 0;
            _destinations.Clear();
            _hostMatches.Clear();
            _visibleHosts.Clear();
        }

        private void EnsureDesignerWindow()
        {
            if (_desk != null) return;
            _studio ??= new DesignerControls(_controls);
            _desk = new DesignerWindow(_overlay, _controls, _studio, _zh, PickDesignerTarget,
                DescribeTarget, () => ToggleDesignerDetail(DesignerDetail.Changes), Confirm,
                CancelConfirmation, Start, SchedulePreview, () => ShowProfiles(true), LocateDesignerError);
        }

        private void SwitchDesignerWindow()
        {
            if (InDesigner)
            {
                EnsureDesignerWindow();
                _window.gameObject.SetActive(false);
                _desk.Resize(_overlay.rect.size, _drawerOpen);
                _desk.Root.gameObject.SetActive(true);
            }
            else
            {
                if (_desk != null && _desk.Root.gameObject.activeSelf) _desk.Hide();
                _window.gameObject.SetActive(true);
            }
        }

        private void RenderDesignerWorkspace(bool completed = false)
        {
            if (_renderingDesigner || !InDesigner || _desk == null) return;
            _renderingDesigner = true;
            try
            {
                var preview = CurrentDesignerPreview;
                var result = FindSystem(preview, _designHost);
                var edit = _draft.Edits?.For(_designHost);
                var previous = _system;
                if (_system == null || _system.Host != _designHost || !ReferenceEquals(_system.Result, result) ||
                    !ReferenceEquals(_system.Tree, edit?.Planets) || _system.MemberCount !=
                        (edit?.Members.Length > 0 ? edit.Members.Length : result?.MemberCount ?? 1))
                    _system = new DesignerSystem(_designHost, edit, result);

                var safe = _system.Resolve(_selection);
                if (_pendingFocus.HasValue && preview != null)
                {
                    safe = _pendingFocus.Value.Resolve(_system) ?? safe;
                    _pendingFocus = null;
                }
                bool changed = !safe.Equals(_selection);
                if (changed) ResetDesignerSelection(safe);
                if (_system.Mismatch) _transferMoon = false;
                _destinations.Clear();
                if (_transferMoon)
                    foreach (var row in _system.Rows)
                        if (!row.IsMoon && DesignerEditing.Destination(_system.Tree, _bodyKey, row.Target.Id) == MoonDestination.Allowed)
                            _destinations.Add(row.Target.Id);

                // On preview completion, a fully explicit inspector only needs new
                // readings. Do not rebuild the grid, lose its scroll or steal input.
                bool reuse = completed && !changed && !_inGalaxy && previous != null && !_system.Mismatch &&
                    previous.Host == _system.Host && previous.MemberCount == _system.MemberCount &&
                    previous.Tree != null && ReferenceEquals(previous.Tree, _system.Tree) &&
                    _selection.Kind == DesignerKind.Body && !_transferMoon && !previous.Mismatch;
                if (!reuse)
                {
                    DrawDesignerHeader();
                    DrawDesignerTree();
                    DrawDesignerInspector();
                }
                else
                {
                    RefreshTreeTitle();
                    RefreshAutoThemeLabel();
                    if (_copySystem != null)
                        _copySystem.interactable = DesignerCopy.SourceBlock(_draft, preview, _designHost) == CopyBlock.None;
                    if (_resolvedReading != null) _resolvedReading.text = ResolvedBodyText(_system.Find(_selection));
                }
                DrawDesignerChart();
                RenderStatus();
            }
            finally { _renderingDesigner = false; }
        }

        private void DrawDesignerHeader()
        {
            var header = _desk.Header;
            ClearChildren(header);
            string path = _inGalaxy ? L("Galaxy", "银河总览") : SelectionPath();
            _studio.Line(header, L("TITAN WORLDS   /   Designer", "TITAN WORLDS   /   星系设计器") +
                "   ·   " + path, 18, DesignerInk.Text, 42);
            _studio.Button(header, L("Undo", "撤销"), () => TravelDesign(false), 67, 36)
                .interactable = _designHistory.UndoCount > 0 && !_transferMoon;
            _studio.Button(header, L("Redo", "重做"), () => TravelDesign(true), 67, 36)
                .interactable = _designHistory.RedoCount > 0 && !_transferMoon;
            if (_desk.Compact)
                _studio.Button(header, _drawerOpen ? L("Hide panel", "收起属性") : L("Inspector", "属性栏"),
                    () => { _drawerOpen = !_drawerOpen; RenderTab(); }, 98, 36, active: _drawerOpen);
            _studio.Button(header, L("Rules", "返回规则"), ToggleDesigner, 92, 36);
            _studio.Button(header, L("Templates", "官方模板"), BrowseTemplates, 98, 36)
                .interactable = !_transferMoon;
            _studio.Button(header, L("Profiles", "用户配置"), () => ShowProfiles(true), 92, 36);
            _studio.Button(header, L("Help", "说明"), () => ToggleDesignerDetail(DesignerDetail.Status), 70, 36);
            _studio.Button(header, L("Close", "关闭"), Close, 70, 36);
        }

        private string SelectionPath()
        {
            string host = "#" + _designHost;
            if (_selection.Kind == DesignerKind.Star)
                return host + " / " + L("Star ", "恒星 ") + (char)('A' + _designMember);
            var row = _system?.Find(_selection);
            return row == null ? host : host + " / " + BodyTitle(row);
        }

        private string BodyTitle(DesignerBodyRow row) => row.Address + "  " +
            (row.Birth ? L("Home", "出生星") : row.IsMoon ? L("Moon", "卫星") :
                row.Giant ? L("Giant", "巨行星") : L("Rocky", "岩质行星"));

        private void SwitchDesignerView(bool galaxy)
        {
            if (_confirmedAction != null || _transferMoon || !InDesigner || galaxy == _inGalaxy) return;
            if (!galaxy && !_hostMatches.Contains(_designHost))
            {
                SetNotice(L("Select a system from the filtered list first.", "请先选中筛选结果中的星系。"), true);
                return;
            }
            if (_inGalaxy) _galaxyOffset = _desk.Tree.content.anchoredPosition.y;
            else _treeOffset = _desk.Tree.content.anchoredPosition.y;
            _pendingFocus = null;
            _inGalaxy = galaxy;
            _chartFeedback = null;
            _designerDetail = DesignerDetail.Closed;
            _themePicker = _veinEditor = false;
            _resetProperties = true;
            _revealSelection = !galaxy;
            SetNotice(null);
            RenderTab();
        }

        private bool EscapeDesigner()
        {
            if (!InDesigner) return false;
            if (_transferMoon) CancelParent();
            else if (_themePicker || _veinEditor)
            {
                _themePicker = _veinEditor = false;
                RenderTab();
            }
            else if (_designerDetail != DesignerDetail.Closed) ToggleDesignerDetail(_designerDetail);
            else if (_orbitScope != OrbitScope.System && !_inGalaxy) SetOrbitScope(OrbitScope.System);
            else if (_desk.Compact && _drawerOpen) { _drawerOpen = false; RenderTab(); }
            else if (!_inGalaxy) SwitchDesignerView(true);
            else ToggleDesigner();
            return true;
        }

        private void PickDesignerTarget(DesignerHit hit, bool doubleClick)
        {
            if (!InDesigner || _confirmedAction != null || CurrentDesignerPreview == null || _system.Mismatch) return;
            _chartFeedback = hit.Count > 1 ? L($"Overlap {hit.Position}/{hit.Count} · Click again to cycle",
                $"重叠星点 {hit.Position}/{hit.Count} · 再次点击切换") : null;
            if (_inGalaxy)
            {
                if (!_visibleHosts.Contains(hit.Target.Host)) return;
                bool enter = doubleClick && _designHost == hit.Target.Host;
                int position = _hostMatches.IndexOf(hit.Target.Host);
                if (position >= 0) _galaxyPage = position / HostsPerPage;
                _galaxyOffset = _desk.Tree.content.anchoredPosition.y;
                SelectDesignHost(hit.Target.Host);
                if (enter) SwitchDesignerView(false);
            }
            else SelectDesignerObject(hit.Target);
        }

        private void SelectDesignerObject(DesignerTarget target)
        {
            if (!InDesigner || _confirmedAction != null || _system == null || !_system.Resolve(target).Equals(target)) return;
            if (_transferMoon) { SelectParent(target); return; }
            if (_orbitScope == OrbitScope.Stars && target.IsPlanet ||
                _orbitScope == OrbitScope.Moons && (!target.IsPlanet || FamilyOf(target) != FamilyOf(_selection)))
            {
                _orbitScope = OrbitScope.System;
                _orbitCamera.Reset();
            }
            ResetDesignerSelection(target);
            SetNotice(null);
            RenderTab();
        }

        private int FamilyOf(DesignerTarget target)
        {
            var row = _system.Find(target);
            return row == null ? 0 : row.IsMoon ? row.Parent : row.Target.Id;
        }

        private void DrawDesignerTree()
        {
            var tools = _desk.TreeTools;
            var scroll = _desk.Tree;
            float offset = scroll.content.anchoredPosition.y;
            ClearChildren(tools);
            ClearChildren(scroll.content);
            if (_inGalaxy)
            {
                DrawGalaxySearch(tools);
                return;
            }
            _systemName = _studio.Line(tools, "", 18, DesignerInk.Text);
            string label = _draft.Edits?.For(_designHost) == null ? L("Inherited", "继承") : L("◆ Edited", "◆ 已编辑");
            if (_designHost == 1) label = L("Home  ·  ", "出生系  ·  ") + label;
            _studio.Line(tools, label + L($"  ·  {_system.Rows.Count}/32 bodies", $"  ·  {_system.Rows.Count}/32 天体"),
                15, _designHost == 1 ? DesignerInk.Gold : DesignerInk.Secondary);
            var pages = _studio.Row(tools);
            _previousHost = _studio.Button(pages, L("‹ Prev", "‹ 上一系"), () => SelectDesignHost(_designHost - 1));
            _nextHost = _studio.Button(pages, L("Next ›", "下一系 ›"), () => SelectDesignHost(_designHost + 1));
            RefreshTreeTitle();
            RectTransform selected = null;
            var content = scroll.content;
            _studio.Line(content, L("STARS", "中心恒星"), 14, DesignerInk.Dim);
            for (int i = 0; i < _system.MemberCount; i++)
            {
                var target = DesignerTarget.Star(_designHost, i);
                var caption = (char)('A' + i) + (i == 0 ? L("   Primary", "   主星") : L("   Companion", "   伴星"));
                bool active = target.Equals(_selection);
                var button = _studio.Button(content, caption, () => SelectDesignerObject(target),
                    height: 36, active: active, left: true);
                button.interactable = !_transferMoon;
                if (active) selected = (RectTransform)button.transform;
            }
            var planetsHeader = _studio.Row(content, 28, 4);
            _studio.Line(planetsHeader, L("ORBITS", "行星轨道") + $"  {_system.PrimaryCount}/{PlanetaryLayout.MaximumPrimaries}",
                14, DesignerInk.Dim, 28);
            _studio.Button(planetsHeader, L("+ Orbit", "+ 轨道"), AddPrimaryOrbit, 74, 28, active: true)
                .interactable = !_transferMoon && _system.CanAddPrimary && (_system.Tree != null || CurrentDesignerPreview != null);
            foreach (var row in _system.Rows)
            {
                bool active = row.Target.Equals(_selection);
                bool allowed = _transferMoon && _destinations.Contains(row.Target.Id);
                string state = row.Node == null ? "" : _system.Tree.Protected(row.Node) ? L("Group lock", "组锁") :
                    row.Node.Fixed ? L("Fixed", "尺寸锁") : "";
                if (row.Node?.HasOverrides == true) state += " ◆";
                string caption = (row.IsMoon ? "    ↳ " : allowed ? "✓ " : "") + BodyTitle(row) +
                    "   " + (row.Steps > 0 ? SizeMultiplierLabel(row.Steps) : "?");
                if (state.Length != 0) caption += "  " + state;
                var button = _studio.Button(content, caption, () => SelectDesignerObject(row.Target), height: 37,
                    active: active || allowed, accentOverride: allowed ? DesignerInk.Good : DesignerInk.Amber, left: true);
                button.interactable = !_transferMoon || allowed;
                if (active) selected = (RectTransform)button.transform;
            }
            if (_system.Rows.Count == 0)
                DesignerParagraph(content, L("Planet data awaits a valid preview.", "行星数据等待有效预览。"));
            if (_draft.Edits != null)
            {
                _studio.Line(content, L("EDITED SYSTEMS", "已编辑星系"), 14, DesignerInk.Good);
                var tabs = _studio.Row(content);
                int index = 0;
                foreach (int id in _draft.Edits.Hosts.Keys)
                {
                    if (index == 8) break;
                    if (index > 0 && index % 4 == 0) tabs = _studio.Row(content);
                    _studio.Button(tabs, "#" + id, () => SelectDesignHost(id), active: id == _designHost)
                        .interactable = !_transferMoon;
                    index++;
                }
                if (_draft.Edits.Hosts.Count > 8)
                    _studio.Button(content, L("Show all edited", "全部已编辑"), () =>
                    {
                        _systemFilter = DesignerFilter.Edited;
                        _hostQuery = "";
                        _galaxyPage = 0;
                        SwitchDesignerView(true);
                    }).interactable = !_transferMoon;
            }
            RestoreScroll(scroll, _treeOffset >= 0 ? _treeOffset : offset);
            _treeOffset = -1;
            if (_revealSelection && selected != null) SetupControls.ScrollToChild(scroll, selected);
            _revealSelection = false;
        }

        private void RefreshTreeTitle()
        {
            bool canNavigate = !_transferMoon && _system.Result != null;
            _systemName.text = "#" + _designHost + "   " + (_system.Result?.Name ?? L("System", "星系"));
            _previousHost.interactable = canNavigate && _designHost > 1;
            _nextHost.interactable = canNavigate && _designHost < _draft.StarCount;
        }

        private void DrawGalaxySearch(Transform tools)
        {
            _studio.Line(tools, L($"Systems · {_draft.StarCount}", $"星系列表 · {_draft.StarCount}"), 18, DesignerInk.Text);
            var search = _studio.Row(tools, 34);
            var field = _studio.Search(search, _hostQuery, L("Name or #15", "名称或 #15"), query =>
            {
                if (!InDesigner || !_inGalaxy) return;
                _hostQuery = query;
                _galaxyPage = 0;
                _chartFeedback = null;
                DrawHostResults();
                DrawDesignerInspector();
                DrawDesignerChart();
                UpdateDesignerStatus();
            });
            TrackInputCancellation(field);
            _studio.Button(search, L("Go", "定位"), () =>
            {
                if (_hostMatches.Count == 1)
                {
                    SelectDesignHost(_hostMatches[0]);
                    SwitchDesignerView(false);
                }
                else SetNotice(L("Enter one system number or choose a row.", "请输入星系编号，或在列表中选择。"), true);
            }, 52);
            var filters = _studio.Row(tools);
            void Filter(DesignerFilter filter, string caption)
            {
                _studio.Button(filters, caption, () =>
                {
                    _systemFilter = filter;
                    _galaxyPage = 0;
                    _galaxyOffset = 0;
                    _chartFeedback = null;
                    SetNotice(null);
                    RenderTab();
                }, active: _systemFilter == filter, tab: true);
            }
            Filter(DesignerFilter.All, L("All", "全部"));
            Filter(DesignerFilter.Home, L("Home", "出生"));
            Filter(DesignerFilter.Edited, L("Edited", "已编辑"));
            DrawHostResults();
        }

        private void DrawHostResults()
        {
            var scroll = _desk.Tree;
            var content = scroll.content;
            ClearChildren(content);
            _hostMatches.Clear();
            _visibleHosts.Clear();
            var preview = CurrentDesignerPreview;
            if (preview != null)
            {
                foreach (var star in preview.Systems)
                    if (DesignerSearch.Matches(star, _draft.Edits, _systemFilter, _hostQuery))
                    {
                        _hostMatches.Add(star.StarId);
                        _visibleHosts.Add(star.StarId);
                    }
            }
            else if (_draft.Edits != null)
            {
                // Only the draft may be used to repair a failed generation.
                foreach (int id in _draft.Edits.Hosts.Keys)
                    if ((_systemFilter != DesignerFilter.Home || id == 1) &&
                        (_hostQuery.Trim().Length == 0 || _hostQuery.Trim().TrimStart('#') == id.ToString()))
                        _hostMatches.Add(id);
            }
            int count = _hostMatches.Count;
            int pages = Math.Max(1, (count + HostsPerPage - 1) / HostsPerPage);
            _galaxyPage = Math.Min(_galaxyPage, pages - 1);
            if (count == 0)
            {
                DesignerParagraph(content, L("No matching systems.", "没有匹配的星系。"));
                _studio.Button(content, L("Clear filters", "清除筛选"), () =>
                {
                    _systemFilter = DesignerFilter.All;
                    _hostQuery = "";
                    _galaxyPage = 0;
                    RenderTab();
                });
            }
            if (pages > 1)
            {
                var pager = _studio.Row(content);
                _studio.Button(pager, "‹", () => { _galaxyPage--; DrawHostResults(); }, 40).interactable = _galaxyPage > 0;
                _studio.Line(pager, $"{_galaxyPage + 1} / {pages}", 15, DesignerInk.Secondary, 32, TextAnchor.MiddleCenter);
                _studio.Button(pager, "›", () => { _galaxyPage++; DrawHostResults(); }, 40).interactable = _galaxyPage + 1 < pages;
            }
            RectTransform selected = null;
            for (int i = _galaxyPage * HostsPerPage; i < Math.Min(count, (_galaxyPage + 1) * HostsPerPage); i++)
            {
                int id = _hostMatches[i];
                var star = FindSystem(preview, id);
                string text = (id == 1 ? "◎ " : "") + (_draft.Edits?.For(id) != null ? "◆ " : "") +
                    "#" + id + "   " + (star == null ? L("Draft", "草稿") : CompactProfileName(star.Name));
                var row = _studio.Button(content, text, () =>
                {
                    _chartFeedback = null;
                    _galaxyOffset = scroll.content.anchoredPosition.y;
                    SelectDesignHost(id);
                }, active: id == _designHost, left: true, height: 36);
                if (id == _designHost) selected = (RectTransform)row.transform;
            }
            RestoreScroll(scroll, _galaxyOffset);
            _galaxyOffset = 0;
            if (_revealSelection && selected != null) SetupControls.ScrollToChild(scroll, selected);
            _revealSelection = false;
        }

        private void DrawDesignerInspector()
        {
            _copySystem = null;
            _autoThemeLabel = _resolvedReading = null;
            var title = _desk.InspectorTitle;
            var scroll = _desk.Inspector;
            float offset = _resetProperties ? 0 : scroll.content.anchoredPosition.y;
            var content = scroll.content;
            ClearChildren(title);
            ClearChildren(content);
            if (!_desk.InspectorVisible) return;
            _resetProperties = false;
            _studio.Line(title, _transferMoon ? L("Change parent", "更换母体") :
                _inGalaxy ? L("System details", "星系详情") : SelectionPath(), 18, DesignerInk.Text, 30);
            if (_system.Mismatch)
            {
                DesignerParagraph(content, L("The preview does not match this draft. Refresh before editing.",
                    "当前预览与草稿的天体对应关系不一致，请刷新后再编辑。"), DesignerInk.Warning);
                _studio.Button(content, L("Refresh preview", "刷新预览"), SchedulePreview);
                return;
            }
            if (!_transferMoon && _designHost > 1 && (!_inGalaxy || _hostMatches.Contains(_designHost)))
            {
                var block = DesignerCopy.SourceBlock(_draft, CurrentDesignerPreview, _designHost);
                if (block == CopyBlock.Wide || _draft.Master.UsesWideSystems)
                    DesignerParagraph(title, L("Copying is unavailable for wide layouts.", "宽距布局暂不支持复制。"));
                else
                {
                    _copySystem = _studio.Button(title, _draft.Edits?.For(_designHost) != null
                        ? L("Copy system design…", "复制本系设计…") : L("Copy inherited layout…", "复制继承布局…"), BrowseCopy);
                    _copySystem.interactable = block == CopyBlock.None;
                }
            }
            if (_inGalaxy)
            {
                if (!_hostMatches.Contains(_designHost))
                {
                    DesignerParagraph(content, L("Selection outside filter. Choose a listed system or clear the filter.",
                        "当前星系不在筛选结果中。请从列表选择，或清除筛选。"));
                    return;
                }
                var star = _system.Result;
                _studio.Line(content, "#" + _designHost + "   " + (star?.Name ?? L("Draft", "草稿")), 19, DesignerInk.Text, 46);
                if (star != null)
                {
                    DesignerParagraph(content, SystemSpectrum(CurrentDesignerPreview, star) + $"   ·   {star.DistanceLy:0.00} ly");
                    DesignerParagraph(content, L($"{star.MemberCount} stars · {star.Bodies.Count} bodies · {star.Moons} moons",
                        $"{star.MemberCount} 颗恒星 · {star.Bodies.Count} 个行星天体 · {star.Moons} 颗卫星"));
                }
                _studio.Button(content, L("Enter system", "进入星系"), () => SwitchDesignerView(false),
                    primary: true, height: 40).interactable = star != null || _draft.Edits?.For(_designHost) != null;
                DesignerParagraph(content, L("A gold ring marks home. A diamond marks edits. Brackets mark your selection.",
                    "金环标记出生系，菱形标记已编辑星系，四角框标记当前选择。"));
            }
            else if (_planetTab)
            {
                var current = _system.Find(_selection);
                if (current == null) return;
                _resolvedReading = _studio.Line(title, ResolvedBodyText(current), 15, DesignerInk.Secondary, 42);
                RenderPlanetDesigner(content, _draft.Edits?.For(_designHost), _system.Result);
            }
            else
            {
                if (_system.Result != null) DesignerParagraph(content, MemberText(_system.Result, _designMember));
                RenderStellarInspector(content, _system.Result);
                RenderPrimaryOrbits(content);
            }
            if (!_transferMoon && _draft.Edits?.For(_designHost) != null)
                _studio.Button(content, L("Reset this system", "恢复本系"), () =>
                    Ask(L($"Clear star and planet edits in #{_designHost}?", $"移除 #{_designHost} 的全部恒星和行星设置？"), RestoreHost),
                    active: true, accentOverride: DesignerInk.Warning);
            if (_inGalaxy && _draft.Edits != null)
                _studio.Button(content, L("Clear all system edits", "清除全部逐系设计"), ConfirmClearDesigns,
                    active: true, accentOverride: DesignerInk.Danger);
            RestoreScroll(scroll, offset);
        }

        private bool DesignerPreviewFailed => _previewFailure != null || _previews.Status == PreviewStatus.Failed ||
            _system?.Mismatch == true || ActiveInputError() != null;

        private string ResolvedBodyText(DesignerBodyRow row) =>
            row?.Result == null && DesignerPreviewFailed ? L("Draft · no current result", "草稿 · 暂无有效结果") :
                BodyReading(_system, row);

        private string BodyReading(DesignerSystem system, DesignerBodyRow row)
        {
            if (row?.Result == null) return L("Draft · awaiting preview", "草稿 · 等待计算");
            string reference = row.IsMoon ? L($"from {DesignerSystem.Roman(row.Ordinal)}", $"距母体 {DesignerSystem.Roman(row.Ordinal)}") :
                system.MemberCount > 1 ? L("from barycenter", "距重心") : L("from star", "距恒星");
            string radius = DesignerProjection.Positive(row.Result.OrbitRadius)
                ? row.Result.OrbitRadius.ToString("0.#####", CultureInfo.InvariantCulture) + " AU" : L("unknown", "未知");
            string size = row.Steps > 0 ? SizeMultiplierLabel(row.Steps) : "?";
            return $"#{row.Result.Id}   ·   {size}   ·   {ThemeCatalog.DisplayName(row.Result.ThemeId, _zh)}\n{radius}  {reference}";
        }

        private static CentralMultiStarContract CentralOf(GalaxyPreview preview, int host) =>
            preview?.Galactic?.ForHost(host)?.Central ?? (host == 1 ? preview?.Central : null);

        private string MemberText(SystemPreview system, int slot) => MemberReading(CurrentDesignerPreview, system, slot);

        private string MemberReading(GalaxyPreview preview, SystemPreview system, int slot)
        {
            var members = CentralOf(preview, system.StarId)?.Members;
            if (slot < 0 || slot >= system.MemberCount || slot > 0 && members == null) return L("Unknown", "未知");
            double mass = members?[slot].Mass ?? system.Mass;
            double temp = members?[slot].Temperature ?? system.Temperature;
            double radius = members?[slot].Radius ?? system.StellarRadius;
            double light = members?[slot].Luminosity ?? system.Luminosity;
            return L($"Star {(char)('A' + slot)}   ·   {temp:0} K   ·   Mass {mass:0.###}\nRadius {radius:0.###}   ·   Light {light:0.###}",
                $"恒星 {(char)('A' + slot)}   ·   {temp:0} K   ·   质量 {mass:0.###}\n半径 {radius:0.###}   ·   光度 {light:0.###}");
        }

        private string DescribeTarget(DesignerTarget target)
        {
            var preview = CurrentDesignerPreview;
            if (preview == null || _system == null) return "";
            if (_inGalaxy)
            {
                var star = FindSystem(preview, target.Host);
                return star == null ? "" : $"#{star.StarId}  {star.Name}   ·   {star.DistanceLy:0.00} ly   ·   " +
                    L($"{star.MemberCount} stars / {star.Bodies.Count} bodies", $"{star.MemberCount} 恒星 / {star.Bodies.Count} 天体");
            }
            if (target.Kind == DesignerKind.Star) return MemberText(_system.Result, target.Id);
            var row = _system.Find(target);
            if (row == null) return "";
            if (_transferMoon && !row.IsMoon) return BodyTitle(row) + "   ·   " + DestinationReason(row);
            return BodyTitle(row) + "   ·   " + ResolvedBodyText(row);
        }

        internal static string PreviewRecovery(bool canUndo, bool zh) => canUndo
            ? (zh ? "可撤销上一步，或修正设置后重试。" : "Undo the last edit or adjust the settings and retry.")
            : (zh ? "请修正设置后重试。" : "Adjust the settings and retry.");

        private void ShowUnavailableChart()
        {
            bool failed = DesignerPreviewFailed;
            _desk.SetPreview(_designSource != null ?
                L("Previous preview · selection paused", "上次有效预览 · 已暂停选点") :
                failed ? L("No preview available", "暂无可用预览") : L("Waiting for a valid preview", "等待有效预览"));
            _desk.Summary.text = failed ? L("Preview unavailable", "预览不可用") :
                L("Waiting for the new result", "等待新结果");
            if (_resolvedReading != null) _resolvedReading.text = ResolvedBodyText(null);
            _desk.Changes.interactable = false;
        }

        private void DrawDesignerChart()
        {
            var tools = _desk.MapTools;
            ClearChildren(tools);
            ClearChildren(_desk.MapActions);
            var preview = CurrentDesignerPreview;
            bool available = preview != null && _system.Result != null && !_system.Mismatch;
            _studio.Button(tools, L("Galaxy", "银河"), () => SwitchDesignerView(true), active: _inGalaxy, tab: true)
                .interactable = !_transferMoon;
            _studio.Button(tools, L("System", "星系"), () => SwitchDesignerView(false), active: !_inGalaxy, tab: true)
                .interactable = !_transferMoon && (!_inGalaxy || _hostMatches.Contains(_designHost)) &&
                    (available || _draft.Edits?.For(_designHost) != null);
            _studio.Button(tools, L("Fit", "复位"), _desk.Chart.Fit, 54).interactable = available;
            _studio.Button(tools, L("Focus", "聚焦"), _desk.Chart.Focus, 64).interactable =
                available && (!_inGalaxy || _visibleHosts.Contains(_designHost));
            _studio.Button(tools, "−", () => _desk.Chart.Zoom(0.8), 32).interactable = available;
            _studio.Button(tools, "+", () => _desk.Chart.Zoom(1.25), 32).interactable = available;
            _desk.Changes.interactable = available && !_transferMoon;

            if (!available)
            {
                ShowUnavailableChart();
                if (_inGalaxy || _transferMoon) DrawMapActions();
                DrawDesignerDetail();
                return;
            }
            _desk.SetPreview(null);
            if (_inGalaxy)
            {
                _galaxyMap ??= new DesignerMap(preview.Systems);
                _desk.Chart.ShowGalaxy(_galaxyCamera, _galaxyMap, _draft.Edits, _visibleHosts, _designHost);
                _desk.Summary.text = L($"{_hostMatches.Count} matches · #{_designHost} selected",
                    $"匹配 {_hostMatches.Count} 系 · 已选 #{_designHost}");
                if (!_visibleHosts.Contains(_designHost))
                    _desk.Summary.text = L($"{_hostMatches.Count} matches · select a system", $"匹配 {_hostMatches.Count} 系 · 请选中星系");
            }
            else
            {
                var central = CentralOf(preview, _designHost);
                if (!ReferenceEquals(_sampledCentral, central))
                {
                    _stellarTracks = central == null ? null : new StellarTracks(central);
                    _sampledCentral = central;
                }
                int family = FamilyOf(_selection);
                bool moons = family != 0 && _system.Rows.Any(r => r.Parent == family);
                if (_orbitScope == OrbitScope.Stars && central == null || _orbitScope == OrbitScope.Moons && !moons)
                {
                    _orbitScope = OrbitScope.System;
                    _orbitCamera.Reset();
                }
                _desk.Chart.ShowSystem(_orbitCamera, _system, _selection, _stellarTracks,
                    _orbitScope, _proportional, ShowBoundaries, _transferMoon ? _destinations : null);
                _desk.Summary.text = _changes == null ? L("First preview", "首次预览") :
                    L($"{_changes.Hosts.Count} systems changed · +{_changes.Added} / −{_changes.Removed}",
                        $"变化 {_changes.Hosts.Count} 系 · 新增 {_changes.Added} / 移除 {_changes.Removed}");
            }
            DrawMapActions();
            DrawDesignerDetail();
        }

        private void SetOrbitScope(OrbitScope scope)
        {
            _orbitScope = scope;
            if (_designerDetail == DesignerDetail.Limits && !ShowBoundaries) _designerDetail = DesignerDetail.Closed;
            _orbitCamera.Reset();
            _chartFeedback = null;
            DrawDesignerChart();
            RenderStatus();
        }

        private void ToggleDesignerDetail(DesignerDetail kind)
        {
            if (!InDesigner || _confirmedAction != null || _transferMoon) return;
            bool hadBoundaries = ShowBoundaries;
            _designerDetail = _designerDetail == kind ? DesignerDetail.Closed : kind;
            if (hadBoundaries) { DrawDesignerChart(); return; }
            if (_system.Result != null) DrawMapActions();
            DrawDesignerDetail();
        }

        private void DrawDesignerDetail()
        {
            var detail = _desk.Detail;
            ClearChildren(detail.content);
            bool visible = _designerDetail != DesignerDetail.Closed &&
                (_designerDetail == DesignerDetail.Status || _system.Result != null && CurrentDesignerPreview != null);
            detail.gameObject.SetActive(visible);
            if (!visible) return;
            var content = detail.content;
            RectTransform selection = null;
            if (_designerDetail == DesignerDetail.Status)
            {
                if (!_designerWarning) DesignerParagraph(content, _status.text, DesignerInk.Warning);
                if (_designerErrorHost > 0)
                    DesignerParagraph(content, L($"Check system #{_designerErrorHost}.", $"请检查星系 #{_designerErrorHost}。"), DesignerInk.Warning);
                if (_noticeStrip.gameObject.activeSelf) DesignerParagraph(content, _notice.text);
                DesignerParagraph(content, L("Select in the tree or on the map. Wheel to zoom. Drag to rotate. Shift-drag or right-drag to pan. Click overlaps to cycle. Planet angles and icon sizes are illustrative.",
                    "点选天体树或星图。滚轮缩放，拖动旋转，Shift 拖动或右键拖动平移。重叠处可重复点选。行星角位置与图标大小仅作示意。"));
                DesignerParagraph(content, L("Fixed size prevents resizing and rerolls. A group lock protects the parent and its moons. Orbits and terrain may still change.",
                    "尺寸锁阻止改尺寸和重抽。组锁保护母体和直属卫星。轨道与地形仍可能变化。"));
                _studio.Button(content, L("Compatibility", "兼容性"), CompatibilityUi.Open);
            }
            else if (_designerDetail == DesignerDetail.Changes) DrawChanges(content);
            else if (_designerDetail == DesignerDetail.Limits) DrawLimits(content);
            else
            {
                foreach (var row in _system.Rows)
                {
                    string caption = BodyTitle(row) + " · " + ResolvedBodyText(row);
                    string rot = SingularitySummary(row.Result.SingularityFlags, _zh);
                    if (rot.Length > 0) caption += " · " + rot;
                    if (row.Node != null)
                    {
                        int add = CountBits(row.Node.IncludeVeins), exclude = CountBits(row.Node.ExcludeVeins);
                        if (add + exclude > 0) caption += $" · +{add}/−{exclude}";
                    }
                    var button = _studio.Button(content, caption, () => SelectDesignerObject(row.Target), height: 52,
                        active: _selection.Equals(row.Target), left: true);
                    if (_selection.Equals(row.Target)) selection = (RectTransform)button.transform;
                }
            }
            RestoreScroll(detail, 0);
            if (selection != null) SetupControls.ScrollToChild(detail, selection);
        }

        private void DrawLimits(Transform content)
        {
            var t = _stellarTracks;
            if (t == null || _inGalaxy)
            {
                DesignerParagraph(content, L("No verified multi-star boundaries for this view.", "此视图没有已核验的多星边界数据。"));
                return;
            }
            if (t.Wide)
            {
                DesignerParagraph(content, L("Wide spacing · independent rooms", "宽距多星 · 独立空间"), DesignerInk.Warning);
                if (t.Rooms != null)
                    for (int i = 0; i < t.Rooms.Length; i++)
                        if (DesignerProjection.Positive(t.Rooms[i])) DesignerParagraph(content, $"{(char)('A' + i)}   {Au(t.Rooms[i])}");
            }
            else
            {
                if (DesignerProjection.Positive(t.Critical))
                    DesignerParagraph(content, L("Critical orbit · ", "临界轨道 · ") + Au(t.Critical), DesignerInk.Danger);
                DesignerParagraph(content, t.DysonAvailable
                    ? L("Dyson radius · ", "戴森半径 · ") + Au(t.MinimumDyson) + " – " + Au(t.MaximumDyson)
                    : L("No verified Dyson range", "没有可核实的戴森半径区间"), DesignerInk.Good);
            }
            if (DesignerProjection.Positive(t.Innermost))
                DesignerParagraph(content, L("Innermost planet · ", "最内行星轨道 · ") + Au(t.Innermost));
            DesignerParagraph(content, L("Boundary overlays use the full-system AU scale. Stellar paths are sampled in X–Z.",
                "边界只在全系 AU 比例下显示。恒星轨迹按 X–Z 平面采样。"));
        }

        private void DrawChanges(Transform content)
        {
            var d = _changes;
            if (d == null || d.Hosts.Count == 0)
            {
                DesignerParagraph(content, d == null ? L("No comparable preview yet.", "尚无可对比的预览。") :
                    L("No changes from the previous preview.", "与上次有效预览相同。"));
                return;
            }
            DesignerParagraph(content, L($"Stellar groups {d.Stars} · Bodies +{d.Added} / −{d.Removed} · Size/type {d.Resized} · Layout resets {d.Resets}",
                $"恒星组 {d.Stars} · 天体 +{d.Added} / −{d.Removed} · 尺寸或类型 {d.Resized} · 恢复布局 {d.Resets}"));
            DesignerParagraph(content, L($"Orbits {d.Orbits} · Themes {d.Themes} · Rotation {d.Rotations} · Veins {d.Veins} · Seeds {d.Seeds} · Locks {d.Locks}",
                $"轨道 {d.Orbits} · 主题 {d.Themes} · 旋转 {d.Rotations} · 矿种 {d.Veins} · 种子 {d.Seeds} · 锁定 {d.Locks}"));
            if (d.Seeds > 0) DesignerParagraph(content, L("Seed changes can affect terrain and deposits.",
                "种子变化可能影响地形与矿点。"), DesignerInk.Warning);
            if (d.ResetHosts.Contains(_designHost))
                DesignerParagraph(content, L("This layout was reset. Previous slots no longer identify the same bodies.",
                    "本系布局已恢复，旧编号不再用于定位。"));
            if (d.RemovedByHost.TryGetValue(_designHost, out int lost))
                DesignerParagraph(content, L($"Removed here: {lost}.", $"本系已移除 {lost} 个天体。"));
            if (d.RemovedMembers.TryGetValue(_designHost, out int lostStars))
                DesignerParagraph(content, L($"Removed {lostStars} stellar members here.", $"本系移除 {lostStars} 颗恒星。"));
            for (int i = 0; i < _system.MemberCount; i++)
            {
                var target = DesignerTarget.Star(_designHost, i);
                if (d.ChangedMembers.Contains(target))
                    _studio.Button(content, L("View changed star ", "定位变化的恒星 ") + (char)('A' + i), () => JumpToChange(target));
            }
            foreach (var body in _system.Rows)
                if (d.Bodies.TryGetValue(body.Target, out var changes))
                    _studio.Button(content, BodyTitle(body) + "   ·   " + ChangeText(changes),
                        () => JumpToChange(body.Target), height: 38, left: true);
            DesignerParagraph(content, L("Affected systems", "受影响星系"), DesignerInk.Amber);
            RectTransform line = null;
            for (int i = 0; i < d.Hosts.Count; i++)
            {
                if (i % 6 == 0) line = _studio.Row(content);
                int id = d.Hosts[i];
                _studio.Button(line, "#" + id, () =>
                {
                    _inGalaxy = false;
                    SelectDesignHost(id);
                }, active: id == _designHost);
            }
        }

        private void JumpToChange(DesignerTarget target)
        {
            _inGalaxy = false;
            _designerDetail = DesignerDetail.Closed;
            SelectDesignerObject(target);
            _desk.Chart.Focus();
        }

        private string ChangeText(BodyChange changes)
        {
            var labels = new List<string>();
            void Add(BodyChange flag, string en, string zh) { if ((changes & flag) != 0) labels.Add(L(en, zh)); }
            Add(BodyChange.Added, "Added", "新增");
            Add(BodyChange.Size, "Size/type", "尺寸或类型");
            Add(BodyChange.Orbit, "Orbit/parent", "轨道或母体");
            Add(BodyChange.Theme, "Theme", "主题");
            Add(BodyChange.Rotation, "Rotation", "自转");
            Add(BodyChange.Veins, "Veins", "矿种");
            Add(BodyChange.Seed, "Seed", "种子");
            Add(BodyChange.Lock, "Lock", "锁定");
            return string.Join(" / ", labels);
        }

        private void DrawMapActions()
        {
            var tools = _desk.MapActions;
            ClearChildren(tools);
            if (_transferMoon)
            {
                _studio.Button(tools, L("Cancel move", "取消迁移"), CancelParent);
                return;
            }
            if (_inGalaxy)
            {
                _studio.Button(tools, L("Home", "出生系"), () =>
                {
                    _systemFilter = DesignerFilter.All;
                    _hostQuery = "";
                    _galaxyPage = 0;
                    SelectDesignHost(1);
                    _desk.Chart.Focus();
                }).interactable = CurrentDesignerPreview != null;
                _studio.Button(tools, L("Enter system", "进入星系"), () => SwitchDesignerView(false),
                    active: true).interactable = _hostMatches.Contains(_designHost);
                return;
            }
            int family = FamilyOf(_selection);
            bool moons = family != 0 && _system.Rows.Any(r => r.Parent == family);
            _studio.Button(tools, _proportional ? L("Schematic", "结构示意") : L("AU scale", "AU 比例"), () =>
            {
                _proportional = !_proportional;
                SetOrbitScope(_orbitScope == OrbitScope.Stars ? OrbitScope.System : _orbitScope);
            }, height: 36);
            if (_stellarTracks != null || _orbitScope == OrbitScope.Stars)
                _studio.Button(tools, _orbitScope == OrbitScope.Stars ? L("Full system", "全系") : L("Stars", "恒星轨迹"),
                    () => SetOrbitScope(_orbitScope == OrbitScope.Stars ? OrbitScope.System : OrbitScope.Stars),
                    active: _orbitScope == OrbitScope.Stars, height: 36);
            _studio.Button(tools, _orbitScope == OrbitScope.Moons ? L("Full system", "全系") : L("Moons", "卫星局部"),
                () => SetOrbitScope(_orbitScope == OrbitScope.Moons ? OrbitScope.System : OrbitScope.Moons),
                height: 36, active: _orbitScope == OrbitScope.Moons).interactable = moons;
            _studio.Button(tools, L("Orbits", "轨道表"), () => ToggleDesignerDetail(DesignerDetail.Orbits),
                height: 36, active: _designerDetail == DesignerDetail.Orbits);
            if (_stellarTracks != null)
                _studio.Button(tools, L("Limits", "边界"), () =>
                {
                    _designerDetail = ShowBoundaries ? DesignerDetail.Closed : DesignerDetail.Limits;
                    _proportional = true;
                    SetOrbitScope(OrbitScope.System);
                }, height: 36, active: ShowBoundaries);
        }

        private bool _designerWarning;
        private int _designerErrorHost;
        private void LocateDesignerError()
        {
            if (!_designerWarning)
            {
                _introDismissed = true;
                UpdateDesignerStatus();
                return;
            }
            if (ActiveInputError() != null)
            {
                _showMasterDetails = true;
                ToggleDesigner();
                foreach (var field in _inlineErrors)
                    if (field.Label != null && field.Label.gameObject.activeInHierarchy &&
                        field.Label.text == ActiveInputError())
                    {
                        SetupControls.ScrollToChild(_leftScroll, field.Label.rectTransform);
                        break;
                    }
                return;
            }
            if (_designerErrorHost > 0 && _draft.Edits?.For(_designerErrorHost) != null)
            {
                _inGalaxy = false;
                SelectDesignHost(_designerErrorHost);
            }
            ToggleDesignerDetail(DesignerDetail.Status);
        }

        private void UpdateDesignerStatus()
        {
            if (!InDesigner || _desk == null) return;
            bool mismatch = _system?.Mismatch == true;
            bool ready = CurrentDesignerPreview != null && !mismatch;
            bool blocked = _confirmedAction != null || _transferMoon;
            _desk.Start.interactable = ready && _startButton.interactable && !blocked;
            _desk.Retry.gameObject.SetActive(_retryButton.gameObject.activeSelf || mismatch);
            _desk.Retry.interactable = !blocked;
            _desk.Save.interactable = !blocked && ActiveInputError() == null && !mismatch;
            string saved = _savedRules && ReferenceEquals(_savedEdits, _draft.Edits) && _selectedProfile != null
                ? L("Saved", "已保存") : L("Unsaved draft", "草稿未保存");
            int edited = _draft.Edits?.Hosts.Count ?? 0;
            string status = mismatch ? L("The draft cannot be paired to this preview.", "当前草稿与预览无法对应。") : _status.text;
            _desk.Status.text = status + "\n" + L($"{saved} · {edited} edited · Seed {_draft.Seed}",
                $"{saved} · 已编辑 {edited} 系 · 种子 {_draft.Seed}");
            _desk.Status.color = ready && _startButton.interactable ? DesignerInk.Good : DesignerInk.Warning;
            bool warning = DesignerPreviewFailed || ready && !_startButton.interactable && !blocked;
            string prompt = _noticeStrip.gameObject.activeSelf ? _notice.text : null;
            if (string.IsNullOrEmpty(prompt))
                prompt = _chartFeedback ?? (_transferMoon ? L("Choose a highlighted primary or press Esc to cancel.",
                    "请选择高亮的母体，或按 Esc 取消。") : !_introDismissed ?
                    L("Select a star to manage orbits, or a planet to manage moons. The gold ring marks home.",
                        "选中恒星管理主行星轨道，选中行星管理卫星。银河图金环标记出生系。") :
                    L("Wheel: zoom  ·  Drag: rotate  ·  Shift + drag: pan  ·  Esc: back",
                        "滚轮缩放 · 拖动旋转 · Shift 拖动平移 · Esc 返回"));
            _desk.Message.text = !warning ? prompt : DesignerPreviewFailed ?
                PreviewRecovery(_designHistory.UndoCount > 0 && !blocked && ActiveInputError() == null, _zh) :
                L("Open Details to review start requirements.", "请打开「查看原因」核对开局条件。");
            _desk.Message.color = warning ? DesignerInk.Warning : DesignerInk.Secondary;
            _designerWarning = warning;
            _desk.Locate.gameObject.SetActive(warning || !_introDismissed);
            _desk.Locate.interactable = !blocked;
            _desk.Locate.GetComponentInChildren<Text>(true).text = warning ? L("Details", "查看原因") : L("Got it", "知道了");
            _desk.Confirm(_confirmedAction == null ? null : _confirmPrompt.text);
            if (_designerDetail == DesignerDetail.Status) DrawDesignerDetail();
        }
    }
}
