using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.Api;
using TitanWorlds.Configuration;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.UI;

namespace TitanWorlds.ValidationTests
{
    internal static class UiRedesignTests
    {
        internal static void Register(Action<string, Action> run)
        {
            SliceMaskTests.Register(run);
            SeedHuntUiTests.Register(run);
            run("ui editing a later weight keeps earlier weights and the scale stable", P5DysonUiTests.WithReferences(StableWeights));
            run("ui weight bar clicks map track positions to the selected scale", P5DysonUiTests.WithReferences(WeightBarTrack));
            run("ui weight bar drags can raise a peak of one and stop at the weight limit", P5DysonUiTests.WithReferences(WeightBarOvershoot));
            run("ui weight bar sensitivity stays continuous above a large peak", P5DysonUiTests.WithReferences(WeightBarSlope));
            run("ui weight bars handle pointer drags and leave wheel scrolling to the parent", P5DysonUiTests.WithReferences(WeightBarEvents));
            run("ui highlights pick distinct birth and galaxy rocky maxima, including moons", DistinctRockyMaxima);
            run("ui highlights merge the same birth and galaxy rocky target", SameRockyMaximum);
            run("ui rocky ties use rounded radius, birth priority, star ID and body ID", RockyTieBreakers);
            run("ui highlights retain all 1x rocky counts and report no rocky candidates", OneXAndNoRocky);
            run("ui highlights distinguish unknown rocky sizes from known and absent sizes", UnknownRockySizes);
            run("ui orbit preview preserves gas identity when the snapshot omits its resource subtype", UnknownGasCategory);
            run("ui format shows half steps, legacy multipliers and unknown values", MultiplierFormatting);
            run("ui planet badge formats rocky choices and color tiers", PlanetBadgeRockySizes);
            run("ui planet badge formats native and unclassified giants", PlanetBadgeGiantSizes);
            run("ui planet badge retains legacy sizes with invariant decimals", PlanetBadgeLegacySizes);
            run("ui planet badge rejects invalid radii and clears outputs", PlanetBadgeInvalidRadii);
            run("ui planet badge places a short name inline", PlanetBadgeInlinePosition);
            run("ui planet badge clamps a long name before the menu", PlanetBadgeMenuPosition);
            run("ui planet badge shares horizontal space with the menu on a different row", PlanetBadgeMenuRow);
            run("ui planet badge uses the header edge when the menu is hidden", PlanetBadgeHiddenMenu);
            run("ui planet badge respects the left edge of a narrow header", PlanetBadgeNarrowHeader);
            run("ui highlights select the parent with the most direct moons, or none", MostMoons);
            run("ui moon parent ties use birth priority, star ID and body ID", MoonParentTieBreakers);
            run("ui peripheral primary range excludes birth and moons and uses lowest max star ID", PrimaryRanges);
            run("ui birth summary follows birth body, explicit star fallback, then no birth", BirthIdentification);
            run("ui preset matching recognizes all natural and P2 preset shapes without editing settings", PresetMatches);
            run("ui preset matching rejects changes to any P2 profile field", ChangedP2Fields);
            run("ui preset matching rejects changed natural distributions and moon preferences", ChangedNaturalFields);
            run("ui preset matching rejects unsupported modes and incomplete shapes", RejectedPresets);
            run("ui preset replacement protects custom and unfinished layout edits", P5DysonUiTests.WithReferences(PresetReplacement));
            run("ui preview requests reject interleaved stale results and start only the latest settings", InterleavedRequests);
            run("ui preview requests revoke highlights on invalid input and close, then retry cleanly", RequestRecovery);
            run("ui highlight navigation jumps by star ID and leaves a missing target untouched", NavigationJump);
            run("ui navigation preserves the chosen system on return and clears stale targets on manual actions", ManualNavigation);
            run("ui system filters use actual rocky radii rounded at the 3x boundary", P5DysonUiTests.WithReferences(RockySystemFilter));
            run("ui multi-star filtering detects galactic companions and legacy birth-only companions",
                P5DysonUiTests.WithReferences(MultiStarSystemFilter));
            run("ui wide spacing is carried over only from a central wide design", WideOptInOnTemplateSwitch);
            run("ui shared luminosity line shows only for a central system that is not wide", SharedLuminosityLine);
            run("ui rare-reserve filtering requires a guaranteed evolution vein goal",
                P5DysonUiTests.WithReferences(RareReserveSystemFilter));
            run("ui wide spacing card remains visible when starting stars are edited in the designer",
                WideSpacingCardWithDesigner);
            run("ui custom birth primary notices disclose native black hole magnets and flyby protection",
                BirthPrimaryNotices);
            run("ui designer body override helpers format rotations, veins, badges and cycle tri-state",
                P5DysonUiTests.WithReferences(DesignerBodyOverrideHelpers));
        }

        private static void StableWeights()
        {
            var group = new WeightedCount(2, 10, new[] { 0, 0, 2, 0, 0, 0, 2, 1, 1 });
            var scale = new WeightBarScale(group);
            var text = new Dictionary<string, string>();
            var errors = new Dictionary<string, string>();
            void Edit(int choice, string value) =>
                True(GalaxySetupPanel.ApplyPlanetaryWeightEdit("rock.", 2, 10, choice, value, group, text,
                    errors, "Rocky", "Keep two", false, 2), "valid weight edit");

            Equal(50, scale.Top, "a peak of two does not cap the track");
            Equal(38, WeightBarHandle.ComputeDraggedWeight(53.2f, 70, scale.Top, 1000), "restore a large value");
            Edit(2, "38");
            foreach (string value in new[] { "50", "1", "0", "125", "1000", "1" })
            {
                Edit(10, value);
                Equal(38, group.Weight(2), "preserve earlier value");
                Equal(50, scale.Top, "no automatic rescaling");
            }
            Edit(2, "0");
            Equal(50, scale.Top, "end edit must not shrink the scale");
            scale.Step(-1);
            scale.Step(-1);
            Equal(10, scale.Top, "fine adjustment lower limit");
            while (scale.CanIncrease) scale.Step(1);
            scale.Step(1);
            Equal(1000, scale.Top, "full range");
            Equal(2, group.Weight(4), "rescaling does not mutate data");
            Equal(50, new WeightBarScale(group).Top, "other grids have independent scales");
            Equal(250, new WeightBarScale(new WeightedCount(2, 3, new[] { 125, 1 })).Top, "large imported weights");
        }

        private static void WeightBarTrack()
        {
            const int max = WeightedCount.MaximumWeight;
            Equal(0, WeightBarHandle.ComputeDraggedWeight(-10f, 70f, 42, max), "below bottom");
            Equal(0, WeightBarHandle.ComputeDraggedWeight(0f, 70f, 42, max), "at bottom");
            Equal(21, WeightBarHandle.ComputeDraggedWeight(35f, 70f, 42, max), "midpoint");
            Equal(22, WeightBarHandle.ComputeDraggedWeight(35f, 70f, 45, max), "22.5 rounds to even");
            Equal(24, WeightBarHandle.ComputeDraggedWeight(35f, 70f, 47, max), "23.5 rounds to even");
            Equal(42, WeightBarHandle.ComputeDraggedWeight(70f, 70f, 42, max), "at top");
        }

        private static void WeightBarOvershoot()
        {
            const int max = WeightedCount.MaximumWeight;
            Equal(1, WeightBarHandle.ComputeDraggedWeight(70f, 70f, 1, max), "at top of smallest peak");
            Equal(2, WeightBarHandle.ComputeDraggedWeight(74f, 70f, 1, max), "four pixels above top");
            Equal(11, WeightBarHandle.ComputeDraggedWeight(110f, 70f, 1, max), "forty pixels above top");
            Equal(1000, WeightBarHandle.ComputeDraggedWeight(5000f, 70f, 1, max), "low peak caps at 1000");
            Equal(1000, WeightBarHandle.ComputeDraggedWeight(72f, 70f, 999, max), "near-limit peak caps at 1000");
        }

