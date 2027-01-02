using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Text;
using TitanWorlds.Plugin;

namespace TitanWorlds.Native
{
    /// <summary>
    /// Safe loader, ABI handshake, sentinel self-test and diagnostic state for
    /// the optional Windows x64 TitanWorlds.Native.dll SIMD library.
    /// Hot paths read only published boolean/int fields without locks,
    /// reflection or per-frame logging.
    /// </summary>
    internal static class NativeAccel
    {
        internal const uint ExpectedAbi = 3u;
        internal const uint CapSse2 = 1u;
        internal const uint CapAvx2 = 2u;

        internal const int ModeScalar = 0;
        internal const int ModeSse2 = 1;
        internal const int ModeAvx2 = 2;

        internal const int OpNoise3 = 0;
        internal const int OpFbm3 = 1;
        internal const int OpFbm3InitAmp = 2;
        internal const int OpRidged3 = 3;

        private const string LibraryFile = "TitanWorlds.Native.dll";
        private const uint LoadWithAlteredSearchPath = 0x00000008u;

        private static readonly object InitLock = new object();
        private static bool _initialized;
        private static IntPtr _loadedModule;
        private static string _loadedPath;
        private static string _loadedSha256;
        private static string _libState = "not-initialized";
        private static string _groupState = "pending";
        private static string _activeAlgosSummary = "none";

        // Internal-only identity of the loaded native module for local verification harnesses.
        // Never emitted into CompatibilityReport or public sanitized logs.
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

        private static NativeAbiFn _fnAbi;
        private static NativeCapsFn _fnCaps;
        private static VeinMinDistFn _fnVein;
        private static SimplexSoaFn _fnSimplexSoa;
        private static SimplexVec3Fn _fnSimplexVec3;

        internal static volatile bool VeinEnabled;
        internal static volatile bool TerrainEnabled;
        internal static volatile int ActiveMode = -1;
        internal static volatile int WidenBeforeRadiusMul = -1;
        internal static volatile string BackendLabel = "Managed";
        internal static volatile string FallbackReason = "not-initialized";
        internal static volatile uint ReportedCaps;

        // Diagnostic counters (thread-safe, read by tests/observations only).
        internal static long VeinNativeCalls;
        internal static long VeinFallbackCalls;
        internal static long TerrainNativeHits;
        internal static long TerrainFallbackHits;
        internal static readonly long[] TerrainAlgoHits = new long[16];

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint capacity);

        // Reject truncated and wrong-machine images before the system loader can
        // display an error dialog. The OS still checks the complete PE image.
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

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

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

        // Mirrors DSP PlanetAlgorithm1/2/4/8.GenerateTerrain IL: ldfld r4; ldfld r4; mul; conv.r8.
        // Unity Player Mono retains double intermediate precision; CoreCLR/standalone Mono narrows to float32.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double ProbeFloatMulToDouble(float a, float b) => (double)(a * b);

        private static int DetectWidenBeforeRadiusMul()
        {
            MethodInfo mi = typeof(NativeAccel).GetMethod(nameof(ProbeFloatMulToDouble),
                BindingFlags.Static | BindingFlags.NonPublic);
            byte[] il = mi?.GetMethodBody()?.GetILAsByteArray();
            if (il == null || il.Length < 5) return -1;
            // Verify IL is strictly ldarg.0; ldarg.1; mul; conv.r8; ret (ignoring nop) with no conv.r4 (0x6B).
            int pos = 0;
            byte[] expected = { 0x02, 0x03, 0x5A, 0x6C, 0x2A };
            for (int i = 0; i < il.Length; i++)
            {
                if (il[i] == 0x00) continue; // nop
                if (pos >= expected.Length || il[i] != expected[pos++]) return -1;
            }
            if (pos != expected.Length) return -1;
            long bits = BitConverter.DoubleToInt64Bits(ProbeFloatMulToDouble(0.7823684f, 200f));
            if (bits == 0x40638F286C000000L) return 1;
            if (bits == 0x40638F2860000000L) return 0;
            return -1;
        }

