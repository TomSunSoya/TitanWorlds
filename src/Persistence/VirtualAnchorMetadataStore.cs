using System;
using System.IO;
using System.Text;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Persistence
{
    /// <summary>P5 envelope shares the existing transactional .dsv/.twmeta pair and autosave rotation.</summary>
    public static class VirtualAnchorMetadataStore
    {
        public const string SchemaName = "titanworlds-p5-virtual-anchor-savemeta";
        public const int SchemaVersion = 1;
        public const int MaximumLength = 65536;

        public static string Serialize(VirtualAnchorContract contract, string mainHash, long mainBytes, string pluginVersion)
        {
            if (contract == null) throw new InvalidOperationException("no virtual-anchor contract");
            contract.Validate();
            var doc = JsonValue.Object(null);
            doc.Add("schema", JsonValue.String(SchemaName));
            doc.Add("schemaVersion", JsonValue.Number(SchemaVersion));
            doc.Add("pluginVersion", JsonValue.String(pluginVersion));
            doc.Add("mainSaveSha256", JsonValue.String(mainHash));
            doc.Add("mainSaveBytes", JsonValue.Number(mainBytes));
            doc.Add("contract", contract.ToJson());
            return doc.ToStorageJson(true);
        }

        public static VirtualAnchorContract Parse(string raw, string expectedMainHash, long expectedMainBytes)
        {
            if (raw == null || raw.Length > MaximumLength) throw Invalid("the metadata is missing or too large.");
            JsonValue doc = JsonValue.Parse(raw, 8);
            VirtualAnchorContract.RequireFields(doc, "schema", "schemaVersion", "pluginVersion", "mainSaveSha256", "mainSaveBytes", "contract");
            if (doc.Get("schema").AsString() != SchemaName || doc.Get("schemaVersion").AsInt() != SchemaVersion)
                throw Invalid("unsupported virtual-anchor save metadata version.");
            if (doc.Get("mainSaveSha256").AsString() != expectedMainHash || doc.Get("mainSaveBytes").AsLong() != expectedMainBytes)
                throw Invalid("the virtual-anchor metadata does not belong to this exact main save.");
            doc.Get("pluginVersion").AsString();
            return VirtualAnchorContract.FromJson(doc.Get("contract"));
        }

        public static VirtualAnchorContract Load(string mainPath)
        {
            string path = SaveMetadataStore.SidecarPath(mainPath);
            if (!File.Exists(mainPath) || !File.Exists(path))
                throw Invalid("the virtual-anchor save requires its matching .twmeta file. Restore the pair from a backup.");
            if (new FileInfo(path).Length > MaximumLength * 4L) throw Invalid("the virtual-anchor metadata is too large.");
            return Parse(File.ReadAllText(path, Encoding.UTF8), SaveMetadataStore.HashFile(mainPath), new FileInfo(mainPath).Length);
        }

        private static TitanWorldsGenerationException Invalid(string reason)
        { return new TitanWorldsGenerationException("Persistence", "save", reason); }
    }
}
