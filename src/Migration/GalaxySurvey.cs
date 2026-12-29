using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Preview;

namespace TitanWorlds.Migration
{
    internal enum SurveyGoal { Mineral, Industry, Sphere, Hub, Scenery, Development, Fog, Editable }

    // A detached, read-only view of a particular observation. A map bookmark
    // can narrow a later selection, never authorize a change to a save.
    internal sealed class GalaxySurvey
    {
        internal sealed class SystemInfo
        {
            internal readonly SystemPreview Star;
            internal readonly double Distance, Dyson;
            internal readonly bool Visited;
            internal readonly HostDependencies Dependencies;
            internal readonly decimal[] Amount = new decimal[15];
            internal readonly int[] Richest = new int[15];
            internal readonly int[] Occurrences = new int[15];
            private readonly long[] maximum = new long[15];
            internal int Bodies, Moons, Rocky, Factories, Hidden, Pending, Known, LandSamples;
            internal int First, ScenicBody, LargeBody, UnbuiltBody;
            internal double LargestLand, HubDistance;
            private int scenicMoons = -1;

            internal int Id => Star.StarId;
            // A relay can be owned by another star. Marking its search or
            // landing target need not increment a local pool counter.
            private int Signals(int count, Protection flag) =>
                Math.Max(count, (Dependencies.Reasons & flag) != 0 ? 1 : 0);
            internal int Activity => Dependencies == null ? 0 :
                Signals(Dependencies.Hives, Protection.Hive) + Signals(Dependencies.Bases, Protection.GroundBase) +
                Signals(Dependencies.Relays, Protection.Relay) + Signals(Dependencies.Tinders, Protection.Tinder) +
                Signals(0, Protection.Combat);
            internal SystemInfo(SystemPreview star, double distance, double dyson, bool visited, HostDependencies dependencies)
            {
                Star = star;
                Distance = distance;
                Dyson = dyson;
                Visited = visited;
                Dependencies = dependencies;
            }

            internal void AddBody(int id, bool gas, bool moon, int moons, bool factory, bool observed,
                bool scanned, double radius, double land, long[] amounts)
            {
                Bodies++;
                if (moon) Moons++;
                if (factory) Factories++;
                if (First == 0) First = id;
                if (!factory && UnbuiltBody == 0) UnbuiltBody = id;
                if (moons > scenicMoons) { scenicMoons = moons; ScenicBody = id; }
                if (gas) return;
                Rocky++;
                // Treat a failed query as unknown, even if the reused native buffer
                // contains valid-looking quantities from another planet.
                if (!observed) { Hidden++; return; }
                if (!scanned || amounts == null || amounts.Length < 15) { Pending++; return; }
                Known++;
                if (land >= 0 && land <= 1 && radius > 0 && !double.IsInfinity(radius))
                {
                    LandSamples++;
                    double area = land * Math.Pow(radius / Models.SizeChoices.RockyBaselineRadius, 2);
                    if (area > LargestLand) { LargestLand = area; LargeBody = id; }
                }
                for (int i = 1; i <= 14; i++)
                {
                    long amount = amounts[i];
                    if (amount <= 0) continue;
                    Amount[i] += amount;
                    Occurrences[i]++;
                    if (amount > maximum[i]) { maximum[i] = amount; Richest[i] = id; }
                }
            }

            internal double To(SystemInfo other)
            {
                var s = other.Star;
                double x = Star.X - s.X, y = Star.Y - s.Y, z = Star.Z - s.Z;
                return Math.Sqrt(x * x + y * y + z * z);
            }

            internal int Target(SurveyGoal goal, int vein) => goal switch
            {
                SurveyGoal.Mineral => Richest[vein],
                SurveyGoal.Industry => LargeBody,
                SurveyGoal.Scenery => ScenicBody,
                SurveyGoal.Hub when UnbuiltBody > 0 => UnbuiltBody,
                _ => First
            };
        }

        internal readonly SystemInfo[] Systems;
        internal readonly SystemPreview[] Map;
        internal readonly int Bodies, Moons, Known, Pending, Hidden, FactorySystems, Visited, Level;
        internal readonly bool CanInspect, Sandbox, Combat;
        internal readonly string Layout;
        internal readonly long Tick;
        internal readonly decimal[] Total = new decimal[15], Untapped = new decimal[15];
        internal readonly int UntappedKnown;
        internal readonly int[] Occurrences = new int[15];
        internal readonly Dictionary<int, SystemInfo> ById;

