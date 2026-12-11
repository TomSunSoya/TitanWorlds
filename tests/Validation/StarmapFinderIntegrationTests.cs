using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class StarmapFinderIntegrationTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("finder and badge patch installers resolve the shipped targets and contribute their counts",
                P5DysonUiTests.WithReferences(PatchRegistration));
            run("finder pagination bounds a 1,537-body result, clamps on rescan and resets on filtering", Pagination);
            run("finder reset clears every query control and returns to the first page", ResetQuery);
            run("finder fits below the expanded UXAssist panel at all three reference resolutions",
                P5DysonUiTests.WithReferences(DrawerSize));
            run("finder recaptures renamed planets, parents and hosts before its scan timer",
                P5DysonUiTests.WithReferences(RenameRefresh));
            run("finder releases name subscriptions on close, disable, destroy and galaxy replacement",
                P5DysonUiTests.WithReferences(RenameLifecycle));
        }

        private static void PatchRegistration()
        {
            var map = typeof(UIStarmap);
            CheckInstaller(typeof(StarmapFinderPatches), new[]
            {
                (map, "_OnOpen"), (map, "_OnUpdate"), (map, "_OnClose"), (map, "FadeOut"),
                (map, "ChangingToMilkyWay"), (map, "_OnFree"), (map, "_OnDestroy"),
                (map, "MouseHoverCheck"), (typeof(StarmapCamera), "CameraControl")
            });
            var star = typeof(UIStarmapStar);
            var planet = typeof(UIStarmapPlanet);
            CheckInstaller(typeof(StarmapBadgePatches), new[]
            {
                (planet, "_OnInit"), (planet, "_OnLateUpdate"), (planet, "_OnFree"),
                (star, "_OnInit"), (star, "_OnLateUpdate"), (star, "_OnClose"), (star, "_OnFree"),
                (map, "_OnFree"), (map, "_OnDestroy")
            });
        }

        private static void CheckInstaller(Type patchClass, (Type type, string name)[] targets)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var installer = patchClass.GetMethod("Install", flags);
            var generation = P5DysonUiTests.OriginalInstructions(typeof(GenerationHooks).GetMethod("Install", flags));
            var operand = generation[0].GetType().GetField("operand");
            var opcode = generation[0].GetType().GetField("opcode");
            int call = Enumerable.Range(0, generation.Count).Single(i => Equals(operand.GetValue(generation[i]), installer));
            Check(Equals(opcode.GetValue(generation[call + 1]), OpCodes.Add), patchClass.Name + " count omitted");

            var instructions = P5DysonUiTests.OriginalInstructions(installer).Cast<object>().ToArray();
            object[] operands = instructions.Select(i => operand.GetValue(i)).ToArray();
            string[] nativeNames = targets.Select(t => t.name).ToArray();
            var registeredNames = operands.OfType<string>().Where(nativeNames.Contains).OrderBy(n => n);
            Check(registeredNames.SequenceEqual(nativeNames.OrderBy(n => n)), patchClass.Name + " targets");
            Check(operands.OfType<MethodInfo>().Count(m =>
                    (m.DeclaringType == typeof(PatchHelpers) && (m.Name == "Prefix" || m.Name == "Postfix")) ||
                    (m.DeclaringType?.FullName == "HarmonyLib.Harmony" && m.Name == "Patch")) == targets.Length,
                patchClass.Name + " patch call count");
            Check(Convert.ToInt32(operands[operands.Length - 2]) == targets.Length, patchClass.Name + " reported count");
            foreach (var target in targets)
                Check(target.type.GetMethod(target.name, BindingFlags.DeclaredOnly | BindingFlags.Instance |
                    BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null,
                    target.type.Name + "." + target.name + " signature");
        }

        private static void Pagination()
        {
            var page = new StarmapFinderPage();
            page.Update(1537, true);
            Check(page.Count == 49 && page.Index == 0 && !page.Move(-1), "first page");
            for (int i = 1; i < page.Count; i++) Check(page.Move(1) && page.Index == i, "next page");
            Check(!page.Move(1) && 1537 - page.Index * StarmapFinderPage.Size == 1, "last partial page");
            page.Update(64, false);
            Check(page.Index == 1 && page.Count == 2, "clamp following scan");
            page.Update(64, true);
            Check(page.Index == 0, "new query goes to first page");
            page.Update(0, true);
            Check(page.Index == 0 && page.Count == 1 && !page.Move(1), "empty page");
        }

        private static void ResetQuery()
        {
            var page = new StarmapFinderPage();
            page.Update(66, false);
            page.Move(1);
            var query = page.Query;
            query.SearchText = "old";
            query.Kind = StarmapBodyKindFilter.RockyMoon;
            query.MinSizeHalfSteps = 8;
            query.MinDirectMoons = 2;
            query.Water = StarmapWaterFilter.Water;
            query.RequiredSingularity = StarmapSingularityFlags.LaySide;
            query.AnyTidalLocked = true;
            query.RequiredStarFeature = StarmapStarFeatureFlags.BlackHole;
            query.MinStarMembers = 2;
            query.RequiredVeinType = 14;
            query.RequiredGasMask = 4;
            query.OnlyObserved = true;
            query.Sort = StarmapSortMode.DistanceAsc;
            page.ResetQuery();
            Check(page.Index == 0, "reset page");
            var defaults = new StarmapFinderQuery();
            foreach (var field in typeof(StarmapFinderQuery).GetFields())
                Check(Equals(field.GetValue(page.Query), field.GetValue(defaults)), "reset " + field.Name);
        }

        private static void DrawerSize()
        {
            foreach (var (width, height) in new[] { (1280, 800), (1920, 1080), (3840, 2160) })
            {
                int uiHeight = UICanvasScalerHandler.GetSuggestUILayoutHeight(height);
                float uiWidth = width * (float)uiHeight / height;
                var panel = StarmapFinderDrawer.CalculateSize(uiWidth, uiHeight);
                Check(panel.x >= 450 && panel.x <= 470 && 18 + panel.x <= uiWidth,
                    width + "x" + height + " horizontal bounds");
                Check(panel.y >= 300 && 56 + panel.y < uiHeight - 402,
                    width + "x" + height + " vertical bounds");
            }
        }

        private static void RenameRefresh()
        {
            var galaxy = new GalaxyData { starCount = 1 };
            var star = new StarData { galaxy = galaxy, id = 1, overrideName = "Old host", planetCount = 2 };
            var parent = new PlanetData { galaxy = galaxy, star = star, id = 101, overrideName = "Old planet" };
            var moon = new PlanetData { galaxy = galaxy, star = star, id = 102, index = 1,
                overrideName = "Moon", orbitAround = 1, orbitAroundPlanet = parent };
            star.planets = new[] { parent, moon };
            galaxy.stars = new[] { star };

            StarmapFinderDataTests.WithGalaxy(galaxy, () =>
            {
                var source = new StarmapFinderDataSource();
                var refresh = (StarmapFinderRefresh)RuntimeHelpers.GetUninitializedObject(typeof(StarmapFinderRefresh));
                var page = new StarmapFinderPage();
                page.Query.Kind = StarmapBodyKindFilter.RockyPrimary;
                page.Query.SearchText = "New planet";
                var entries = source.Capture();
                StarmapFinderResult Results() => StarmapFinderEngine.FilterAndSort(entries, page.Query);
                bool Tick(float time)
                {
                    if (!refresh.NeedsCapture(galaxy, time, false, source)) return false;
                    refresh.BeginCapture(time);
                    entries = source.Capture();
                    return true;
                }
                try
                {
                    Check(Tick(1) && !Tick(1.01f) && Results().Matches.Count == 0, "idle drawer before rename");
                    parent.overrideName = "New planet";
                    galaxy.NotifyAstroNameChange(parent.astroId);
                    Check(Tick(1.02f) && Results().Matches.Single().PlanetId == parent.id,
                        "existing search should find the renamed planet on the next frame");
                    Check(entries.Single(e => e.PlanetId == moon.id).ParentPlanetName == "New planet",
                        "moon should show the updated parent name");
                    page.Query.SearchText = "Old planet";
                    Check(Results().Matches.Count == 0, "old planet name still matched");

                    page.Query.SearchText = "New host";
                    star.overrideName = "New host";
                    galaxy.NotifyAstroNameChange(star.astroId);
                    Check(Tick(1.03f) && Results().Matches.Single().PlanetId == parent.id &&
                        entries.All(e => e.StarName == "New host"), "host rename should retain the primary-only filter");
                    page.Query.SearchText = "Old host";
                    Check(Results().Matches.Count == 0 && !Tick(1.04f), "old host matched or rename stayed dirty");
                }
                finally { refresh.Detach(); }
            });
        }

        private static void RenameLifecycle()
        {
            var first = new GalaxyData();
            var second = new GalaxyData();
            var refresh = (StarmapFinderRefresh)RuntimeHelpers.GetUninitializedObject(typeof(StarmapFinderRefresh));
            var handlers = typeof(GalaxyData).GetField("onAstroNameChange", BindingFlags.Instance | BindingFlags.NonPublic);
            int Subscriptions(GalaxyData galaxy) =>
                ((Delegate)handlers.GetValue(galaxy))?.GetInvocationList().Count(d => ReferenceEquals(d.Target, refresh)) ?? 0;
            bool Tick(GalaxyData galaxy) => refresh.NeedsCapture(galaxy, 1, false, null);
            foreach (Action close in new Action[] { refresh.Detach, refresh.OnDisable, refresh.OnDestroy })
            {
                Check(Tick(first) && Subscriptions(first) == 1, "open should subscribe");
                refresh.BeginCapture(1);
                Check(!Tick(first) && Subscriptions(first) == 1, "repeated tick subscribed twice");
                Check(Tick(second) && Subscriptions(first) == 0 && Subscriptions(second) == 1,
                    "galaxy switch should move its only subscription");
                refresh.BeginCapture(1);
                first.NotifyAstroNameChange(101);
                Check(!Tick(second), "a previous galaxy's event dirtied the active drawer");
                second.NotifyAstroNameChange(101);
                Check(Tick(second), "new galaxy event missed");
                close();
                Check(Subscriptions(second) == 0, close.Method.Name + " left an event handler");
            }
        }

        private static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }
    }
}