        internal static void EnsureInitialized()
        {
            if (Volatile.Read(ref _initialized)) return;
            lock (InitLock)
            {
                if (_initialized) return;
                InitializeCore(
                    Environment.GetEnvironmentVariable("TW_NATIVE_BACKEND"),
                    Environment.GetEnvironmentVariable("TW_NATIVE_DISABLE_VEIN") == "1",
                    Environment.GetEnvironmentVariable("TW_NATIVE_DISABLE_TERRAIN") == "1",
                    null);
                Volatile.Write(ref _initialized, true);
            }
        }

        internal static void ResetCounters()
        {
            Interlocked.Exchange(ref VeinNativeCalls, 0);
            Interlocked.Exchange(ref VeinFallbackCalls, 0);
            Interlocked.Exchange(ref TerrainNativeHits, 0);
            Interlocked.Exchange(ref TerrainFallbackHits, 0);
            for (int i = 0; i < TerrainAlgoHits.Length; i++)
                Interlocked.Exchange(ref TerrainAlgoHits[i], 0);
        }

        internal static void ResetForTests(string backendOverride, bool disableVein = false,
            bool disableTerrain = false, string libraryPathOverride = null)
        {
            lock (InitLock)
            {
                ResetCounters();
                InitializeCore(backendOverride, disableVein, disableTerrain, libraryPathOverride);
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

        private static void InitializeCore(string backendSpec, bool disableVein, bool disableTerrain,
            string libraryPathOverride)
        {
            VeinEnabled = false;
            TerrainEnabled = false;
            ActiveMode = -1;
            WidenBeforeRadiusMul = -1;
            BackendLabel = "Managed";
            ReportedCaps = 0u;
            Volatile.Write(ref _loadedSha256, null);
            Volatile.Write(ref _libState, "not-loaded");
            _fnAbi = null;
            _fnCaps = null;
            _fnVein = null;
            _fnSimplexSoa = null;
            _fnSimplexVec3 = null;

            string spec = string.IsNullOrWhiteSpace(backendSpec)
                ? "auto"
                : backendSpec.Trim().ToLowerInvariant();
            if (spec == "off" || spec == "managed" || spec == "none")
            {
                Volatile.Write(ref _libState, "disabled");
                FallbackReason = "disabled-by-env";
                return;
            }
            if (spec != "auto" && spec != "scalar" && spec != "sse2" && spec != "avx2")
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
                    // Drop the previous cached module handle when tests explicitly switch paths.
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
                VeinMinDistFn fnVein = Bind<VeinMinDistFn>(module, "tw_vein_min_dist_sq_pre");
                SimplexSoaFn fnSoa = Bind<SimplexSoaFn>(module, "tw_simplex3_eval_soa");
                SimplexVec3Fn fnVec3 = Bind<SimplexVec3Fn>(module, "tw_simplex3_eval_vec3_exact");
                if (fnAbi == null || fnCaps == null || fnVein == null || fnSoa == null || fnVec3 == null)
                {
                    if (module != _loadedModule) FreeLibrary(module);
                    Volatile.Write(ref _libState, "error");
                    FallbackReason = "entrypoint-missing";
                    return;
                }

                _loadedModule = module;
                Volatile.Write(ref _loadedPath, resolved);
                Volatile.Write(ref _loadedSha256, fileSha);
                _fnAbi = fnAbi;
                _fnCaps = fnCaps;
                _fnVein = fnVein;
                _fnSimplexSoa = fnSoa;
                _fnSimplexVec3 = fnVec3;
                Volatile.Write(ref _libState, "loaded");

                uint abi = fnAbi();
                if (abi != ExpectedAbi)
                {
                    FallbackReason = "abi-mismatch";
                    return;
                }

                uint caps = fnCaps();
                ReportedCaps = caps;
                int mode = SelectMode(spec, caps);
                if (mode < 0)
                {
                    FallbackReason = "cpu-cap-unavailable";
                    return;
                }

                if (!RunSelfTests(mode))
                {
                    FallbackReason = "self-test-failed";
                    return;
                }

                int widen = DetectWidenBeforeRadiusMul();
                WidenBeforeRadiusMul = widen;
                ActiveMode = mode;
                BackendLabel = mode == ModeAvx2 ? "AVX2" : mode == ModeSse2 ? "SSE2" : "Scalar";
                VeinEnabled = !disableVein;
                TerrainEnabled = !disableTerrain && widen >= 0;
                if (disableVein && disableTerrain) FallbackReason = "disabled-by-env";
                else if (widen < 0 && !disableTerrain) FallbackReason = "unsupported-fp-mode";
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

        private static int SelectMode(string spec, uint caps)
        {
            if (spec == "scalar") return ModeScalar;
            if (spec == "sse2") return (caps & CapSse2) != 0 ? ModeSse2 : -1;
            if (spec == "avx2") return (caps & CapAvx2) != 0 ? ModeAvx2 : -1;
            if ((caps & CapAvx2) != 0) return ModeAvx2;
            if ((caps & CapSse2) != 0) return ModeSse2;
            return ModeScalar;
        }

        private static unsafe bool RunSelfTests(int mode)
        {
            // 1. Vein distance exactness, rejection, and NaN fallback signal.
            float* sx = stackalloc float[10];
            float* sy = stackalloc float[10];
            float* sz = stackalloc float[10];
            float* lim = stackalloc float[10];
            for (int i = 0; i < 10; i++)
            {
                sx[i] = 2f + i;
                sy[i] = 0f;
                sz[i] = 0f;
                lim[i] = 0.01f;
            }
            float dist = _fnVein(ExpectedAbi, sx, sy, sz, lim, 10u, 1f, 0f, 0f, 0f, mode);
            if (dist != 1f) return false;
            lim[9] = 1000f;
            if (_fnVein(ExpectedAbi, sx, sy, sz, lim, 10u, 1f, 0f, 0f, 0f, mode) != 0f)
                return false;
            sx[0] = float.NaN;
            if (_fnVein(ExpectedAbi, sx, sy, sz, lim, 10u, 1f, 0f, 0f, 0f, mode) >= 0f)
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
                OpFbm3, 3, 0.5, 0.5, 2.0, output, mode) != 1)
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
                OpFbm3, 3, 0.5, 0.45, 1.8, output, mode) != 1)
                return false;
            for (int i = 0; i < 4; i++)
                if (BitConverter.DoubleToInt64Bits(output[i]) != SentinelVec3Expected[i])
                    return false;
            if (_fnSimplexVec3(ExpectedAbi, perm, permMod, verts, 4u, 200f, 1,
                0.01, 0.012, 0.01, 0, 1.0, 1.0, 1.0, 1, 1.375,
                OpFbm3, 3, 0.5, 0.45, 1.8, output, mode) != 1)
                return false;
            for (int i = 0; i < 4; i++)
                if (BitConverter.DoubleToInt64Bits(output[i]) != SentinelVec3WidenExpected[i])
                    return false;

