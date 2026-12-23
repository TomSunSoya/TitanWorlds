using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private bool _designing;
        private int _designHost = 1, _designMember;
        private GalaxyPreview _designSource;
        private GalaxyEdits _previewedEdits;
        private DesignerChanges _changes;

        private void AcceptDesignerPreview(GalaxyPreview preview)
        {
            _changes = DesignerChanges.Compare(_designSource, _previewedEdits, preview, _draft.Edits);
            _designSource = preview;
            _previewedEdits = _draft.Edits;
        }
        private int _historySeed = -1, _historyCount;

        private void BindDesignHistory()
        {
            if (_historySeed == _draft.Seed && _historyCount == _draft.StarCount) return;
            ClearDesigner();
            _historySeed = _draft.Seed;
            _historyCount = _draft.StarCount;
        }

        private StarChoice InheritedChoice(int slot)
        {
            if (_designHost != 1 || slot == 0 || slot >= _draft.Master.Stars.Length) return StarChoice.Auto;
            MasterStar star = _draft.Master.Stars[slot];
            if (star.StellarType == MasterStellarType.Giant) return StarChoice.AnyGiant;
            if (star.StellarType == MasterStellarType.Vanilla)
                return star.Spectrum == MasterSpectrum.Vanilla ? StarChoice.RandomMainSequence : (StarChoice)star.Spectrum;
            return Enum.TryParse(star.StellarType.ToString(), out StarChoice choice) ? choice : StarChoice.Auto;
        }
        private readonly DesignerStarMap.View _view = new DesignerStarMap.View();
        private readonly List<GalaxyEdits> _undo = new List<GalaxyEdits>();
        private readonly List<GalaxyEdits> _redo = new List<GalaxyEdits>();

        internal static string CustomBirthPrimaryNotice(StarChoice choice, bool zh)
        {
            if (choice == StarChoice.Auto) return null;
            if (choice == StarChoice.BlackHole)
                return zh
                    ? "自定义黑洞出生主星会按原版规则在出生星生成少量单极磁石矿点，开场飞越将启用保护。"
                    : "Custom black hole birth star keeps DSP's native unipolar magnet veins on the birth world. Opening flight uses central flyby protection.";
            return zh
                ? "自定义出生主星会启用开场飞越保护，并沿用对应恒星类型的原生资源规则。"
                : "Custom starting star adjusts the opening flight with central flyby protection and follows native star-type resource rules.";
        }

        private bool CanDesign => _draft.Mode == GenerationMode.Master &&
            _draft.Master?.UsesGalaxyMultiplicity == true && _draft.Layout.PlanetaryLayout?.UsesBirthSize == true;

        private void ClearDesigner()
        {
            _designing = _planetTab = _transferMoon = _themePicker = _veinEditor = false;
            _bodyKey = 0;
            _designSource = null;
            _previewedEdits = null;
            _changes = null;
            _designMember = 0;
            _designHost = 1;
            _undo.Clear();
            _redo.Clear();
        }

        // The rules page owns unfinished text and template constraints. Keep it
        // reachable until both are valid. A failed generation preview can still be
        // repaired in the designer when the underlying settings are valid.
        internal static string DesignRulesError(NewGameSettings draft, GalaxyEdits edits, string inputError)
        {
            if (inputError != null) return inputError;
            try
            {
                var candidate = draft.Clone();
                candidate.Edits = edits;
                candidate.Validate();
                return null;
            }
            catch (TitanWorldsGenerationException error) { return error.Reason; }
        }

        private bool CheckDesignRules(GalaxyEdits edits)
        {
            string error = DesignRulesError(_draft, edits, ActiveInputError());
            if (error == null) return true;
            SetNotice(L("Correct the rules first. ", "请先修正规则中的设置。") + FriendlyValidation(error), true);
            return false;
        }

        private void ToggleDesigner()
        {
            if (!CanDesign || _hunt.IsRunning) return;
            if (!_designing && !CheckDesignRules(_draft.Edits)) return;
            BindDesignHistory();
            CancelConfirmation();
            if (!_designing)
            {
                if (_previews.Result == null && _draft.Edits == null)
                {
                    SetNotice(L("Wait for a valid preview before editing.", "请先完成一次有效预览。"), true);
                    return;
                }
                _designSource = _previews.Result;
                _previewedEdits = _draft.Edits;
                _changes = null;
                if (_designSource == null)
                    foreach (int host in _draft.Edits.Hosts.Keys) { _designHost = host; break; }
                else if (_designHost > _designSource.StarCount) _designHost = 1;
            }
            _designing = !_designing;
            _transferMoon = _themePicker = _veinEditor = false;
            SetNotice(null);
            RenderTab();
            RebuildPreview(resetScroll: true);
            RestoreScroll(_leftScroll, 0);
        }

        private void SelectDesignHost(int id)
        {
            if (!_designing || _showProfiles || _confirmedAction != null || id < 1 || id > _draft.StarCount) return;
            _designHost = id;
            _bodyKey = _designMember = 0;
            _transferMoon = _themePicker = _veinEditor = false;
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
                L(system.Bodies.Count == 1 ? "1 body" : $"{system.Bodies.Count} bodies", $"{system.Bodies.Count} 个行星天体"), DspTheme.Cyan);
            var members = preview.Galactic?.ForHost(system.StarId)?.Central?.Members;
            int active = Math.Min(system.MemberCount - 1, _designMember);
            double mass = members?[active].Mass ?? system.Mass;
            double temp = members?[active].Temperature ?? system.Temperature;
            double radius = members?[active].Radius ?? system.StellarRadius;
            double luminosity = members?[active].Luminosity ?? system.Luminosity;
            Paragraph(card, L($"Star {(char)('A' + active)}  ·  Mass {mass:0.###}  ·  Radius {radius:0.###}  ·  {temp:0} K  ·  Light {luminosity:0.###}",
                $"恒星 {(char)('A' + active)}  ·  质量 {mass:0.###}  ·  半径 {radius:0.###}  ·  {temp:0} K  ·  光度 {luminosity:0.###}"));
            if (_changes != null && _changes.Hosts.Count > 0)
            {
                var delta = _changes;
                var summary = _controls.Card(content, "Changes", L("Since last preview", "与上次有效预览相比"));
                Paragraph(summary, L($"Affected systems · {string.Join(", ", delta.Hosts)}",
                    $"受影响星系 · {string.Join(", ", delta.Hosts)}"), DspTheme.Amber);
                Paragraph(summary, L($"Stellar groups {delta.Stars} · Bodies +{delta.Added} / −{delta.Removed} · Type or size {delta.Resized} · Reset layouts {delta.Resets}",
                    $"恒星组变化 {delta.Stars} · 天体 +{delta.Added} / −{delta.Removed} · 类型或尺寸 {delta.Resized} · 恢复布局 {delta.Resets}"));
                Paragraph(summary, L($"Orbits {delta.Orbits} · Themes {delta.Themes} · Changed seeds {delta.Seeds}",
                    $"轨道变化 {delta.Orbits} · 主题变化 {delta.Themes} · 生成种子变化 {delta.Seeds}"));
                if (delta.Rotations > 0 || delta.Veins > 0)
                    Paragraph(summary, L($"Rotations {delta.Rotations} · Vein overrides {delta.Veins}",
                        $"旋转变化 {delta.Rotations} · 矿脉覆写变化 {delta.Veins}"));
                if (delta.Seeds > 0) Paragraph(summary, L("Changed seeds may affect terrain and deposits.", "种子变化可能影响地形与矿点。"), DspTheme.Amber);
            }
            if (_planetTab)
            {
                var table = _controls.Card(content, "Resolved planets", L("Resolved orbits", "实际轨道"));
                var editedOrder = _draft.Edits?.For(system.StarId)?.Planets?.EmissionOrder(system.StarId == 1);
                for (int i = 0; i < system.Bodies.Count; i++)
                {
                    var body = system.Bodies[i];
                    string themeName = GameIntegration.ThemeCatalog.DisplayName(body.ThemeId, _zh);
                    string rot = SingularitySummary(body.SingularityFlags, _zh);
                    string veinTag = "";
                    if (editedOrder != null && editedOrder.Count == system.Bodies.Count)
                    {
                        int inc = CountBits(editedOrder[i].IncludeVeins);
                        int exc = CountBits(editedOrder[i].ExcludeVeins);
                        if (inc > 0 || exc > 0) veinTag = $" · +{inc}/−{exc}";
                    }
                    Paragraph(table, $"#{body.Id}  " + (body.IsMoon ? $"↳ #{body.ParentId}  " : "") +
                        $"{body.SizeMultiplier:0.#}×   ·   {body.OrbitRadius:0.####} AU   ·   " +
                        themeName + (string.IsNullOrEmpty(rot) ? "" : " · " + rot) + veinTag);
                }
            }
            else if (system.MemberCount > 1) RenderGalacticSystemPreview(content, preview, system.StarId);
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
            ClearConfirmation();
            if (remember)
            {
                _undo.Add(_draft.Edits);
                if (_undo.Count > 30) _undo.RemoveAt(0);
                _redo.Clear();
            }
            _draft.Edits = next?.Hosts.Count > 0 ? next : null;
            _transferMoon = false;
            SetNotice(null);
            SchedulePreview();
            RenderTab();
        }

        private void TravelDesign(List<GalaxyEdits> source, List<GalaxyEdits> target)
        {
            BindDesignHistory();
            if (source.Count == 0) return;
            GalaxyEdits next = source[source.Count - 1];
            if (next != null && (next.Seed != _draft.Seed || next.StarCount != _draft.StarCount))
            {
                ClearDesigner();
                RenderTab();
                RebuildPreview();
                return;
            }
            if (!CheckDesignRules(next)) return;
            target.Add(_draft.Edits);
            source.RemoveAt(source.Count - 1);
            ApplyDesign(next, false);
        }

        private void EditHost(Action<HostEdit> update)
        {
            var next = _draft.Edits?.Clone() ?? new GalaxyEdits(_draft.Seed, _draft.StarCount);
            HostEdit edit = next.For(_designHost);
            if (edit == null || edit.Members.Length == 0)
            {
                if (_designSource == null || _previews.Status != PreviewStatus.Succeeded ||
                    !ReferenceEquals(_designSource, _previews.Result)) return;
                SystemPreview system = _designSource.Systems[_designHost - 1];
                edit ??= new HostEdit { HostId = system.StarId, NativeSeed = system.NativeSeed };
                edit.Resize(system.MemberCount);
                for (int i = 1; i < edit.Members.Length; i++) edit.Members[i] = InheritedChoice(i);
                next.Hosts[edit.HostId] = edit;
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
            var pages = SetupControls.Row(group);
            _controls.StyledButton(pages, L("Stars", "恒星"), () => { _planetTab = false; RenderTab(); RebuildPreview(); }, active: !_planetTab);
            _controls.StyledButton(pages, L("Planets & moons", "行星与卫星"), () => { _planetTab = true; RenderTab(); RebuildPreview(); }, active: _planetTab);
            if (_planetTab)
            {
                RenderPlanetDesigner(content, edit, system);
                return;
            }
            edit = _draft.Edits?.Stellar(_designHost);
            if (edit == null && (system == null || !ReferenceEquals(_designSource, _previews.Result)))
            {
                Paragraph(group, L("Stellar controls require a current preview.", "请等待最新预览完成后再编辑恒星。"));
                return;
            }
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
                }, active: count == i).interactable = count != i;
            }
            if (_draft.Master.UsesWideSystems && count > 1)
                Paragraph(group, L("Wide spacing is enabled: each star keeps its own room for a Dyson sphere and Dark Fog hives.",
                    "已启用宽距多星模式：本系每颗恒星保留独立的戴森球与黑雾巢穴空间。"), DspTheme.Cyan);
            if (edit == null)
                _controls.StyledButton(group, L("Fix current count", "固定当前星数"), () => EditHost(h => h.Resize(count)));
            var tabs = SetupControls.Row(group);
            for (int i = 0; i < count; i++)
            {
                int member = i;
                _controls.StyledButton(tabs, i == 0 ? L("A · Primary", "A · 主星") :
                    ((char)('A' + member)) + L(" · Star", " · 伴星"), () => { _designMember = member; RenderTab(); RebuildPreview(); },
                    active: member == _designMember);
            }
            int slot = _designMember;
            StarChoice selected = edit?.Members[slot] ?? InheritedChoice(slot);
            var types = _controls.Card(content, "Stellar choices", L("Stellar type", "恒星类型"));
            void Choice(Transform row, StarChoice value, string label)
            {
                _controls.StyledButton(row, label, () => EditHost(h =>
                {
                    h.Members[slot] = value;
                    h.Rolls[slot] = 0;
                }), active: selected == value).interactable = selected != value;
            }
            Choice(types, StarChoice.Auto, slot == 0 ? L("Keep native primary", "保留原生主星") : L("Automatic companion", "自动选择伴星"));
            if (slot > 0)
            {
                var families = SetupControls.Row(types);
                Choice(families, StarChoice.RandomMainSequence, L("Random M–F", "随机主序 M–F"));
                Choice(families, StarChoice.AnyGiant, L("Any giant", "随机巨星"));
            }
            RectTransform main = SetupControls.Row(types);
            for (int i = 1; i <= 7; i++) Choice(main, (StarChoice)i, ((StarChoice)i).ToString());
            var giants = SetupControls.Row(types);
            Choice(giants, StarChoice.RedGiant, L("Red giant", "红巨星"));
            Choice(giants, StarChoice.BlueGiant, L("Blue giant", "蓝巨星"));
            var compact = SetupControls.Row(types);
            Choice(compact, StarChoice.WhiteDwarf, L("White dwarf", "白矮星"));
            Choice(compact, StarChoice.NeutronStar, L("Neutron star", "中子星"));
            Choice(compact, StarChoice.BlackHole, L("Black hole", "黑洞"));
            if (selected != StarChoice.Auto && edit != null)
                _controls.StyledButton(types, L("Reroll same type", "重抽同型参数") + "  ·  " + edit.Rolls[slot],
                    () => EditHost(h => h.Rolls[slot]++)).interactable = edit.Rolls[slot] < int.MaxValue;
            if (edit != null)
                _controls.StyledButton(types, L("Restore generated stars", "恢复恒星默认值"), () =>
                    Ask(L("Clear this system's stellar choices?", "恢复本系恒星规则并保留行星编辑？"), () => ResetPart(false)));
            if (_designHost == 1 && edit?.HasPrimary == true)
            {
                string notice = CustomBirthPrimaryNotice(edit.Members[0], _zh);
                if (notice != null)
                    Paragraph(types, notice, edit.Members[0] == StarChoice.BlackHole ? DspTheme.Amber : DspTheme.Cyan);
            }
        }
    }
}
