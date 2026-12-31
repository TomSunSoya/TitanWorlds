using System;
using System.Collections.Generic;
using System.IO;

namespace TitanWorlds.Migration
{
    [Flags]
    internal enum Protection
    {
        None = 0, Birth = 1, Visited = 2, Local = 4, Factory = 8, Surface = 16,
        Dyson = 32, Logistics = 64, Navigation = 128, Named = 256, Marked = 512,
        Hive = 1024, Relay = 2048, GroundBase = 4096, Tinder = 8192, Combat = 16384,
        Transit = 32768, Warning = 65536, Unresolved = 131072, Locked = 262144, LegacyMoon = 524288, FixedLayout = 1048576,
        NativeProgress = 2097152
    }

    internal enum Eligibility { Full, Limited, Protected, Busy, Unsupported }

    internal enum LinkKind { Seed, Searching, Landing, Marker, Assault, Cargo }
    internal readonly struct SystemLink
    {
        internal readonly int From, To, Target;
        internal readonly LinkKind Kind;
        internal SystemLink(int from, int to, int target, LinkKind kind)
        { From = from; To = to; Target = target; Kind = kind; }
    }

    internal sealed class HostDependencies
    {
        internal readonly int Id, Bodies;
        internal int Scanned, Hives, Factories, Bases, Relays, Tinders;
        internal Protection Reasons;
        internal byte Occupied;
        internal readonly List<SystemLink> Links = new List<SystemLink>();
        internal HostDependencies(int id, int bodies) { Id = id; Bodies = bodies; }

        internal Eligibility Classify(bool protectMarks = true)
        {
            Protection flags = Reasons;
            if (!protectMarks) flags &= ~(Protection.Named | Protection.Marked);
            if ((flags & Protection.Unresolved) != 0) return Eligibility.Unsupported;
            if ((flags & (Protection.Birth | Protection.Visited | Protection.Local | Protection.Factory |
                Protection.Surface | Protection.Dyson | Protection.Logistics | Protection.Named |
                Protection.Marked | Protection.GroundBase | Protection.Locked | Protection.LegacyMoon | Protection.NativeProgress)) != 0)
                return Eligibility.Protected;
            if ((flags & ~(Protection.Hive | Protection.FixedLayout)) != 0) return Eligibility.Busy;
            // A scan is cached terrain, never an exploration decision.
            return flags != Protection.None || (Reasons & (Protection.Named | Protection.Marked)) != 0
                ? Eligibility.Limited : Eligibility.Full;
        }
    }

    // A detached snapshot of the saved tick. No references to pooled game objects
    // survive the load that supplied it. All links are resolved across the galaxy.
    internal sealed class GalaxyDependencyIndex
    {
        internal readonly HostDependencies[] Hosts;
        private readonly Dictionary<int, int> incoming = new Dictionary<int, int>();
        private readonly Dictionary<int, int> expected = new Dictionary<int, int>();
        internal const int HiveBase = 1000000;
        internal const int Slots = 8;

        internal GalaxyDependencyIndex(int[] bodies)
        {
            Hosts = new HostDependencies[bodies.Length];
            for (int i = 0; i < bodies.Length; i++)
            {
                Check(bodies[i] > 0 && bodies[i] <= 32);
                Hosts[i] = new HostDependencies(i + 1, bodies[i]);
            }
            Get(1).Reasons |= Protection.Birth;
        }

        internal static void Check(bool valid)
        {
            if (!valid) throw new InvalidDataException("Unresolved or inconsistent saved object reference.");
        }

        // Native pool cursors are exclusive and slot zero is reserved. Ship arrays
        // start at zero. Empty ranges may have no storage, but never truncate a
        // nonempty range: that would hide dependencies or change the progress digest.
        internal static void CheckPool(Array buffer, int end, int first = 1)
        {
            Check(end >= 0 && (end <= first || buffer != null && end <= buffer.Length));
        }

        internal HostDependencies Get(int id)
        {
            Check(id > 0 && id <= Hosts.Length);
            return Hosts[id - 1];
        }

        internal int HiveHost(int astro)
        {
            Check(astro > HiveBase && astro <= HiveBase + Hosts.Length * Slots);
            return (astro - HiveBase - 1) / Slots + 1;
        }

        internal void Mark(int astro, Protection reason)
        {
            if (astro == 0) return;
            if (astro > HiveBase) { Get(HiveHost(astro)).Reasons |= reason; return; }
            HostDependencies host = Get(astro / 100);
            Check(astro % 100 <= host.Bodies);
            host.Reasons |= reason;
        }

        internal void Hive(int hostId, int astro, int orbit, int arrivals)
        {
            Check(orbit >= 0 && orbit < Slots && astro == HiveBase + (hostId - 1) * Slots + orbit + 1 &&
                arrivals >= 0 && !expected.ContainsKey(astro));
            expected.Add(astro, arrivals);
            HostDependencies host = Get(hostId);
            host.Occupied |= (byte)(1 << orbit);
            host.Hives++;
            host.Reasons |= Protection.Hive;
        }

        internal void Link(int from, int target, LinkKind kind)
        {
            if (target == 0) return;
            int to = target > HiveBase ? HiveHost(target) : target / 100;
            var item = new SystemLink(from, to, target, kind);
            void Add(int id)
            {
                var links = Get(id).Links;
                if (!links.Contains(item)) links.Add(item);
            }
            Add(from);
            if (from != to) Add(to);
        }

        internal void Tinder(int host, int origin, int target)
        {
            Check(HiveHost(origin) == host && expected.ContainsKey(origin));
            if (target == 0) return;
            HostDependencies from = Get(host), to = Get(HiveHost(target));
            from.Reasons |= Protection.Tinder;
            to.Reasons |= Protection.Tinder;
            Link(host, target, LinkKind.Seed);
            from.Tinders++;
            if (to != from) to.Tinders++;
            incoming.TryGetValue(target, out int n);
            incoming[target] = n + 1;
        }

        internal void Relay(int host, int search, int target, int marker, bool moving)
        {
            if (search == 0 && target == 0 && marker == 0 && !moving) return;
            Get(host).Relays++;
            Get(host).Reasons |= Protection.Relay;
            Mark(search, Protection.Relay);
            Mark(target, Protection.Relay);
            Mark(marker, Protection.Relay);
            Link(host, search, LinkKind.Searching);
            Link(host, target, LinkKind.Landing);
            Link(host, marker, LinkKind.Marker);
        }

        internal void VerifyArrivals()
        {
            void Isolate(int target)
            {
                var host = Get(HiveHost(target));
                host.Reasons |= Protection.Unresolved;
                // A sibling hive may have a consistent set of arrivals on this same host.
                foreach (var link in host.Links)
                    if (link.Kind == LinkKind.Seed && link.Target == target)
                        Get(link.From).Reasons |= Protection.Unresolved;
            }
            foreach (var entry in incoming)
                if (!expected.ContainsKey(entry.Key)) Isolate(entry.Key);
            foreach (var entry in expected)
            {
                incoming.TryGetValue(entry.Key, out int count);
                if (count != entry.Value) Isolate(entry.Key);
            }
        }
    }
}
