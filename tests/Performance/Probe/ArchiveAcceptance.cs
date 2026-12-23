using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TitanWorlds.Diagnostics;
using TitanWorlds.Persistence;

namespace TitanWorlds.Performance
{
    internal sealed partial class PerformanceProbePlugin
    {
        private int expectedSeed = 24681357;
        private bool anchorFixture;
        private string archiveHash, archiveSideHash, archiveContract, archiveAction;
        private bool archivePeace;

        // The normal measurement path always uses its original seed. This is
        // restricted to a separately hash-bound, non-timing archive fixture.
        private void PrepareArchive(string line)
        {
            string[] parts = (line ?? "").Split('|');
            if (parts.Length != 4 || parts[0] != "acceptance=archive" ||
                !new[] { "save", "rollback", "read" }.Contains(parts[3]))
                throw new InvalidDataException("Expected archive identity and operation");
            archiveAction = parts[3];
            string path = GameSave.SavePath(cfg.Slot);
            string side = SaveMetadataStore.SidecarPath(path);
            archiveHash = HashFile(path);
            archiveSideHash = HashFile(side);
            Check(parts[1] == archiveHash && parts[2] == archiveSideHash, "input pair bound to archive spec");
            var doc = JsonValue.Parse(File.ReadAllText(side));
            anchorFixture = doc.Get("schema").AsString() == VirtualAnchorMetadataStore.SchemaName;
            if (anchorFixture)
            {
                var a = VirtualAnchorMetadataStore.Load(path);
                archiveContract = a.ContractSha256;
                expectedSeed = a.Input.Seed;
                archivePeace = a.Input.IsPeaceMode;
            }
            else
            {
                var info = SaveMetadataStore.Load(path, archiveHash);
                Check(info.Contract != null && info.MainSaveBytes == new FileInfo(path).Length,
                    "valid expanded archive", info.Error);
                archiveContract = info.Contract.ContractSha256;
                expectedSeed = info.Contract.Input.Seed;
                archivePeace = info.Contract.Input.IsPeaceMode;
            }
            Check(archiveContract.Length == 64 && doc.Get("contract").Get("contractSha256").AsString() == archiveContract,
                "original contract bound to archive");
            Record("archiveInput", new { archiveHash, archiveSideHash, archiveContract, archiveAction, anchorFixture,
                archivePeace, plugin = doc.Get("pluginVersion").AsString(), schema = doc.Get("schemaVersion").AsInt() });
        }

        private static string Geometry()
        {
            using (var memory = new MemoryStream())
            using (var writer = new BinaryWriter(memory, Encoding.UTF8, true))
            using (var hash = SHA256.Create())
            {
                var game = GameMain.data.gameDesc;
                writer.Write(game.galaxyAlgo);
                writer.Write(game.galaxySeed);
                writer.Write(game.resourceMultiplier);
                writer.Write(game.isPeaceMode);
                foreach (StarData s in GameMain.galaxy.stars)
                {
                    writer.Write(s.id);
                    writer.Write((int)s.type);
                    writer.Write(s.radius);
                    writer.Write(s.planetCount);
                    foreach (PlanetData p in s.planets)
                    {
                        writer.Write(p.id);
                        writer.Write(p.seed);
                        writer.Write(p.orbitAround);
                        writer.Write(p.orbitIndex);
                        writer.Write(p.orbitRadius);
                        writer.Write(p.radius);
                        writer.Write(p.scale);
                        writer.Write((int)p.type);
                        writer.Write(p.theme);
                    }
                }
                writer.Flush();
                return BitConverter.ToString(hash.ComputeHash(memory.ToArray())).Replace("-", "").ToLowerInvariant();
            }
        }

