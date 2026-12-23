using System;
using System.IO;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    internal static partial class Program
    {
        private static void SaveRoundTripIntegrity()
        {
            // The first value is the period of body 1513, seed 20, on both tested
            // x64 Unity Mono builds. The second is body 311 in an unedited seed
            // 4645 galaxy. Mono's "R" strings can parse to adjacent doubles.
            foreach (long bits in new[] { 0x40D4EDC0D746A353L, 0x408E366F291E5C62L,
                0x3FE26E7E62DC6E2BL, 0x3F7A3EDA4FE2E06CL })
            {
                var number = JsonValue.Number(BitConverter.Int64BitsToDouble(bits));
                var doc = JsonValue.Object(null).Add("a", JsonValue.Array(null));
                doc.Get("a").Items.Add(number);
                Assert(doc.ToJson() == doc.ToVerifiedCanonicalJson(), "generation hash spelling changed");
                Assert(!number.SameValue(JsonValue.Number(BitConverter.Int64BitsToDouble(bits + 1))),
                    "contract comparison lost a one-ULP change");
                foreach (bool indent in new[] { false, true })
                {
                    var value = JsonValue.Parse(doc.ToStorageJson(indent)).Get("a").Items[0].AsDouble();
                    Assert(BitConverter.DoubleToInt64Bits(value) == bits, "save number changed on read");
                }
            }
            foreach (double invalid in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
            {
                bool rejected = false;
                try { JsonValue.Number(invalid).ToStorageJson(); }
                catch (FormatException) { rejected = true; }
                Assert(rejected, "non-finite save number accepted");
            }

            var world = MakeSaveContract();
            var nested = JsonValue.Parse("{\"x\":[null,true,\"embedded \\\"text\\\"\",1]}");
            var header = JsonValue.Object(null).Add("name", JsonValue.String("title\\\n"));
            var wrap = nested.PrepareStorageMember("data", out var parsed);
            string complete = wrap(header);
            Assert(nested.SameValue(parsed) && complete == header.Add("data", nested).ToStorageJson(true),
                "split storage altered member spelling or indentation");
            foreach (string different in new[] { "{\"x\":[null,false,\"a\",1]}", "{\"x\":[]}", "{\"y\":[]}", "false" })
                Assert(!nested.SameValue(JsonValue.Parse(different)), "changed nested contract accepted");
            Assert(world.ContractSha256 == P2ContractJson.ComputeNewWorldHash(world), "new world digest changed");
            string dir = TempDir();
            string main = Path.Combine(dir, "_autosave_tmp.dsv");
            string meta = SaveMetadataStore.SidecarPath(main);
            string mod = main + ".moddsv";
            try
            {
                var fresh = SaveTransaction.Begin(main, true, mod);
                fresh.Contract = world;
                File.WriteAllText(main, "new main");
                File.WriteAllText(mod, "new companion");
                Assert(!fresh.CommitMetadata((hash, bytes) => "{", out _) && fresh.LastRollbackSucceeded &&
                    !File.Exists(main) && !File.Exists(meta) && !File.Exists(mod), "invalid first save was retained");

                var save = SaveTransaction.Begin(main, true, mod);
                File.WriteAllText(main, "old main");
                File.WriteAllText(mod, "old companion");
                Assert(save.Commit(world, "test", out _), "failed valid save");
                string original = File.ReadAllText(meta);
                string hashBefore = SaveMetadataStore.HashFile(main);
                var other = MakeSaveContract();
                other.Input.Seed++;
                other.InputFingerprint = P2ContractJson.ComputeInputFingerprint(other);
                other.ContractSha256 = P2ContractJson.ComputeContractSha256(other);
                string Encode(string hash, long bytes) => SaveMetadataStore.Serialize(world, hash, bytes, "test");
                var prepared = new SaveMetadataStore.PreparedContract(world);
                var changed = SaveMetadataStore.Serialize(other, hashBefore, 8, "test");
                Assert(SaveMetadataStore.Parse(changed, hashBefore, 8).Contract != null &&
                    SaveMetadataStore.ParseForCommit(changed, hashBefore, 8, prepared).Error != null,
                    "prepared validation accepted an unrelated but well-formed payload");
                string bound = prepared.Finish(hashBefore, 8, "test", true);
                Assert(SaveMetadataStore.ParseForCommit(bound, hashBefore, 8, prepared).Error == null &&
                    SaveMetadataStore.ParseForCommit(bound, hashBefore, 9, prepared).Error != null &&
                    SaveMetadataStore.ParseForCommit(bound, new string('f', 64), 8, prepared).Error != null,
                    "prepared commit did not validate its final main file binding");
                foreach (var serialize in new Func<string, long, string>[]
                {
                    (h, n) => Encode(h, n + 1),
                    (h, n) => Encode(new string('0', 64), n),
                    (h, n) => Encode(h, n).Replace(world.InputFingerprint, new string('f', 64)),
                    (h, n) => Encode(h, n).Replace(world.ContractSha256, new string('e', 64)),
                    (h, n) => SaveMetadataStore.Serialize(other, h, n, "test"),
                    (h, n) => SaveMetadataStore.SerializeScaledFactory(world, h, n, "test")
                })
                {
                    var tx = SaveTransaction.Begin(main, true, mod);
                    tx.Contract = world;
                    File.WriteAllText(main, "new main");
                    File.WriteAllText(mod, "new companion");
                    Assert(tx.Prepared && !tx.CommitMetadata(serialize, out var error) && error != null &&
                        tx.LastRollbackSucceeded && !tx.Messages.Exists(m => m.Contains("TW_SAVE_METADATA_OK")),
                        "unreadable or unrelated save acknowledged");
                    Assert(SaveMetadataStore.HashFile(main) == hashBefore && File.ReadAllText(meta) == original &&
                        File.ReadAllText(mod) == "old companion" && SaveMetadataStore.Load(main, hashBefore).Error == null,
                        "failed overwrite lost the previous save");
                }
                foreach (var damaged in new[] { original.Substring(1), "!" + original.Substring(1) })
                {
                    bool rejected = false;
                    try { SaveTransaction.VerifyWrittenBytes(meta, damaged); }
                    catch (InvalidDataException) { rejected = true; }
                    Assert(rejected, "corrupt on-disk bytes accepted");
                }
                var invalid = SaveTransaction.Begin(main, true, mod);
                File.WriteAllBytes(main, new byte[SaveFileHash.BlockSize + 1]);
                File.WriteAllText(mod, "new");
                other.Input.Seed++;
                Assert(!invalid.Commit(other, "test", out _) && invalid.LastRollbackSucceeded &&
                    SaveMetadataStore.HashFile(main) == hashBefore && File.ReadAllText(meta) == original &&
                    File.ReadAllText(mod) == "old companion", "parallel commit did not restore all files");
                var scaled = SaveTransaction.Begin(main, true, mod);
                scaled.HasScaledFactory = true;
                var large = new byte[SaveFileHash.BlockSize];
                large[large.Length - 1] = 42;
                File.WriteAllBytes(main, large);
                Assert(scaled.Commit(world, "test", out _), "scaled commit");
                var loaded = SaveMetadataStore.Load(main, SaveMetadataStore.HashFile(main));
                Assert(loaded.Contract != null && loaded.Error == null && !loaded.LegacyBuildPlane &&
                    loaded.MainSaveBytes == large.Length && loaded.Contract.ContractSha256 == world.ContractSha256 &&
                    Directory.GetFiles(dir, "*.twsavebak.*").Length == 0, "scaled verified commit");
            }
            finally
            {
                foreach (string path in Directory.GetFiles(dir)) File.Delete(path);
                Directory.Delete(dir);
            }
        }
    }
}
