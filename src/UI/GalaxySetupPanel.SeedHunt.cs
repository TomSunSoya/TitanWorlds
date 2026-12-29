using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private readonly SeedHuntSession _hunt = new SeedHuntSession();
        private readonly Stopwatch _huntTime = new Stopwatch();
        private SeedHuntCriteria _huntCriteria = new SeedHuntCriteria();
        private FrozenNewGameSettings _huntTemplate;
        private (PreviewRequest Request, int Star, int? Body, int Attempts)? _pendingHuntJump;
        private bool _hunterExpanded;
        private RectTransform _hunterDrawer;
        private int _huntWrapWidth;
        private Text _huntStatusLabel;
        private Button _huntActionButton;

        private bool CanHunt => _draft.Edits == null && !_designing && !_draft.VirtualAnchor && !_showProfiles && !_pendingHuntJump.HasValue && _confirmedAction == null &&
            _huntCriteria.HasAnyCondition && ActiveInputError() == null;

        private void RenderSeedHunter(Transform parent)
        {
            _hunterDrawer = SetupControls.Column(parent, "Seed hunter", 4);
            RebuildHunter();
        }

        private void ReflowHunter()
        {
            if (!_hunterExpanded || _showProfiles || _hunterDrawer == null) return;
            // Unity resolves the viewport and its padding during the layout pass
            // after a window resize. Reflow only when the settled width changes.
            int width = Mathf.FloorToInt(_hunterDrawer.rect.width);
            if (width > 0 && width != _huntWrapWidth) RebuildHunter();
        }

        private void RebuildHunter()
        {
            if (_hunterDrawer == null) return;
            ClearChildren(_hunterDrawer);
            _huntWrapWidth = Mathf.FloorToInt(_hunterDrawer.rect.width);
            _huntActionButton = null;
            _huntStatusLabel = null;
            bool rareAvailable = _draft.AstrophysicalRules == true && (_draft.Expanded || _draft.Mode == GenerationMode.Master);
            if (!rareAvailable) _huntCriteria.RequireRareReserve = false;
            if (_draft.Mode != GenerationMode.Master && IsMultiplicity(_huntCriteria.StarFeature))
                _huntCriteria.StarFeature = SeedHuntStarFilter.Any;

            RectTransform header = HuntRow();
            _controls.StyledButton(header, (_hunterExpanded ? "▾ " : "▸ ") + L("Seed hunter", "条件刷种"), () =>
            {
                _hunterExpanded = !_hunterExpanded;
                RebuildHunter();
            }, 124, 28, active: _hunterExpanded);
            if (_hunt.IsRunning)
            {
                _huntStatusLabel = _controls.Label(header, "", 14, DspTheme.Cyan);
                _huntStatusLabel.resizeTextForBestFit = true;
                _huntStatusLabel.resizeTextMinSize = 11;
                _huntStatusLabel.resizeTextMaxSize = 14;
                SetupControls.Size(_huntStatusLabel.rectTransform, 28);
                UpdateHuntProgress();
            }
            if (!_hunterExpanded) return;

            string any = L("Any", "不限");
            HuntChoices(L("Scope", "作用范围"), _huntCriteria.Scope, value => _huntCriteria.Scope = value,
                (SeedHuntScope.Galaxy, L("Galaxy", "全银河")), (SeedHuntScope.BirthSystem, L("Starting system", "出生星系")));
            HuntChoices(L("Rocky size ≥", "岩质尺寸 ≥"), _huntCriteria.MinRockyHalfSteps ?? 0, value =>
            {
                _huntCriteria.MinRockyHalfSteps = value == 0 ? (int?)null : value;
                if (value == 0) _huntCriteria.MinRockyCount = 1;
            }, (0, any), (3, "1.5×"), (4, "2×"), (5, "2.5×"), (6, "3×"), (7, "3.5×"), (8, "4×"), (9, "4.5×"), (10, "5×"));

            RectTransform modifiers = null;
            if (_huntCriteria.MinRockyHalfSteps.HasValue)
            {
                modifiers = HuntRow();
                HuntCaption(modifiers, L("Count ≥", "数量 ≥"));
                _controls.StyledButton(modifiers, "−", () => EditHunt(() => _huntCriteria.MinRockyCount--), 28, 26)
                    .interactable = _huntCriteria.MinRockyCount > 1;
                HuntCaption(modifiers, _huntCriteria.MinRockyCount.ToString(CultureInfo.InvariantCulture));
                _controls.StyledButton(modifiers, "+", () => EditHunt(() => _huntCriteria.MinRockyCount++), 28, 26)
                    .interactable = _huntCriteria.MinRockyCount < 20;
            }
            if (_huntCriteria.SelectBody)
                HuntToggle(modifiers ?? HuntRow(), L("Exclude birth", "排除出生星"), _huntCriteria.ExcludeBirthBody,
                    () => _huntCriteria.ExcludeBirthBody = !_huntCriteria.ExcludeBirthBody);

            HuntChoices(L("Direct moons ≥", "直属卫星 ≥"), _huntCriteria.MinDirectMoons ?? 0,
                value => _huntCriteria.MinDirectMoons = value == 0 ? (int?)null : value,
                (0, any), (2, "2"), (3, "3"), (4, "4"), (6, "6"));
            HuntChoices(L("Theme", "主题"), _huntCriteria.Theme, value => _huntCriteria.Theme = value,
                (SeedHuntThemeFilter.Any, any), (SeedHuntThemeFilter.Ocean, L("Ocean", "海洋")),
                (SeedHuntThemeFilter.Lava, L("Lava", "熔岩")), (SeedHuntThemeFilter.SulfuricAcid, L("Acid", "硫酸")),
                (SeedHuntThemeFilter.Ice, L("Ice", "冰原")), (SeedHuntThemeFilter.Desert, L("Desert", "荒漠")),
                (SeedHuntThemeFilter.Barren, L("Barren", "贫瘠")));
            HuntChoices(L("Singularity", "特殊属性"), _huntCriteria.Singularity, value => _huntCriteria.Singularity = value,
                (SeedHuntSingularityFilter.Any, any), (SeedHuntSingularityFilter.TidalLocked1To1, L("1:1 tidal", "1:1 潮汐")),
                (SeedHuntSingularityFilter.AnyTidalLocked, L("Any tidal", "任意潮汐")),
                (SeedHuntSingularityFilter.LaySide, L("Sideways", "横躺自转")),
                (SeedHuntSingularityFilter.ReverseRotation, L("Retrograde", "逆向自转")));
            var stars = new List<(SeedHuntStarFilter, string)> { (SeedHuntStarFilter.Any, any) };
            if (_draft.Mode == GenerationMode.Master)
            {
                stars.Add((SeedHuntStarFilter.MultiStar2Plus, L("2+ stars", "多星 2+")));
                stars.Add((SeedHuntStarFilter.MultiStar3Plus, L("3+ stars", "多星 3+")));
                stars.Add((SeedHuntStarFilter.MultiStar4, L("4 stars", "四星")));
            }
            stars.Add((SeedHuntStarFilter.BlackHole, L("Black hole", "黑洞")));
            stars.Add((SeedHuntStarFilter.NeutronStar, L("Neutron star", "中子星")));
            stars.Add((SeedHuntStarFilter.WhiteDwarf, L("White dwarf", "白矮星")));
            stars.Add((SeedHuntStarFilter.BlueGiant, L("Blue giant", "蓝巨星")));
            stars.Add((SeedHuntStarFilter.RedGiant, L("Red giant", "红巨星")));
            stars.Add((SeedHuntStarFilter.OType, L("O-type", "O 型星")));
            HuntChoices(L("Star", "恒星特征"), _huntCriteria.StarFeature, value => _huntCriteria.StarFeature = value, stars.ToArray());
            if (rareAvailable)
                HuntToggle(HuntRow(), L("Rare reserve", "必出稀矿"), _huntCriteria.RequireRareReserve,
                    () => _huntCriteria.RequireRareReserve = !_huntCriteria.RequireRareReserve);
            HuntChoices(L("Max seeds", "扫描上限"), _huntCriteria.MaxAttempts, value => _huntCriteria.MaxAttempts = value,
                (50, "50"), (200, "200"), (500, "500"), (1000, "1000"));
            RectTransform actions = HuntRow();
            if (_hunt.IsRunning)
                _controls.StyledButton(actions, L("Stop", "停止刷种"), () => CancelHunt(), height: 30,
                    primary: true, accentOverride: DspTheme.Amber);
            else
            {
                _huntActionButton = _controls.StyledButton(actions, L("Hunt seed", "开始刷种"), StartHunt,
                    height: 30, primary: true);
                _huntActionButton.interactable = CanHunt;
            }
            _controls.StyledButton(actions, L("Reset", "重置条件"), () => EditHunt(() => _huntCriteria = new SeedHuntCriteria()),
                height: 30);
        }

        private static bool IsMultiplicity(SeedHuntStarFilter feature) =>
            feature == SeedHuntStarFilter.MultiStar2Plus || feature == SeedHuntStarFilter.MultiStar3Plus ||
            feature == SeedHuntStarFilter.MultiStar4;

        private RectTransform HuntRow()
        {
            RectTransform row = SetupControls.Row(_hunterDrawer);
            row.GetComponent<HorizontalLayoutGroup>().spacing = 4;
            SetupControls.Size(row, 28);
            return row;
        }

        private float HuntCaption(Transform row, string text)
        {
            Text label = _controls.Label(row, text, 15, DspTheme.Muted);
            float width = Mathf.Ceil(label.preferredWidth) + 4;
            SetupControls.Size(label.rectTransform, 26, width);
            return width;
        }

        private void HuntChoices<T>(string caption, T selected, Action<T> select, params (T Value, string Text)[] choices)
        {
            RectTransform row = HuntRow();
            float occupied = HuntCaption(row, caption);
            // Before the first layout pass a newly created Unity rect has a default
            // width of 100. Use the pane estimate until the drawer's width is known.
            float available = _huntWrapWidth > 100 ? _huntWrapWidth : Mathf.Max(386, _leftScroll.viewport.rect.width - 24);
            foreach (var choice in choices)
            {
                Button button = _controls.StyledButton(row, choice.Text, () => EditHunt(() => select(choice.Value)),
                    height: 26, active: EqualityComparer<T>.Default.Equals(selected, choice.Value));
                float width = Mathf.Max(32, Mathf.Ceil(button.GetComponentInChildren<Text>().preferredWidth) + 17);
                if (occupied + 4 + width > available)
                {
                    row = HuntRow();
                    button.transform.SetParent(row, false);
                    occupied = 0;
                }
                SetupControls.Size((RectTransform)button.transform, 26, width);
                occupied += 4 + width;
            }
        }

        private void HuntToggle(Transform row, string label, bool selected, Action toggle) =>
            _controls.StyledButton(row, (selected ? "✓ " : "") + label, () => EditHunt(toggle), height: 26, active: selected);

        private void EditHunt(Action edit)
        {
            CancelHunt();
            edit();
            RebuildHunter();
        }

        private void StartHunt()
        {
            if (_hunt.IsRunning || !CanHunt) return;
            try { _huntTemplate = _draft.Freeze(); }
            catch (TitanWorldsGenerationException error)
            {
                SetNotice(FriendlyValidation(error.Reason), true);
                return;
            }
            _hunt.Start(_huntTemplate.Seed, _huntCriteria);
            _huntTime.Restart();
            SetNotice(null);
            RenderStatus();
            RebuildHunter();
        }

        private void TickHunt()
        {
            try
            {
                ScanHuntFrame(_hunt, _huntTemplate, _probe, Stopwatch.Frequency * 12 / 1000);
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_SEED_HUNT_PROBE_ERROR " + error);
                CancelHunt();
                SetNotice(L("Seed hunt interrupted by a generation error.", "生成遇到错误，已停止刷种。"), true);
                return;
            }
            if (_hunt.IsRunning) UpdateHuntProgress();
            else FinishHunt();
        }

        internal static void ScanHuntFrame(SeedHuntSession hunt, FrozenNewGameSettings template,
            Func<FrozenNewGameSettings, GalaxySnapshot> probe, long budgetTicks)
        {
            long started = Stopwatch.GetTimestamp();
            do
            {
                if (!hunt.TryDequeueNextSeed(out int seed)) return;
                GalaxyPreview preview = null;
                try
                {
                    GalaxySnapshot snapshot = probe(template.WithSeed(seed));
                    if (snapshot != null && snapshot.MasterStartBlockReason == null)
                        preview = GalaxyPreview.FromSnapshot(snapshot);
                }
                catch (TitanWorldsGenerationException) { /* A rejected seed consumes one attempt. */ }
                hunt.RecordOutcome(seed, preview, preview == null);
            } while (hunt.IsRunning && Stopwatch.GetTimestamp() - started < budgetTicks);
        }

        private void UpdateHuntProgress()
        {
            double rate = _hunt.Attempts / Math.Max(.001, _huntTime.Elapsed.TotalSeconds);
            string text = L($"Scanning {_hunt.Attempts} / {_hunt.MaxAttempts} (~{rate:0}/s)…",
                $"正在扫描 {_hunt.Attempts} / {_hunt.MaxAttempts}（约 {rate:0} 种子/秒）…");
            _status.text = text;
            _status.color = DspTheme.Cyan;
            if (_huntStatusLabel != null) _huntStatusLabel.text = text;
        }

        private bool CancelHunt()
        {
            if (!_hunt.IsRunning) return false;
            _hunt.Cancel();
            FinishHunt();
            return true;
        }

        private void FinishHunt()
        {
            _huntTime.Stop();
            string status = _hunt.Matched ? "matched" : _hunt.Cancelled ? "cancelled" : "exhausted";
            TitanWorldsPlugin.SafeLogInfo(FormattableString.Invariant(
                $"TW_SEED_HUNT_DONE status={status} seed={_hunt.MatchedSeed ?? _huntTemplate.Seed} attempts={_hunt.Attempts} skipped={_hunt.SkippedFailures} elapsedMs={_huntTime.ElapsedMilliseconds}"));
            if (_hunt.Matched)
            {
                ResetPreviewRequest();
                _pendingHuntJump = BeginMatchedPreview(_hunt, _huntTemplate, _draft, _numberText, _numberErrors, _previews);
                _requestForNextFrame = _pendingHuntJump.Value.Request;
                _previewDequeuedAt = Stopwatch.GetTimestamp();
                RenderTab();
                RebuildPreview();
            }
            else
            {
                SetNotice(_hunt.Cancelled
                    ? L($"Hunt stopped after {_hunt.Attempts} seeds.", $"已停止刷种，共扫描 {_hunt.Attempts} 个种子。")
                    : L($"Scanned {_hunt.Attempts} seeds without a match.", $"已扫描 {_hunt.Attempts} 个种子，未命中当前条件。"), true);
                RebuildHunter();
            }
            _huntTemplate = null;
            RenderStatus();
        }

        internal static (PreviewRequest Request, int Star, int? Body, int Attempts) BeginMatchedPreview(
            SeedHuntSession hunt, FrozenNewGameSettings template,
            NewGameSettings draft, Dictionary<Number, string> numberText, Dictionary<Number, string> numberErrors,
            PreviewRequests previews)
        {
            draft.Seed = hunt.MatchedSeed.Value;
            numberText.Remove(Number.Seed);
            numberErrors.Remove(Number.Seed);
            return (previews.BeginImmediate(template.WithSeed(draft.Seed)), hunt.Match.TargetStarId.Value,
                hunt.Match.TargetBodyId, hunt.Attempts);
        }
    }
}
