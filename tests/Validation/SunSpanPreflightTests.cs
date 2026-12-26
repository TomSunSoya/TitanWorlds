using System;
using System.IO;
using System.Linq;
using TitanWorlds.Api;
using TitanWorlds.Validation;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using Sync = TitanWorlds.Persistence.HostWorldSync;

namespace TitanWorlds.ValidationTests
{
    /// <summary>A saved sun mapping that is malformed is refused before the provider runs, on save load and on a Nebula join.</summary>
    internal static class SunSpanPreflightTests
    {
        public static void Register(Action<string, Action> run)
        {
            run("saved malformed sun spans refuse the load before the provider", P5DysonUiTests.WithReferences(SaveLoad));
            run("nebula import of malformed sun spans is unsupported before the provider", P5DysonUiTests.WithReferences(NebulaImport));
        }

        // Spans of the world's wide hosts one after the other behind the generated stars, the first one moved by shift.
        private static SunMapping Mapping(P2Contract world, int shift)
        {
            var hosts = world.WideHosts();
            int next = world.Stars.Length + 1;
            var spans = new SunSpan[hosts.Length];
            for (int i = 0; i < hosts.Length; i++)
            {
                spans[i] = new SunSpan(hosts[i].Id, next + (i == 0 ? shift : 0), hosts[i].Members.Length);
                next += hosts[i].Members.Length;
            }
            return new SunMapping { Provider = WideSystems.Provider, Spans = spans };
        }

        private static void Refused(string how)
        {
            var provider = new SunProviderRunTests.Fake { Make = g => throw new InvalidOperationException("must not be called") };
            SunProviderRunTests.WithProvider(provider, () => Refused(CensusSpreadTests.Generate().World, how, provider));
        }

        private static void Refused(P2Contract world, string how, SunProviderRunTests.Fake provider)
        {
            bool central = TitanWorldsPlugin.CentralPhysicsAvailable;
            TitanWorldsPlugin.SetCentralCompatibility(true, "environment-damage", "");
            try
            {
                Check(world.UsesWideSystems && world.WideHosts().Length > 1, "the fixture has wide hosts");
                Check(SunMapping.SpanReason(WideSystems.Provider.Name, world.WideHosts().Select(h => (h.Id, h.Members.Length)).ToArray(),
                    world.Stars.Length, world.Stars.Length + world.WideHosts().Sum(h => h.Members.Length), Mapping(world, 0).Spans) == null,
                    "the unshifted mapping is well formed");
                world.Suns = Mapping(world, 0);
                P2Runtime.RequireAdoptable(world);
                Check(provider.Calls == 0, "a good mapping passes the preflight alone");
                world.Suns = Mapping(world, 1);
                if (how == "save") SaveLoad(world, provider);
                else NebulaImport(world, provider);
            }
            finally { TitanWorldsPlugin.SetCentralCompatibility(central, "", ""); }
        }

        private static void SaveLoad() => HostWorldSyncTests.Verified(() => Refused("save"));

        private static void NebulaImport() => HostWorldSyncTests.Verified(() => Refused("nebula"));

        private static void SaveLoad(P2Contract world, SunProviderRunTests.Fake provider)
        {
            string path = Path.Combine(Path.GetTempPath(), "titanworlds-suns-" + Guid.NewGuid().ToString("N") + ".dsv");
            try
            {
                File.WriteAllText(path, "synthetic main-save bytes");
                string hash = SaveMetadataStore.HashFile(path);
                SaveMetadataStore.WriteAtomic(SaveMetadataStore.SidecarPath(path),
                    SaveMetadataStore.Serialize(world, hash, new FileInfo(path).Length, "offline"));
                SidecarLoadResult loaded = SaveMetadataStore.Load(path, hash);
                Check(loaded.Contract != null && loaded.Error == null, "the sidecar loads: " + loaded.Error);
                var e = Throws(() => P2Runtime.RequireAdoptable(loaded.Contract));
                Check(e.Reason == SunMapping.MappingMismatch, "refused with the mapping reason: " + e.Reason);
                Check(provider.Calls == 0, "the provider never ran");
            }
            finally
            {
                File.Delete(SaveMetadataStore.SidecarPath(path));
                File.Delete(path);
            }
        }

        private static void NebulaImport(P2Contract world, SunProviderRunTests.Fake provider)
        {
            try
            {
                Sync.Import(HostWorldSyncTests.RoundTrip(Sync.FromContract(world)));
                Check(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason == SunMapping.MappingMismatch,
                    "unsupported with the mapping reason: " + Sync.Current.Kind + " " + Sync.Current.Reason);
                Check(provider.Calls == 0, "the provider never ran");
            }
            finally { Sync.Clear(); }
        }

        private static TitanWorldsGenerationException Throws(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException e) { return e; }
            throw new InvalidOperationException("expected a refusal");
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }
    }
}
