using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.GameIntegration;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using Host = TitanWorlds.Migration.GalaxySurvey.SystemInfo;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        internal static void RegisterPlanning(Action<string, Action> run)
        {
            RegisterSurvey(run);
            RegisterRecipes(run);
            RegisterPlanStore(run);
        }

        internal static void RegisterSurvey(Action<string, Action> run)
        {
            run("survey: unobserved, pending and valid zero never share resource evidence", SurveyVisibility);
            run("survey: per-planet 6 LY limit and negative native queries", P5DysonUiTests.WithReferences(SurveyNative));
            run("private import: effects guard is restricted to the exact unloaded player", P5DysonUiTests.WithReferences(EffectOwnership));
            run("survey: exact totals, targets and distance-weighted results", SurveyAmounts);
            run("survey: industry, scenery, Dyson, logistics and visit metrics", SurveyRank);
            run("survey: live view has no safety or eligibility inference", SurveyProtection);
            run("survey: remote relay destinations count as activity without a local relay", SurveyCrossHost);
            run("survey: shortlists are isolated by generation and never authorize edits", SurveyBookmarks);
        }

        private static Host SurveyHost(int id, double distance, int members = 1, HostDependencies evidence = null) =>
            new Host(new SystemPreview(new StarSnapshot { Id = id, X = distance, Luminosity = 1 },
                null, new List<OrbitPreview>(), null, 0, members), distance, id * 0.5, id == 1, evidence);

        private static GalaxySurvey Survey(params Host[] hosts) => new GalaxySurvey(hosts, 3, false, true, "layout", 42);
        private static long[] Ore(int id, long amount)
        {
            var a = new long[15];
            a[id] = amount;
            return a;
        }

        private static void SurveyVisibility()
        {
            Host h = SurveyHost(1, 2);
            var buffer = Ore(7, 18);
            h.AddBody(101, false, false, 0, false, false, true, 900, 1, buffer);
            h.AddBody(102, false, false, 0, false, true, false, 900, 1, buffer);
            h.AddBody(103, false, false, 0, false, true, true, 900, 1, null);
            h.AddBody(104, true, false, 0, false, true, true, 900, 1, buffer);
            h.AddBody(105, false, false, 0, false, true, true, 200, 0.5, Ore(7, 0));
            var view = Survey(h);
            Require(h.Rocky == 4 && view.Hidden == 1 && view.Pending == 2 && view.Known == 1 && view.Total[7] == 0);
            Require(h.LargeBody == 105 && h.Richest[7] == 0 && view.Rank(SurveyGoal.Mineral, 7, false, false, true).Length == 0);
            Require(view.KnownTotal(7, true) == 0 && Survey().KnownTotal(7, false) == null);
        }

        private static void EffectOwnership()
        {
            var galaxy = new GalaxyData();
            var data = new GameData { galaxy = galaxy };
            var player = new Player();
            var effect = (PlayerEffect)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PlayerEffect));
            effect.player = player;
            typeof(GameData).GetProperty(nameof(GameData.mainPlayer)).SetValue(data, player);
            typeof(Player).GetProperty(nameof(Player.effect)).SetValue(player, effect);
            Require(MigrationSession.OwnsEffects(data, galaxy, effect, false, false));
            Require(!MigrationSession.OwnsEffects(data, galaxy, effect, true, false));
            Require(!MigrationSession.OwnsEffects(data, galaxy, effect, false, true));
            Require(!MigrationSession.OwnsEffects(data, new GalaxyData(), effect, false, false));
            Require(!MigrationSession.OwnsEffects(data, null, effect, false, false));
            Require(!MigrationSession.OwnsEffects(null, galaxy, effect, false, false));
            Require(!MigrationSession.OwnsEffects(data, galaxy, null, false, false));
            effect.player = new Player();
            Require(!MigrationSession.OwnsEffects(data, galaxy, effect, false, false));
        }

        private static void SurveyNative()
        {
            var galaxy = StarmapFinderDataTests.BoundaryGalaxy(6.01, 5.99, 6.00);
            foreach (var body in galaxy.stars[0].planets)
            {
                body.type = EPlanetType.Desert;
                body.factoryIndex = -1;
                body.scanned = true;
                body.veinGroups = new[] { default, new VeinGroup { type = EVeinType.Titanium, count = 2, amount = body.id } };
            }
            StarmapFinderDataTests.WithGalaxy(galaxy, () =>
            {
                typeof(GameHistoryData).GetField("featureKeys", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    .SetValue(GameMain.data.history, new HashSet<int> { 3000001 });
                var survey = GalaxySurveySource.Capture(GameMain.data);
                var context = new StarmapFinderDataSource();
                context.TrackSurveyContext();
                Require(!context.ContextChanged());
                Require(survey.Known == 1 && survey.Hidden == 1 && survey.Total[4] == 101 && survey.Visited == 1);
                GameMain.data.history.universeObserveLevel = 4;
                Require(context.ContextChanged());
                var far = galaxy.stars[0].planets[1];
                Require(GalaxySurveySource.Capture(GameMain.data).Total[4] == 203);
                far.veinGroups = null;
                survey = GalaxySurveySource.Capture(GameMain.data);
                Require(survey.Known == 1 && survey.Pending == 1 && survey.Total[4] == 101);
                GameMain.data.history.universeObserveLevel = 0;
                Require(GalaxySurveySource.Capture(GameMain.data).Total[4] == 0 && !far.scanning);
            });
        }

        private static void SurveyAmounts()
        {
            var a = SurveyHost(1, 2);
            var b = SurveyHost(2, 10);
            var shared = Ore(4, 50);
            a.AddBody(101, false, false, 0, false, true, true, 200, 1, shared);
            shared[4] = 100;
            a.AddBody(102, false, false, 0, false, true, true, 200, 1, shared);
            shared[4] = 200;
            b.AddBody(201, false, false, 0, true, true, true, 200, 1, shared);
            var survey = Survey(b, a);
            Require(survey.Total[4] == 350 && survey.Untapped[4] == 150 && a.Target(SurveyGoal.Mineral, 4) == 102);
            Require(survey.Rank(SurveyGoal.Mineral, 4, false, false, true)[0] == b &&
                survey.Rank(SurveyGoal.Mineral, 4, true, false, true)[0] == a &&
                survey.Rank(SurveyGoal.Mineral, 4, false, true, true).Single() == a);
            foreach (var h in new[] { a, b }) h.AddBody(h.Id * 100 + 3, false, false, 0, false, true, true, 100, 1, Ore(14, long.MaxValue));
            Require(Survey(a, b).Total[14] == 2m * long.MaxValue);
        }

        private static void SurveyRank()
        {
            var a = SurveyHost(1, 0);
            var b = SurveyHost(2, 5, 2);
            var c = SurveyHost(3, 10);
            a.AddBody(101, false, false, 0, true, true, true, 200, 1, Ore(1, 2));
            b.AddBody(201, true, false, 1, false, false, false, 500, 0, null);
            b.AddBody(202, false, true, 0, false, true, true, 400, 0.9, Ore(1, 0));
            c.AddBody(301, false, false, 0, true, true, true, 600, 0.25, Ore(1, 0));
            var survey = Survey(c, a, b);
            Host First(SurveyGoal goal) => survey.Rank(goal, 1, false, false, true).First();
            Require(survey.Bodies == 4 && survey.Moons == 1 && survey.FactorySystems == 2 && survey.Visited == 1);
            Require(First(SurveyGoal.Scenery) == b && First(SurveyGoal.Industry) == b && b.LargeBody == 202);
            Require(First(SurveyGoal.Sphere) == c && First(SurveyGoal.Development) == a);
            Require(b.HubDistance == 5 && survey.Rank(SurveyGoal.Hub, 1, false, true, true).Single() == b);
            Require(!Survey(c).Available(SurveyGoal.Hub));
        }

        private static void SurveyProtection()
        {
            var live = Survey(SurveyHost(1, 1));
            Require(!live.Available(SurveyGoal.Fog) && !live.Available(SurveyGoal.Editable));
            var index = new GalaxyDependencyIndex(new[] { 1, 1, 1, 1 });
            index.Get(2).Reasons = Protection.Hive;
            index.Get(2).Hives = 1;
            index.Get(3).Reasons = Protection.Unresolved;
            var hosts = index.Hosts.Select(h => SurveyHost(h.Id, h.Id, evidence: h)).ToArray();
            foreach (Host h in hosts) h.AddBody(h.Id * 100 + 1, false, false, 0, false, true, false, 200, 1, null);
            var report = Survey(hosts);
            Require(report.Rank(SurveyGoal.Editable, 1, false, false, true).Select(h => h.Id).SequenceEqual(new[] { 4, 2 }));
            Require(report.Rank(SurveyGoal.Fog, 1, false, false, true).Select(h => h.Id).SequenceEqual(new[] { 1, 4, 2 }));
            index.Get(4).Reasons |= Protection.Marked;
            Require(report.Rank(SurveyGoal.Editable, 1, false, false, true).Single().Id == 2);
            Require(report.Score(hosts[3], SurveyGoal.Editable, 1, false, false) == 1);
        }

        private static void SurveyCrossHost()
        {
            var index = new GalaxyDependencyIndex(new[] { 1, 1, 1, 1 });
            index.Relay(2, 301, 0, 0, true);
            var hosts = index.Hosts.Select(h => SurveyHost(h.Id, h.Id, evidence: h)).ToArray();
            foreach (var h in hosts) h.AddBody(h.Id * 100 + 1, false, false, 0, false, false, false, 100, 1, null);
            var result = Survey(hosts);
            Require(hosts[2].Dependencies.Relays == 0 && hosts[2].Activity == 1 && hosts[1].Activity == 1);
            Require(result.Rank(SurveyGoal.Fog, 4, false, true, true).Select(h => h.Id).SequenceEqual(new[] { 1, 4, 2, 3 }));
            Require(result.KnownTotal(4, true) == null && result.KnownTotal(4, false) == null);
        }

        private static void SurveyBookmarks()
        {
            var list = new SurveyShortlist();
            list.Toggle("one", 8); list.Toggle("one", 2); list.Toggle("one", 3); list.Toggle("one", 2);
            list.Toggle(null, 7);
            Require(list.For("one").SequenceEqual(new[] { 3, 8 }) && list.For("other").Length == 0);
            list.Toggle("other", 1);
            Require(!list.Contains("one", 8) && list.Contains("other", 1));
            list.Clear("one");
            Require(list.For("other").Length == 1);
            list.Clear("other");
            Require(list.For("other").Length == 0);
        }
    }
}