        private static void WeightBarSlope()
        {
            const int max = WeightedCount.MaximumWeight;
            Equal(39, WeightBarHandle.ComputeDraggedWeight(65f, 70f, 42, max), "five pixels below top");
            Equal(42, WeightBarHandle.ComputeDraggedWeight(70f, 70f, 42, max), "at top");
            Equal(45, WeightBarHandle.ComputeDraggedWeight(75f, 70f, 42, max), "five pixels above top");
            Equal(90, WeightBarHandle.ComputeDraggedWeight(45f, 50f, 100, max), "two units per pixel below top");
            Equal(110, WeightBarHandle.ComputeDraggedWeight(55f, 50f, 100, max), "two units per pixel above top");
        }

        private static void WeightBarEvents()
        {
            Type handle = typeof(WeightBarHandle);
            const string events = "UnityEngine.EventSystems.";
            foreach (string name in new[] { "IPointerDownHandler", "IDragHandler", "IPointerUpHandler", "IPointerEnterHandler", "IPointerExitHandler" })
                True(handle.GetInterface(events + name) != null, "weight bar implements " + name);
            True(handle.GetInterface(events + "IScrollHandler") == null, "wheel events reach the ScrollRect");
        }

        private static void NavigationJump()
        {
            GalaxyPreview preview = Preview(2, 201, Star(2, Rocky(201, 200)), Star(9, Rocky(901, 600)));
            var nav = new PreviewNavigationState { Filter = SystemListFilter.LargeRocky3x };
            Equal(PreviewSubView.Overview, nav.SubView, "open on overview");
            True(nav.JumpTo(preview.Systems, 9, 901), "jump by star ID rather than ordinal");
            Equal(1, nav.SystemIndex, "target system array index");
            Equal(PreviewSubView.Detail, nav.SubView, "jump switches to detail");
            Equal<int?>(9, nav.HighlightStarId, "target star");
            Equal<int?>(901, nav.HighlightBodyId, "target body");
            True(nav.MatchesSystem(9) && nav.MatchesBody(9, 901), "target is scoped to star and body");
            True(!nav.MatchesBody(2, 901) && !nav.MatchesBody(9, 902), "different star or body cannot inherit the target");
            True(!nav.JumpTo(preview.Systems, 99, null) && !nav.JumpTo(null, 9, 901), "missing system is a no-op");
            Equal(1, nav.SystemIndex, "missing target preserves current index");
            Equal(PreviewSubView.Detail, nav.SubView, "missing target preserves current view");
            True(nav.MatchesBody(9, 901), "missing target preserves current marker");
            Equal(SystemListFilter.LargeRocky3x, nav.Filter, "jump does not change the list filter");
            True(nav.JumpTo(preview.Systems, 2, null), "system-only target");
            Equal(0, nav.SystemIndex, "system-only index");
            True(nav.MatchesSystem(2) && !nav.HighlightBodyId.HasValue && !nav.MatchesBody(2, 201),
                "a system-only jump cannot mark one of its bodies");
        }

        private static void ManualNavigation()
        {
            GalaxyPreview preview = Preview(1, 101, Star(1, Rocky(101, 200)), Star(8, Rocky(801, 600)), Star(4));
            var nav = new PreviewNavigationState { Filter = SystemListFilter.MultiStar };
            nav.JumpTo(preview.Systems, 8, 801);
            nav.BackToOverview();
            Equal(PreviewSubView.Overview, nav.SubView, "back opens overview");
            Equal(1, nav.SystemIndex, "back keeps selected system");
            ClearMarker(nav, "back");

            nav.JumpTo(preview.Systems, 8, 801);
            nav.SelectSystem(1, preview.Systems.Count);
            Equal(PreviewSubView.Detail, nav.SubView, "explicit selection enters detail even at the current index");
            Equal(1, nav.SystemIndex, "select current index");
            ClearMarker(nav, "select current system");

            nav.JumpTo(preview.Systems, 8, null);
            nav.StepSystem(1, preview.Systems.Count);
            Equal(2, nav.SystemIndex, "page forward");
            ClearMarker(nav, "page forward");
            nav.StepSystem(1, preview.Systems.Count);
            Equal(2, nav.SystemIndex, "page stops at the last system");
            nav.StepSystem(int.MinValue, preview.Systems.Count);
            Equal(0, nav.SystemIndex, "page stops at the first system");

            nav.JumpTo(preview.Systems, 8, 801);
            nav.OnPresetOrSeedChanged();
            Equal(1, nav.SystemIndex, "preset or seed change retains the current index");
            ClearMarker(nav, "preset or seed change");
            nav.JumpTo(preview.Systems, 8, null);
            nav.ClearTarget();
            Equal(1, nav.SystemIndex, "clearing target preserves current index");
            Equal(PreviewSubView.Detail, nav.SubView, "clearing target preserves current view");
            ClearMarker(nav, "explicit clear");
            Equal(SystemListFilter.MultiStar, nav.Filter, "navigation never resets filtering");

            nav.JumpTo(preview.Systems, 8, 801);
            nav.ClampSystems(1);
            Equal(0, nav.SystemIndex, "selection clamps when a new preview has fewer systems");
            ClearMarker(nav, "clamp to smaller result");
            nav.ClampSystems(0);
            Equal(PreviewSubView.Overview, nav.SubView, "empty result has no detail view");
            nav.Reset();
            Equal(SystemListFilter.All, nav.Filter, "modal reset restores default filter");
        }

