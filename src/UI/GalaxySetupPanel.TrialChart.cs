using System;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private readonly DesignerCamera _trialCamera = new DesignerCamera();
        private DesignerSystem _trialModel;
        private DesignerTarget _trialFocus;
        private StellarTracks _trialTracks;
        private OrbitScope _trialScope;
        private bool _trialAu;

        private string TemplateName(DesignerTemplate id) => id == DesignerTemplate.TwinSuns
            ? L("Twin Suns", "双日凌空") : L("Giant’s Cradle", "巨人摇篮");

        private string TemplatePurpose(DesignerTemplate id) => id == DesignerTemplate.TwinSuns
            ? L("Explore a birth binary with a K companion. Switch to Stars to see both paths.",
                "出生系保留原生主星，加入一颗 K 型伴星。切到恒星视图查看两者轨迹。")
            : L("Start on the first of five moons around a 3× giant. Inspect the moons and their parent.",
                "出生在 3 倍巨行星的第一颗卫星上。切到卫星视图，查看母星和五颗卫星。");

        private string DestinationLabel(CopyBlock restriction) => restriction switch
        {
            CopyBlock.Birth => L("Home", "出生系"),
            CopyBlock.SameHost => L("Source", "来源"),
            CopyBlock.Occupied => L("Edited", "已编辑"),
            CopyBlock.Wide => L("Wide", "宽距"),
            _ => L("Unavailable", "不可用")
        };

        private void DrawTrialOptions()
        {
            var scroll = _trialWindow.Options;
            float offset = scroll.content.anchoredPosition.y;
            var list = scroll.content;
            ClearChildren(list);
            int source = _trialOrigin.Source;
            if (source == 0)
            {
                foreach (var id in new[] { DesignerTemplate.TwinSuns, DesignerTemplate.GiantsCradle })
                {
                    _studio.Button(list, TemplateName(id), () => QueueTrial(id, 1), height: 42,
                        active: _trial?.Template == id, left: true);
                    DesignerParagraph(list, TemplatePurpose(id));
                }
                DesignerParagraph(list, L("These templates replace the whole galaxy. Save your own draft first if you want to keep it.",
                    "模板将替换整份银河配置。如需保留当前设计，请先取消并保存。"), DesignerInk.Warning);
            }
            else
            {
                var systems = _trialOrigin.Preview.Systems;
                int pages = (systems.Count + HostsPerPage - 1) / HostsPerPage;
                var nav = _studio.Row(list);
                _studio.Button(nav, "‹", () => Page(-1), 38).interactable = _trialPage > 0;
                _studio.Line(nav, $"{_trialPage + 1} / {pages}", 16, DesignerInk.Text, 32, TextAnchor.MiddleCenter);
                _studio.Button(nav, "›", () => Page(1), 38).interactable = _trialPage + 1 < pages;
                void Page(int delta)
                {
                    _trialPage += delta;
                    DrawTrialOptions();
                    RestoreScroll(scroll, 0);
                }
                for (int i = _trialPage * HostsPerPage; i < Math.Min((_trialPage + 1) * HostsPerPage, systems.Count); i++)
                {
                    var system = systems[i];
                    int host = system.StarId;
                    var block = DesignerCopy.TargetBlock(_draft, _trialOrigin.Preview, source, host);
                    bool available = block == CopyBlock.None;
                    string title = available ? CompactProfileName(system.Name) : DestinationLabel(block);
                    _studio.Button(list, $"#{host}   {title}", () => QueueTrial(null, host), height: 36,
                        active: _trial?.Destination == host, left: true).interactable = available;
                }
                DesignerParagraph(list, L("Only unedited outer systems can receive a copy.",
                    "仅可选择未编辑的外围星系。"), DesignerInk.Dim);
            }
            RestoreScroll(scroll, offset);
        }

        private void ResetTrialDisplay()
        {
            var window = _trialWindow;
            bool copy = _trialOrigin.Source != 0;
            window.Caption.text = _trial == null ? L("Preview", "预览") : copy
                ? $"#{_trialOrigin.Source}   →   #{_trial.Destination}" : TemplateName(_trial.Template.Value);
            window.Note.color = DesignerInk.Secondary;
            window.Note.text = L("Your draft stays open until you confirm. Esc cancels.",
                "确认前保留原草稿。按 Esc 取消。");
            var details = window.Details.content;
            ClearChildren(details);
            _studio.Line(details, L("Current draft", "当前草稿"), 17, DesignerInk.Text, 30);
            DesignerParagraph(details, L($"Seed {_draft.Seed} · {_draft.StarCount} systems · {_draft.Edits?.Hosts.Count ?? 0} edited",
                $"种子 {_draft.Seed} · {_draft.StarCount} 系 · 已编辑 {_draft.Edits?.Hosts.Count ?? 0} 系"));
            if (copy)
            {
                var origin = _trialOrigin.Preview.Systems[_trialOrigin.Source - 1];
                DesignerParagraph(details, L($"Copy from #{origin.StarId}   {origin.Name}", $"来源 #{origin.StarId}   {origin.Name}"),
                    DesignerInk.Gold);
                DesignerParagraph(details, TrialCounts(_trialOrigin.Preview, origin));
                CopyScope(details);
            }
            else if (_trial != null) DesignerParagraph(details, TemplatePurpose(_trial.Template.Value));
            if (_trial != null)
            {
                window.Message(L("Generating and checking the preview…", "正在生成并校验预览…"));
                if (copy) window.ActionLabel.text = L($"Copy to #{_trial.Destination}", $"确认复制到 #{_trial.Destination}");
            }
            else if (copy && !_trialOrigin.Preview.Systems.Any(s =>
                DesignerCopy.TargetBlock(_draft, _trialOrigin.Preview, _trialOrigin.Source, s.StarId) == CopyBlock.None))
                window.Message(L("Every other outer system has edits. Reset a destination first.",
                    "其他外围星系均已编辑。请先恢复一个目标星系。"));
            else window.Message(copy ? L("Choose a destination to preview changes.", "选择目标星系，预览复制前后的变化。") :
                L("Select a template to preview its birth system.", "选择模板，预览它的出生星系。"));
            RestoreScroll(window.Details, 0);
        }

        private string TrialCounts(GalaxyPreview preview, SystemPreview host)
        {
            var members = CentralOf(preview, host.StarId)?.Members;
            string stars = members == null ? SystemSpectrum(preview, host) :
                string.Join("  ·  ", members.Select((star, i) => $"{(char)('A' + i)}  {CentralMemberType(star)}"));
            return stars + "\n" + L($"Planets {host.Bodies.Count - host.Moons} · Moons {host.Moons}",
                $"{host.Bodies.Count - host.Moons} 颗主行星 · {host.Moons} 颗卫星");
        }

        private void CopyScope(Transform parent)
        {
            var source = _draft.Edits?.For(_trialOrigin.Source);
            if (source == null)
            {
                DesignerParagraph(parent, L("Copy inherited layout", "复制继承布局"), DesignerInk.Gold);
                DesignerParagraph(parent, L("Use the star count, planet types, sizes and moon families. Only the destination becomes editable.",
                    "复制恒星数量、岩质与巨行星类别、尺寸和卫星关系。只在目标系创建设计。"));
                DesignerParagraph(parent, L("Stars and themes stay automatic. The target generates its own orbits and terrain.",
                    "恒星类型和主题仍为自动。目标使用自己的种子重新生成轨道和地形。"), DesignerInk.Dim);
                return;
            }
            string items = source.Planets == null ? L("Stellar choices only", "只复制恒星设置") :
                source.Members.Length == 0 ? L("Planet tree only", "只复制行星和卫星树") :
                L("Stellar choices and planet tree", "复制恒星设置与行星卫星树");
            DesignerParagraph(parent, items, DesignerInk.Gold);
            if (source.Planets != null)
                DesignerParagraph(parent, L("Sizes, locks, manual themes, spins and ore rules are retained.",
                    "保留尺寸、锁定、指定主题、自转和矿脉规则。"));
            DesignerParagraph(parent, L("The target keeps its identity. Automatic values, orbits and terrain regenerate. Reroll counts reset.",
                "保留目标原生身份。自动值、轨道与地形重新生成，重抽次数归零。"), DesignerInk.Dim);
        }

        internal static string TemplateReplacement(int seed, int edits, bool zh)
        {
            if (zh) return edits == 0
                ? $"将替换原种子 {seed} 和全部规则，并清空撤销历史。"
                : $"将替换原种子 {seed}、全部规则与 {edits} 个逐系设计，并清空撤销历史。";
            string scope = edits == 0 ? "and all rules" :
                edits == 1 ? "all rules and 1 edited system" : $"all rules and {edits} edited systems";
            return $"Replaces seed {seed}{(edits == 0 ? " " : ", ")}{scope}. This clears undo history.";
        }

        private void ShowTrialResult()
        {
            var window = _trialWindow;
            var info = window.Details.content;
            ClearChildren(info);
            var after = _trial.Result.Systems[_trial.Destination - 1];
            if (_trial.Template.HasValue)
            {
                var id = _trial.Template.Value;
                _studio.Line(info, TemplateName(id), 19, DesignerInk.Gold, 34);
                DesignerParagraph(info, TemplatePurpose(id));
                DesignerParagraph(info, L($"Master · Seed {_trial.Request.Settings.Seed} · {_trial.Result.StarCount} systems",
                    $"大师模式 · 种子 {_trial.Request.Settings.Seed} · {_trial.Result.StarCount} 系"));
                DesignerParagraph(info, L($"Birth system · {after.Name}", $"出生系 · {after.Name}"), DesignerInk.Text);
                DesignerParagraph(info, TrialCounts(_trial.Result, after));
                DesignerParagraph(info, TemplateReplacement(_draft.Seed, _draft.Edits?.Hosts.Count ?? 0, _zh),
                    DesignerInk.Warning);
                window.Note.text = L("Replace the entire unsaved draft? Saved files will not change.",
                    "确认替换整份草稿？未保存的设计会丢失，已保存文件不变。");
            }
            else
            {
                var before = _trialOrigin.Preview.Systems[after.StarId - 1];
                _studio.Line(info, $"#{after.StarId}   {after.Name}", 18, DesignerInk.Text, 32);
                DesignerParagraph(info, L("Before", "复制前"), DesignerInk.Dim);
                DesignerParagraph(info, TrialCounts(_trialOrigin.Preview, before));
                DesignerParagraph(info, L("After", "复制后"), DesignerInk.Gold);
                DesignerParagraph(info, TrialCounts(_trial.Result, after), DesignerInk.Text);
                var diff = _trial.Changes;
                if (diff.Added != 0 || diff.Removed != 0)
                    DesignerParagraph(info, L($"Replaces {before.Bodies.Count} bodies with {after.Bodies.Count} new ones.",
                        $"将用 {after.Bodies.Count} 个新天体替换原有的 {before.Bodies.Count} 个。"));
                else
                    DesignerParagraph(info, L($"Orbit changes {diff.Orbits} · Themes {diff.Themes} · Seeds {diff.Seeds}",
                        $"轨道变化 {diff.Orbits} · 主题变化 {diff.Themes} · 种子变化 {diff.Seeds}"));
                var other = diff.Hosts.Where(id => id != after.StarId).Select(id => "#" + id).ToArray();
                if (other.Length > 0) DesignerParagraph(info, L("Also changed in preview ", "预览中同时变化的星系 ") +
                    string.Join(", ", other), DesignerInk.Warning);
                CopyScope(info);
            }
            if (!_trial.CanApply)
            {
                window.Note.text = FriendlyValidation(_trial.Result.MasterStartBlockReason);
                DesignerParagraph(info, window.Note.text, DesignerInk.Warning);
            }
            window.Note.color = _trial.CanApply ? DesignerInk.Text : DesignerInk.Warning;
            RestoreScroll(window.Details, 0);
            window.Message(null);
            _trialAu = false;
            SelectTrialView(false);
        }

        private void SelectTrialView(bool before)
        {
            if (_trial?.Ready != true) return;
            _trialBefore = before;
            var result = before ? _trialOrigin.Preview : _trial.Result;
            int host = _trial.Destination;
            var edit = before ? _draft.Edits?.For(host) : _trial.CopyTarget();
            _trialModel = new DesignerSystem(host, edit, result.Systems[host - 1]);
            var central = CentralOf(result, host);
            _trialTracks = central == null ? null : new StellarTracks(central);
            var home = _trialModel.Rows.FirstOrDefault(row => row.Birth);
            _trialFocus = home?.Target ?? DesignerTarget.Star(host);
            _trialScope = OrbitScope.System;
            _trialCamera.Reset();
            if (!_trial.Template.HasValue && _trial.CanApply)
                _trialWindow.Note.text = before ? L("Viewing the original. Switch to After to confirm.",
                    "正在查看原布局。切换到「复制后」即可确认。") :
                    L($"Copy #{_trialOrigin.Source} to #{host}? Undo once to restore this draft.",
                        $"确认将 #{_trialOrigin.Source} 的设计复制到 #{host}？撤销一次即可恢复。");
            _trialWindow.Apply.interactable = _trial.CanApply && !before;
            DrawTrialChart();
        }

        private void DrawTrialChart()
        {
            var tools = _trialWindow.Tools;
            ClearChildren(tools);
            if (!_trial.Template.HasValue)
            {
                _studio.Button(tools, L("Before", "复制前"), () => SelectTrialView(true), active: _trialBefore, tab: true);
                _studio.Button(tools, L("After", "复制后"), () => SelectTrialView(false), active: !_trialBefore, tab: true);
            }
            void Scope(OrbitScope mode)
            {
                if (mode == OrbitScope.Stars && _trialFocus.IsPlanet)
                    _trialFocus = DesignerTarget.Star(_trialModel.Host);
                _trialScope = mode;
                _trialCamera.Reset();
                DrawTrialChart();
            }
            if (_trialTracks != null)
                _studio.Button(tools, L("Stars", "恒星"), () => Scope(_trialScope == OrbitScope.Stars ?
                    OrbitScope.System : OrbitScope.Stars), active: _trialScope == OrbitScope.Stars);
            if (_trialModel.Rows.Any(r => r.IsMoon))
                _studio.Button(tools, L("Moons", "卫星"), () =>
                {
                    if (_trialScope == OrbitScope.Moons) { Scope(OrbitScope.System); return; }
                    var focus = _trialModel.Find(_trialFocus);
                    if (focus == null || !focus.IsMoon && !_trialModel.Rows.Any(r => r.Parent == focus.Target.Id))
                        _trialFocus = _trialModel.Rows.First(r => r.IsMoon).Target;
                    Scope(OrbitScope.Moons);
                }, active: _trialScope == OrbitScope.Moons);
            if (_trialScope != OrbitScope.Stars)
                _studio.Button(tools, "AU", () => { _trialAu = !_trialAu; Scope(_trialScope); }, 44, active: _trialAu);
            _studio.Button(tools, L("Fit", "复位"), _trialWindow.Chart.Fit, 52);
            _trialWindow.Chart.ShowSystem(_trialCamera, _trialModel, _trialFocus, _trialTracks, _trialScope,
                _trialAu, false, null);
        }

        private void PickTrialTarget(DesignerHit hit, bool doubleClick)
        {
            if (_trial?.Ready != true || hit.Target.Host != _trialModel.Host) return;
            _trialFocus = _trialModel.Resolve(hit.Target);
            DrawTrialChart();
            if (doubleClick) _trialWindow.Chart.Focus();
        }

        private string DescribeTrialTarget(DesignerTarget target)
        {
            if (_trialModel == null || _trial?.Ready != true) return "";
            if (target.Kind == DesignerKind.Star)
                return MemberReading(_trialBefore ? _trialOrigin.Preview : _trial.Result, _trialModel.Result, target.Id);
            var row = _trialModel.Find(target);
            return row == null ? "" : BodyTitle(row) + "   ·   " + BodyReading(_trialModel, row);
        }
    }
}
