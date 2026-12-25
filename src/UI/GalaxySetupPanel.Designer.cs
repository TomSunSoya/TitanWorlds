using System;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private bool _designing;
        private GalaxyPreview _designSource;
        private GalaxyEdits _previewedEdits;
        private HostEdit _copiedTarget;
        private DesignerChanges _changes;

        private void AcceptDesignerPreview(GalaxyPreview preview)
        {
            if (!DesignerSystem.MatchesGalaxy(_draft, preview))
            {
                _previewFailure = L("The preview no longer matches this design. Refresh before editing.",
                    "预览与当前设计不一致。请刷新后再编辑。");
                _changes = null;
                _designSource = null;
                _galaxyMap = null;
                return;
            }
            if (!ReferenceEquals(_designSource, preview))
            {
                _galaxyMap = null;
                _selection = _selection.Persistent;
            }
            int replaced = _copiedTarget?.Planets != null && _previewedEdits?.For(_copiedTarget.HostId) == null &&
                ReferenceEquals(_copiedTarget, _draft.Edits?.For(_copiedTarget.HostId)) ? _copiedTarget.HostId : 0;
            _changes = DesignerChanges.Compare(_designSource, _previewedEdits, preview, _draft.Edits, replaced);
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
        private readonly DesignerHistory _designHistory = new DesignerHistory();
        private DesignerTarget _selection = DesignerTarget.Star(1);
        private int _designHost => _selection.Host;
        private int _designMember => _selection.Kind == DesignerKind.Star ? _selection.Id : 0;
        private int _bodyKey => _selection.Kind == DesignerKind.Body ? _selection.Id : 0;
        private bool _planetTab => _selection.IsPlanet;
        private readonly DesignerCamera _galaxyCamera = new DesignerCamera { Tilt = 0.42 };
        private readonly DesignerCamera _orbitCamera = new DesignerCamera();
        private bool _inGalaxy, _drawerOpen = true, _proportional, _introDismissed;
        private bool ShowBoundaries => _designerDetail == DesignerDetail.Limits &&
            _orbitScope == OrbitScope.System && _proportional && !_inGalaxy;
        private OrbitScope _orbitScope;
        private DesignerFilter _systemFilter;
        private string _hostQuery = "";
        private bool InDesigner => _designing && !_showProfiles && CanDesign;

        private GalaxyPreview CurrentDesignerPreview => _designing && _previewFailure == null &&
            _previews.Status == PreviewStatus.Succeeded && ReferenceEquals(_designSource, _previews.Result) &&
            ReferenceEquals(_previewedEdits, _draft.Edits) ? _designSource : null;

        private static SystemPreview FindSystem(GalaxyPreview preview, int host)
        {
            if (preview == null || host < 1 || host > preview.Systems.Count) return null;
            var system = preview.Systems[host - 1];
            return system.StarId == host ? system : null;
        }

        private void ResetDesignerSelection(DesignerTarget target)
        {
            _selection = target;
            _transferMoon = _themePicker = _veinEditor = false;
            _drawerOpen = true;
            _resetProperties = true;
            _revealSelection = true;
        }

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
            _designing = _transferMoon = _themePicker = _veinEditor = false;
            _selection = DesignerTarget.Star(1);
            _designHistory.Clear();
            _hostQuery = "";
            _systemFilter = DesignerFilter.All;
            _galaxyCamera.Reset(0.42);
            _orbitCamera.Reset();
            _orbitScope = OrbitScope.System;
            _inGalaxy = _proportional = false;
            _galaxyPage = 0;
            ReleaseDesignerPreview();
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

        private void EnterDesigner()
        {
            if (_confirmedAction != null || _showProfiles || _starting) return;
            if (_hunt.IsRunning || _pendingHuntJump.HasValue)
            {
                SetNotice(L("Wait for the seed search or stop it before designing.",
                    "请先结束刷种，或等待目标定位完成。"), true);
                return;
            }
            if (_draft.VirtualAnchor || _draft.Layout.PlanetaryLayout?.UsesBirthSize != true)
            {
                SetNotice(L("Use a current natural layout and turn off Rogue start to design systems.",
                    "请使用当前自然布局并关闭流浪开局，再进入设计器。"), true);
                return;
            }
            if (!TitanWorldsPlugin.StaticBuildVerified)
            {
                SetNotice(L("This game build is not verified. Check Compatibility.", "当前构建未通过身份核验，请查看兼容性。"), true);
                return;
            }
            if (_draft.Master != null && !_draft.Master.UsesGalaxyMultiplicity)
            {
                SetNotice(L("Convert this legacy layout in the Master rules or choose a current profile first.",
                    "请先在大师规则页转换旧布局，或选择当前版本的配置。"), true);
                return;
            }
            if (!CheckDesignRules(_draft.Edits)) return;
            if (_draft.Mode == GenerationMode.Master)
            {
                if (CanDesign) ToggleDesigner();
                else SetNotice(L("This legacy profile needs a current Master layout. Return to the rules first.",
                    "旧配置需要当前大师布局，请先返回规则页处理。"), true);
                return;
            }
            Ask(L("Switch this draft to Master and open the galaxy designer? Your profile file will not change.",
                "将当前草稿切换到大师模式并打开星系设计器？不会改写配置文件。"), () =>
            {
                ChangeMode(GenerationMode.Master);
                if (CanDesign) ToggleDesigner();
                else SetNotice(L("Select a current natural layout in Master first.", "请先在大师模式选择当前自然布局。"), true);
            });
        }

        private void ToggleDesigner()
        {
            if (!CanDesign || _hunt.IsRunning) return;
            if (!_designing && !CheckDesignRules(_draft.Edits)) return;
            BindDesignHistory();
            CancelConfirmation();
            if (!_designing)
            {
                if (_previews.Result != null) AcceptDesignerPreview(_previews.Result);
                _changes = null;
                if (_designSource == null && _draft.Edits != null && _draft.Edits.For(_designHost) == null)
                {
                    foreach (int host in _draft.Edits.Hosts.Keys) { _selection = DesignerTarget.Star(host); break; }
                }
                if (_designHost > _draft.StarCount) _selection = DesignerTarget.Star(1);
                ResetDesignerSelection(_selection.Persistent);
                _inGalaxy = false;
                _designerDetail = DesignerDetail.Closed;
            }
            else
            {
                _selection = _selection.Persistent;
                ReleaseDesignerPreview();
            }
            _designing = !_designing;
            _transferMoon = _themePicker = _veinEditor = false;
            SetNotice(null);
            RenderTab();
            if (!_designing)
            {
                RebuildPreview(resetScroll: true);
                RestoreScroll(_leftScroll, 0);
            }
            RenderStatus();
        }

        private void SelectDesignHost(int id)
        {
            if (!InDesigner || _confirmedAction != null || id < 1 || id > _draft.StarCount) return;
            if (FindSystem(CurrentDesignerPreview, id) == null && _draft.Edits?.For(id) == null) return;
            if (id != _designHost)
            {
                ResetDesignerSelection(DesignerTarget.Star(id));
                _orbitScope = OrbitScope.System;
                _orbitCamera.Reset();
            }
            _revealSelection = true;
            SetNotice(null);
            RenderTab();
        }

        private void ApplyDesign(GalaxyEdits next, bool remember = true, DesignerTarget? select = null)
        {
            ClearConfirmation();
            if (remember) _designHistory.Record(_draft.Edits, _selection);
            _draft.Edits = next?.Hosts.Count > 0 ? next : null;
            var target = select ?? _selection.Persistent;
            if (!target.Equals(_selection))
            {
                if (_designHost != target.Host) _orbitCamera.Reset();
                ResetDesignerSelection(target);
            }
            _transferMoon = false;
            _designerDetail = DesignerDetail.Closed;
            _chartFeedback = null;
            SetNotice(null);
            SchedulePreview();
            RenderTab();
        }

        private void TravelDesign(bool redo)
        {
            if (!InDesigner || _confirmedAction != null) return;
            BindDesignHistory();
            if (!_designHistory.Travel(redo, _draft.Seed, _draft.StarCount, _draft.Edits, _selection,
                CheckDesignRules, out var entry)) return;
            _inGalaxy = false;
            _revealSelection = true;
            _themePicker = _veinEditor = false;
            ApplyDesign(entry.Edits, false, entry.Selection);
        }

        private void ConfirmClearDesigns()
        {
            if (_draft.Edits == null) return;
            int count = _draft.Edits.Hosts.Count;
            Ask(L($"Discard edits in all {count} systems? Changing the seed or system count will also clear undo history.",
                $"清除全部 {count} 个星系的手工设计？更换种子或星系数量后，撤销历史也将清空。"), () =>
            {
                BindDesignHistory();
                _systemFilter = DesignerFilter.All;
                _hostQuery = "";
                _galaxyPage = 0;
                ApplyDesign(null, select: DesignerTarget.Star(1));
            });
        }

        private void EditHost(Action<HostEdit> update)
        {
            var next = _draft.Edits?.Clone() ?? new GalaxyEdits(_draft.Seed, _draft.StarCount);
            HostEdit edit = next.For(_designHost);
            if (edit == null || edit.Members.Length == 0)
            {
                SystemPreview system = FindSystem(CurrentDesignerPreview, _designHost);
                if (system == null) return;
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
            ApplyDesign(next, select: DesignerTarget.Star(_designHost));
        }

        private void RenderStellarInspector(Transform content, SystemPreview system)
        {
            var edit = _draft.Edits?.Stellar(_designHost);
            if (edit == null && system == null)
            {
                _studio.Label(content, L("A current preview is required to edit inherited stars.",
                    "请等待最新预览完成后再编辑继承的恒星。"));
                return;
            }
            var group = _studio.Card(content, "Stars");
            int count = edit?.Members.Length ?? system.MemberCount;
            _studio.Label(group, L("Stars in this system", "本系恒星数量"), 17, DesignerInk.Text);
            RectTransform choices = _studio.Row(group);
            for (int i = 1; i <= 4; i++)
            {
                int requested = i;
                _studio.Button(choices, i.ToString(), () =>
                {
                    if (requested < count)
                        Ask(L($"Remove stars {(char)('A' + requested)} through {(char)('A' + count - 1)} and their settings from #{_designHost}?",
                            $"移除 #{_designHost} 成员 {(char)('A' + requested)} 至 {(char)('A' + count - 1)} 及其设置？"),
                            () => EditHost(h => h.Resize(requested)));
                    else EditHost(h => h.Resize(requested));
                }, active: count == i).interactable = count != i;
            }
            if (_draft.Master.UsesWideSystems && count > 1)
                DesignerParagraph(group, L("Wide spacing is enabled: each star keeps its own room for a Dyson sphere and Dark Fog hives.",
                    "已启用宽距多星模式：本系每颗恒星保留独立的戴森球与黑雾巢穴空间。"), DesignerInk.Amber);
            if (edit == null)
                _studio.Button(group, L("Fix current count", "固定当前星数"), () => EditHost(h => h.Resize(count)));
            // Member selection is shared with the tree and the projected star markers.
            int slot = _designMember;
            StarChoice selected = edit?.Members[slot] ?? InheritedChoice(slot);
            var types = _studio.Card(content, "Stellar choices", L("Stellar type", "恒星类型"));
            void Choice(Transform row, StarChoice value, string label)
            {
                _studio.Button(row, label, () => EditHost(h =>
                {
                    h.Members[slot] = value;
                    h.Rolls[slot] = 0;
                }), active: selected == value).interactable = selected != value;
            }
            Choice(types, StarChoice.Auto, slot == 0 ? L("Keep native primary", "保留原生主星") : L("Automatic companion", "自动选择伴星"));
            if (slot > 0)
            {
                var families = _studio.Row(types);
                Choice(families, StarChoice.RandomMainSequence, L("Random M–F", "随机主序 M–F"));
                Choice(families, StarChoice.AnyGiant, L("Any giant", "随机巨星"));
            }
            RectTransform main = _studio.Row(types);
            for (int i = 1; i <= 7; i++) Choice(main, (StarChoice)i, ((StarChoice)i).ToString());
            var giants = _studio.Row(types);
            Choice(giants, StarChoice.RedGiant, L("Red giant", "红巨星"));
            Choice(giants, StarChoice.BlueGiant, L("Blue giant", "蓝巨星"));
            var compact = _studio.Row(types, 40);
            Choice(compact, StarChoice.WhiteDwarf, L("White dwarf", "白矮星"));
            Choice(compact, StarChoice.NeutronStar, L("Neutron star", "中子星"));
            Choice(compact, StarChoice.BlackHole, L("Black hole", "黑洞"));
            if (selected != StarChoice.Auto && edit != null)
                _studio.Button(types, L("Reroll same type", "重抽同型参数") + "  ·  " + edit.Rolls[slot],
                    () => EditHost(h => h.Rolls[slot]++)).interactable = edit.Rolls[slot] < int.MaxValue;
            if (edit != null)
                _studio.Button(types, L("Restore generated stars", "恢复恒星默认值"), () =>
                    Ask(L("Clear this system's stellar choices?", "恢复本系恒星规则并保留行星编辑？"), () => ResetPart(false)));
            if (_designHost == 1 && edit?.HasPrimary == true)
            {
                string notice = CustomBirthPrimaryNotice(edit.Members[0], _zh);
                if (notice != null)
                    DesignerParagraph(types, notice, edit.Members[0] == StarChoice.BlackHole ? DesignerInk.Warning : DesignerInk.Amber);
            }
        }
    }
}
