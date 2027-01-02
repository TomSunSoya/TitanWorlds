using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TitanWorlds.Plugin;

namespace TitanWorlds.Native
{
    /// <summary>
    /// Safe loader, ABI v4 handshake, CPU capability verification, per-kernel ISA
    /// dispatch, sentinel self-tests, optional thread-pool lifecycle, and diagnostic
    /// state for TitanWorlds.Native.dll (Windows x64).
    /// Hot paths read only published fields without locks, reflection or logging.
    /// </summary>
    internal static class NativeAccel
    {
        internal const uint ExpectedAbi = 4u;
        internal const uint CapSse2 = 1u;
        internal const uint CapAvx2 = 2u;
        internal const uint CapAvx512 = 4u;

        internal const int ModeScalar = 0;
        internal const int ModeSse2 = 1;
        internal const int ModeAvx2 = 2;
        internal const int ModeAvx512 = 3;

        internal const int OpNoise3 = 0;
        internal const int OpFbm3 = 1;
        internal const int OpFbm3InitAmp = 2;
        internal const int OpRidged3 = 3;

        private const string LibraryFile = "TitanWorlds.Native.dll";
        private const uint LoadWithAlteredSearchPath = 0x00000008u;

        private static readonly object InitLock = new object();
        private static bool _initialized;
        private static bool _processExitHooked;
        private static IntPtr _loadedModule;
        private static string _loadedPath;
        private static string _loadedSha256;
        private static string _libState = "not-initialized";
        private static string _groupState = "pending";
        private static string _activeAlgosSummary = "none";

        internal static string LoadedModulePath => Volatile.Read(ref _loadedPath);
        internal static string LoadedModuleSha256 => Volatile.Read(ref _loadedSha256);

        internal static void SetTerrainGroupStatus(string groupState, string activeAlgosSummary)
        {
            Volatile.Write(ref _groupState, string.IsNullOrEmpty(groupState) ? "unknown" : groupState);
            Volatile.Write(ref _activeAlgosSummary, string.IsNullOrEmpty(activeAlgosSummary) ? "none" : activeAlgosSummary);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint NativeAbiFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint NativeCapsFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NativeSetThreadsFn(int requested);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NativeGetThreadsFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeShutdownFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private unsafe delegate void NativePoolStatsFn(ulong* out6);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private unsafe delegate float VeinMinDistFn(
            uint abi, float* sx, float* sy, float* sz, float* limitSq, uint count,
            float x, float y, float z, float uniformLimitSq, int mode);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private unsafe delegate int SimplexSoaFn(
            uint abi, int* perm32, int* permMod12_32, double* px, double* py, double* pz,
            uint count, int op, int octaves, double initialAmp, double deltaAmp, double deltaWlen,
            double* outValues, int mode);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private unsafe delegate int SimplexVec3Fn(
            uint abi, int* perm32, int* permMod12_32, float* verticesXyz, uint count, float planetRadius, int widenBeforeRadiusMul,
            double mul1X, double mul1Y, double mul1Z, int hasMul2, double mul2X, double mul2Y, double mul2Z,
            int hasFreq, double freq, int op, int octaves, double initialAmp, double deltaAmp, double deltaWlen,
            double* outValues, int mode);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private unsafe delegate int QueryHeightBatchFn(
            uint abi, float* verticesXyz, ushort* heightData, int* indexMap, int indexMapLen,
            int precision, int indexMapPrecision, int indexMapFaceStride, int indexMapCornerStride,
            float* qx, float* qy, float* qz, uint count, float resultScale, int widenFp, float* outHeights, int mode);

        private static NativeAbiFn _fnAbi;
        private static NativeCapsFn _fnCaps;
        private static NativeSetThreadsFn _fnSetThreads;
        private static NativeGetThreadsFn _fnGetThreads;
        private static NativeShutdownFn _fnShutdown;
        private static NativePoolStatsFn _fnPoolStats;
        private static VeinMinDistFn _fnVein;
        private static SimplexSoaFn _fnSimplexSoa;
        private static SimplexVec3Fn _fnSimplexVec3;
        private static QueryHeightBatchFn _fnQueryHeight;

        internal static volatile bool VeinEnabled;
        internal static volatile bool TerrainEnabled;
        internal static volatile bool HeightEnabled;
        internal static volatile bool EarlySpacingEnabled = true;

        // Per-kernel published ISA modes (set during init; hot paths read without locks).
        internal static volatile int ActiveMode = -1;
        internal static volatile int VeinMode = -1;
        internal static volatile int TerrainMode = -1;
        internal static volatile int HeightMode = -1;
        internal static volatile int WidenBeforeRadiusMul = -1;
        internal static volatile int QueryHeightWidenFp = -1;
        internal static volatile int RequestedThreads = 0;
        internal static volatile int ActiveThreads = 1;
        internal static volatile string BackendLabel = "Managed";
        internal static volatile string FallbackReason = "not-initialized";
        internal static volatile uint ReportedCaps;

        // Diagnostic counters (thread-safe, read by tests/observations only).
        internal static long VeinNativeCalls;
        internal static long VeinFallbackCalls;
        internal static long TerrainNativeHits;
        internal static long TerrainFallbackHits;
        internal static long HeightNativeCalls;
        internal static long HeightBatchCalls;
        internal static long HeightFallbackCalls;
        internal static readonly long[] TerrainAlgoHits = new long[16];

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint capacity);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        private static bool IsX64Library(FileStream stream)
        {
            if (stream.Length < 64) return false;
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            if (reader.ReadUInt16() != 0x5A4D) return false;
            stream.Position = 60;
            int pe = reader.ReadInt32();
            if (pe < 64 || pe > stream.Length - 26) return false;
            stream.Position = pe;
            if (reader.ReadUInt32() != 0x4550 || reader.ReadUInt16() != 0x8664) return false;
            stream.Position = pe + 20L;
            int optional = reader.ReadUInt16();
            return optional >= 112 && optional <= stream.Length - pe - 24 &&
                (reader.ReadUInt16() & 0x2000) != 0 && reader.ReadUInt16() == 0x20B;
        }

