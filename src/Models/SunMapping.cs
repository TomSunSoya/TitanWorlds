using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    /// <summary>The registered sun provider; Name and Version only serve messages and are never compared.</summary>
    internal sealed class SunProviderId
    {
        public string Guid;
        public string Name;
        public string Version;
        public int Revision;

        internal string Label => string.IsNullOrEmpty(Version) ? Name : Name + " " + Version;
    }

    /// <summary>Which stars hold the suns of which wide hosts, as stored beside the contract.</summary>
    internal sealed class SunMapping
    {
        private const string Stage = "Sun provider";
        private const string Path = "sunProvider";
        private const string UpdateOrReport = " Update {0} or report this.";

        public SunProviderId Provider;
        public SunSpan[] Spans;

        internal SunMapping Clone() => new SunMapping
        {
            Provider = Provider == null ? null : new SunProviderId
            {
                Guid = Provider.Guid, Name = Provider.Name, Version = Provider.Version, Revision = Provider.Revision
            },
            Spans = Spans == null ? null : (SunSpan[])Spans.Clone()
        };

        /// <summary>The spans as host:first+count, comma separated.</summary>
        public override string ToString() => string.Join(",", Spans.Select(s => s.HostStarId + ":" + s.FirstSunStarId + "+" + s.SunCount));

        internal JsonValue ToJson()
        {
            var spans = new List<JsonValue>();
            foreach (SunSpan span in Spans)
                spans.Add(JsonValue.Object(new List<KeyValuePair<string, JsonValue>>())
                    .Add("host", JsonValue.Number(span.HostStarId))
                    .Add("first", JsonValue.Number(span.FirstSunStarId))
                    .Add("count", JsonValue.Number(span.SunCount)));
            return JsonValue.Object(new List<KeyValuePair<string, JsonValue>>())
                .Add("guid", JsonValue.String(Provider.Guid))
                .Add("name", JsonValue.String(Provider.Name))
                .Add("version", JsonValue.String(Provider.Version))
                .Add("revision", JsonValue.Number(Provider.Revision))
                .Add("spans", JsonValue.Array(spans));
        }

        internal static SunMapping FromJson(JsonValue json)
        {
            try
            {
                Exact(json, "guid", "name", "version", "revision", "spans");
                var id = new SunProviderId
                {
                    Guid = json.Get("guid").AsString(),
                    Name = json.Get("name").AsString(),
                    Version = json.Get("version").AsString(),
                    Revision = json.Get("revision").AsInt()
                };
                if (id.Guid.Length == 0) throw Invalid("the provider GUID is empty.");
                if (id.Revision < 1) throw Invalid("the revision must be at least 1.");
                List<JsonValue> items = json.Get("spans").AsArray();
                if (items.Count == 0) throw Invalid("a mapping needs at least one span.");
                var spans = new SunSpan[items.Count];
                for (int i = 0; i < spans.Length; i++)
                {
                    Exact(items[i], "host", "first", "count");
                    spans[i] = new SunSpan(items[i].Get("host").AsInt(), items[i].Get("first").AsInt(), items[i].Get("count").AsInt());
                    if (spans[i].HostStarId < 1 || spans[i].FirstSunStarId < 1 || spans[i].SunCount < 1)
                        throw Invalid("every star id and count must be positive.");
                    if (i > 0 && spans[i].HostStarId <= spans[i - 1].HostStarId)
                        throw Invalid("the hosts must be ascending and unique.");
                }
                return new SunMapping { Provider = id, Spans = spans };
            }
            catch (FormatException e) { throw new TitanWorldsGenerationException(Stage, Path, "the sun mapping is malformed: " + e.Message, e); }
        }

        /// <summary>Why the provider's spans do not fit the wide hosts (id, member count) and the star counts, or null.</summary>
        internal static string SpanReason(string provider, (int Id, int Members)[] hosts, int generated, int total, IReadOnlyList<SunSpan> spans)
        {
            if (total > StarCapacity.MaxStars)
                return provider + " brought the galaxy to " + total + " stars; " + StarCapacity.Clause + ".";
            for (int i = 0; i < hosts.Length; i++)
                if (i >= spans.Count || spans[i].HostStarId != hosts[i].Id)
                    return provider + " made no suns for the wide system at star " + hosts[i].Id + "." + string.Format(UpdateOrReport, provider);
            if (spans.Count > hosts.Length)
                return provider + " made suns for star " + spans[hosts.Length].HostStarId + ", which is not a wide system." +
                    string.Format(UpdateOrReport, provider);
            for (int i = 0; i < hosts.Length; i++)
                if (spans[i].SunCount != hosts[i].Members)
                    return provider + " made " + spans[i].SunCount + " suns for the wide system at star " + hosts[i].Id +
                        ", which has " + hosts[i].Members + " stars." + string.Format(UpdateOrReport, provider);
            long sum = 0;
            for (int i = 0; i < spans.Count; i++)
            {
                SunSpan s = spans[i];
                long last = (long)s.FirstSunStarId + s.SunCount - 1;
                if (s.FirstSunStarId < generated + 1 || last > total)
                    return provider + " put the suns of star " + s.HostStarId + " at stars " + s.FirstSunStarId + "-" + last +
                        ", outside the added stars " + (generated + 1) + "-" + total + "." + string.Format(UpdateOrReport, provider);
                sum += s.SunCount;
            }
            for (int i = 0; i < spans.Count; i++)
                for (int j = 0; j < i; j++)
                {
                    long first = Math.Max(spans[i].FirstSunStarId, spans[j].FirstSunStarId);
                    long last = Math.Min((long)spans[i].FirstSunStarId + spans[i].SunCount - 1,
                        (long)spans[j].FirstSunStarId + spans[j].SunCount - 1);
                    if (first <= last)
                        return provider + " gave star " + first + " to two wide systems." + string.Format(UpdateOrReport, provider);
                }
            if (total - generated != sum)
                return provider + " added " + (total - generated) + " stars but named " + sum + " of them as suns." +
                    string.Format(UpdateOrReport, provider);
            return null;
        }

        /// <summary>Why the saved spans differ from the ones the installed provider made now, or null.</summary>
        internal static string MismatchReason(SunMapping saved, SunMapping made)
        {
            if (saved == null && made == null) return null;
            if (saved == null || made == null || saved.Spans.Length != made.Spans.Length)
                return MappingMismatch;
            for (int i = 0; i < saved.Spans.Length; i++)
            {
                SunSpan a = saved.Spans[i], b = made.Spans[i];
                if (a.HostStarId != b.HostStarId) return MappingMismatch;
                if (a.FirstSunStarId != b.FirstSunStarId || a.SunCount != b.SunCount)
                    return "The suns of star " + a.HostStarId + " are stars " + a.FirstSunStarId + "-" + Last(a) + " in this world, but " +
                        made.Provider.Label + " made " + b.FirstSunStarId + "-" + Last(b) + "." + Remedy(saved.Provider, made.Provider);
            }
            return null;
        }

        /// <summary>Why a world of this many stars (hosts and suns) does not fit the star capacity, or null.</summary>
        internal static string CapacityReason(long total) => total <= StarCapacity.MaxStars ? null :
            "This world has " + total + " stars, but " + StarCapacity.Clause + ". It needs a star capacity of at least " + total +
            ": load it with the mod that raised the capacity when it was made.";

        /// <summary>Why the saved record cannot be used with these wide hosts (id, member count), the generated stars and the installed provider, or null.</summary>
        internal static string LoadBlockReason(SunMapping saved, (int Id, int Members)[] hosts, int generated, SunProviderId installed)
        {
            if (hosts.Length == 0 && saved != null) return MappingMismatch;
            if (hosts.Length > 0)
            {
                if (saved == null) return "This world has wide multi-star systems but no sun mapping. Load a backup or start a new game.";
                if (saved.Spans.Length != hosts.Length) return MappingMismatch;
                for (int i = 0; i < hosts.Length; i++)
                    if (saved.Spans[i].HostStarId != hosts[i].Id) return MappingMismatch;
            }
            long total = generated + hosts.Sum(h => (long)h.Members);
            if (CapacityReason(total) is string capacity) return capacity;
            if (hosts.Length == 0) return null;
            if (SpanReason(saved.Provider.Name, hosts, generated, (int)total, saved.Spans) != null) return MappingMismatch;
            SunProviderId p = saved.Provider;
            if (installed == null || installed.Guid != p.Guid)
                return "This world needs " + p.Label + " (" + p.Guid + ") for its wide multi-star systems. Install it to load this world.";
            if (installed.Revision != p.Revision)
                return "This world needs " + p.Label + "; the installed " + installed.Label + " numbers the suns differently." +
                    Remedy(p, installed);
            return null;
        }

        // The same version cannot be installed again: then the provider has to change.
        private static string Remedy(SunProviderId saved, SunProviderId installed) => saved.Label == installed.Label
            ? string.Format(UpdateOrReport, installed.Name)
            : " Install " + saved.Label + " to load this world.";

        internal const string MappingMismatch =
            "This world's sun mapping does not match its wide multi-star systems. Load a backup.";

        private static int Last(SunSpan s) => s.FirstSunStarId + s.SunCount - 1;

        private static TitanWorldsGenerationException Invalid(string reason) =>
            new TitanWorldsGenerationException(Stage, Path, "the sun mapping is malformed: " + reason);

        private static void Exact(JsonValue json, params string[] names)
        {
            if (json.Type != JsonValue.Kind.Object || json.Members.Count != names.Length)
                throw Invalid("unexpected or missing fields.");
            foreach (string name in names)
                if (!json.Has(name)) throw Invalid("missing field " + name + ".");
        }
    }
}
