using System;
using System.IO;
using System.Threading;

// Swaps a finished temporary file into place. Shared by the policy files, enforcement.txt and the agent journal.
internal static class FileSwap
{
    // About 1.5 to 3 seconds in all, for a write that meets another program holding or replacing the file.
    private static readonly int[] Delays = { 20, 50, 100, 200, 400, 800 };

    // File.Replace fails at once when anything else (a scanner, an indexer, a backup tool) has the file at that
    // moment, e.g. with ERROR_UNABLE_TO_REMOVE_REPLACED (1175). The stored file is untouched then, so try again.
    // The final error names the file, which the message from Windows does not.
    internal static void SwapIn(string temporary, string path)
    {
        var random = new Random(Guid.NewGuid().GetHashCode());
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                if (attempt >= Delays.Length)
                    throw new IOException(Path.GetFileName(path) + ": " + ex.Message +
                        " (error " + (ex.HResult & 0xFFFF) + ")", ex);
                Thread.Sleep(Delays[attempt] + random.Next(Delays[attempt]));
            }
        }
    }
}