        private static T Bind<T>(IntPtr module, string exportName) where T : class
        {
            IntPtr proc = GetProcAddress(module, exportName);
            if (proc == IntPtr.Zero) return null;
            return (T)(object)Marshal.GetDelegateForFunctionPointer(proc, typeof(T));
        }

        private static readonly long[] SentinelSoaExpected =
        {
            unchecked((long)0x3FC80528796E834EL),
            unchecked((long)0xBFD52CD6B566874BL),
            unchecked((long)0x3FCBF34D7ACC1066L),
            unchecked((long)0x3FD1E189FA3FD259L)
        };

        private static readonly long[] SentinelVec3Expected =
        {
            unchecked((long)0xBFD689D6DF5CD6C5L),
            unchecked((long)0xBFC5C782F344EFB8L),
            unchecked((long)0xBFABFCF5C910268DL),
            unchecked((long)0xBFC4F476C1C21103L)
        };

        private static readonly long[] SentinelVec3WidenExpected =
        {
            unchecked((long)0xBFD689D6DF5CD6C5L),
            unchecked((long)0xBFC5C7821099FCF0L),
            unchecked((long)0xBFABFCF506110741L),
            unchecked((long)0xBFC4F47668FF022CL)
        };

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double ProbeFloatMulToDouble(float a, float b) => (double)(a * b);

        private static int DetectWidenBeforeRadiusMul()
        {
            MethodInfo mi = typeof(NativeAccel).GetMethod(nameof(ProbeFloatMulToDouble),
                BindingFlags.Static | BindingFlags.NonPublic);
            byte[] il = mi?.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length < 5) return -1;
            int pos = 0;
            byte[] expected = { 0x02, 0x03, 0x5A, 0x6C, 0x2A };
            for (int i = 0; i < il.Length; i++)
            {
                if (il[i] == 0x00) continue;
                if (pos >= expected.Length || il[i] != expected[pos++]) return -1;
            }
            if (pos != expected.Length) return -1;
            long bits = BitConverter.DoubleToInt64Bits(ProbeFloatMulToDouble(0.7823684f, 200f));
            if (bits == 0x40638F286C000000L) return 1;
            if (bits == 0x40638F2860000000L) return 0;
            return -1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float ProbeQueryHeightDivMul(float hs, float ws) => (hs / ws) * 0.01f;

        private static unsafe int DetectQueryHeightWidenFp()
        {
            MethodInfo mi = typeof(NativeAccel).GetMethod(nameof(ProbeQueryHeightDivMul),
                BindingFlags.Static | BindingFlags.NonPublic);
            byte[] il = mi?.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length < 10) return -1;
            int pos = 0;
            byte[] expected = { 0x02, 0x03, 0x5B, 0x22, 0x0A, 0xD7, 0x23, 0x3C, 0x5A, 0x2A };
            for (int i = 0; i < il.Length; i++)
            {
                if (il[i] == 0x00) continue;
                if (pos >= expected.Length || il[i] != expected[pos++]) return -1;
            }
            if (pos != expected.Length) return -1;
            int hi = 0x46AA1836, wi = 0x3F8B12AA;
            float res = ProbeQueryHeightDivMul(*(float*)&hi, *(float*)&wi);
            int bits = *(int*)&res;
            if (bits == 0x434862DF) return 1;
            if (bits == 0x434862E0) return 0;
            return -1;
        }