        private static void ClearMarker(PreviewNavigationState nav, string operation) =>
            True(!nav.HighlightStarId.HasValue && !nav.HighlightBodyId.HasValue, operation + " clears both marker IDs");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RockySystemFilter()
        {
            GalaxyPreview preview = Preview(1, 101,
                Star(1, Rocky(101, 599.9994), Giant(102, 2000), Rocky(103, double.PositiveInfinity)),
                Star(2, Rocky(201, 599.9996, 202), Giant(202, 800)),
                Star(3, Rocky(301, 600)), Star(4));
            foreach (SystemPreview system in preview.Systems)
                True(PreviewNavigationState.MatchesFilter(preview, system, SystemListFilter.All), "all includes every system");
            True(!PreviewNavigationState.MatchesFilter(preview, preview.Systems[0], SystemListFilter.LargeRocky3x),
                "giants, invalid radii and rocky radii rounding below 600 do not qualify");
            True(PreviewNavigationState.MatchesFilter(preview, preview.Systems[1], SystemListFilter.LargeRocky3x),
                "an eligible moon rounds up to 600");
            True(PreviewNavigationState.MatchesFilter(preview, preview.Systems[2], SystemListFilter.LargeRocky3x),
                "exactly 600 qualifies");
            True(!PreviewNavigationState.MatchesFilter(preview, preview.Systems[3], SystemListFilter.LargeRocky3x),
                "empty system cannot qualify");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WideOptInOnTemplateSwitch()
        {
            WideSystems.RegisterSunProvider("test.provider", 1, new NoSuns());
            try
            {
                MasterDesign wide = MasterDesign.CreateGalacticTemplate(2);
                wide.UsesWideSystems = true;
                True(GalaxySetupPanel.KeepsWideSpacing(wide), "central wide design is kept");
                wide.UsesWideSystems = false;
                True(!GalaxySetupPanel.KeepsWideSpacing(wide), "compact design stays compact with a provider");
                True(!GalaxySetupPanel.KeepsWideSpacing(null), "no previous design stays compact with a provider");
                True(!GalaxySetupPanel.KeepsWideSpacing(MasterDesign.CreateVariedSurfaceTemplate(1)), "a single star stays compact");
            }
            finally
            {
                foreach (string field in new[] { "_provider", "_instance" })
                    typeof(WideSystems).GetField(field, BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
            }
        }

        private sealed class NoSuns : ISunProvider
        {
            public IReadOnlyList<SunSpan> CreateSuns(GalaxyData galaxy, IReadOnlyList<int> wideHostIds) => new SunSpan[0];
            public void Discard(GalaxyData galaxy) { }
        }

        private static void SharedLuminosityLine()
        {
            CentralMultiStarContract Build(bool wide)
            {
                MasterDesign design = MasterDesign.CreateGalacticTemplate(2);
                design.UsesWideSystems = wide;
                var desc = new GameDesc { starNameLCID = 2052 };
                var galaxy = new GalaxyData { starCount = 20, stars = new StarData[20] };
                StarData primary = StarGen.CreateStar(galaxy, new VectorLF3(10, 0, 0), desc, 1, 47062,
                    EStarType.MainSeqStar, ESpectrType.G);
                galaxy.stars[0] = primary;
                StarData companion = CentralStarFactory.GenerateCompanion(galaxy, primary, desc, design.Stars[1], 2468);
                return new CentralMultiStarContract(design, 12345678,
                    new[] { new CentralStarMember(CentralStarFactory.CopyPrimary(primary)), new CentralStarMember(companion) },
                    adaptOrbits: true, externalHost: true);
            }
            CentralMultiStarContract compact = Build(false), wide = Build(true);
            True(!compact.IsWide && GalaxySetupPanel.ShowsSharedLuminosity(compact), "compact central shows the line");
            True(wide.IsWide && !GalaxySetupPanel.ShowsSharedLuminosity(wide), "wide central hides the line");
            True(!GalaxySetupPanel.ShowsSharedLuminosity(null), "no contract shows no line");
        }

        private static void WideSpacingCardWithDesigner()
        {
            NewGameSettings draft = NewGameSettings.CreateNaturalGeneration();
            draft.Mode = GenerationMode.Master;
            draft.Master = MasterDesign.CreateGalacticTemplate(2);
            True(!GalaxySetupPanel.ShowsWideSpacingCardSeparately(draft, true), "unedited birth keeps normal card");
            draft.Edits = new GalaxyEdits(draft.Seed, draft.StarCount);
            draft.Edits.Hosts.Add(1, new HostEdit { HostId = 1, Members = new[] { StarChoice.F, StarChoice.M }, Rolls = new int[2] });
            True(GalaxySetupPanel.ShowsWideSpacingCardSeparately(draft, true), "provider shows separate card");
            True(!GalaxySetupPanel.ShowsWideSpacingCardSeparately(draft, false), "hidden when compact without provider");
            draft.Master.UsesWideSystems = true;
            True(GalaxySetupPanel.ShowsWideSpacingCardSeparately(draft, false), "shown when wide already active");
            draft.Master = MasterDesign.CreateGalacticTemplate(1);
            True(!GalaxySetupPanel.ShowsWideSpacingCardSeparately(draft, true), "single-star template has no wide card");
        }

        private static void BirthPrimaryNotices()
        {
            True(GalaxySetupPanel.CustomBirthPrimaryNotice(StarChoice.Auto, false) == null, "auto EN");
            True(GalaxySetupPanel.CustomBirthPrimaryNotice(StarChoice.Auto, true) == null, "auto ZH");
            string bhEn = GalaxySetupPanel.CustomBirthPrimaryNotice(StarChoice.BlackHole, false);
            string bhZh = GalaxySetupPanel.CustomBirthPrimaryNotice(StarChoice.BlackHole, true);
            True(bhEn.Contains("unipolar magnet") && bhEn.Contains("flyby"), "black hole EN: " + bhEn);
            True(bhZh.Contains("单极磁石") && bhZh.Contains("飞越"), "black hole ZH: " + bhZh);
            string rgEn = GalaxySetupPanel.CustomBirthPrimaryNotice(StarChoice.RedGiant, false);
            string rgZh = GalaxySetupPanel.CustomBirthPrimaryNotice(StarChoice.RedGiant, true);
            True(rgEn.Contains("flyby") && !rgEn.Contains("verification"), "red giant EN: " + rgEn);
            True(rgZh.Contains("飞越") && !rgZh.Contains("仍待实机验证"), "red giant ZH: " + rgZh);
        }

        private static void DesignerBodyOverrideHelpers()
        {
            foreach (BodyRotationChoice choice in Enum.GetValues(typeof(BodyRotationChoice)))
            {
                True(!string.IsNullOrEmpty(GalaxySetupPanel.RotationLabel(choice, false)), "rotation EN " + choice);
                True(!string.IsNullOrEmpty(GalaxySetupPanel.RotationLabel(choice, true)), "rotation ZH " + choice);
            }
            for (int t = 1; t < (int)EVeinType.Max; t++)
            {
                var vein = (EVeinType)t;
                True(!string.IsNullOrEmpty(GalaxySetupPanel.VeinLabel(vein, false)), "vein EN " + vein);
                True(!string.IsNullOrEmpty(GalaxySetupPanel.VeinLabel(vein, true)), "vein ZH " + vein);
            }
            var body = new DesignBody();
            Equal("", GalaxySetupPanel.BodyOverrideBadge(body, false), "empty badge");
            GalaxySetupPanel.CycleVeinState(body, EVeinType.Oil);
            True(body.IncludeVeins == (1u << (int)EVeinType.Oil) && body.ExcludeVeins == 0, "cycle default -> include");
            GalaxySetupPanel.CycleVeinState(body, EVeinType.Oil);
            True(body.IncludeVeins == 0 && body.ExcludeVeins == (1u << (int)EVeinType.Oil), "cycle include -> exclude");
            GalaxySetupPanel.CycleVeinState(body, EVeinType.Oil);
            True(body.IncludeVeins == 0 && body.ExcludeVeins == 0, "cycle exclude -> default");

            body.ThemeId = 9;
            body.Rotation = BodyRotationChoice.TidalLocked;
            body.IncludeVeins = 1u << (int)EVeinType.Mag;
            body.ExcludeVeins = (1u << (int)EVeinType.Coal) | (1u << (int)EVeinType.Stone);
            string badgeEn = GalaxySetupPanel.BodyOverrideBadge(body, false);
            string badgeZh = GalaxySetupPanel.BodyOverrideBadge(body, true);
            True(badgeEn.Contains("T9") && badgeEn.Contains("1:1 Tidal lock") && badgeEn.Contains("+1/−2"), "badge EN: " + badgeEn);
            True(badgeZh.Contains("T9") && badgeZh.Contains("1:1 潮汐锁定") && badgeZh.Contains("+1/−2"), "badge ZH: " + badgeZh);
            Equal("1:1潮汐", GalaxySetupPanel.SingularitySummary(StarmapSingularityFlags.TidalLocked1To1 | StarmapSingularityFlags.MultipleSatellites, true), "singularity summary ZH");
            Equal("Retrograde", GalaxySetupPanel.SingularitySummary(StarmapSingularityFlags.ClockwiseRotate, false), "singularity summary EN");
        }

        private static void MultiStarSystemFilter()
        {
            const int seed = 12345678;
            MasterDesign binary = MasterDesign.CreateCentralTemplate(2);
            var members = new CentralStarMember[binary.Stars.Length];
            for (int i = 0; i < members.Length; i++)
            {
                bool m = binary.Stars[i].Spectrum == MasterSpectrum.M;
                members[i] = new CentralStarMember(new StarData
                {
                    seed = i + 73, type = EStarType.MainSeqStar, spectr = m ? ESpectrType.M : i == 0 ? ESpectrType.G : ESpectrType.K,
                    radius = m ? 0.65f : 1f, mass = m ? 0.45f : 1f, luminosity = m ? 0.25f : 1f,
                    lightBalanceRadius = 1, habitableRadius = 1, orbitScaler = 1, dysonRadius = 0.28f
                });
            }
            var snapshot = new GalaxySnapshot { StarCount = 2, Stars = new[] { Star(1), Star(2) } };
            snapshot.Central = new CentralMultiStarContract(binary, seed, members);
            GalaxyPreview legacy = GalaxyPreview.FromSnapshot(snapshot);
            True(PreviewNavigationState.MatchesFilter(legacy, legacy.Systems[0], SystemListFilter.MultiStar),
                "old central contract identifies the birth system");
            True(!PreviewNavigationState.MatchesFilter(legacy, legacy.Systems[1], SystemListFilter.MultiStar),
                "old central contract cannot mark a peripheral host");

            snapshot.Central = null;
            snapshot.Galactic = new GalacticCentralContract(2, 2);
            var world = new P2Contract { Input = new GenerationInput { Seed = seed }, Master = MasterDesign.CreateGalacticTemplate(2) };
            for (int hostId = 1; hostId <= 2; hostId++)
                snapshot.Galactic.Add(GalacticSystemContract.Sample(new StarData
                {
                    id = hostId, seed = hostId + 73, type = EStarType.MainSeqStar, spectr = ESpectrType.G, mass = 1
                }, world));
            GalaxyPreview galactic = GalaxyPreview.FromSnapshot(snapshot);
            True(PreviewNavigationState.MatchesFilter(galactic, galactic.Systems[1], SystemListFilter.MultiStar),
                "galactic contract identifies a peripheral binary without the legacy central contract");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RareReserveSystemFilter()
        {
            var snapshot = new GalaxySnapshot
            {
                StarCount = 3, Stars = new[] { Star(1), Star(2), Star(3) },
                AstrophysicalSystems = new[]
                {
                    null,
                    new StarContract { Bodies = new[] { new BodyContract { EvolutionVeins = new[] { new EvolutionVeinGoal(EVeinType.Mag, 4) } } } },
                    new StarContract
                    {
                        Bodies = new[] { new BodyContract(), new BodyContract
                        {
                            EvolutionVeins = new[] { new EvolutionVeinGoal(EVeinType.Mag, 4), new EvolutionVeinGoal(EVeinType.Diamond, 1, true) }
                        } }
                    }
                }
            };
            GalaxyPreview preview = GalaxyPreview.FromSnapshot(snapshot);
            True(!PreviewNavigationState.MatchesFilter(preview, preview.Systems[0], SystemListFilter.RareReserve), "no astrophysical data");
            True(!PreviewNavigationState.MatchesFilter(preview, preview.Systems[1], SystemListFilter.RareReserve), "non-guaranteed goals are excluded");
            True(PreviewNavigationState.MatchesFilter(preview, preview.Systems[2], SystemListFilter.RareReserve), "a single guaranteed goal is enough");
        }

        private static void DistinctRockyMaxima()
        {
            GalaxyPreview preview = Preview(7, 701,
                Star(3, Giant(301, 1600), Rocky(302, 900, 301), Rocky(303, 800)),
                Star(7, Rocky(701, 200), Rocky(702, 600)));
            PreviewHighlights h = preview.Highlights;
            Equal(7, h.BirthLargestRocky.StarId, "birth target system");
            Equal(702, h.BirthLargestRocky.BodyId, "birth target is not necessarily the birth body");
            Equal((double?)3, h.BirthLargestRocky.SizeMultiplier, "birth target multiplier");
            Equal(3, h.GalaxyLargestRocky.StarId, "galaxy target system");
            Equal(302, h.GalaxyLargestRocky.BodyId, "galaxy target body");
            True(h.GalaxyLargestRocky.IsMoon, "rocky moons are eligible");
            True(h.GalaxyLargestRocky.SizeKnown, "positive rocky radius is known");
            Equal(PlanetSizeCategory.Rocky, h.GalaxyLargestRocky.SizeCategory, "galaxy target category");
            Equal((double?)4.5, h.GalaxyLargestRocky.SizeMultiplier, "galaxy target multiplier");
            Equal((double?)2, preview.Systems[0].Bodies[0].SizeMultiplier, "valid gas uses its own baseline");
            Equal(4, h.GalaxyRockyCount, "galaxy rocky count includes moons, not giants");
            True(!h.BirthAndGalaxyLargestSame, "do not merge distinct targets");
            True(ReferenceEquals(h, preview.Highlights), "preview owns one highlights instance");
        }

        private static void SameRockyMaximum()
        {
            var target = Rocky(802, 700);
            var h = Preview(8, 801, Star(2, Rocky(201, 600)), Star(8, Rocky(801, 200), target)).Highlights;
            True(h.BirthAndGalaxyLargestSame, "merge when both results identify the same body");
            Equal(802, h.BirthLargestRocky.BodyId, "birth target");
            Equal(802, h.GalaxyLargestRocky.BodyId, "galaxy target");
            target.RealRadius = 1000;
            Equal(700.0, h.GalaxyLargestRocky.Radius, "later snapshot edits cannot change the frozen result");
        }

        private static void RockyTieBreakers()
        {
            var lowStar = Star(3, Rocky(305, 600.0001), Rocky(303, 600));
            var highStar = Star(6, Rocky(601, 600.0001));
            var birth = Star(8, Rocky(801, 200), Rocky(807, 600.0001), Rocky(805, 599.9999));
            var h = Preview(8, 801, highStar, lowStar, birth).Highlights;
            Equal(805, h.BirthLargestRocky.BodyId, "within birth use lower body ID, not iteration order or float drift");
            Equal(805, h.GalaxyLargestRocky.BodyId, "birth wins a rounded-radius tie against earlier, lower-ID systems");
            Equal(2, h.BirthLargestRockyTieCount, "two birth bodies share the rounded maximum");
            Equal(5, h.GalaxyLargestRockyTieCount, "all five tied bodies are counted");

            h = Preview(8, 801, highStar, lowStar, Star(8, Rocky(801, 200))).Highlights;
            Equal(3, h.GalaxyLargestRocky.StarId, "lower peripheral star wins regardless of input order");
            Equal(303, h.GalaxyLargestRocky.BodyId, "lower body wins regardless of input order");
        }

        private static void OneXAndNoRocky()
        {
            var h = Preview(4, 405, Star(2, Rocky(201, 200)), Star(4, Rocky(405, 200), Rocky(403, 200, 405))).Highlights;
            Equal(403, h.GalaxyLargestRocky.BodyId, "only 1x still yields a deterministic target");
            Equal((double?)1, h.GalaxyLargestRocky.SizeMultiplier, "all candidates are 1x");
            Equal(2, h.BirthRockyCount, "birth count includes rocky moon");
            Equal(3, h.GalaxyRockyCount, "all rocky bodies are counted");
            Equal(2, h.BirthOneXRockyCount, "multiple 1x in birth system are retained");
            Equal(3, h.GalaxyOneXRockyCount, "multiple 1x throughout galaxy are retained");
            Equal(3, h.GalaxyLargestRockyTieCount, "all 1x worlds share the maximum");

            var ice = Giant(401, 1200);
            ice.GasItems = new[] { 1011, 1120 };
            GalaxyPreview preview = Preview(4, 0, Star(4, ice), Star(2, Giant(201, 1600)));
            h = preview.Highlights;
            True(h.HasBirthSystem, "this giant-only fixture has a known birth system");
            True(h.GalaxyLargestRocky == null && h.BirthLargestRocky == null, "giants are not rocky candidates");
            True(h.BirthSummary.LargestRocky == null, "summary does not invent a rocky body");
            Equal(0, h.GalaxyRockyCount, "no rocky worlds");
            True(!h.HasUnknownRockySize, "no rocky bodies is not unknown rocky size");
            Equal(PlanetSizeCategory.IceGiant, preview.Systems[0].Bodies[0].SizeCategory, "valid ice subtype is preserved");
            Equal((double?)1.5, preview.Systems[0].Bodies[0].SizeMultiplier, "valid ice uses its own baseline");
        }

        private static void UnknownRockySizes()
        {
            var birth = Star(5, Rocky(504, double.NaN), Rocky(503, 0), Rocky(505, double.NegativeInfinity));
            var other = Star(2, Rocky(201, -1), Rocky(202, double.PositiveInfinity));
            GalaxyPreview preview = Preview(5, 504, other, birth);
            var h = preview.Highlights;
            foreach (SystemPreview system in preview.Systems)
                foreach (OrbitPreview body in system.Bodies)
                    True(!body.SizeMultiplier.HasValue, "invalid radius has no orbit multiplier: " + body.Id);
            True(h.HasUnknownRockySize && h.BirthHasUnknownRockySize, "unknown sizes are flagged in both scopes");
            Equal(5, h.GalaxyRockyCount, "unknown sizes still count as rocky bodies");
            Equal(503, h.BirthLargestRocky.BodyId, "unknown birth tie uses lower body ID");
            Equal(503, h.GalaxyLargestRocky.BodyId, "all unknown still yields a target, prioritizing birth");
            True(!h.GalaxyLargestRocky.SizeKnown, "target size is unknown");
            True(!h.GalaxyLargestRocky.SizeMultiplier.HasValue, "unknown target carries no multiplier");
            Equal(0, h.GalaxyLargestRockyTieCount, "unknown candidates do not share a measured maximum");

            h = Preview(5, 504, birth, Star(2, Rocky(203, 200), Rocky(204, 260), Rocky(201, double.PositiveInfinity))).Highlights;
            Equal(204, h.GalaxyLargestRocky.BodyId, "known size beats unknown size even outside birth");
            True(h.GalaxyLargestRocky.SizeKnown && h.HasUnknownRockySize, "show known maximum and the presence of unknowns");
            Equal((double?)1.3, h.GalaxyLargestRocky.SizeMultiplier, "legacy positive radius keeps its multiplier");
            True(!h.BirthLargestRocky.SizeKnown, "birth remains unknown independently of galaxy result");
        }

        private static void MultiplierFormatting()
        {
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                Equal("1×", PreviewHighlights.FormatMultiplier(1, 200), "integer has no decimal suffix");
                Equal("1.5×", PreviewHighlights.FormatMultiplier(1.5, 300), "half step has one fractional digit");
                Equal("5×", PreviewHighlights.FormatMultiplier(5, 1000), "upper integer boundary");
                Equal("1.3×", PreviewHighlights.FormatMultiplier(1.3, 260), "legacy radius retains its fractional value");
                Equal("1.234×", PreviewHighlights.FormatMultiplier(1.234, 246.8), "retain display precision");
                Equal("—", PreviewHighlights.FormatMultiplier(null, 200), "unknown multiplier");
                Equal("—", PreviewHighlights.FormatMultiplier(1, double.NaN), "unknown radius");
                Equal("—", PreviewHighlights.FormatMultiplier(1, 0), "zero radius");
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }

        private static void PlanetBadgeRockySizes()
        {
            foreach (var entry in new (int Radius, string Label, int Tier)[]
            {
                (200, "1×", 0), (300, "1.5×", 1), (400, "2×", 1), (500, "2.5×", 1),
                (600, "3×", 1), (700, "3.5×", 1), (800, "4×", 2), (900, "4.5×", 2), (1000, "5×", 2)
            })
                AssertPlanetBadge(entry.Radius, false, null, entry.Label, entry.Tier, "Rocky world", "岩质星球",
                    entry.Radius.ToString(CultureInfo.InvariantCulture));
        }

        private static void PlanetBadgeGiantSizes()
        {
            int[] gas = { 1120, 1121 };
            int[] ice = { 1011, 1120 };
            AssertPlanetBadge(800, true, gas, "1×", 0, "Gas giant", "气态巨星", "800");
            AssertPlanetBadge(3200, true, gas, "4×", 2, "Gas giant", "气态巨星", "3200");
            AssertPlanetBadge(4000, true, gas, "5×", 2, "Gas giant", "气态巨星", "4000");
            AssertPlanetBadge(800, true, ice, "1×", 0, "Ice giant", "冰巨星", "800");
            AssertPlanetBadge(2400, true, ice, "3×", 1, "Ice giant", "冰巨星", "2400");
            foreach (int[] items in new[] { null, Array.Empty<int>(), new[] { 1120 }, new[] { 1120, 999 },
                         new[] { 1120, 1120 } })
                AssertPlanetBadge(1600, true, items, "2×", 1, "Gas / ice giant", "气态／冰巨星", "1600");
        }

        private static void PlanetBadgeLegacySizes()
        {
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                AssertPlanetBadge(260, false, null, "1.3×", 1, "Rocky world", "岩质星球", "260");
                AssertPlanetBadge(100, false, null, "0.5×", 0, "Rocky world", "岩质星球", "100");
                AssertPlanetBadge(246.816, false, null, "1.234×", 1, "Rocky world", "岩质星球", "246.82");
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }

        private static void PlanetBadgeInvalidRadii()
        {
            foreach (double radius in new[] { 0d, -200d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                True(!PlanetSizeBadgeLayout.TryFormat(radius, false, null, out string label, out string en,
                    out string zh, out int tier), "invalid radius is rejected: " + radius);
                True(label == null && en == null && zh == null && tier == 0, "invalid radius clears all outputs");
            }
        }

        private static void AssertPlanetBadge(double radius, bool isGas, int[] gasItems, string expectedLabel,
            int expectedTier, string categoryEn, string categoryZh, string radiusText)
        {
            True(PlanetSizeBadgeLayout.TryFormat(radius, isGas, gasItems, out string label, out string en,
                out string zh, out int tier), "valid radius is formatted: " + radius);
            Equal(expectedLabel, label, "badge multiplier");
            Equal(expectedTier, tier, "badge tier");
            Equal($"{categoryEn} · {expectedLabel} (effective radius {radiusText} m)", en, "English badge tooltip");
            Equal($"{categoryZh} · {expectedLabel}（有效半径 {radiusText} m）", zh, "Chinese badge tooltip");
        }

        private static void PlanetBadgeInlinePosition()
        {
            PlanetSizeBadgeLayout.ComputePosition(-100f, 100f, -90f, 30f, 80f, true, 36f,
                out float badgeX, out float nameRight, out bool fitsInline);
            True(fitsInline, "a short name fits inline");
            Equal(-54f, badgeX, "badge starts six units after the rendered name");
            Equal(-60f, nameRight, "the full short name still fits");
        }

        private static void PlanetBadgeMenuPosition()
        {
            PlanetSizeBadgeLayout.ComputePosition(-100f, 100f, -90f, 300f, 80f, true, 36f,
                out float badgeX, out float nameRight, out bool fitsInline);
            True(!fitsInline, "a long name does not fit inline");
            Equal(38f, badgeX, "badge clamps to the menu-side limit");
            True(badgeX + 36f <= 80f - PlanetSizeBadgeLayout.Gap, "badge clears the active menu");
            True(nameRight < badgeX, "the bounded name clears the badge");
            Equal(badgeX - PlanetSizeBadgeLayout.Gap, nameRight, "preserve the gap after the bounded name");
        }

        private static void PlanetBadgeMenuRow()
        {
            const float rowBottom = 40f, rowTop = 62f;
            True(PlanetSizeBadgeLayout.MenuLimitsRow(rowBottom, rowTop, 32f, 41f), "one unit of overlap limits the row");
            True(!PlanetSizeBadgeLayout.MenuLimitsRow(rowBottom, rowTop, 18f, rowBottom), "touching the bottom is clear");
            True(!PlanetSizeBadgeLayout.MenuLimitsRow(rowBottom, rowTop, rowTop, 85f), "touching the top is clear");

            // The base-info menu sits below and to the left of the planet name.
            bool menuLimitsRow = PlanetSizeBadgeLayout.MenuLimitsRow(rowBottom, rowTop, 0f, 24f);
            True(!menuLimitsRow, "the lower menu leaves the name row clear");
            PlanetSizeBadgeLayout.ComputePosition(0f, 240f, 40f, 60f, 4f, menuLimitsRow, 36f,
                out float badgeX, out _, out bool fitsInline);
            True(fitsInline, "the lower-left menu permits an inline badge");
            Equal(106f, badgeX, "badge follows the name despite the menu lying farther left");
        }

        private static void PlanetBadgeHiddenMenu()
        {
            PlanetSizeBadgeLayout.ComputePosition(-100f, 100f, -90f, 300f, 80f, false, 36f,
                out float badgeX, out float nameRight, out bool fitsInline);
            True(!fitsInline, "a long name still needs bounding when the menu is hidden");
            Equal(58f, badgeX, "hidden menu lets the badge reach the header edge minus the gap");
            Equal(52f, nameRight, "name gets the newly available space");
        }

        private static void PlanetBadgeNarrowHeader()
        {
            PlanetSizeBadgeLayout.ComputePosition(20f, 35f, 22f, 100f, 28f, true, 36f,
                out float badgeX, out float nameRight, out bool fitsInline);
            True(!fitsInline, "the name does not fit in a header narrower than the badge");
            Equal(20f, badgeX, "narrow header never moves the badge past its left edge");
            Equal(22f, nameRight, "name boundary never crosses the name origin");

            // A name rect can extend past a resized header, even without the menu.
            PlanetSizeBadgeLayout.ComputePosition(20f, 35f, -30f, 10f, 0f, false, 36f,
                out badgeX, out _, out fitsInline);
            True(!fitsInline, "an off-header name does not create space for a badge");
            Equal(20f, badgeX, "off-header name cannot pull the badge outside a narrow header");
        }

        private static void UnknownGasCategory()
        {
            var missing = Giant(101, 800);
            missing.GasItems = null;
            var empty = Giant(102, 1600);
            empty.GasItems = Array.Empty<int>();
            GalaxyPreview preview = Preview(1, 0, Star(1, missing, empty));
            Equal(2, preview.Systems[0].Giants, "missing subtypes remain giant primaries");
            foreach (OrbitPreview orbit in preview.Systems[0].Bodies)
            {
                True(orbit.IsGas, "keep the gas type from the snapshot");
                Equal(PlanetSizeCategory.Unknown, orbit.SizeCategory, "no giant subtype can be inferred");
                True(!orbit.SizeMultiplier.HasValue, "unknown subtype has no display multiplier");
            }
            True(preview.Highlights.GalaxyLargestRocky == null, "unknown giant subtype is not rocky");
        }

        private static void MostMoons()
        {
            var h = Preview(1, 101,
                Star(1, Rocky(101, 200), Rocky(102, 200, 101)),
                Star(4, Giant(401, 1600), Rocky(402, 200, 401), Rocky(403, 300, 401),
                    Rocky(404, 500, 401), Rocky(405, 200), Rocky(406, 200, 405))).Highlights;
            Equal(4, h.MostMoonsParent.StarId, "parent system");
            Equal(401, h.MostMoonsParent.BodyId, "parent body");
            Equal(3, h.MostMoonsParent.MoonCount, "count only direct children of the winning parent");
            Equal(PlanetSizeCategory.GasGiant, h.MostMoonsParent.SizeCategory, "carry parent category");
            True(!h.MostMoonsParent.IsMoon && h.MostMoonsParent.SizeKnown, "carry parent type and size status");
            Equal(1600.0, h.MostMoonsParent.Radius, "carry effective parent radius");
            Equal((double?)2, h.MostMoonsParent.SizeMultiplier, "carry parent multiplier");

            h = Preview(1, 101, Star(1, Rocky(101, 200)), Star(4, Giant(401, 800))).Highlights;
            True(h.MostMoonsParent == null, "no direct moons gives no parent target");
        }

        private static void MoonParentTieBreakers()
        {
            var low = Star(3, Rocky(305, 200), Rocky(306, 200, 305), Rocky(303, 200), Rocky(304, 200, 303));
            var high = Star(6, Rocky(601, 200), Rocky(602, 200, 601));
            var birth = Star(8, Rocky(805, 200), Rocky(806, 200, 805), Rocky(803, 0), Rocky(804, 200, 803));
            var h = Preview(8, 804, high, low, birth).Highlights;
            Equal(803, h.MostMoonsParent.BodyId, "tied birth parents beat peripheral, then compare body ID");
            True(!h.MostMoonsParent.SizeKnown && !h.MostMoonsParent.SizeMultiplier.HasValue,
                "unknown parent size does not disqualify its moon count");

            h = Preview(8, 801, high, low, Star(8, Rocky(801, 200))).Highlights;
            Equal(3, h.MostMoonsParent.StarId, "lower star wins the peripheral moon tie");
            Equal(303, h.MostMoonsParent.BodyId, "lower body wins the moon tie within a star");
        }

        private static void PrimaryRanges()
        {
            var birth = Star(7, Rocky(701, 200), Rocky(702, 200), Rocky(703, 300), Giant(704, 800),
                Rocky(705, 650, 704));
            var h = Preview(7, 701,
                Star(5, Giant(501, 800), Rocky(502, 200), Rocky(503, 200)),
                Star(9, Giant(901, 800), Rocky(902, 200, 901), Rocky(903, 200, 901), Rocky(904, 200, 901)),
                Star(2, Giant(201, 800), Rocky(202, 200), Rocky(203, 200)),
                birth).Highlights;
            var range = h.PeripheralPrimaryRange;
            True(range.HasPeripheralSystems, "peripheral systems exist");
            Equal(1, range.MinPrimaries, "exclude the moons in the lowest-primary system");
            Equal(3, range.MaxPrimaries, "count both rocky and giant primaries, but skip the four-primary birth system");
            Equal(2, range.MaxPrimariesStarId, "lowest peripheral star ID wins the max-count tie");

            var summary = h.BirthSummary;
            Equal(7, summary.StarId, "birth summary identifies the system");
            Equal(4, summary.PrimaryCount, "birth primary count includes giant");
            Equal(1, summary.MoonCount, "birth moon count");
            Equal(4, summary.RockyCount, "birth rocky count includes moon");
            Equal(705, summary.LargestRocky.BodyId, "birth summary includes largest rocky moon");
            Equal(650.0, summary.LargestRocky.Radius, "birth summary effective radius");

            range = Preview(7, 701, birth).Highlights.PeripheralPrimaryRange;
            True(!range.HasPeripheralSystems, "one birth star leaves no peripheral systems");
            Equal(0, range.MinPrimaries, "absent range minimum");
            Equal(0, range.MaxPrimaries, "absent range maximum");
            Equal(0, range.MaxPrimariesStarId, "absent range has no jump target");
        }

        private static void BirthIdentification()
        {
            var first = Star(2, Rocky(201, 300), Rocky(202, 200));
            var last = Star(8, Rocky(801, 200));
            var h = Preview(2, 801, first, last).Highlights;
            True(h.HasBirthSystem, "birth body identifies birth system");
            Equal(8, h.BirthStarId, "birth body takes precedence over conflicting snapshot star ID");
            Equal(2, h.PeripheralPrimaryRange.MaxPrimariesStarId, "the body-selected birth is excluded");

            h = Preview(8, 999, first, last).Highlights;
            True(h.HasBirthSystem, "known snapshot star can identify birth without a matching body");
            Equal(8, h.BirthSummary.StarId, "explicit fallback is not the first system");
            Equal(801, h.BirthLargestRocky.BodyId, "fallback birth system still yields a rocky target");

            foreach (int missingId in new[] { 0, 99 })
            {
                h = Preview(missingId, 999, first, last).Highlights;
                True(!h.HasBirthSystem && h.BirthSummary == null && h.BirthLargestRocky == null,
                    "no matching birth data cannot invent a birth system");
                Equal(0, h.BirthRockyCount, "no birth scope has no rocky candidates");
                True(!h.BirthAndGalaxyLargestSame, "galaxy target cannot merge with an absent birth target");
                Equal(1, h.PeripheralPrimaryRange.MinPrimaries, "all systems contribute to peripheral range");
                Equal(2, h.PeripheralPrimaryRange.MaxPrimaries, "the first system remains peripheral");
                Equal(2, h.PeripheralPrimaryRange.MaxPrimariesStarId, "the first system can be a peripheral target");
            }

            h = Preview(0, 0).Highlights;
            True(!h.HasBirthSystem && !h.PeripheralPrimaryRange.HasPeripheralSystems, "empty snapshot has neither scope");
            True(h.GalaxyLargestRocky == null && h.MostMoonsParent == null, "empty snapshot has no targets");

            h = Preview(0, 0, Star(1, Rocky(0, 200))).Highlights;
            True(!h.HasBirthSystem, "missing birth ID cannot mark a placeholder body ID of zero");
        }

        private static void PresetMatches()
        {
            foreach (bool? randomizeNaturalSizes in new bool?[] { null, false, true })
                foreach (GenerationPreset preset in Enum.GetValues(typeof(GenerationPreset)))
                {
                    var settings = Preset(preset, randomizeNaturalSizes);
                    P2Profile original = settings.Layout;
                    PlanetaryLayout originalNatural = original.PlanetaryLayout;
                    Equal((GenerationPreset?)preset, GenerationPresets.Match(settings), "match immediately after Apply: " + preset);
                    settings.Seed = NewGameSettings.MaxSeed;
                    settings.StarCount = NewGameSettings.MinStarCount;
                    settings.Mode = GenerationMode.Expert;
                    settings.Layout.Name = "loaded-user-profile";
                    foreach (bool? physics in new bool?[] { null, true, false })
                    {
                        settings.AstrophysicalRules = physics;
                        Equal((GenerationPreset?)preset, GenerationPresets.Match(settings),
                            "top-level metadata and name do not change structural match: " + preset);
                    }
                    True(ReferenceEquals(original, settings.Layout) &&
                         ReferenceEquals(originalNatural, settings.Layout.PlanetaryLayout),
                         "Match cannot replace the editable profile or natural layout");
                    Equal("loaded-user-profile", settings.Layout.Name, "Match cannot overwrite the profile name");
                    Equal((GenerationPreset?)preset, GenerationPresets.Match(settings.Clone()),
                        "match independent of structural storage identity: " + preset);
                    var reloaded = UserProfileJson.Parse(UserProfileJson.Serialize(settings));
                    Equal((GenerationPreset?)preset, GenerationPresets.Match(reloaded),
                        "match after JSON save/reload round-trip: " + preset);
                }
            foreach (GenerationPreset preset in new[] { GenerationPreset.LargeWorlds, GenerationPreset.Mixed })
            {
                var natural = NewGameSettings.CreateNaturalGeneration();
                GenerationPresets.Apply(natural, preset);
                natural.Layout.PlanetaryLayout.BirthSizeSteps = 6;
                var reloaded = UserProfileJson.Parse(UserProfileJson.Serialize(natural));
                Equal(6, reloaded.Layout.PlanetaryLayout.BirthSizeSteps, "reloaded birth size: " + preset);
                Equal((GenerationPreset?)preset, GenerationPresets.Match(reloaded),
                    "natural layout-4 birth size preset match after JSON reload: " + preset);
            }
        }

        private static void ChangedP2Fields()
        {
            var edits = new (string Name, Action<P2Profile> Apply)[]
            {
                ("bodies per system", p => p.BodiesPerSystem++),
                ("giants per system", p => p.GasGiantsPerSystem++),
                ("giant scale", p => p.GasGiantScale++),
                ("moons per system", p => p.MoonsPerSystem++),
                ("moons per parent", p => p.MaxMoonsPerParent--),
                ("terrestrial radius", p => p.TerrestrialRadius = 260),
                ("moon radius", p => p.MoonRadius = 100),
                ("birth radius", p => p.BirthPlanetRadius = 260),
                ("generator version", p => p.GeneratorVersionStamp = P2Profile.ScaledGeneratorVersion),
                ("terrestrial steps", p => p.TerrestrialSizeSteps = 5),
                ("giant steps", p => p.GiantSizeSteps++)
            };
            foreach (bool? natural in new bool?[] { null, true })
                foreach (var edit in edits)
                {
                    var settings = Preset(GenerationPreset.LargeWorlds, natural);
                    edit.Apply(settings.Layout);
                    // Natural profiles omit dormant legacy P2 fields when saved, so only generatorVersion affects Match.
                    var expected = natural == true && edit.Name != "generator version"
                        ? (GenerationPreset?)GenerationPreset.LargeWorlds : null;
                    Equal(expected, GenerationPresets.Match(settings), "edited " + edit.Name);
                }
        }

        private static void ChangedNaturalFields()
        {
            var distributionFields = new (string Name, Func<PlanetaryLayout, WeightedCount> Get)[]
            {
                ("primaries", l => l.Primaries), ("giants", l => l.Giants), ("moons", l => l.Moons),
                ("rocky sizes", l => l.RockySizes), ("giant sizes", l => l.GiantSizes)
            };
            foreach (var field in distributionFields)
            {
                var settings = Preset(GenerationPreset.Mixed, true);
                field.Get(settings.Layout.PlanetaryLayout).Weights[0] += 100;
                Equal<GenerationPreset?>(null, GenerationPresets.Match(settings), "edited weight of " + field.Name);
            }

            var edits = new (string Name, Action<PlanetaryLayout> Apply)[]
            {
                ("primary lower bound", l => l.Primaries.Minimum++),
                ("primary upper bound", l => l.Primaries.Maximum--),
                ("uniform weights instead of non-uniform", l => l.Primaries.Weights = null),
                ("rocky moon capacity", l => l.RockyMoons.Capacity++),
                ("rocky moon affinity", l => l.RockyMoons.Affinity++),
                ("giant moon capacity", l => l.GiantMoons.Capacity++),
                ("giant moon affinity", l => l.GiantMoons.Affinity++)
            };
            foreach (var edit in edits)
            {
                var settings = Preset(GenerationPreset.Mixed, true);
                edit.Apply(settings.Layout.PlanetaryLayout);
                Equal<GenerationPreset?>(null, GenerationPresets.Match(settings), "edited " + edit.Name);
            }
        }

        private static void PresetReplacement()
        {
            var errors = new Dictionary<GalaxySetupPanel.Number, string>();
            var advanced = new Dictionary<string, string>();
            bool Guard(GenerationPreset? current) => GalaxySetupPanel.NeedsPresetConfirmation(current, errors, advanced);
            Equal(false, Guard(GenerationPreset.LargeWorlds), "unchanged preset");
            Equal(true, Guard(null), "custom weights");
            errors[GalaxySetupPanel.Number.Seed] = "unfinished seed";
            Equal(false, Guard(GenerationPreset.LargeWorlds), "presets preserve seed input");
            advanced["outside.planetary.rockySize.weight.2"] = "unfinished weight";
            Equal(true, Guard(GenerationPreset.LargeWorlds), "invalid weight on an otherwise matching preset");
            advanced.Clear();
            errors[GalaxySetupPanel.Number.GasGiants] = "unfinished giant count";
            Equal(true, Guard(GenerationPreset.LargeWorlds), "invalid legacy count");
        }

        private static void RejectedPresets()
        {
            Equal<GenerationPreset?>(null, GenerationPresets.Match(null), "no editable settings");
            var settings = Preset(GenerationPreset.LargeWorlds, true);
            settings.VirtualAnchor = true;
            Equal<GenerationPreset?>(null, GenerationPresets.Match(settings), "experimental opening is not a preset");
            settings.VirtualAnchor = false;
            settings.Mode = GenerationMode.Master;
            Equal<GenerationPreset?>(null, GenerationPresets.Match(settings), "Master design is not a preset");
            settings.Mode = GenerationMode.Simple;
            settings.Expanded = false;
            Equal<GenerationPreset?>(null, GenerationPresets.Match(settings), "expanded flag is structural");
            settings.Layout = null;
            Equal<GenerationPreset?>(null, GenerationPresets.Match(settings), "no profile");

            settings = Preset(GenerationPreset.Mixed, true);
            settings.Layout.PlanetaryLayout.Moons.Weights = new[] { 1 };
            Equal<GenerationPreset?>(null, GenerationPresets.Match(settings), "invalid draft weight length is not a match");
        }

        private static void InterleavedRequests()
        {
            var queue = new PreviewRequests();
            var draft = NewGameSettings.CreateNaturalGeneration();
            GalaxyPreview a = Preview(1, 101, Star(1, Rocky(101, 200)));
            GalaxyPreview b = Preview(2, 201, Star(2, Rocky(201, 300)));
            GalaxyPreview c = Preview(3, 301, Star(3, Rocky(301, 400)));
            draft.Seed = 11;
            PreviewRequest requestA = ScheduleAndTake(queue, draft, 0);
            draft.Seed = 22;
            PreviewRequest requestB = ScheduleAndTake(queue, draft, 1);
            draft.Seed = 33;
            draft.StarCount = 42;
            GenerationPresets.Apply(draft, GenerationPreset.LargeWorlds);
            PreviewRequest requestC = ScheduleAndTake(queue, draft, 2);
            draft.Seed = 44;
            draft.StarCount = 55;
            GenerationPresets.Apply(draft, GenerationPreset.MoonRich);

            True(!queue.Complete(requestA, a), "stale A completion rejected");
            NoResult(queue, PreviewStatus.Computing, "after late A completion");
            True(!queue.Fail(requestB, "late B failed"), "stale B failure rejected");
            NoResult(queue, PreviewStatus.Computing, "after late B failure");
            True(queue.Error == null, "stale failure cannot publish an error");
            True(!queue.Complete(requestB, b), "stale B completion rejected");
            NoResult(queue, PreviewStatus.Computing, "after late B completion");

            True(queue.Complete(requestC, c), "only C completes");
            Equal(PreviewStatus.Succeeded, queue.Status, "C ready");
            True(ReferenceEquals(c.Highlights, queue.Result.Highlights), "retain C's exact cached highlights");
            Equal(301, queue.Result.Highlights.GalaxyLargestRocky.BodyId, "C target, not A or B");
            True(queue.TryGetStart(out FrozenNewGameSettings start), "C alone enables start");
            True(ReferenceEquals(requestC.Settings, start), "start uses the exact frozen C settings");
            Equal(33, start.Seed, "later draft edits cannot change the frozen seed");
            Equal(42, start.StarCount, "later draft edits cannot change the frozen star count");
            Equal(4, start.CopyLayout().TerrestrialSizeSteps, "later preset changes cannot change C's layout");
            True(!queue.Complete(requestA, a) && !queue.Fail(requestB, "stale"), "stale callbacks stay rejected after success");
            True(ReferenceEquals(c, queue.Result), "stale callbacks cannot replace a ready result");
        }

        private static void RequestRecovery()
        {
            var queue = new PreviewRequests();
            var draft = NewGameSettings.CreateNaturalGeneration();
            GalaxyPreview preview = Preview(1, 101, Star(1, Rocky(101, 200)));
            PreviewRequest initial = ScheduleAndTake(queue, draft, 0);
            True(queue.Complete(initial, preview), "initial preview ready");
            True(queue.TryGetStart(out _), "initial result enables start");

            draft.Seed = -1;
            queue.Schedule(draft, 1);
            NoResult(queue, PreviewStatus.Failed, "invalid input revokes the previous result");
            True(!string.IsNullOrEmpty(queue.Error), "invalid input reports the cause");
            True(!queue.TryTake(2, out _), "invalid input is never dispatched");
            True(!queue.Complete(initial, preview), "previous success cannot restore revoked highlights");

            draft.Seed = 51;
            PreviewRequest retry = ScheduleAndTake(queue, draft, 2);
            True(queue.Complete(retry, preview), "fixed settings form a fresh request");
            True(queue.TryGetStart(out FrozenNewGameSettings retryStart), "fixed settings can start");
            Equal(51, retryStart.Seed, "retry uses fixed seed");

            queue.Cancel();
            NoResult(queue, PreviewStatus.Idle, "closing clears a ready result");
            True(queue.Error == null && !queue.Complete(retry, preview), "closing invalidates the request token");

            PreviewRequest failure = ScheduleAndTake(queue, draft, 3);
            True(queue.Fail(failure, "generation failed"), "current failure is reported");
            NoResult(queue, PreviewStatus.Failed, "generation failure cannot start");
            draft.Seed = 52;
            True(queue.Complete(ScheduleAndTake(queue, draft, 4), preview), "retry after a generation failure succeeds");
            True(queue.TryGetStart(out FrozenNewGameSettings recovered), "new successful preview enables start");
            Equal(52, recovered.Seed, "recovery uses latest seed");
        }

        private static PreviewRequest ScheduleAndTake(PreviewRequests queue, NewGameSettings settings, double now)
        {
            queue.Schedule(settings, now);
            NoResult(queue, PreviewStatus.Pending, "new request revokes old output and waits");
            True(queue.TryTake(now + 0.25, out PreviewRequest request), "ready request can be taken");
            return request;
        }

        private static void NoResult(PreviewRequests queue, PreviewStatus expectedStatus, string context)
        {
            Equal(expectedStatus, queue.Status, context + " status");
            True(queue.Result == null, context + " has no visible result or highlights");
            True(!queue.TryGetStart(out FrozenNewGameSettings start) && start == null, context + " is not startable");
        }

        private static NewGameSettings Preset(GenerationPreset preset, bool? randomizeNaturalSizes)
        {
            var settings = new NewGameSettings();
            if (randomizeNaturalSizes.HasValue)
                settings.Layout.PlanetaryLayout = PlanetaryLayout.CreatePeripheral(randomizeNaturalSizes.Value);
            GenerationPresets.Apply(settings, preset);
            return settings;
        }

        private static GalaxyPreview Preview(int birthStarId, int birthPlanetId, params StarSnapshot[] stars) =>
            GalaxyPreview.FromSnapshot(new GalaxySnapshot
            {
                StarCount = stars.Length, BirthStarId = birthStarId, BirthPlanetId = birthPlanetId, Stars = stars
            });

        private static StarSnapshot Star(int id, params PlanetSnapshot[] bodies)
        {
            foreach (PlanetSnapshot body in bodies) body.HostStarId = id;
            return new StarSnapshot { Id = id, SpectralType = "G", PlanetCount = bodies.Length, Planets = bodies };
        }

        private static PlanetSnapshot Rocky(int id, double radius, int parent = 0) => new PlanetSnapshot
        {
            Id = id, Type = "Ocean", RealRadius = radius, ParentPlanetId = parent, OrbitAround = parent == 0 ? 0 : 1
        };

        private static PlanetSnapshot Giant(int id, double radius) => new PlanetSnapshot
        {
            Id = id, Type = "Gas", RealRadius = radius, GasItems = new[] { 1120, 1121 }
        };

        private static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new InvalidOperationException(message + " (expected " + expected + ", got " + actual + ")");
        }

        private static void True(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
