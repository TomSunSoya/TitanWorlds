using System;
using System.IO;

namespace TitanWorlds.Configuration
{
    internal static class ProfileFileWrite
    {
        internal static void WithTemporary(string path, byte[] bytes, Action<string> commit)
        {
            string temporary = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }
                commit(temporary);
            }
            finally { DeleteTemporary(temporary); }
        }

        internal static void ReplaceWithBackup(string temporary, string path)
        {
            string backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
            try { File.Replace(temporary, path, backup); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // Windows can fail to move the replacement after moving the original to the backup.
                if (File.Exists(backup) && !File.Exists(path))
                {
                    try { File.Move(backup, path); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (File.Exists(backup))
                    throw new IOException("Profile replacement failed. The previous file is retained at " + backup + ".", error);
                throw;
            }
            DeleteTemporary(backup);
        }

        private static void DeleteTemporary(string path)
        {
            // A cleanup failure leaves the file available on disk and must not mask the write result.
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