        private static int ParseThreadsEnv(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0; // Default: auto (bounded min(4, max(1, procs/2)))
            string s = raw.Trim().ToLowerInvariant();
            if (s == "auto") return 0; // 0 tells native pool to pick bounded auto count
            if (int.TryParse(s, out int n) && (n == 1 || n == 2 || n == 4 || n == 8)) return n;
            return 1; // Invalid value safely falls back to serial.
        }

        internal static void EnsureInitialized()
        {
            if (Volatile.Read(ref _initialized)) return;
            lock (InitLock)
            {
                if (_initialized) return;
                if (!_processExitHooked)
                {
                    _processExitHooked = true;
                    AppDomain.CurrentDomain.ProcessExit += (_, __) => Shutdown();
                }
                InitializeCore(
                    Environment.GetEnvironmentVariable("TW_NATIVE_BACKEND"),
                    Environment.GetEnvironmentVariable("TW_NATIVE_DISABLE_VEIN") == "1",
                    Environment.GetEnvironmentVariable("TW_NATIVE_DISABLE_TERRAIN") == "1",
                    Environment.GetEnvironmentVariable("TW_NATIVE_DISABLE_HEIGHT") == "1",
                    Environment.GetEnvironmentVariable("TW_NATIVE_EARLY_SPACING") != "0",
                    ParseThreadsEnv(Environment.GetEnvironmentVariable("TW_NATIVE_THREADS")),
                    null);
                Volatile.Write(ref _initialized, true);
            }
        }

        internal static void Shutdown()
        {
            lock (InitLock)
            {
                try { _fnShutdown?.Invoke(); } catch { }
                ActiveThreads = 1;
            }
        }

        internal static void SetThreadsForTests(int requested)
        {
            EnsureInitialized();
            lock (InitLock)
            {
                RequestedThreads = requested;
                ActiveThreads = _fnSetThreads != null ? _fnSetThreads(requested) : 1;
            }
        }

        internal static unsafe ulong[] GetPoolStats()
        {
            var stats = new ulong[6];
            NativePoolStatsFn fn = _fnPoolStats;
            if (fn == null) return stats;
            fixed (ulong* p = stats) fn(p);
            return stats;
        }

        internal static void ResetCounters()
        {
            Interlocked.Exchange(ref VeinNativeCalls, 0);
            Interlocked.Exchange(ref VeinFallbackCalls, 0);
            Interlocked.Exchange(ref TerrainNativeHits, 0);
            Interlocked.Exchange(ref TerrainFallbackHits, 0);
            Interlocked.Exchange(ref HeightNativeCalls, 0);
            Interlocked.Exchange(ref HeightBatchCalls, 0);
            Interlocked.Exchange(ref HeightFallbackCalls, 0);
            for (int i = 0; i < TerrainAlgoHits.Length; i++)
                Interlocked.Exchange(ref TerrainAlgoHits[i], 0);
        }

        internal static void ResetForTests(string backendOverride, bool disableVein = false,
            bool disableTerrain = false, string libraryPathOverride = null,
            bool disableHeight = false, bool earlySpacing = true, int threads = 1)
        {
            lock (InitLock)
            {
                ResetCounters();
                InitializeCore(backendOverride, disableVein, disableTerrain, disableHeight,
                    earlySpacing, threads, libraryPathOverride);
                Volatile.Write(ref _initialized, true);
            }
        }

