using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    internal static class SaveReadbackTests
    {
        // A legal orbital period whose decimal form is parsed one ULP low by
        // both Unity Mono builds. Test the entire transaction as well as JSON.
        private const long PeriodBits = 0x408E366F291E5C62L; // v9 Master, seed 4645, planet 311
        private const long OtherPeriodBits = 0x40D4EDC0D746A353L;

        internal static void Register(Action<string, Action> run)
        {
            run("orbital period survives both envelope versions and a culture change", Period);
            run("a modified world cannot overwrite a verified save", StaleWorld);
            run("strict JSON integer reads preserve limits, decimals and exponent syntax", Numbers);
            run("paired metadata checks agree with the two original full encodings", Digests);
            run("a virtual anchor must still belong to this exact main save", Anchor);
            run("Unity Mono can instrument the public metadata reader", MetadataReader);
        }

        private static void MetadataReader()
        {
            var reader = typeof(SaveMetadataStore).GetMethod(nameof(SaveMetadataStore.Load),
                new[] { typeof(string), typeof(string) });
            Check(reader != null, "missing save metadata reader");
            foreach (var clause in reader.GetMethodBody().ExceptionHandlingClauses)
                Check(clause.Flags != ExceptionHandlingClauseOptions.Filter,
                    "HarmonyX on Unity Mono cannot re-emit a filtered catch in SaveMetadataStore.Load");
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        private static void WithSlot(Action<string> test)
        {
            string folder = Path.Combine(Path.GetTempPath(), "tw-readback-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try { test(Path.Combine(folder, "sample.dsv")); }
            finally
            {
                foreach (string file in Directory.EnumerateFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
        }

        private static P2Contract World()
        {
            var world = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
            world.Stars[0].Bodies[0].OrbitalPeriodSeconds = BitConverter.Int64BitsToDouble(PeriodBits);
            world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
            world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
            return world;
        }

        private static void Period()
        {
            CultureInfo saved = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                foreach (long bits in new[] { PeriodBits - 1, PeriodBits, PeriodBits + 1, OtherPeriodBits })
                {
                    string text = JsonValue.Number(BitConverter.Int64BitsToDouble(bits)).ToStorageJson();
                    Check(BitConverter.DoubleToInt64Bits(JsonValue.Parse(text).AsDouble()) == bits,
                        "adjacent orbital periods must stay distinct");
                }
                WithSlot(main =>
                {
                    P2Contract world = World();
                    foreach (bool scaled in new[] { false, true })
                    {
                        var tx = SaveTransaction.Begin(main, true);
                        Check(tx.Prepared, "missing transaction");
                        tx.HasScaledFactory = scaled;
                        File.WriteAllText(main, "native main " + scaled);
                        Check(tx.Commit(world, "1.1.5", out string error), error);
                        var result = SaveMetadataStore.Load(main, SaveMetadataStore.HashFile(main));
                        Check(result.Contract != null && result.LegacyBuildPlane != scaled, result.Error);
                        Check(result.Contract.InputFingerprint == world.InputFingerprint &&
                            result.Contract.ContractSha256 == world.ContractSha256 &&
                            BitConverter.DoubleToInt64Bits(result.Contract.Stars[0].Bodies[0].OrbitalPeriodSeconds) == PeriodBits,
                            "round-trip changed the committed contract");
                    }
                });
            }
            finally { CultureInfo.CurrentCulture = saved; }
        }

        private static void Digests()
        {
            var world = World();
            foreach (var contract in new[] { world, SizeMultiplierTests.CreateContract(
                P2Profile.CreateNewGeneration(), true, true) })
            {
                foreach (var text in new[] { "", "escaped quote \" and braces { }", "中文\n荧光" })
                {
                    contract.GameVersion = text;
                    P2ContractJson.ComputeStoredDigests(contract, out string fingerprint, out string hash);
                    Check(fingerprint == P2ContractJson.ComputeInputFingerprint(contract)
                        && hash == P2ContractJson.ComputeContractSha256(contract),
                        "canonical field order changed");
                }
            }
        }

        private static void StaleWorld()
        {
            WithSlot(main =>
            {
                var world = World();
                var tx = SaveTransaction.Begin(main, true);
                File.WriteAllText(main, "old");
                Check(tx.Commit(world, "1.1.5", out string error), error);
                string side = SaveMetadataStore.SidecarPath(main);
                string oldContent = File.ReadAllText(side);
                world.Stars[0].Bodies[0].OrbitalPeriodSeconds += 1;
                tx = SaveTransaction.Begin(main, true);
                File.WriteAllText(main, "new");
                Check(!tx.Commit(world, "1.1.5", out _) && tx.LastRollbackSucceeded &&
                      File.ReadAllText(main) == "old" && File.ReadAllText(side) == oldContent,
                      "mutated contract was saved or backups were lost");
            });
        }

        private static void Numbers()
        {
            foreach (string s in new[] { "0", "-0", "42", "-18", "2147483648", "-2147483648",
                "999999999999999", "1000000000000000", "2.5", "-1.2E+3", "5e-6", "-2e1" })
            {
                double expected = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
                double actual = JsonValue.Parse("[" + s + "]").Items[0].AsDouble();
                Check(BitConverter.DoubleToInt64Bits(actual) == BitConverter.DoubleToInt64Bits(expected),
                    "unexpected number " + s);
            }
            foreach (string invalid in new[] { "-", "+1", "01", "-01", "1.", "2e", "2E+", "1x", "--1" })
            {
                try { JsonValue.Parse(invalid); }
                catch (FormatException) { continue; }
                throw new InvalidOperationException("invalid number was accepted " + invalid);
            }
        }

        private static void Anchor()
        {
            WithSlot(main =>
            {
                var anchor = VirtualAnchorContract.Create(P5CoreTests.Snapshot(), new string('a', 64), "0.10.35.29151");
                var tx = SaveTransaction.Begin(main, true);
                tx.VirtualAnchorContract = anchor;
                File.WriteAllText(main, "anchor");
                Check(tx.CommitMetadata((hash, size) =>
                    VirtualAnchorMetadataStore.Serialize(anchor, hash, size, "before"), out string error), error);
                tx = SaveTransaction.Begin(main, true);
                tx.VirtualAnchorContract = anchor;
                File.WriteAllText(main, "changed");
                Check(!tx.CommitMetadata((hash, size) =>
                    VirtualAnchorMetadataStore.Serialize(anchor, hash, size + 1, "bad"), out _) &&
                    tx.LastRollbackSucceeded && File.ReadAllText(main) == "anchor" &&
                    VirtualAnchorMetadataStore.Load(main) != null, "virtual-anchor overwrite was not rolled back");
            });
        }
    }
}
