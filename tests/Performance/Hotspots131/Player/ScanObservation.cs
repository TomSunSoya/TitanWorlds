using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using TitanWorlds.Diagnostics;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.Native;
using TitanWorlds.Persistence;

namespace TitanWorlds.Bench
{
    // Link into the separate, guarded Player test assembly only. The caller owns
    // the private read, saved descriptor and detached replay, and disposes all three.
    internal static class ScanObservation
    {
        private static string Digest(byte[] data) => SnapshotJson.ToHex(SaveFileHash.Compute(data));

        internal static int[] Select(P2Contract world)
        {
            // One rocky body per radius and a further five 5x bodies, in native ID order
            // within each group. Locked systems are only examined on an unloaded copy.
            return world.Stars.SelectMany(star => star.Bodies.Where(b => !b.Gas)
                    .Select(b => new { id = (star.Index + 1) * 100 + b.Index + 1, b.ActualRadius }))
                .GroupBy(p => p.ActualRadius).OrderBy(group => group.Key)
                .SelectMany(group => group.Take(group.Key == 1000 ? 6 : 1)).Select(p => p.id).ToArray();
        }

        private static string Raw(PlanetData original, GameDesc descriptor)
        {
            PlanetData copy = PlanetData.GetUnloadedCopy(original);
            try
            {
                UpgradeScanPatches.Regenerate(copy, descriptor);
                var data = copy.data;
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream);
                writer.Write(data.heightData.Length);
                foreach (ushort h in data.heightData) writer.Write(h);
                writer.Write(data.biomoData.Length);
                writer.Write(data.biomoData);
                writer.Write(data.veinCursor);
                for (int i = 1; i < data.veinCursor; i++) data.veinPool[i].Export(writer);
                writer.Write(data.vegeCursor);
                for (int i = 1; i < data.vegeCursor; i++) data.vegePool[i].Export(writer);
                writer.Flush();
                return Digest(stream.ToArray());
            }
            finally { PlanetData.ReleaseCopy(copy); }
        }

        internal static IEnumerator Run(P2Contract world, GalaxyData replay, GameDesc descriptor,
            string output, bool qualify)
        {
            if (replay == null || replay == GameMain.galaxy || !Directory.Exists(output))
                throw new InvalidOperationException("Expected an isolated replay and output directory.");
            int[] ids = Select(world);
            using var patches = UpgradeScanPatches.Install();
            using var results = new StreamWriter(Path.Combine(output, "scans.tsv"));
            results.WriteLine("phase\tseed\tplanet\talgorithm\ttheme\tradius\tbytes\tms\tallocated\tscanHash\trawHash");
            NativeAccel.EnsureInitialized();
            NativeAccel.ResetCounters();
            bool warmed = false;
            foreach (int id in ids.Prepend(ids.First()))
            {
                var p = replay.PlanetById(id);
                var rule = world.Stars[id / 100 - 1].Bodies[id % 100 - 1];
                if (p.factory != null || p.data != null || p.scanning || p.realRadius != rule.ActualRadius)
                    throw new InvalidOperationException("Non-detached body or changed radius.");
                bool warm = !warmed;
                warmed = true;
                long initial = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                byte[] data = ScanRebuilder.Rebuild(p, rule, descriptor);
                long elapsed = Stopwatch.GetTimestamp() - start;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - initial;
                string raw = qualify ? Raw(p, descriptor) : "-";
                string phase = warm ? "warmup" : qualify ? "qualification" : "measurement";
                results.WriteLine(string.Join("\t", phase, world.Input.Seed, id, p.algoId, p.theme,
                    (int)p.realRadius, data.Length, (elapsed * 1000d / Stopwatch.Frequency).ToString("F6", CultureInfo.InvariantCulture),
                    allocated, Digest(data), raw));
                results.Flush();
                if (warm) NativeAccel.ResetCounters();
                yield return null;
            }
            using (var nativeOut = new StreamWriter(Path.Combine(output, "native.tsv")))
            {
                nativeOut.WriteLine("backend\treason\tveinEnabled\tterrainEnabled\tveinHits\tveinFallbacks\tterrainHits\tterrainFallbacks\talgo1\talgo2\talgo4\talgo8");
                nativeOut.WriteLine(string.Join("\t",
                    NativeAccel.BackendLabel,
                    NativeAccel.FallbackReason ?? "unknown",
                    NativeAccel.VeinEnabled ? "1" : "0",
                    NativeAccel.TerrainEnabled ? "1" : "0",
                    Interlocked.Read(ref NativeAccel.VeinNativeCalls),
                    Interlocked.Read(ref NativeAccel.VeinFallbackCalls),
                    Interlocked.Read(ref NativeAccel.TerrainNativeHits),
                    Interlocked.Read(ref NativeAccel.TerrainFallbackHits),
                    Interlocked.Read(ref NativeAccel.TerrainAlgoHits[1]),
                    Interlocked.Read(ref NativeAccel.TerrainAlgoHits[2]),
                    Interlocked.Read(ref NativeAccel.TerrainAlgoHits[4]),
                    Interlocked.Read(ref NativeAccel.TerrainAlgoHits[8])));
            }
            patches.Verify();
        }
    }
}
