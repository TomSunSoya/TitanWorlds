#if RELEASE_COMPAT_HOST
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;

namespace TitanWorlds.ValidationTests
{
    // Exercise the actual serializers in an isolated non-Unity process. No Awake,
    // config, game startup, Steam calls or user save paths are involved.
    internal static class UpgradeCompanionChecks
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static Assembly Verify(string path, params string[] expected)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            string digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            if (!expected.Contains(digest)) throw new InvalidDataException("Unknown companion test binary.");
            return Assembly.LoadFrom(path);
        }

        internal static void Run(string dsp, string ux)
        {
            var container = Verify(dsp, "7B840504D750EFCA661703F8F9E9530BFC58BF18CBE6DD91840F3F77B73B9727");
            var plugin = Verify(ux, "F75376EC6F6EC9F1339B6515BF335B3265B43CD32696AF536D483A2B8CCF875A",
                "136BEA268C3FA3DBA801D0D4D4E95C8AECE61B87A17E604D9C33E01B0BFD8ADF");
            Type type = plugin.GetType("UXAssist.UXAssist", true);
            var instance = FormatterServices.GetUninitializedObject(type);
            var register = type.GetMethod("RegisterExporter", Static);
            void Exporter(string className, string name)
            {
                var export = plugin.GetType(className, true).GetMethod(name, Static);
                register.Invoke(null, new object[] { export.CreateDelegate(typeof(Action<BinaryWriter>)) });
            }
            Exporter("UXAssist.Patches.Factory.FactoryPatch", "Export");
            Exporter("UXAssist.Functions.UIFunctions", "ExportClusterUploadResults");
            var import = type.GetMethod("RegisterImporter", Static);
            void Importer(string className, string name)
            {
                var read = plugin.GetType(className, true).GetMethod(name, Static);
                import.Invoke(null, new object[] { read.CreateDelegate(typeof(Action<BinaryReader, ushort>)) });
            }
            Importer("UXAssist.Patches.Factory.FactoryPatch", "Import");
            Importer("UXAssist.Functions.UIFunctions", "ImportClusterUploadResults");
            var store = container.GetType("crecheng.DSPModSave.DSPModSavePlugin", true);
            var map = (IDictionary)store.GetField("allModData", Static).GetValue(null);
            var current = store.GetField("currentFileStream", Static);
            store.GetField("logger", Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("TW-Companion"));
            string emptyPath = Path.Combine(Path.GetTempPath(), "tw-empty-" + Guid.NewGuid().ToString("N") + ".moddsv");
            try
            {
                if (map.Count != 0) throw new InvalidDataException("Expected an empty record table.");
                using (var output = new FileStream(emptyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    store.GetMethod("SaveData", Static).Invoke(null, new object[] { output });
                byte[] empty = File.ReadAllBytes(emptyPath);
                TitanWorlds.Migration.UpgradeCompanion.Validate(empty);
                using (var input = File.OpenRead(emptyPath))
                {
                    current.SetValue(null, input);
                    try { store.GetMethod("LoadData", Static).Invoke(null, null); }
                    finally { current.SetValue(null, null); }
                }
                if (empty.Length != 51 || ((IDictionary)store.GetField("saveEntries", Static).GetValue(null)).Count != 0 ||
                    !empty.SequenceEqual(File.ReadAllBytes(emptyPath))) throw new InvalidDataException("Unexpected empty companion.");
                Console.WriteLine("PASS DSPModSave zero-entry export and import bytes=" + empty.Length);
            }
            finally { File.Delete(emptyPath); }
            var options = Activator.CreateInstance(container.GetType("crecheng.DSPModSave.ModSaveSettings", true), true);
            options.GetType().GetField("mod", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .SetValue(options, instance);
            map.Add("org.soardev.uxassist", options);
            var counters = (int[])plugin.GetType("UXAssist.Patches.Factory.BeltSignalPatch+BeltSignalsForBuyOut", true)
                .GetField("DarkFogItemsInVoid", Static).GetValue(null);
            for (int i = 0; i < 6; i++) counters[i] = i + 1;
            var history = plugin.GetType("UXAssist.Functions.UI.MilkyWayUI", true);
            var entries = (Array)history.GetField("_clusterUploadResults", Static).GetValue(null);
            object entry = entries.GetValue(0);
            entry.GetType().GetField("UploadTime").SetValue(entry, new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            entry.GetType().GetField("RequestTime").SetValue(entry, 1.25f);
            entries.SetValue(entry, 0);
            history.GetField("_clusterUploadResultsCount", Static).SetValue(null, 1);
            string path = Path.Combine(Path.GetTempPath(), "tw-ux-companion-" + Guid.NewGuid().ToString("N") + ".moddsv");
            try
            {
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    store.GetMethod("SaveData", Static).Invoke(null, new object[] { output });
                byte[] raw = File.ReadAllBytes(path);
                TitanWorlds.Migration.UpgradeCompanion.Validate(raw);
                if (raw.Length != 138 || BitConverter.ToInt32(raw, 90) != 1 || BitConverter.ToInt32(raw, 110) != 6 ||
                    BitConverter.ToInt32(raw, 114) != 1 || BitConverter.ToSingle(raw, 134) != 1.25f)
                    throw new InvalidDataException("The UXAssist record layout changed.");
                Array.Clear(counters, 0, counters.Length);
                Array.Clear(entries, 0, entries.Length);
                history.GetField("_clusterUploadResultsCount", Static).SetValue(null, 0);
                var loadOrder = options.GetType().GetField("loadOrder", BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic).GetValue(options);
                using (var input = File.OpenRead(path))
                {
                    current.SetValue(null, input);
                    try
                    {
                        store.GetMethod("LoadData", Static).Invoke(null, null);
                        store.GetMethod("CallImports", Static).Invoke(null, new[] { loadOrder });
                    }
                    finally { current.SetValue(null, null); }
                }
                if (!counters.Take(6).SequenceEqual(Enumerable.Range(1, 6)) ||
                    !entry.Equals(entries.GetValue(0)) || (int)history.GetField("_clusterUploadResultsCount", Static).GetValue(null) != 1 ||
                    !raw.SequenceEqual(File.ReadAllBytes(path)))
                    throw new InvalidDataException("The original companion reader did not restore the saved values.");
                Console.WriteLine("PASS DSPModSave export and import with UXAssist " + plugin.GetName().Version +
                    " bytes=" + raw.Length + " digest=" + TitanWorlds.Migration.UpgradeCompanion.Hash(raw));
            }
            finally { File.Delete(path); }
        }
    }
}
#endif
