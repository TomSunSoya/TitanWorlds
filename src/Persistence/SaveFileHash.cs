using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace TitanWorlds.Persistence
{
    // Keep one read handle throughout, including a retry after a partial native hash.
    internal static class SaveFileHash
    {
        internal const int BlockSize = 1024 * 1024;

        // The same SHA-256 provider and fallback for already encoded, in-memory
        // contract documents. The main save continues to use the stream path.
        internal static byte[] Compute(byte[] bytes)
        {
            if (bytes.Length >= 64 * 1024 && RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                using var input = new MemoryStream(bytes, writable: false);
                return Compute(input, WindowsSha256);
            }
            using var sha = SHA256.Create();
            return sha.ComputeHash(bytes);
        }

        internal static byte[] Compute(Stream input)
        {
            if (input.Length >= BlockSize && RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return Compute(input, WindowsSha256);
            return Managed(input);
        }

        internal static byte[] Compute(Stream input, Func<Stream, byte[]> accelerated)
        {
            try
            {
                var digest = accelerated(input);
                if (digest != null && digest.Length == 32) return digest;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { }
            catch (PlatformNotSupportedException) { }
            // File read failures must propagate to the existing save transaction.
            input.Position = 0;
            return Managed(input);
        }

        private static byte[] Managed(Stream input)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(input);
        }

        internal static byte[] WindowsSha256(Stream input)
        {
            if (BCryptOpenAlgorithmProvider(out var provider, "SHA256", null, 0) != 0) return null;
            try
            {
                if (BCryptCreateHash(provider, out var hash, IntPtr.Zero, 0, IntPtr.Zero, 0, 0) != 0)
                    return null;
                try
                {
                    var buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
                    try
                    {
                        int read;
                        while ((read = input.Read(buffer, 0, BlockSize)) != 0)
                            if (BCryptHashData(hash, buffer, read, 0) != 0) return null;
                        var digest = new byte[32];
                        return BCryptFinishHash(hash, digest, digest.Length, 0) == 0 ? digest : null;
                    }
                    finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
                }
                finally { BCryptDestroyHash(hash); }
            }
            finally { BCryptCloseAlgorithmProvider(provider, 0); }
        }

        private const string Library = "bcrypt.dll";

        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int BCryptOpenAlgorithmProvider(out IntPtr provider, string algorithm, string implementation, int flags);
        [DllImport(Library, ExactSpelling = true)]
        private static extern int BCryptCreateHash(IntPtr provider, out IntPtr hash, IntPtr memory, int length,
            IntPtr secret, int secretLength, int flags);
        [DllImport(Library, ExactSpelling = true)]
        private static extern int BCryptHashData(IntPtr hash, byte[] data, int length, int flags);
        [DllImport(Library, ExactSpelling = true)]
        private static extern int BCryptFinishHash(IntPtr hash, [Out] byte[] digest, int length, int flags);
        [DllImport(Library, ExactSpelling = true)]
        private static extern int BCryptDestroyHash(IntPtr hash);
        [DllImport(Library, ExactSpelling = true)]
        private static extern int BCryptCloseAlgorithmProvider(IntPtr provider, int flags);
    }
}