        private static string ComputeSha256Hex(string filePath)
        {
            using (FileStream stream = File.OpenRead(filePath))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(stream);
                var chars = new char[digest.Length * 2];
                const string hex = "0123456789abcdef";
                for (int i = 0; i < digest.Length; i++)
                {
                    chars[i * 2] = hex[digest[i] >> 4];
                    chars[i * 2 + 1] = hex[digest[i] & 0xF];
                }
                return new string(chars);
            }
        }

        private static string ModeName(int mode) =>
            mode == ModeAvx512 ? "AVX512" : mode == ModeAvx2 ? "AVX2" : mode == ModeSse2 ? "SSE2" : mode == ModeScalar ? "Scalar" : "Managed";

        private static void InitializeCore(string backendSpec, bool disableVein, bool disableTerrain,
            bool disableHeight, bool earlySpacing, int threads, string libraryPathOverride)
        {
            try { _fnShutdown?.Invoke(); } catch { }
            VeinEnabled = false;
            TerrainEnabled = false;
            HeightEnabled = false;
            EarlySpacingEnabled = earlySpacing;
            ActiveMode = -1;
            VeinMode = -1;
            TerrainMode = -1;
            HeightMode = -1;
            WidenBeforeRadiusMul = -1;
            QueryHeightWidenFp = -1;
            RequestedThreads = threads;
            ActiveThreads = 1;
            BackendLabel = "Managed";
            ReportedCaps = 0u;
            Volatile.Write(ref _loadedSha256, null);
            Volatile.Write(ref _libState, "not-loaded");
            _fnAbi = null;
            _fnCaps = null;
            _fnSetThreads = null;
            _fnGetThreads = null;
            _fnShutdown = null;
            _fnPoolStats = null;
            _fnVein = null;
            _fnSimplexSoa = null;
            _fnSimplexVec3 = null;
            _fnQueryHeight = null;

            string spec = string.IsNullOrWhiteSpace(backendSpec)
                ? "auto"
                : backendSpec.Trim().ToLowerInvariant();
            if (spec == "off" || spec == "managed" || spec == "none")
            {
                Volatile.Write(ref _libState, "disabled");
                FallbackReason = "disabled-by-env";
                return;
            }
            if (spec != "auto" && spec != "scalar" && spec != "sse2" && spec != "avx2" && spec != "avx512")
            {
                Volatile.Write(ref _libState, "disabled");
                FallbackReason = "invalid-backend-option";
                return;
            }
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || IntPtr.Size != 8)
            {
                Volatile.Write(ref _libState, "unsupported-platform");
                FallbackReason = "non-windows-x64";
                return;
            }

            string path = libraryPathOverride;
            if (path == null)
            {
                try
                {
                    string location = typeof(TitanWorldsPlugin).Assembly.Location;
                    string dir = string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
                    if (string.IsNullOrEmpty(dir))
                    {
                        Volatile.Write(ref _libState, "missing");
                        FallbackReason = "plugin-dir-unavailable";
                        return;
                    }
                    path = Path.Combine(dir, LibraryFile);
                }
                catch
                {
                    Volatile.Write(ref _libState, "error");
                    FallbackReason = "plugin-dir-unavailable";
                    return;
                }
            }

            if (!File.Exists(path))
            {
                Volatile.Write(ref _libState, "missing");
                FallbackReason = "missing-library";
                return;
            }

            try
            {
                string fullPath = Path.GetFullPath(path);
                if (_loadedModule != IntPtr.Zero &&
                    !string.Equals(_loadedPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    FreeLibrary(_loadedModule);
                    _loadedModule = IntPtr.Zero;
                    Volatile.Write(ref _loadedPath, null);
                }
                using var image = File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!IsX64Library(image))
                {
                    Volatile.Write(ref _libState, "error");
                    FallbackReason = "load-failed";
                    return;
                }
                IntPtr module = (_loadedModule != IntPtr.Zero &&
                    string.Equals(_loadedPath, fullPath, StringComparison.OrdinalIgnoreCase))
                    ? _loadedModule
                    : LoadLibraryExW(fullPath, IntPtr.Zero, LoadWithAlteredSearchPath);
                if (module == IntPtr.Zero)
                {
                    Volatile.Write(ref _libState, "error");
                    FallbackReason = "load-failed";
                    return;
                }

                var pathBuffer = new StringBuilder(32768);
                uint n = GetModuleFileNameW(module, pathBuffer, (uint)pathBuffer.Capacity);
                if (n == 0 || n >= pathBuffer.Capacity ||
                    !string.Equals(Path.GetFullPath(pathBuffer.ToString()), fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (module != _loadedModule) FreeLibrary(module);
                    Volatile.Write(ref _libState, "error");
                    FallbackReason = "module-path-mismatch";
                    return;
                }
                string resolved = pathBuffer.ToString();
                string fileSha = ComputeSha256Hex(resolved);
                NativeAbiFn fnAbi = Bind<NativeAbiFn>(module, "tw_native_abi");
                NativeCapsFn fnCaps = Bind<NativeCapsFn>(module, "tw_native_caps");
                if (fnAbi == null || fnCaps == null)
                {
                    if (module != _loadedModule) FreeLibrary(module);
                    Volatile.Write(ref _libState, "error");
                    FallbackReason = "entrypoint-missing";
                    return;
                }

                Volatile.Write(ref _loadedPath, resolved);
                Volatile.Write(ref _loadedSha256, fileSha);
                _loadedModule = module;
                Volatile.Write(ref _libState, "loaded");

                // Check ABI before binding v4-only exports so old v3 DLLs report abi-mismatch cleanly.
                uint abi = fnAbi();
                if (abi != ExpectedAbi)
                {
                    FallbackReason = "abi-mismatch";
                    return;
                }

                NativeSetThreadsFn fnSetT = Bind<NativeSetThreadsFn>(module, "tw_native_set_threads");
                NativeGetThreadsFn fnGetT = Bind<NativeGetThreadsFn>(module, "tw_native_get_threads");
                NativeShutdownFn fnShut = Bind<NativeShutdownFn>(module, "tw_native_shutdown");
                NativePoolStatsFn fnStats = Bind<NativePoolStatsFn>(module, "tw_native_get_pool_stats");
                VeinMinDistFn fnVein = Bind<VeinMinDistFn>(module, "tw_vein_min_dist_sq_pre");
                SimplexSoaFn fnSoa = Bind<SimplexSoaFn>(module, "tw_simplex3_eval_soa");
                SimplexVec3Fn fnVec3 = Bind<SimplexVec3Fn>(module, "tw_simplex3_eval_vec3_exact");
                QueryHeightBatchFn fnQh = Bind<QueryHeightBatchFn>(module, "tw_query_height_batch");
                if (fnSetT == null || fnGetT == null || fnShut == null || fnStats == null ||
                    fnVein == null || fnSoa == null || fnVec3 == null || fnQh == null)
                {
                    Volatile.Write(ref _libState, "error");
                    FallbackReason = "entrypoint-missing";
                    return;
                }

                _fnAbi = fnAbi;
                _fnCaps = fnCaps;
                _fnSetThreads = fnSetT;
                _fnGetThreads = fnGetT;
                _fnShutdown = fnShut;
                _fnPoolStats = fnStats;
                _fnVein = fnVein;
                _fnSimplexSoa = fnSoa;
                _fnSimplexVec3 = fnVec3;
                _fnQueryHeight = fnQh;

                uint caps = fnCaps();
                ReportedCaps = caps;
                int mode = SelectMode(spec, caps, preferAvx512: true);
                if (mode < 0)
                {
                    FallbackReason = "cpu-cap-unavailable";
                    return;
                }

                // Per-kernel auto routing: AVX-512 wins big on Simplex (-32% to -37% on 9700X);
                // vein stays AVX2 in auto unless explicitly requested (AVX-512 tied AVX2 within -0.7%).
                int vMode = spec == "auto"
                    ? SelectPerKernel(Environment.GetEnvironmentVariable("TW_NATIVE_VEIN_BACKEND"), caps, preferAvx512: false)
                    : mode;
                int tMode = spec == "auto"
                    ? SelectPerKernel(Environment.GetEnvironmentVariable("TW_NATIVE_TERRAIN_BACKEND"), caps, preferAvx512: true)
                    : mode;
                int hMode = spec == "auto"
                    ? SelectPerKernel(Environment.GetEnvironmentVariable("TW_NATIVE_HEIGHT_BACKEND"), caps, preferAvx512: true)
                    : mode;
                if (vMode < 0 || tMode < 0 || hMode < 0)
                {
                    FallbackReason = "cpu-cap-unavailable";
                    return;
                }

                if (!RunSelfTests(vMode, tMode, hMode))
                {
                    FallbackReason = "self-test-failed";
                    return;
                }

                int widen = DetectWidenBeforeRadiusMul();
                int qhWiden = DetectQueryHeightWidenFp();
                WidenBeforeRadiusMul = widen;
                QueryHeightWidenFp = qhWiden;
                ActiveMode = mode;
                VeinMode = vMode;
                TerrainMode = tMode;
                HeightMode = hMode;
                ActiveThreads = fnSetT(threads);
                BackendLabel = ModeName(mode);
                VeinEnabled = !disableVein;
                TerrainEnabled = !disableTerrain && widen >= 0;
                HeightEnabled = !disableHeight && qhWiden >= 0;
                if (disableVein && disableTerrain && disableHeight) FallbackReason = "disabled-by-env";
                else if ((widen < 0 && !disableTerrain) || (qhWiden < 0 && !disableHeight)) FallbackReason = "unsupported-fp-mode";
                else FallbackReason = "none";
            }
            catch (DllNotFoundException)
            {
                Volatile.Write(ref _libState, "missing");
                FallbackReason = "missing-library";
            }
            catch (EntryPointNotFoundException)
            {
                Volatile.Write(ref _libState, "error");
                FallbackReason = "entrypoint-missing";
            }
            catch (BadImageFormatException)
            {
                Volatile.Write(ref _libState, "error");
                FallbackReason = "bad-image-format";
            }
            catch
            {
                Volatile.Write(ref _libState, "error");
                FallbackReason = "init-exception";
            }
        }

        private static int SelectPerKernel(string envSpec, uint caps, bool preferAvx512)
        {
            string s = string.IsNullOrWhiteSpace(envSpec) ? "auto" : envSpec.Trim().ToLowerInvariant();
            return SelectMode(s, caps, preferAvx512);
        }

        private static int SelectMode(string spec, uint caps, bool preferAvx512)
        {
            if (spec == "scalar") return ModeScalar;
            if (spec == "sse2") return (caps & CapSse2) != 0 ? ModeSse2 : -1;
            if (spec == "avx2") return (caps & CapAvx2) != 0 ? ModeAvx2 : -1;
            if (spec == "avx512") return (caps & CapAvx512) != 0 ? ModeAvx512 : -1;
            if (preferAvx512 && (caps & CapAvx512) != 0) return ModeAvx512;
            if ((caps & CapAvx2) != 0) return ModeAvx2;
            if ((caps & CapSse2) != 0) return ModeSse2;
            return ModeScalar;
        }

        private static unsafe bool RunSelfTests(int veinMode, int terrainMode, int heightMode)
        {
            // 1. Vein distance exactness, rejection, and NaN fallback signal (18 entries covers 16-lane AVX-512 + tail).
            float* sx = stackalloc float[18];
            float* sy = stackalloc float[18];
            float* sz = stackalloc float[18];
            float* lim = stackalloc float[18];
            for (int i = 0; i < 18; i++)
            {
                sx[i] = 2f + i;
                sy[i] = 0f;
                sz[i] = 0f;
                lim[i] = 0.01f;
            }
            float dist = _fnVein(ExpectedAbi, sx, sy, sz, lim, 18u, 1f, 0f, 0f, 0f, veinMode);
            if (dist != 1f) return false;
            lim[17] = 1000f;
            if (_fnVein(ExpectedAbi, sx, sy, sz, lim, 18u, 1f, 0f, 0f, 0f, veinMode) != 0f)
                return false;
            sx[0] = float.NaN;
            if (_fnVein(ExpectedAbi, sx, sy, sz, lim, 18u, 1f, 0f, 0f, 0f, veinMode) >= 0f)
                return false;

            // 2. Simplex3D SOA & VEC3 exact IEEE-754 bit patterns.
            int* perm = stackalloc int[512];
            int* permMod = stackalloc int[512];
            for (int i = 0; i < 512; i++)
            {
                int v = (i * 73 + 19) & 255;
                perm[i] = v;
                permMod[i] = v % 12;
            }
            double* px = stackalloc double[4] { -2.0, 0.25, 1.375, -0.8125 };
            double* py = stackalloc double[4] { 0.5, -1.75, 0.125, 2.5 };
            double* pz = stackalloc double[4] { 1.25, 0.625, -2.0, -0.375 };
            double* output = stackalloc double[4];
            if (_fnSimplexSoa(ExpectedAbi, perm, permMod, px, py, pz, 4u,
                OpFbm3, 3, 0.5, 0.5, 2.0, output, terrainMode) != 1)
                return false;
            for (int i = 0; i < 4; i++)
                if (BitConverter.DoubleToInt64Bits(output[i]) != SentinelSoaExpected[i])
                    return false;

            float* verts = stackalloc float[12]
            {
                0.0f, 1.0f, 0.0f,
                0.5f, -0.5f, 0.70710677f,
                -0.6f, 0.2f, -0.77f,
                0.8f, 0.1f, 0.59f
            };
            if (_fnSimplexVec3(ExpectedAbi, perm, permMod, verts, 4u, 200f, 0,
                0.01, 0.012, 0.01, 0, 1.0, 1.0, 1.0, 1, 1.375,
                OpFbm3, 3, 0.5, 0.45, 1.8, output, terrainMode) != 1)
                return false;
            for (int i = 0; i < 4; i++)
                if (BitConverter.DoubleToInt64Bits(output[i]) != SentinelVec3Expected[i])
                    return false;
            if (_fnSimplexVec3(ExpectedAbi, perm, permMod, verts, 4u, 200f, 1,
                0.01, 0.012, 0.01, 0, 1.0, 1.0, 1.0, 1, 1.375,
                OpFbm3, 3, 0.5, 0.45, 1.8, output, terrainMode) != 1)
                return false;
            for (int i = 0; i < 4; i++)
                if (BitConverter.DoubleToInt64Bits(output[i]) != SentinelVec3WidenExpected[i])
                    return false;

            // 3. QueryHeight parity check across Scalar vs selected heightMode.
            const int prec = 2;
            const int dataLen = (prec + 1) * (prec + 1) * 4;
            const int imp = 2;
            const int imapLen = 8 * 3 * imp * imp;
            float* hv = stackalloc float[dataLen * 3];
            ushort* hh = stackalloc ushort[dataLen];
            int* hi = stackalloc int[imapLen];
            for (int i = 0; i < dataLen; i++)
            {
                hv[i * 3 + 0] = 0.6f; hv[i * 3 + 1] = 0.5f; hv[i * 3 + 2] = 0.6245f;
                hh[i] = (ushort)(20000 + i * 17);
            }
            for (int i = 0; i < imapLen; i++) hi[i] = i % dataLen;
            float* hqx = stackalloc float[1] { 0.6f };
            float* hqy = stackalloc float[1] { 0.5f };
            float* hqz = stackalloc float[1] { 0.6245f };
            float* hRef = stackalloc float[1];
            float* hGot = stackalloc float[1];
            for (int wf = 0; wf <= 1; wf++)
            {
                if (_fnQueryHeight(ExpectedAbi, hv, hh, hi, imapLen, prec, imp, imp * imp, 3 * imp * imp, hqx, hqy, hqz, 1u, 1f, wf, hRef, ModeScalar) != 1 ||
                    _fnQueryHeight(ExpectedAbi, hv, hh, hi, imapLen, prec, imp, imp * imp, 3 * imp * imp, hqx, hqy, hqz, 1u, 1f, wf, hGot, heightMode) != 1)
                    return false;
                if (*(int*)hRef != *(int*)hGot)
                    return false;
            }

            return true;
        }

        internal static unsafe float VeinMinDistSqPre(
            float[] sx, float[] sy, float[] sz, float[] limitSq, int count,
            float x, float y, float z, float uniformLimitSq)
        {
            int mode = VeinMode;
            VeinMinDistFn fn = _fnVein;
            if (mode < 0 || !VeinEnabled || fn == null || count <= 0 ||
                sx == null || sy == null || sz == null || count > sx.Length ||
                count > sy.Length || count > sz.Length || (limitSq != null && count > limitSq.Length))
                return -1f;
            fixed (float* px = sx)
            fixed (float* py = sy)
            fixed (float* pz = sz)
            fixed (float* pl = limitSq)
            {
                float result = fn(ExpectedAbi, px, py, pz, pl, (uint)count,
                    x, y, z, uniformLimitSq, mode);
                if (result >= 0f)
                {
                    Interlocked.Increment(ref VeinNativeCalls);
                    return result;
                }
            }
            Interlocked.Increment(ref VeinFallbackCalls);
            return -1f;
        }

        internal static unsafe bool QueryHeightBatch(
            PlanetRawData data, float[] qx, float[] qy, float[] qz, int count,
            float resultScale, float[] outHeights)
        {
            int mode = HeightMode;
            int widenFp = QueryHeightWidenFp;
            QueryHeightBatchFn fn = _fnQueryHeight;
            if (mode < 0 || widenFp < 0 || !HeightEnabled || fn == null || data == null || count <= 0 ||
                qx == null || qy == null || qz == null || outHeights == null ||
                qx.Length < count || qy.Length < count || qz.Length < count || outHeights.Length < count)
                return false;
            var verts = data.vertices;
            var heights = data.heightData;
            var imap = data.indexMap;
            int prec = data.precision;
            if (verts == null || heights == null || imap == null || prec <= 0 || prec > 10000)
                return false;
            int dataLen = (prec + 1) * (prec + 1) * 4;
            if (verts.Length < dataLen || heights.Length < dataLen || imap.Length <= 0)
                return false;
            fixed (UnityEngine.Vector3* pv = verts)
            fixed (ushort* ph = heights)
            fixed (int* pi = imap)
            fixed (float* ax = qx)
            fixed (float* ay = qy)
            fixed (float* az = qz)
            fixed (float* po = outHeights)
            {
                int ok = fn(ExpectedAbi, (float*)pv, ph, pi, imap.Length,
                    prec, data.indexMapPrecision, data.indexMapFaceStride, data.indexMapCornerStride,
                    ax, ay, az, (uint)count, resultScale, widenFp, po, mode);
                if (ok == 1)
                {
                    Interlocked.Add(ref HeightNativeCalls, count);
                    Interlocked.Increment(ref HeightBatchCalls);
                    return true;
                }
            }
            Interlocked.Increment(ref HeightFallbackCalls);
            return false;
        }

        internal static unsafe float QueryHeightOne(PlanetRawData data, UnityEngine.Vector3 dir, float resultScale)
        {
            int mode = HeightMode;
            int widenFp = QueryHeightWidenFp;
            QueryHeightBatchFn fn = _fnQueryHeight;
            if (mode < 0 || widenFp < 0 || !HeightEnabled || fn == null || data == null) return -1f;
            var verts = data.vertices;
            var heights = data.heightData;
            var imap = data.indexMap;
            int prec = data.precision;
            if (verts == null || heights == null || imap == null || prec <= 0 || prec > 10000) return -1f;
            int dataLen = (prec + 1) * (prec + 1) * 4;
            if (verts.Length < dataLen || heights.Length < dataLen || imap.Length <= 0) return -1f;
            float qx = dir.x, qy = dir.y, qz = dir.z, res = -1f;
            fixed (UnityEngine.Vector3* pv = verts)
            fixed (ushort* ph = heights)
            fixed (int* pi = imap)
            {
                int ok = fn(ExpectedAbi, (float*)pv, ph, pi, imap.Length,
                    prec, data.indexMapPrecision, data.indexMapFaceStride, data.indexMapCornerStride,
                    &qx, &qy, &qz, 1u, resultScale, widenFp, &res, mode);
                if (ok == 1 && res >= 0f)
                {
                    Interlocked.Increment(ref HeightNativeCalls);
                    Interlocked.Increment(ref HeightBatchCalls);
                    return res;
                }
            }
            Interlocked.Increment(ref HeightFallbackCalls);
            return -1f;
        }

        internal static unsafe bool EvalSimplexSoa(
            int[] perm32, int[] permMod12_32, double[] px, double[] py, double[] pz, int count,
            int op, int octaves, double initialAmp, double deltaAmp, double deltaWlen,
            double[] outValues)
        {
            int mode = TerrainMode;
            SimplexSoaFn fn = _fnSimplexSoa;
            if (mode < 0 || !TerrainEnabled || fn == null ||
                count < 0 || px == null || py == null || pz == null || outValues == null ||
                px.Length < count || py.Length < count || pz.Length < count || outValues.Length < count ||
                perm32 == null || perm32.Length < 512 || permMod12_32 == null || permMod12_32.Length < 512)
                return false;
            fixed (int* pp = perm32)
            fixed (int* pm = permMod12_32)
            fixed (double* ax = px)
            fixed (double* ay = py)
            fixed (double* az = pz)
            fixed (double* po = outValues)
            {
                return fn(ExpectedAbi, pp, pm, ax, ay, az, (uint)count,
                    op, octaves, initialAmp, deltaAmp, deltaWlen, po, mode) == 1;
            }
        }

        internal static unsafe bool EvalSimplexVec3Exact(
            int[] perm32, int[] permMod12_32, UnityEngine.Vector3[] vertices, int count, float planetRadius,
            double mul1X, double mul1Y, double mul1Z, int hasMul2, double mul2X, double mul2Y, double mul2Z,
            int hasFreq, double freq, int op, int octaves, double initialAmp, double deltaAmp, double deltaWlen,
            double[] outValues)
        {
            int mode = TerrainMode;
            int widen = WidenBeforeRadiusMul;
            SimplexVec3Fn fn = _fnSimplexVec3;
            if (mode < 0 || widen < 0 || !TerrainEnabled || fn == null ||
                count < 0 || count > int.MaxValue / 3 || vertices == null || vertices.Length < count ||
                outValues == null || outValues.Length < count || perm32 == null || perm32.Length < 512 ||
                permMod12_32 == null || permMod12_32.Length < 512) return false;
            fixed (int* pp = perm32)
            fixed (int* pm = permMod12_32)
            fixed (UnityEngine.Vector3* pv = vertices)
            fixed (double* po = outValues)
            {
                return fn(ExpectedAbi, pp, pm, (float*)pv, (uint)count, planetRadius, widen,
                    mul1X, mul1Y, mul1Z, hasMul2, mul2X, mul2Y, mul2Z,
                    hasFreq, freq, op, octaves, initialAmp, deltaAmp, deltaWlen, po, mode) == 1;
            }
        }

        internal static void RecordTerrainHit(int algoId)
        {
            Interlocked.Increment(ref TerrainNativeHits);
            if ((uint)algoId < (uint)TerrainAlgoHits.Length)
                Interlocked.Increment(ref TerrainAlgoHits[algoId]);
        }

        internal static void RecordTerrainFallback()
        {
            Interlocked.Increment(ref TerrainFallbackHits);
        }

        internal static string SafeBackendSummary()
        {
            EnsureInitialized();
            string reason = FallbackReason ?? "unknown";
            string lib = Volatile.Read(ref _libState) ?? "unknown";
            string grp = Volatile.Read(ref _groupState) ?? "unknown";
            string algos = Volatile.Read(ref _activeAlgosSummary) ?? "none";
            uint caps = ReportedCaps;
            string cpu = (caps & CapAvx512) != 0 ? "AVX512" : (caps & CapAvx2) != 0 ? "AVX2" : (caps & CapSse2) != 0 ? "SSE2" : (caps != 0 ? "Other" : "none");
            long vHits = Interlocked.Read(ref VeinNativeCalls);
            long tHits = Interlocked.Read(ref TerrainNativeHits);
            long hHits = Interlocked.Read(ref HeightNativeCalls);
            long vFb = Interlocked.Read(ref VeinFallbackCalls);
            long tFb = Interlocked.Read(ref TerrainFallbackHits);
            long hFb = Interlocked.Read(ref HeightFallbackCalls);
            bool anyActive = VeinEnabled || HeightEnabled || (TerrainEnabled && grp == "on" && algos != "none");
            string status = anyActive ? BackendLabel : "Managed";
            return status + " (lib=" + lib + ", cpu=" + cpu + ", grp=" + grp +
                ", algos=" + algos +
                ", vein=" + (VeinEnabled ? ModeName(VeinMode) : "off") +
                ", terrain=" + (TerrainEnabled ? ModeName(TerrainMode) : "off") +
                ", height=" + (HeightEnabled ? ModeName(HeightMode) : "off") +
                ", thr=" + ActiveThreads +
                ", hits=v" + vHits + ":t" + tHits + ":h" + hHits +
                ", fb=v" + vFb + ":t" + tFb + ":h" + hFb +
                (reason == "none" ? "" : ", reason=" + reason) + ")";
        }
    }
}