        internal GalaxySurvey(SystemInfo[] systems, int level, bool sandbox, bool combat, string layout, long tick)
        {
            Systems = systems;
            Map = Array.ConvertAll(systems, h => h.Star);
            ById = systems.ToDictionary(h => h.Id);
            CanInspect = systems.Length != 0 && systems.All(s => s.Dependencies != null);
            Level = level;
            Sandbox = sandbox;
            Combat = combat;
            Layout = layout;
            Tick = tick;
            var developed = systems.Where(s => s.Factories > 0).ToArray();
            FactorySystems = developed.Length;
            foreach (var s in systems)
            {
                Bodies += s.Bodies;
                Moons += s.Moons;
                if (s.Visited) Visited++;
                Known += s.Known;
                Hidden += s.Hidden;
                Pending += s.Pending;
                if (s.Factories == 0) UntappedKnown += s.Known;
                // A host is one endpoint, irrespective of the number of factories in it.
                s.HubDistance = developed.Length == 0 ? double.PositiveInfinity : developed.Average(s.To);
                for (int i = 1; i <= 14; i++)
                {
                    Total[i] += s.Amount[i];
                    Occurrences[i] += s.Occurrences[i];
                    if (s.Factories == 0) Untapped[i] += s.Amount[i];
                }
            }
        }

        internal decimal? KnownTotal(int type, bool withoutFactories) => withoutFactories
            ? UntappedKnown == 0 ? null : Untapped[type]
            : Known == 0 ? null : Total[type];

        internal bool Available(SurveyGoal goal) => goal switch
        {
            SurveyGoal.Hub => FactorySystems >= 2,
            SurveyGoal.Fog => CanInspect && Combat,
            SurveyGoal.Editable => CanInspect,
            _ => true
        };

        // Higher ranks first. Null always means insufficient information or
        // no matching target, never a resource estimate of zero.
        internal double? Score(SystemInfo s, SurveyGoal goal, int vein, bool nearby, bool protectMarks)
        {
            if (!Available(goal) || s.Bodies == 0 || vein < 1 || vein > 14) return null;
            switch (goal)
            {
                case SurveyGoal.Mineral:
                    if (s.Amount[vein] <= 0) return null;
                    return (double)s.Amount[vein] / (nearby ? 1 + s.Distance : 1);
                case SurveyGoal.Industry: return s.LargeBody == 0 ? null : s.LargestLand;
                case SurveyGoal.Sphere: return s.Dyson > 0 ? s.Dyson : null;
                case SurveyGoal.Hub: return 1 / (1 + s.HubDistance);
                case SurveyGoal.Scenery:
                    return s.Star.MemberCount <= 1 && s.Moons == 0 ? null : (s.Star.MemberCount - 1) * 4 + s.Moons;
                case SurveyGoal.Development: return s.Factories;
                case SurveyGoal.Fog:
                    return (s.Dependencies.Reasons & Protection.Unresolved) != 0 ? null : 1d / (1 + s.Activity);
                case SurveyGoal.Editable:
                    return s.Dependencies.Classify(protectMarks) switch
                    {
                        Eligibility.Full => 2, Eligibility.Limited => 1, _ => (double?)null
                    };
                default: return null;
            }
        }

        internal SystemInfo[] Rank(SurveyGoal goal, int vein, bool nearby, bool noFactories, bool protectMarks) =>
            Systems.Where(s => !noFactories || s.Factories == 0)
                .Select(s => (Host: s, Value: Score(s, goal, vein, nearby, protectMarks)))
                .Where(x => x.Value.HasValue).OrderByDescending(x => x.Value.Value)
                .ThenBy(x => x.Host.Distance).ThenBy(x => x.Host.Id).Select(x => x.Host).ToArray();
    }

    // Never persist a live game reference. Shortlists are local to the current
    // generation identity. Two identical galaxies can share suggestions only.
    internal sealed class SurveyShortlist
    {
        internal static readonly SurveyShortlist Current = new SurveyShortlist();
        private string layout;
        private readonly HashSet<int> selected = new HashSet<int>();
        internal bool Contains(string key, int id) => !string.IsNullOrEmpty(key) && key == layout && selected.Contains(id);
        internal int[] For(string key) => !string.IsNullOrEmpty(key) && key == layout
            ? selected.OrderBy(id => id).ToArray() : Array.Empty<int>();
        internal void Toggle(string key, int id)
        {
            if (string.IsNullOrEmpty(key) || id < 1) return;
            if (key != layout) { selected.Clear(); layout = key; }
            if (!selected.Add(id)) selected.Remove(id);
        }
        internal void Clear(string key) { if (key == layout) selected.Clear(); }
    }
}
