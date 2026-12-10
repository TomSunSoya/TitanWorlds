using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Preview;

namespace TitanWorlds.UI
{
    internal enum PreviewSubView { Overview, Detail }
    internal enum SystemListFilter { All, MultiStar, LargeRocky3x, RareReserve, BirthLargestRocky, GalaxyLargestRocky }

    /// <summary>Navigation over a completed preview. Does not own settings or a preview result.</summary>
    internal sealed class PreviewNavigationState
    {
        internal PreviewSubView SubView { get; private set; }
        internal int SystemIndex { get; private set; }
        internal int? HighlightStarId { get; private set; }
        internal int? HighlightBodyId { get; private set; }
        internal SystemListFilter Filter { get; set; }

        internal bool JumpTo(IReadOnlyList<SystemPreview> systems, int starId, int? bodyId)
        {
            if (systems == null) return false;
            for (int index = 0; index < systems.Count; index++)
            {
                if (systems[index].StarId != starId) continue;
                SystemIndex = index;
                SubView = PreviewSubView.Detail;
                HighlightStarId = starId;
                HighlightBodyId = bodyId;
                return true;
            }
            return false;
        }

        internal void BackToOverview()
        {
            SubView = PreviewSubView.Overview;
            ClearTarget();
        }

        internal void SelectSystem(int index, int systemCount) => SelectSystem((long)index, systemCount);

        internal void StepSystem(int delta, int systemCount) => SelectSystem((long)SystemIndex + delta, systemCount);

        private void SelectSystem(long index, int systemCount)
        {
            ClearTarget();
            if (systemCount <= 0)
            {
                SystemIndex = 0;
                SubView = PreviewSubView.Overview;
                return;
            }
            SystemIndex = (int)Math.Max(0L, Math.Min(index, systemCount - 1L));
            SubView = PreviewSubView.Detail;
        }

        internal void ClampSystems(int systemCount)
        {
            if (systemCount <= 0)
            {
                SystemIndex = 0;
                BackToOverview();
            }
            else if (SystemIndex >= systemCount)
            {
                SystemIndex = systemCount - 1;
                ClearTarget();
            }
        }

        internal void OnPresetOrSeedChanged()
        {
            if (Filter == SystemListFilter.BirthLargestRocky || Filter == SystemListFilter.GalaxyLargestRocky)
                Filter = SystemListFilter.All;
            ClearTarget();
        }

        internal void ClearTarget()
        {
            HighlightStarId = null;
            HighlightBodyId = null;
        }

        internal void Reset()
        {
            BackToOverview();
            SystemIndex = 0;
            Filter = SystemListFilter.All;
        }

        internal bool MatchesSystem(int starId) => HighlightStarId == starId;
        internal bool MatchesBody(int starId, int bodyId) => MatchesSystem(starId) && HighlightBodyId == bodyId;

        internal static bool MatchesFilter(GalaxyPreview preview, SystemPreview system, SystemListFilter filter)
        {
            if (filter == SystemListFilter.All) return true;
            if (system == null) return false;
            switch (filter)
            {
                case SystemListFilter.MultiStar:
                    return (preview?.Galactic != null && system.StarId > 0 &&
                            system.StarId <= preview.Galactic.Systems.Length &&
                            preview.Galactic.ForHost(system.StarId)?.Count > 1) ||
                        (system.StarId == 1 && preview?.Central?.Members?.Length > 1);
                case SystemListFilter.LargeRocky3x:
                    foreach (OrbitPreview body in system.Bodies)
                        if (body.SizeCategory == PlanetSizeCategory.Rocky && OrbitPreview.HasValidRadius(body.Radius) &&
                            Math.Round(body.Radius, 3) >= 600d) return true;
                    return false;
                case SystemListFilter.RareReserve:
                    if (system.Astrophysical?.Bodies == null) return false;
                    foreach (BodyContract body in system.Astrophysical.Bodies)
                    {
                        if (body?.EvolutionVeins == null) continue;
                        foreach (EvolutionVeinGoal goal in body.EvolutionVeins)
                            if (goal.Guaranteed) return true;
                    }
                    return false;
                default:
                    return false;
            }
        }
    }
}
