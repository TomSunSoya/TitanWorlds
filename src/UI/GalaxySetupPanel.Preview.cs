using System;
using System.Globalization;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private readonly PreviewNavigationState _nav = new PreviewNavigationState();
        private bool _showSizeBreakdown;
        private bool _revealOnReturn;

        private void RebuildPreview(bool resetScroll = false, bool focusSystemList = false)
        {
            if (!IsOpen || _rightScroll == null) return;
            if (InDesigner)
            {
                if (_desk != null)
                {
                    if (CurrentDesignerPreview != null) RenderDesignerWorkspace(completed: true);
                    else
                    {
                        // Retry and a rejected start can invalidate a published
                        // result without an edit or a subsequent tab rebuild.
                        if (_system?.Result != null && _system.Host == _designHost && ReferenceEquals(_previewedEdits, _draft.Edits))
                            RenderDesignerWorkspace();
                        ShowUnavailableChart();
                        _desk.Detail.gameObject.SetActive(false);
                    }
                }
                return;
            }
            string inputError = ActiveInputError();
            PreviewStatus status = _previews.Status;
            GalaxyPreview preview = _previews.Result;
            bool visible = _rightScroll.gameObject.activeInHierarchy;
            if (!visible) return;

            RectTransform content = _rightScroll.content;
            if (content == null) return;
            ClearChildren(_rightHighlights);
            ClearChildren(_rightBar);
            _rightHighlights.gameObject.SetActive(false);
            _rightBar.gameObject.SetActive(false);
            _rightScroll.StopMovement();
            bool current = inputError == null && _previewFailure == null &&
                status == PreviewStatus.Succeeded && preview != null;
            if (_hasRenderedPreview && !current)
            {
                _rightHighlights.gameObject.SetActive(true);
                _previewContentState.alpha = 0.60f;
                _previewContentState.interactable = false;
                string state = inputError != null ? L("Correct the highlighted settings to refresh.", "修正标注的输入后将刷新。") :
                    _previewFailure ?? (status == PreviewStatus.Failed ? FriendlyValidation(_previews.Error) :
                    L("Updating for the current settings…", "正在按当前设置更新…"));
                var banner = _controls.Card(_rightHighlights, "Previous preview", paddingV: 5);
                Paragraph(banner, L("Previous preview · ", "上次有效预览 · ") + state, DspTheme.Amber);
                return;
            }
            _previewContentState.alpha = 1f;
            _previewContentState.interactable = true;
            _systemRows = null;
            ClearChildren(content);

            if (inputError != null)
            {
                RenderPreviewMessage(content, L("Check the settings", "请检查配置"), inputError, warning: true);
                return;
            }
            if (_previewFailure != null)
            {
                RenderPreviewMessage(content, L("Preview unavailable", "预览不可用"), _previewFailure,
                    warning: true, retry: L("Retry preview", "重试预览"));
                return;
            }
            if (status == PreviewStatus.Failed)
            {
                RenderPreviewMessage(content, L("Preview failed", "预览失败"), FriendlyValidation(_previews.Error),
                    warning: true, retry: L("Retry preview", "重试预览"));
                return;
            }
            if (status == PreviewStatus.Pending || status == PreviewStatus.Computing || _requestForNextFrame != null)
            {
                RenderPreviewMessage(content, L("Live preview", "实时预览"), status == PreviewStatus.Pending
                    ? L("Waiting for edits…", "等待输入结束…") : L("Computing preview…", "正在计算预览…"));
                return;
            }
            if (status != PreviewStatus.Succeeded || preview == null)
            {
                RenderPreviewMessage(content, L("Live preview", "实时预览"),
                    L("A preview will appear here when the settings pass validation.", "设置通过校验后，预览会显示在这里。"),
                    retry: L("Refresh preview", "刷新预览"));
                return;
            }

            _nav.ClampSystems(preview.Systems.Count);
            _hasRenderedPreview = true;
            bool showHighlights = _nav.SubView == PreviewSubView.Overview;
            _rightHighlights.gameObject.SetActive(showHighlights);
            _rightBar.gameObject.SetActive(true);
            if (showHighlights) RenderSeedHighlights(_rightHighlights, preview);
            RenderPreviewSwitcher(_rightBar, preview);
            if (resetScroll) ResetPreviewScroll();
            if (_nav.SubView == PreviewSubView.Overview)
            {
                RectTransform list = RenderGalaxyOverview(content, preview);
                if (focusSystemList)
                {
                    SetupControls.ScrollToChild(_rightScroll, list);
                    RefreshSystemRows();
                }
            }
            else
            {
                RectTransform target = RenderSystemDetail(content, preview, preview.Systems[_nav.SystemIndex]);
                if (resetScroll && target != null)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)_rightScroll.transform.parent);
                    SetupControls.ScrollToChild(_rightScroll, target);
                }
            }
        }

        private void ResetPreviewScroll()
        {
            if (_rightScroll != null && _rightScroll.content != null)
                _rightScroll.content.anchoredPosition = Vector2.zero;
        }

        private void RenderPreviewMessage(Transform content, string title, string message, bool warning = false, string retry = null)
        {
            ResetPreviewScroll();
            RectTransform card = _controls.Card(content, "Preview state", title, warning ? DspTheme.AmberBorder : (Color?)null);
            Paragraph(card, message, warning ? DspTheme.Amber : DspTheme.Muted);
            if (retry != null) _controls.StyledButton(card, retry, SchedulePreview, width: 142, height: 29);
        }

        private void RenderSeedHighlights(Transform content, GalaxyPreview preview)
        {
            PreviewHighlights highlights = preview.Highlights;
            if (highlights == null) return;
            RectTransform card = _controls.Card(content, "Current seed highlights",
                L("Current seed highlights", "当前种子亮点"), paddingV: 6, spacing: 4);
            if (preview.VirtualAnchor)
            {
                HighlightLine(card, L("Stationary virtual anchor · no sunlight, solar power or Dyson systems",
                        "静止虚拟锚点 · 无日照、太阳能和戴森系统"),
                    highlights.HasBirthSystem ? L("View rogue start", "查看流浪出生系") : null, highlights.BirthStarId);
                return;
            }

            switch (GenerationPresets.Match(_draft))
            {
                case GenerationPreset.LargeWorlds:
                    if (highlights.BirthAndGalaxyLargestSame)
                    {
                        RockyHighlightLine(card, L("Largest rocky in the galaxy · also in the starting system", "全银河最大岩质天体 · 出生星系也有"),
                            highlights.GalaxyLargestRocky, highlights.GalaxyLargestRockyTieCount);
                        break;
                    }
                    if (highlights.HasBirthSystem)
                        RockyHighlightLine(card, L("Largest rocky in the starting system", "出生星系内最大岩质天体"),
                            highlights.BirthLargestRocky, highlights.BirthLargestRockyTieCount, birthOnly: true);
                    else PreviewCopy(card, L("No birth system", "无出生星系"));
                    RockyHighlightLine(card, L("Largest rocky · galaxy", "全银河最大岩质天体"),
                        highlights.GalaxyLargestRocky, highlights.GalaxyLargestRockyTieCount);
                    break;
                case GenerationPreset.MoonRich:
                    MoonHighlightLine(card, highlights.MostMoonsParent);
                    break;
                case GenerationPreset.MorePlanets:
                    PrimaryRangeHighlight range = highlights.PeripheralPrimaryRange;
                    if (!range.HasPeripheralSystems)
                        PreviewCopy(card, L("No peripheral systems for a primary-planet range.", "无外围星系，主行星范围为空。"));
                    else HighlightLine(card, L($"Outer systems · {range.MinPrimaries}–{range.MaxPrimaries} primaries (moons excluded)",
                        $"外围星系 · {range.MinPrimaries}–{range.MaxPrimaries} 颗主行星（不含卫星）"),
                        L("View most primaries", "查看最多主行星系"), range.MaxPrimariesStarId);
                    break;
                case GenerationPreset.Mixed:
                    SystemBirthSummary birth = highlights.BirthSummary;
                    if (birth == null) PreviewCopy(card, L("No birth system", "无出生星系"));
                    else
                    {
                        string rocky = birth.LargestRocky == null ? L("no rocky bodies", "无岩质天体") :
                            L("largest rocky ", "最大岩质 ") + SizeText(birth.LargestRocky.SizeMultiplier, birth.LargestRocky.Radius);
                        HighlightLine(card, L($"Birth #{birth.StarId} · {birth.PrimaryCount} primaries · {birth.MoonCount} moons",
                            $"出生系 #{birth.StarId} · {birth.PrimaryCount} 颗主行星 · {birth.MoonCount} 颗卫星") + " · " + rocky,
                            L("View birth system", "查看出生星系"), birth.StarId, birth.LargestRocky?.BodyId);
                    }
                    break;
                case GenerationPreset.Vanilla:
                    HighlightLine(card, L($"Vanilla-equivalent layout · {preview.StarCount} systems · {preview.TotalBodies} bodies",
                        $"原版等价布局 · {preview.StarCount} 个星系 · {preview.TotalBodies} 个天体"),
                        highlights.HasBirthSystem ? L("View birth system", "查看出生星系") : null, highlights.BirthStarId);
                    break;
                default:
                    PreviewCopy(card, L($"{preview.StarCount} systems · {preview.TotalBodies} bodies",
                        $"{preview.StarCount} 个星系 · {preview.TotalBodies} 个天体"));
                    RockyHighlightLine(card, L("Largest rocky · galaxy", "全银河最大岩质天体"),
                        highlights.GalaxyLargestRocky, highlights.GalaxyLargestRockyTieCount);
                    MoonHighlightLine(card, highlights.MostMoonsParent);
                    break;
            }
        }

        private void RockyHighlightLine(Transform card, string scope, RockyHighlight rocky, int ties, bool birthOnly = false)
        {
            if (rocky == null)
            {
                PreviewCopy(card, scope + " · " + L("No rocky bodies", "无岩质天体"));
                return;
            }
            string headline = SizeText(rocky.SizeMultiplier, rocky.Radius) + " · " +
                BodySizeLabel(rocky.SizeCategory, rocky.IsMoon);
            RectTransform row = SetupControls.Row(card);
            row.GetComponent<LayoutElement>().preferredHeight = -1;
            row.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            RectTransform copy = SetupControls.Column(row, "Rocky highlight", 1);
            copy.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            _controls.Label(copy, headline, 18, DspTheme.Ink);
            _controls.Label(copy, scope + " · " + PreviewLocation(rocky.StarId, rocky.BodyId), 13, DspTheme.Muted);
            _controls.StyledButton(row, L("Locate", "定位查看"),
                () => JumpToHighlight(rocky.StarId, rocky.BodyId), 82, 30);
            if (ties > 1)
                _controls.StyledButton(row, L($"View all {ties}", $"查看全部 {ties} 颗"), () =>
                {
                    _nav.Filter = birthOnly ? SystemListFilter.BirthLargestRocky : SystemListFilter.GalaxyLargestRocky;
                    RebuildPreview(resetScroll: true, focusSystemList: true);
                }, 112, 30);
        }

        private string PreviewLocation(int starId, int bodyId, GalaxyPreview source = null)
        {
            string location = L($"System {starId}", $"星系 {starId}");
            foreach (SystemPreview system in (source ?? _previews.Result).Systems)
            {
                if (system.StarId != starId) continue;
                foreach (OrbitPreview body in system.Bodies)
                {
                    if (body.Id != bodyId) continue;
                    if (!body.IsMoon) return location + L($" · orbit {body.OrbitIndex}", $" · 轨道 {body.OrbitIndex}");
                    foreach (OrbitPreview parent in system.Bodies)
                        if (parent.Id == body.ParentId)
                            return location + L($" · orbit {parent.OrbitIndex} · moon orbit {body.OrbitIndex}",
                                $" · 轨道 {parent.OrbitIndex} · 卫星轨道 {body.OrbitIndex}");
                    return location + L($" · moon orbit {body.OrbitIndex}", $" · 卫星轨道 {body.OrbitIndex}");
                }
            }
            return location;
        }

        private void MoonHighlightLine(Transform card, MoonParentHighlight moonParent)
        {
            if (moonParent == null)
            {
                PreviewCopy(card, L("This seed has no direct moons.", "当前种子没有直接卫星。"));
                return;
            }
            HighlightLine(card, L($"Most direct moons · {moonParent.MoonCount}", $"直接卫星最多 · {moonParent.MoonCount} 颗") +
                "\n" + PreviewLocation(moonParent.StarId, moonParent.BodyId),
                L("Locate", "定位查看"), moonParent.StarId, moonParent.BodyId, 82);
        }

        private string SizeText(double? multiplier, double radius)
        {
            string label = PreviewHighlights.FormatMultiplier(multiplier, radius);
            return label == "—" ? L("Size unknown", "尺寸未知") : label;
        }

        private RectTransform HighlightLine(Transform card, string text, string jump, int starId, int? bodyId = null, float jumpWidth = 154)
        {
            if (jump == null) { PreviewCopy(card, text); return null; }
            // Let the row use the label's measured wrapped height. Keep the target action at its edge.
            RectTransform row = SetupControls.Row(card);
            LayoutElement height = row.GetComponent<LayoutElement>();
            height.minHeight = 28;
            height.preferredHeight = -1;
            row.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            Text label = PreviewCopy(row, text);
            label.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            _controls.StyledButton(row, jump, () => JumpToHighlight(starId, bodyId), jumpWidth,
                28, active: true);
            return row;
        }

        private bool JumpToHighlight(int starId, int? bodyId)
        {
            if (!_nav.JumpTo(_previews.Result?.Systems, starId, bodyId)) return false;
            // A hunt can finish while the profiles tab hides the preview pane.
            if (_showProfiles) _revealOnReturn = true;
            else RebuildPreview(resetScroll: true);
            return true;
        }

        private void RenderPreviewSwitcher(Transform content, GalaxyPreview preview)
        {
            int count = preview.Systems.Count;
            RectTransform row = SetupControls.Row(content);
            _controls.StyledButton(row, L("Galaxy overview", "全银河概览"), BackToGalaxyOverview,
                active: _nav.SubView == PreviewSubView.Overview);
            string index = count > 0 ? $" · {_nav.SystemIndex + 1} / {count}" : "";
            _controls.StyledButton(row, L("System detail", "星系详情") + index,
                () => SelectPreviewSystem(_nav.SystemIndex, count), active: _nav.SubView == PreviewSubView.Detail)
                .interactable = count > 0;
            _controls.StyledButton(row, "‹", () => StepPreviewSystem(-1, count), 30).interactable = _nav.SystemIndex > 0;
            _controls.StyledButton(row, "›", () => StepPreviewSystem(1, count), 30).interactable = _nav.SystemIndex + 1 < count;
            if (_nav.SubView == PreviewSubView.Overview) RenderOverviewFilters(content, preview);
        }

        private void BackToGalaxyOverview()
        {
            _nav.BackToOverview();
            RebuildPreview(resetScroll: true);
        }

        private void SelectPreviewSystem(int index, int count)
        {
            _nav.SelectSystem(index, count);
            RebuildPreview(resetScroll: true);
        }

        private void StepPreviewSystem(int delta, int count)
        {
            _nav.StepSystem(delta, count);
            RebuildPreview(resetScroll: true);
        }

        private RectTransform RenderGalaxyOverview(Transform content, GalaxyPreview preview)
        {
            RectTransform summary = _controls.Card(content, "Galaxy overview", L("Galaxy overview", "银河总览"), paddingV: 6);
            PreviewCopy(summary, Summary(preview));
            if (preview.Expanded) PreviewCopy(summary, AstrophysicalRulesLabel(preview.UsesAstrophysicalRules));
            RectTransform list = null;
            _controls.StyledButton(summary, L("Browse systems ↓", "查看星系列表 ↓"),
                () => SetupControls.ScrollToChild(_rightScroll, list), width: 154, height: 28);
            if (_draft.Mode == GenerationMode.Simple)
                _controls.StyledButton(summary, (_showSizeBreakdown ? "▾ " : "▸ ") +
                    L("Size distribution · multiplier / count", "尺寸分布 · 倍率 / 数量"), () =>
                    {
                        _showSizeBreakdown = !_showSizeBreakdown;
                        RebuildPreview();
                    }, height: 28);
            if (_draft.Mode != GenerationMode.Simple || _showSizeBreakdown) RenderCategorySizes(summary, preview);

            list = _controls.Card(content, "System list", L("Systems", "星系列表"), paddingV: 6, spacing: 5);
            var entries = new PreviewList(preview, _nav.Filter);
            if (entries.Count == 0) PreviewCopy(list, L("No systems match this filter.", "没有符合当前筛选的星系。"));
            else if (entries.Count <= 10)
            {
                for (int i = 0; i < entries.Count; i++) RenderEntry(list, i);
            }
            else
            {
                _systemRows = new SystemRows(list, entries, RenderEntry);
                RefreshSystemRows();
            }
            return list;

            RectTransform RenderEntry(Transform parent, int row)
            {
                var (index, bodyIndex) = entries[row];
                SystemPreview system = preview.Systems[index];
                if (bodyIndex < 0) return RenderSystemListRow(parent, preview, system, index);
                OrbitPreview body = system.Bodies[bodyIndex];
                return HighlightLine(parent, PreviewLocation(system.StarId, body.Id, preview) + " · " +
                    BodySizeLabel(body.SizeCategory, body.IsMoon), L("Locate", "定位查看"), system.StarId, body.Id, 82);
            }
        }

        private SystemRows _systemRows;

        private void RefreshSystemRows()
        {
            if (_systemRows != null && _rightScroll != null && _rightScroll.gameObject.activeInHierarchy &&
                !CanvasUpdateRegistry.IsRebuildingLayout() && !CanvasUpdateRegistry.IsRebuildingGraphics())
                _systemRows.Refresh(_rightScroll.viewport);
        }

        // One fixed-height element keeps the scrollbar and all row offsets stable.
        // Only rows entering or leaving the viewport and padding are changed.
        private sealed class SystemRows
        {
            private readonly RectTransform _host;
            private readonly PreviewList _entries;
            private readonly Func<Transform, int, RectTransform> _render;
            private readonly RectTransform[] _rows;
            private int _first, _end;

            internal SystemRows(Transform parent, PreviewList entries, Func<Transform, int, RectTransform> render)
            {
                _host = SetupControls.Node(parent, "System rows");
                _host.pivot = new Vector2(0.5f, 1);
                SetupControls.Size(_host, entries.Height);
                _entries = entries;
                _render = render;
                _rows = new RectTransform[entries.Count];
            }

            internal void Refresh(RectTransform viewport)
            {
                if (viewport == null || _host == null) return;
                var top = viewport.TransformPoint(new Vector3(0, viewport.rect.yMax));
                var (first, end) = _entries.Visible(_host.rect.yMax - _host.InverseTransformPoint(top).y,
                    viewport.rect.height);
                if (first == _first && end == _end) return;
                for (int i = _first; i < _end; i++)
                {
                    if (i >= first && i < end) continue;
                    ClearSelection(_rows[i]);
                    Destroy(_rows[i]);
                    _rows[i] = null;
                }
                for (int i = first; i < end; i++)
                {
                    if (_rows[i] != null) continue;
                    RectTransform row = _rows[i] = _render(_host, i);
                    row.anchorMin = new Vector2(0, 1);
                    row.anchorMax = Vector2.one;
                    row.pivot = new Vector2(0.5f, 1);
                    row.sizeDelta = new Vector2(0, _entries.RowHeight);
                    row.anchoredPosition = new Vector2(0, -i * _entries.Stride);
                    row.SetSiblingIndex(i - first);
                }
                _first = first;
                _end = end;
            }
        }

        private void RenderOverviewFilters(Transform content, GalaxyPreview preview)
        {
            bool multi = false;
            foreach (SystemPreview system in preview.Systems)
                if (PreviewNavigationState.MatchesFilter(preview, system, SystemListFilter.MultiStar)) { multi = true; break; }
            if ((!multi && _nav.Filter == SystemListFilter.MultiStar) ||
                (!preview.UsesAstrophysicalRules && _nav.Filter == SystemListFilter.RareReserve))
                _nav.Filter = SystemListFilter.All;

            RectTransform filters = SetupControls.Row(content);
            SetupControls.Size(filters, 30);
            PreviewFilter(filters, SystemListFilter.All, L("All", "全部"));
            if (multi) PreviewFilter(filters, SystemListFilter.MultiStar, L("Multi-star", "多星系"));
            PreviewFilter(filters, SystemListFilter.LargeRocky3x, L("Rocky ≥3×", "大岩星 ≥3×"));
            if (preview.UsesAstrophysicalRules) PreviewFilter(filters, SystemListFilter.RareReserve, L("Rare reserve", "保底稀矿"));
            if (IsMaximumFilter(_nav.Filter))
                PreviewCopy(content, _nav.Filter == SystemListFilter.BirthLargestRocky ?
                    L("Largest rocky bodies in the starting system", "出生星系内全部最大岩质天体") :
                    L("Largest rocky bodies in the galaxy", "全银河全部最大岩质天体"));
        }

        private static bool IsMaximumFilter(SystemListFilter filter) =>
            filter == SystemListFilter.BirthLargestRocky || filter == SystemListFilter.GalaxyLargestRocky;

        private void PreviewFilter(Transform parent, SystemListFilter filter, string label) =>
            _controls.StyledButton(parent, label, () =>
            {
                _nav.Filter = filter;
                RebuildPreview(resetScroll: true, focusSystemList: true);
            }, height: 28, active: _nav.Filter == filter);

        private RectTransform RenderSystemListRow(Transform parent, GalaxyPreview preview, SystemPreview system, int index)
        {
            RectTransform row = SetupControls.Row(parent);
            SetupControls.Size(row, 32);
            row.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            bool target = IsSystemTarget(system);
            string title = "#" + system.StarId + "  ·  " + SystemSpectrum(preview, system) + "  ›";
            _controls.StyledButton(row, title, () => SelectPreviewSystem(index, preview.Systems.Count),
                height: 31, active: index == _nav.SystemIndex || target, accentOverride: target ? DspTheme.Amber : (Color?)null);
            if (preview.Highlights?.BirthSummary?.StarId == system.StarId) BirthBadge(row);
            if (target) TargetBadge(row);
            TableText(row, L($"Rocky {system.RockyPrimaries} · Giants {system.Giants} · Moons {system.Moons}",
                $"岩质主行星 {system.RockyPrimaries} · 巨星 {system.Giants} · 卫星 {system.Moons}"), 196, 32, DspTheme.Muted);
            OrbitPreview largest = LargestRockyInSystem(system);
            SizeBadge(row, largest?.SizeMultiplier, largest?.Radius ?? 0, 94,
                largest == null ? L("No rocky", "无岩质") : null, L("Rocky ", "岩质 "));
            return row;
        }

        private string SystemSpectrum(GalaxyPreview preview, SystemPreview system)
        {
            if (preview.VirtualAnchor && system.StarId == 1) return L("Virtual anchor", "虚拟锚点");
            GalacticSystemContract row = preview.Galactic?.ForHost(system.StarId);
            int members = row?.Count ?? (system.StarId == 1 ? preview.Central?.Members.Length ?? 1 : 1);
            string spectrum = row == null ? system.Spectrum : StellarLabel(row.PrimaryType, row.PrimarySpectrum);
            return (string.IsNullOrWhiteSpace(spectrum) ? L("Unknown spectrum", "光谱未知") : spectrum) +
                L(members == 1 ? " · Single" : $" · {members} stars", $" · {members} 星");
        }

        private static OrbitPreview LargestRockyInSystem(SystemPreview system)
        {
            OrbitPreview largest = null;
            foreach (OrbitPreview body in system.Bodies)
            {
                if (body.SizeCategory != PlanetSizeCategory.Rocky) continue;
                if (largest == null || (OrbitPreview.HasValidRadius(body.Radius) &&
                    (!OrbitPreview.HasValidRadius(largest.Radius) || body.Radius > largest.Radius))) largest = body;
            }
            return largest;
        }

        private bool IsSystemTarget(SystemPreview system) => _nav.MatchesSystem(system.StarId) && !_nav.HighlightBodyId.HasValue;

        private RectTransform RenderSystemDetail(Transform content, GalaxyPreview preview, SystemPreview system)
        {
            RectTransform intro = _controls.Card(content, "System detail header", paddingV: 6, spacing: 5);
            RectTransform pager = SetupControls.Row(intro);
            int count = preview.Systems.Count;
            _controls.StyledButton(pager, L("← Back to overview", "← 返回总览"), BackToGalaxyOverview, 158);
            _controls.StyledButton(pager, L("‹ Previous system", "‹ 上一系"), () => StepPreviewSystem(-1, count))
                .interactable = _nav.SystemIndex > 0;
            _controls.StyledButton(pager, L("Next system ›", "下一系 ›"), () => StepPreviewSystem(1, count))
                .interactable = _nav.SystemIndex + 1 < count;
            RectTransform headline = SetupControls.Row(intro);
            headline.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            _controls.Label(headline, L($"System #{system.StarId}", $"星系 #{system.StarId}") + " · " +
                SystemSpectrum(preview, system), 17, DspTheme.Cyan).gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            if (_previews.Result?.Highlights?.BirthSummary?.StarId == system.StarId) BirthBadge(headline);
            if (IsSystemTarget(system)) TargetBadge(headline);

            bool isRogue = preview.VirtualAnchor && system.StarId == 1;
            bool isMulti = PreviewNavigationState.MatchesFilter(preview, system, SystemListFilter.MultiStar);
            if (isRogue) RenderVirtualAnchorPreview(intro);
            if (isMulti)
            {
                if (preview.Galactic?.ForHost(system.StarId)?.Central != null)
                    RenderGalacticSystemPreview(content, preview, system.StarId);
                else if (system.StarId == 1 && preview.Central != null) RenderMasterPreview(content, preview);
            }
            RectTransform table = _controls.Card(content, "Planet table",
                L($"Planetary bodies · {system.Bodies.Count}", $"行星天体 · {system.Bodies.Count} 颗"), paddingH: 8, paddingV: 6, spacing: 3);
            RenderRockySizeDistribution(table, system);
            if (system.Astrophysical != null) RenderStellarEvolution(table, system);
            string primaryOrigin = isRogue ? L("anchor", "距锚点") : isMulti ? L("barycenter", "距重心") : L("star", "距恒星");

            RectTransform header = SetupControls.Row(table);
            header.GetComponent<HorizontalLayoutGroup>().padding = new RectOffset(5, 5, 0, 0);
            SetupControls.Size(header, 25);
            TableText(header, L("Body / orbit", "天体 / 轨道"), 160, 25, DspTheme.Cyan);
            TableText(header, L("Size", "尺寸"), 76, 25, DspTheme.Cyan);
            TableText(header, L("Distance from", "轨道距离"), 100, 25, DspTheme.Cyan);
            TableText(header, L("Details", "详情"), 0, 25, DspTheme.Cyan);

            RectTransform target = null;
            var children = system.Bodies.Where(body => body.IsMoon).ToLookup(body => body.ParentId);
            foreach (OrbitPreview parent in system.Bodies.Where(body => !body.IsMoon).OrderBy(body => body.OrbitIndex))
            {
                AddBody(parent);
                foreach (OrbitPreview moon in children[parent.Id].OrderBy(body => body.OrbitIndex)) AddBody(moon);
            }
            return target;

            void AddBody(OrbitPreview body)
            {
                bool selected = _nav.MatchesBody(system.StarId, body.Id);
                RectTransform row = RenderBodyRow(table, system, body, selected, primaryOrigin);
                if (selected) target = row;
            }
        }

        private RectTransform RenderBodyRow(Transform table, SystemPreview system, OrbitPreview body, bool target, string primaryOrigin)
        {
            RectTransform row = SetupControls.Row(table);
            bool tagged = body.IsBirth || target;
            int height = tagged ? 68 : 48;
            SetupControls.Size(row, height);
            HorizontalLayoutGroup layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.childForceExpandHeight = false;
            layout.padding = new RectOffset(5, 5, 0, 0);
            _controls.Frame(row, target ? DspTheme.TargetRowFill : DspTheme.CardFill,
                target ? DspTheme.AmberBorder : DspTheme.CardBorder);
            string type = body.IsGas && body.SizeCategory == PlanetSizeCategory.Unknown ?
                L("Gas / ice giant", "气态／冰巨星") : BodySizeLabel(body.SizeCategory, body.IsMoon);
            TableText(row, (body.IsMoon ? "    ↳ " : "") + type + " " + body.OrbitIndex, 160, height);
            SizeBadge(row, body.SizeMultiplier, body.Radius, 76);
            TableText(row, body.OrbitRadius.ToString("0.###", CultureInfo.InvariantCulture) + " AU\n" +
                (body.IsMoon ? L("parent", "距父体") : primaryOrigin), 100, height);

            RectTransform details = SetupControls.Column(row, "Body details", 2);
            SetupControls.Size(details, height - 4);
            if (tagged)
            {
                RectTransform badges = SetupControls.Row(details);
                SetupControls.Size(badges, 21);
                badges.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
                if (body.IsBirth) BirthBadge(badges);
                if (target) TargetBadge(badges);
            }
            int moons = system.MoonsOf(body.Id);
            string detail = body.IsMoon
                ? L("Tilt ", "倾角 ") +
                    body.Inclination.ToString("0.##", CultureInfo.InvariantCulture) + "°"
                : moons > 0 ? L($"{moons} moons", $"{moons} 颗卫星") : "";
            if (!body.IsGas && !double.IsNaN(body.WindStrength) && !double.IsInfinity(body.WindStrength))
                detail += (detail.Length > 0 ? "\n" : "") + L("Wind ", "风能 ") +
                    body.WindStrength.ToString("0.##%", CultureInfo.InvariantCulture);
            if (detail.Length > 0) TableText(details, detail, 0, tagged ? 35 : 34, DspTheme.Muted);
            return row;
        }

        private void BirthBadge(Transform parent) => _controls.Badge(parent, L("Birth", "出生"), DspTheme.CardSelectedFill,
            DspTheme.ActiveBorder, DspTheme.Cyan, 20);

        private void TargetBadge(Transform parent) => _controls.Badge(parent, L("★ Target", "★ 目标"), DspTheme.TargetRowFill,
            DspTheme.AmberBorder, DspTheme.Amber, 20);

        private void SizeBadge(Transform parent, double? multiplier, double radius, int width, string fallback = null, string prefix = "")
        {
            DspTheme.SizeBadgeColors(multiplier, out Color fill, out Color border, out Color ink);
            string size = PreviewHighlights.FormatMultiplier(multiplier, radius);
            string text = fallback ?? (size == "—" ? L("Unknown", "尺寸未知") : prefix + size);
            RectTransform badge = _controls.Badge(parent, text, fill, border, ink, 21, width);
            badge.GetComponent<LayoutElement>().preferredWidth = width;
        }

        private void TableText(Transform parent, string text, int width, int height, Color? color = null)
        {
            Text label = _controls.Label(parent, text, 14, color);
            SetupControls.Size(label.rectTransform, height, width);
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 13;
            label.resizeTextMaxSize = 14;
        }

        private Text PreviewCopy(Transform parent, string text)
        {
            Text label = _controls.Label(parent, text, 14, DspTheme.Muted);
            label.verticalOverflow = VerticalWrapMode.Overflow;
            return label;
        }
    }
}