            return true;
        }

        internal static unsafe float VeinMinDistSqPre(
            float[] sx, float[] sy, float[] sz, float[] limitSq, int count,
            float x, float y, float z, float uniformLimitSq)
        {
            int mode = ActiveMode;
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

        internal static unsafe bool EvalSimplexSoa(
            int[] perm32, int[] permMod12_32, double[] px, double[] py, double[] pz, int count,
            int op, int octaves, double initialAmp, double deltaAmp, double deltaWlen,
            double[] outValues)
        {
            int mode = ActiveMode;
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
            int mode = ActiveMode;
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
            string cpu = (caps & CapAvx2) != 0 ? "AVX2" : (caps & CapSse2) != 0 ? "SSE2" : (caps != 0 ? "Other" : "none");
            long vHits = Interlocked.Read(ref VeinNativeCalls);
            long tHits = Interlocked.Read(ref TerrainNativeHits);
            long vFb = Interlocked.Read(ref VeinFallbackCalls);
            long tFb = Interlocked.Read(ref TerrainFallbackHits);
            bool anyActive = VeinEnabled || (TerrainEnabled && grp == "on" && algos != "none");
            string status = anyActive ? BackendLabel : "Managed";
            return status + " (lib=" + lib + ", cpu=" + cpu + ", grp=" + grp +
                ", algos=" + algos + ", vein=" + (VeinEnabled ? "on" : "off") +
                ", terrain=" + (TerrainEnabled ? "on" : "off") +
                ", hits=v" + vHits + ":t" + tHits +
                ", fb=v" + vFb + ":t" + tFb +
                (reason == "none" ? "" : ", reason=" + reason) + ")";
        }
    }
}
