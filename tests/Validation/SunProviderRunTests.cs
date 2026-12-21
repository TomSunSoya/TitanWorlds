using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class SunProviderRunTests
    {
        private const string Update = " Update MultiSun or report this.";
        private static readonly (int Id, int Members)[] Hosts = { (2, 3), (5, 2) };
        private static readonly SunProviderId Id = new SunProviderId { Guid = "dsp.multisun", Name = "MultiSun", Version = "0.1.0", Revision = 1 };

        public static void Register(Action<string, Action> run)
        {
            run("sun run turns a provider exception into a refusal and discards", ProviderThrows);
            run("sun run discards when validation fails after CreateSuns", ValidationFails);
            run("sun run refuses a missing or misnumbered sun", MisnumberedSun);
            run("sun run with combat refuses suns without hive orbits; peace passes", HiveOrbits);
            run("sun run stores on a new game and refuses a changed span on load", StoreAndCompare);
            run("sidecar keeps the sun mapping outside the contract hashes", Sidecar);
            run("wide contract JSON has no wideProvider", NoWideProvider);
        }

        private sealed class Fake : ISunProvider
        {
            public Func<GalaxyData, SunSpan[]> Make;
            public int Discards;
            public bool Combat;
            public IReadOnlyList<SunSpan> CreateSuns(GalaxyData galaxy, IReadOnlyList<int> wideHostIds) => Make(galaxy);
            public void Discard(GalaxyData galaxy) => Discards++;
        }

        private static GalaxyData Galaxy() => new GalaxyData { starCount = 80, stars = new StarData[80] };

        // Appends 5 stars as the spans say, first = 81 + shift, each with hive orbits unless asked otherwise.
        private static SunSpan[] Append(GalaxyData galaxy, int shift = 0, bool orbits = true, int idOffset = 0)
        {
            Array.Resize(ref galaxy.stars, 85);
            for (int i = 0; i < 5; i++)
            {
                var star = new StarData { id = 81 + i + idOffset, index = 80 + i, maxHiveCount = 2, initialHiveCount = 1 };
                star.hiveAstroOrbits = new AstroOrbitData[StarData.kMaxDFHiveOrbit];
                for (int o = 0; o < star.hiveAstroOrbits.Length; o++)
                    star.hiveAstroOrbits[o] = new AstroOrbitData { orbitRadius = orbits ? 1f : 0f };
                galaxy.stars[80 + i] = star;
            }
            galaxy.starCount = 85;
            return new[] { new SunSpan(2, 81 + shift, 3), new SunSpan(5, 84 + shift, 2) };
        }

        private static string Refusal(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException e)
            {
                if (e.Stage != "Sun provider" || e.DataPath != "sunProvider") throw new InvalidOperationException(e.Message);
                return e.Reason;
            }
            throw new InvalidOperationException("expected a refusal");
        }

        private static void Equal(string expected, string actual)
        {
            if (expected != actual) throw new InvalidOperationException("expected: " + expected + "\nactual:   " + actual);
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }

        private static void ProviderThrows()
        {
            var fake = new Fake { Make = g => throw new InvalidOperationException("no room") };
            Equal("MultiSun could not create the suns: no room.",
                Refusal(() => SunProviderRun.Run(fake, Id, Galaxy(), Hosts, false)));
            Check(fake.Discards == 1, "the provider is discarded");
        }

        private static void ValidationFails()
        {
            var fake = new Fake { Make = g => { Append(g); return new[] { new SunSpan(2, 81, 3) }; } };
            Equal("MultiSun made no suns for the wide system at star 5." + Update,
                Refusal(() => SunProviderRun.Run(fake, Id, Galaxy(), Hosts, false)));
            Check(fake.Discards == 1, "the provider is discarded");
        }

        private static void MisnumberedSun()
        {
            var fake = new Fake { Make = g => Append(g, idOffset: 1) };
            Equal("Star 81, a sun of star 2, is missing or numbered 82." + Update,
                Refusal(() => SunProviderRun.Run(fake, Id, Galaxy(), Hosts, false)));
            var gap = new Fake { Make = g => { SunSpan[] spans = Append(g); g.stars[82] = null; return spans; } };
            Equal("Star 83, a sun of star 2, is missing or numbered 0." + Update,
                Refusal(() => SunProviderRun.Run(gap, Id, Galaxy(), Hosts, false)));
            Check(fake.Discards == 1 && gap.Discards == 1, "both are discarded");
        }

        private static void HiveOrbits()
        {
            var bare = new Fake { Make = g => Append(g, orbits: false) };
            Equal("Sun 81 of star 2 has no valid Dark Fog hive orbits." + Update,
                Refusal(() => SunProviderRun.Run(bare, Id, Galaxy(), Hosts, true)));
            Check(SunProviderRun.Run(bare, Id, Galaxy(), Hosts, false) != null, "peace needs no hive orbits");
            var good = new Fake { Make = g => Append(g) };
            Check(SunProviderRun.Run(good, Id, Galaxy(), Hosts, true) != null && good.Discards == 0, "valid orbits pass");
            var noRoom = new Fake
            {
                Make = g =>
                {
                    SunSpan[] spans = Append(g);
                    foreach (StarData star in g.stars.Skip(80)) { star.maxHiveCount = 0; star.initialHiveCount = 0; }
                    return spans;
                }
            };
            Check(SunProviderRun.Run(noRoom, Id, Galaxy(), Hosts, true) != null, "a sun with no hive room is legal");
        }

        private static void StoreAndCompare()
        {
            var fake = new Fake { Make = g => Append(g) };
            SunMapping stored = SunProviderRun.Resolve(fake, Id, Galaxy(), Hosts, false, null, load: false);
            Equal("2:81+3,5:84+2", stored.ToString());
            Check(SunProviderRun.Resolve(fake, Id, Galaxy(), Hosts, false, stored, load: true).ToString() == stored.ToString(), "same spans load");
            var other = new SunMapping { Provider = Id, Spans = new[] { new SunSpan(2, 82, 3), new SunSpan(5, 85, 2) } };
            string reason = Refusal(() => SunProviderRun.Resolve(fake, Id, Galaxy(), Hosts, false, other, load: true));
            Equal("The suns of star 2 are stars 82-84 in this save, but MultiSun 0.1.0 made 81-83. Install MultiSun 0.1.0 to load the save.", reason);
            Check(fake.Discards == 1, "a changed span discards");
            Check(SunProviderRun.Run(null, null, Galaxy(), new (int, int)[0], false) == null, "no provider and no hosts");
        }

        private static void Sidecar()
        {
            P4PersistenceTests.WithSave((path, hash, length) =>
            {
                P2Contract contract = P4PersistenceTests.Contract(P4PersistenceTests.Settings());
                string plain = SaveMetadataStore.Serialize(contract, hash, length, "1");
                contract.Suns = new SunMapping { Provider = Id, Spans = new[] { new SunSpan(2, 81, 3), new SunSpan(5, 84, 2) } };
                string withSuns = SaveMetadataStore.Serialize(contract, hash, length, "1");
                JsonValue doc = JsonValue.Parse(withSuns);
                Check(doc.Has("sunProvider") && !JsonValue.Parse(plain).Has("sunProvider"), "the block is written only with a mapping");
                Check(doc.Get("contractSha256").AsString() == JsonValue.Parse(plain).Get("contractSha256").AsString() &&
                    doc.Get("inputFingerprint").AsString() == JsonValue.Parse(plain).Get("inputFingerprint").AsString(), "hashes ignore the record");
                string sidecar = SaveMetadataStore.SidecarPath(path);
                File.WriteAllText(sidecar, withSuns);
                SidecarLoadResult loaded = SaveMetadataStore.Load(path, hash);
                Check(loaded.Error == null && loaded.Contract.Suns.ToString() == "2:81+3,5:84+2" && loaded.Contract.Suns.Provider.Revision == 1,
                    "the record round-trips");
                File.WriteAllText(sidecar, withSuns.Replace("\"first\": 84", "\"first\": 0"));
                Check(SaveMetadataStore.Load(path, hash).Error?.Contains("contract is invalid") == true, "a malformed record fails Load");
                File.WriteAllText(sidecar, plain);
                Check(SaveMetadataStore.Load(path, hash).Contract.Suns == null, "no record, no mapping");
            });
        }

        private static void NoWideProvider()
        {
            P2Contract contract = P4PersistenceTests.Contract(P4PersistenceTests.Settings(2));
            contract.Master.UsesWideSystems = true;
            JsonValue doc = JsonValue.Parse(P2ContractJson.ToCanonicalJson(contract));
            Check(doc.Has("wideLayout") && !doc.Has("wideProvider"), "wideLayout alone marks a wide contract");
        }
    }
}
