using System;
using System.IO;
using System.Security.Cryptography;
using TitanWorlds.Persistence;

internal static class SaveHashTests
{
    public static void Register(Action<string, Action> run)
    {
        run("save SHA-256 matches independent digest around block boundaries", Boundaries);
        run("save SHA-256 rewinds the same input after provider failure", Retry);
        run("save SHA-256 propagates file read errors", ReadFailure);
    }

    private static void Boundaries()
    {
        const int block = SaveFileHash.BlockSize;
        foreach (int size in new[] { 0, 1, 63, 64, 65, 65535, 65536, 65537, block - 1, block, block + 1, 3 * block + 23 })
        {
            byte[] bytes = new byte[size];
            new Random(123).NextBytes(bytes);
            var expected = SHA256.HashData(bytes);
            Verify(expected, SaveFileHash.Compute(bytes));
            using var file = new MemoryStream(bytes);
            Verify(expected, SaveFileHash.Compute(file));
            if (OperatingSystem.IsWindows())
            {
                file.Position = 0;
                Verify(expected, SaveFileHash.WindowsSha256(file));
            }
        }
    }

    private static void Retry()
    {
        byte[] bytes = { 0x31, 0x42, 0x00, 0xfe, 0x05 };
        var expected = SHA256.HashData(bytes);
        foreach (var error in new Exception[] { null, new DllNotFoundException(), new EntryPointNotFoundException(),
            new BadImageFormatException(), new PlatformNotSupportedException() })
        {
            using var input = new MemoryStream(bytes);
            Verify(expected, SaveFileHash.Compute(input, stream =>
            {
                stream.ReadByte();
                if (error != null) throw error;
                return null;
            }));
        }
    }

    private static void ReadFailure()
    {
        using var input = new MemoryStream(new byte[4]);
        var failure = new IOException("read failed after partial input");
        try
        {
            SaveFileHash.Compute(input, stream => { stream.ReadByte(); throw failure; });
        }
        catch (IOException e) when (e == failure) { return; }
        throw new Exception("I/O error was lost");
    }

    private static void Verify(byte[] expected, byte[] actual)
    {
        if (actual == null || !CryptographicOperations.FixedTimeEquals(expected, actual))
            throw new Exception("SHA-256 mismatch");
    }
}