        private IEnumerator ArchiveAcceptance()
        {
            long tick = GameMain.gameTick;
            double limit = Now + 60;
            string geometry = Geometry();
            var snapshot = CompatibilityReport.BuildSnapshot();
            Check(snapshot.WorldKey == (anchorFixture ? "vanilla" : "expanded"), "expected eligibility in restored archive");
            Check(GameMain.data.gameDesc.isPeaceMode == archivePeace, "original peace/combat setting");
            while (GameMain.gameTick < tick + 300)
            {
                if (Now > limit) throw new TimeoutException("archive simulation");
                yield return null;
            }
            Check(geometry == Geometry(), "stable world geometry");
            if (cfg.Slot == "period" + cfg.Build)
            {
                Check(archiveAction == "read" && expectedSeed == 4645, "period cold-read mode");
                var file = GameSave.SavePath(cfg.Slot);
                RecordPeriod("coldPeriod", SaveMetadataStore.Load(file, archiveHash).Contract, archiveHash, archiveSideHash);
            }
            Record("archiveRuntime", new
            {
                tick, end = GameMain.gameTick, geometry, stars = GameMain.galaxy.starCount,
                bodies = GameMain.galaxy.stars.Sum(s => s.planetCount), GameMain.data.gameDesc.galaxyAlgo,
                GameMain.data.gameDesc.resourceMultiplier, snapshot.WorldKey,
                summary = CompatibilityReport.BuildDiagnosticSummary(false)
            });
            if (archiveAction != "read")
            {
                Check(!string.IsNullOrEmpty(cfg.SaveSlot) && cfg.SaveSlot != cfg.Slot, "independent output slot");
                string main = GameSave.SavePath(cfg.SaveSlot), side = SaveMetadataStore.SidecarPath(main);
                Check(!File.Exists(main) && !File.Exists(side), "empty output slot");
                double start = Now;
                bool saved = GameSave.SaveCurrentGame(cfg.SaveSlot);
                double seconds = Now - start;
                Check(saved && File.Exists(side) && File.Exists(main), "archive save as");
                string a = HashFile(main), b = HashFile(side);
                string contract = anchorFixture ? VirtualAnchorMetadataStore.Load(main).ContractSha256 :
                    SaveMetadataStore.Load(main, a).Contract?.ContractSha256;
                Check(archiveContract == contract, "archive retains exact contract on save");
                var doc = JsonValue.Parse(File.ReadAllText(side));
                Check(doc.Get("pluginVersion").AsString() == cfg.ExpectedProductVersion &&
                    doc.Get("mainSaveBytes").AsLong() == new FileInfo(main).Length &&
                    doc.Get("mainSaveSha256").AsString() == a, "new metadata with expected writer and file");
                Record("archiveOutput", new { a, b, contract, seconds, bytes = new FileInfo(main).Length,
                    schema = doc.Get("schemaVersion").AsInt() });
                if (archiveAction == "rollback")
                {
                    Check(!anchorFixture, "rollback fixture is an expanded world");
                    bool mismatched = SaveMetadataStore.Load(main, archiveHash).Contract == null;
                    Check(a != archiveHash && mismatched, "reject old main paired with new metadata");
                    string obstacle = side + ".tmp";
                    Check(!Directory.Exists(obstacle) && !File.Exists(obstacle), "unoccupied fixture path");
                    Directory.CreateDirectory(obstacle);
                    bool accepted;
                    try
                    {
                        for (int step = 0; step < 30; step++) yield return null;
                        accepted = GameSave.SaveCurrentGame(cfg.SaveSlot);
                    }
                    finally { Directory.Delete(obstacle, false); }
                    bool exactPair = HashFile(main) == a && HashFile(side) == b;
                    Check(!accepted && exactPair, "failed metadata replacement restores previous pair byte for byte");
                    Check(!Directory.GetFiles(Path.GetDirectoryName(main), Path.GetFileName(main) + ".twsavebak.*").Any(),
                        "completed rollback leaves no pending backup");
                    Record("archiveFailure", new { mismatched, accepted, exactPair });
                }
            }
            string original = GameSave.SavePath(cfg.Slot);
            Check(HashFile(original) == archiveHash && HashFile(SaveMetadataStore.SidecarPath(original)) == archiveSideHash,
                "immutable input archive pair");
            CheckWorldAudit();
        }
    }
}
