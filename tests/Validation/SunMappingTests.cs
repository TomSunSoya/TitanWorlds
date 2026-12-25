using System;
using System.Collections.Generic;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class SunMappingTests
    {
        private const string P = "MultiSun";
        private const string Update = " Update MultiSun or report this.";
        private static readonly (int Id, int Members)[] Hosts = { (2, 3), (5, 2) };

        public static void Register(Action<string, Action> run)
        {
            run("sun spans pass with one span per wide host", Control);
            run("sun spans refuse a wide host without suns", MissingHost);
            run("sun spans refuse a wrong sun count", WrongCount);
            run("sun spans refuse ranges outside the added stars and overlaps", RangeAndOverlap);
            run("sun spans refuse stars added outside the spans", ExtraStars);
            run("sun spans refuse a galaxy past the star capacity", PastCapacity);
            run("sun spans without wide hosts need no spans and no new stars", NoHosts);
            run("sun mapping JSON round-trips and is strict", Json);
            run("sun mapping mismatch names both ranges", Mismatch);
            run("sun load refuses malformed spans before the provider", BadSpans);
            run("sun load refuses a missing provider, another revision, a missing or an extra mapping and a world past the star capacity", Load);
        }

        private static string Reason(SunSpan[] spans, int generated = 80, int total = 85) =>
            SunMapping.SpanReason(P, Hosts, generated, total, spans);

        private static SunSpan[] Good() => new[] { new SunSpan(2, 81, 3), new SunSpan(5, 84, 2) };

        private static void Control() => Equal(null, Reason(Good()));

        private static void MissingHost()
        {
            Equal("MultiSun made no suns for the wide system at star 5." + Update, Reason(new[] { new SunSpan(2, 81, 3) }));
            Equal("MultiSun made no suns for the wide system at star 2." + Update, Reason(new SunSpan[0]));
            Equal("MultiSun made no suns for the wide system at star 5." + Update,
                Reason(new[] { new SunSpan(2, 81, 3), new SunSpan(6, 84, 2) }));
        }

        private static void WrongCount()
        {
            Equal("MultiSun made 2 suns for the wide system at star 2, which has 3 stars." + Update,
                Reason(new[] { new SunSpan(2, 81, 2), new SunSpan(5, 84, 2) }, 80, 84));
        }

        private static void RangeAndOverlap()
        {
            Equal("MultiSun put the suns of star 5 at stars 85-86, outside the added stars 81-85." + Update,
                Reason(new[] { new SunSpan(2, 81, 3), new SunSpan(5, 85, 2) }));
            Equal("MultiSun put the suns of star 2 at stars 80-82, outside the added stars 81-85." + Update,
                Reason(new[] { new SunSpan(2, 80, 3), new SunSpan(5, 84, 2) }));
            Equal("MultiSun gave star 83 to two wide systems." + Update,
                Reason(new[] { new SunSpan(2, 81, 3), new SunSpan(5, 83, 2) }));
        }

        private static void ExtraStars()
        {
            Equal("MultiSun added 6 stars but named 5 of them as suns." + Update, Reason(Good(), 80, 86));
        }

        private static void PastCapacity()
        {
            SunSpan[] spans = { new SunSpan(2, 251, 3), new SunSpan(5, 254, 2) };
            Equal(null, SunMapping.SpanReason(P, Hosts, 250, 255, spans));
            Equal("MultiSun brought the galaxy to 256 stars; the star capacity is 255.",
                SunMapping.SpanReason(P, Hosts, 251, 256, new[] { new SunSpan(2, 252, 3), new SunSpan(5, 255, 2) }));
            StarCapacityTests.With(2048, () =>
                Equal("MultiSun brought the galaxy to 2049 stars; the star capacity is 2048 (raised by test).",
                    SunMapping.SpanReason(P, Hosts, 2044, 2049, new[] { new SunSpan(2, 2045, 3), new SunSpan(5, 2048, 2) })));
        }

        private static void NoHosts()
        {
            Equal(null, SunMapping.SpanReason(P, new (int, int)[0], 80, 80, new SunSpan[0]));
            Equal("MultiSun added 1 stars but named 0 of them as suns." + Update,
                SunMapping.SpanReason(P, new (int, int)[0], 80, 81, new SunSpan[0]));
        }

        private static SunMapping Mapping(string guid = "dsp.multisun", int revision = 1, int first = 81) => new SunMapping
        {
            Provider = new SunProviderId { Guid = guid, Name = P, Version = "0.1.0", Revision = revision },
            Spans = new[] { new SunSpan(2, first, 3), new SunSpan(5, first + 3, 2) }
        };

        private static void Json()
        {
            SunMapping map = Mapping();
            string text = map.ToJson().ToJson();
            Equal("{\"guid\":\"dsp.multisun\",\"name\":\"MultiSun\",\"version\":\"0.1.0\",\"revision\":1," +
                "\"spans\":[{\"host\":2,\"first\":81,\"count\":3},{\"host\":5,\"first\":84,\"count\":2}]}", text);
            SunMapping back = SunMapping.FromJson(JsonValue.Parse(text));
            Check(back.ToJson().ToJson() == text && back.Provider.Revision == 1 && back.Spans[1].Equals(map.Spans[1]), "round trip");
            string[] bad =
            {
                text.Replace("\"revision\":1", "\"revision\":0"),
                text.Replace("\"guid\":\"dsp.multisun\"", "\"guid\":\"\""),
                text.Replace("\"name\":\"MultiSun\",", ""),
                text.Replace("\"revision\":1", "\"revision\":1,\"extra\":1"),
                text.Replace("\"spans\":[{\"host\":2,\"first\":81,\"count\":3},{\"host\":5,\"first\":84,\"count\":2}]", "\"spans\":[]"),
                text.Replace("\"host\":5", "\"host\":2"),
                text.Replace("\"host\":2,\"first\":81,\"count\":3},{\"host\":5", "\"host\":6,\"first\":81,\"count\":3},{\"host\":5"),
                text.Replace("\"count\":3", "\"count\":0"),
                text.Replace("\"first\":81", "\"first\":-1"),
                text.Replace("\"first\":81", "\"first\":81.5"),
                text.Replace("\"first\":81", "\"first\":\"81\""),
                text.Replace("\"count\":3}", "\"count\":3,\"x\":1}"),
                "[]"
            };
            foreach (string doc in bad)
            {
                bool refused = false;
                try { SunMapping.FromJson(JsonValue.Parse(doc)); }
                catch (TitanWorldsGenerationException) { refused = true; }
                Check(refused, "strict JSON accepted " + doc);
            }
        }

        private static void Mismatch()
        {
            Equal(null, SunMapping.MismatchReason(Mapping(), Mapping()));
            Equal(null, SunMapping.MismatchReason(null, null));
            SunMapping made = Mapping(first: 82);
            made.Provider.Version = "0.2.0";
            Equal("The suns of star 2 are stars 81-83 in this world, but MultiSun 0.2.0 made 82-84. Install MultiSun 0.1.0 to load this world.",
                SunMapping.MismatchReason(Mapping(), made));
            made.Provider.Version = "0.1.0";
            Equal("The suns of star 2 are stars 81-83 in this world, but MultiSun 0.1.0 made 82-84. Update MultiSun or report this.",
                SunMapping.MismatchReason(Mapping(), made));
            Check(SunMapping.MismatchReason(Mapping(), null) != null && SunMapping.MismatchReason(null, Mapping()) != null, "one side only");
        }

        private static void Load()
        {
            var ids = Hosts;
            SunProviderId here = Mapping().Provider;
            Equal(null, SunMapping.LoadBlockReason(Mapping(), ids, 80, here));
            Equal(null, SunMapping.LoadBlockReason(null, new (int, int)[0], 80, null));
            Equal("This world needs MultiSun 0.1.0 (dsp.multisun) for its wide multi-star systems. Install it to load this world.",
                SunMapping.LoadBlockReason(Mapping(), ids, 80, null));
            Equal("This world needs MultiSun 0.1.0 (dsp.multisun) for its wide multi-star systems. Install it to load this world.",
                SunMapping.LoadBlockReason(Mapping(), ids, 80, Mapping("other.mod").Provider));
            SunProviderId newer = Mapping(revision: 2).Provider;
            newer.Version = "0.2.0";
            Equal("This world needs MultiSun 0.1.0; the installed MultiSun 0.2.0 numbers the suns differently. Install MultiSun 0.1.0 to load this world.",
                SunMapping.LoadBlockReason(Mapping(), ids, 80, newer));
            newer.Version = "0.1.0";
            Equal("This world needs MultiSun 0.1.0; the installed MultiSun 0.1.0 numbers the suns differently. Update MultiSun or report this.",
                SunMapping.LoadBlockReason(Mapping(), ids, 80, newer));
            Equal("This world has wide multi-star systems but no sun mapping. Load a backup or start a new game.",
                SunMapping.LoadBlockReason(null, ids, 80, here));
            const string l4 = "This world's sun mapping does not match its wide multi-star systems. Load a backup.";
            Equal(l4, SunMapping.LoadBlockReason(Mapping(), new (int, int)[0], 80, here));
            Equal(l4, SunMapping.LoadBlockReason(Mapping(), new[] { (2, 3), (6, 2) }, 80, here));
            Equal(l4, SunMapping.LoadBlockReason(Mapping(), new[] { (2, 3) }, 80, here));
            Equal(null, SunMapping.LoadBlockReason(Mapping(first: 251), ids, 250, here));
            const string full = "This world has 256 stars, but the star capacity is 255. It needs a star capacity of at least 256: " +
                "load it with the mod that raised the capacity when it was made.";
            Equal(full, SunMapping.LoadBlockReason(Mapping(), ids, 251, null));
            Equal(full, SunMapping.LoadBlockReason(Mapping(), ids, 251, Mapping("other.mod").Provider));
            Equal(l4, SunMapping.LoadBlockReason(Mapping(), new[] { (2, 3), (6, 2) }, 251, here));
            Equal("This world has 300 stars, but the star capacity is 255. It needs a star capacity of at least 300: " +
                "load it with the mod that raised the capacity when it was made.", SunMapping.LoadBlockReason(null, new (int, int)[0], 300, null));
            StarCapacityTests.With(2048, () =>
            {
                Equal(null, SunMapping.LoadBlockReason(Mapping(first: 2044), ids, 2043, here));
                Equal("This world has 2049 stars, but the star capacity is 2048 (raised by test). It needs a star capacity of at least 2049: " +
                    "load it with the mod that raised the capacity when it was made.", SunMapping.LoadBlockReason(Mapping(), ids, 2044, here));
            });
        }

        private static void BadSpans()
        {
            SunProviderId here = Mapping().Provider;
            var bad = new Dictionary<string, SunSpan[]>
            {
                ["count"] = new[] { new SunSpan(2, 81, 2), new SunSpan(5, 83, 2) },
                ["first in the generated stars"] = new[] { new SunSpan(2, 80, 3), new SunSpan(5, 83, 2) },
                ["first past the total"] = new[] { new SunSpan(2, 81, 3), new SunSpan(5, 90, 2) },
                ["overlap"] = new[] { new SunSpan(2, 81, 3), new SunSpan(5, 83, 2) },
            };
            foreach (var (name, spans) in bad)
            {
                SunMapping saved = new SunMapping { Provider = here, Spans = spans };
                foreach (SunProviderId installed in new[] { here, null })
                    Equal(SunMapping.MappingMismatch, SunMapping.LoadBlockReason(saved, Hosts, 80, installed), name);
            }
        }

        private static void Equal(string expected, string actual, string what = null)
        {
            if (expected != actual) throw new InvalidOperationException(what + " expected: " + (expected ?? "null") + "\nactual:   " + (actual ?? "null"));
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }
    }
}
