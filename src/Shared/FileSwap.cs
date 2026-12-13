using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

// Swaps a finished temporary file into place. Shared by the policy files, enforcement.txt and the agent journal.
internal static class FileSwap
{
    // About 1.5 to 3 seconds in all, for a write that meets another program holding or replacing the file.
    private static readonly int[] Delays = { 20, 50, 100, 200, 400, 800 };

    // Our own temporary files ("name.<32 hex>.tmp") older than this belong to a write that has ended.
    internal static readonly TimeSpan StaleTemporaryAge = TimeSpan.FromMinutes(2);

    // One swap per target at a time in this process. Two replacements racing each other are what make Windows
    // fail with 1175 and leave "name~RFxxxx.TMP" behind, and the clean-up below must not delete the copy
    // that a replacement still in flight is using. policy.json and secrets.json are also written under the
    // cross-process policy lock (PolicyStore.Save).
    private static readonly Dictionary<string, object> Gates = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

    private static object GateFor(string path)
    {
        string key = Path.GetFullPath(path);
        lock (Gates)
        {
            object gate;
            if (!Gates.TryGetValue(key, out gate)) { gate = new object(); Gates.Add(key, gate); }
            return gate;
        }
    }

    // File.Replace fails at once when anything else (a scanner, an indexer, a backup tool) has the file at that
    // moment, e.g. with ERROR_UNABLE_TO_REMOVE_REPLACED (1175). The stored file is untouched then, so try again.
    // The final error names the file, which the message from Windows does not.
    internal static void SwapIn(string temporary, string path)
    {
        lock (GateFor(path))
        {
            var random = new Random(Guid.NewGuid().GetHashCode());
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                    break;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                    // A temporary file that is gone cannot be swapped in by waiting; fail at once, not after 3 s.
                    if (!File.Exists(temporary)) throw;
                    if (attempt >= Delays.Length)
                    {
                        RemoveLeftovers(path, temporary);
                        throw new IOException(Path.GetFileName(path) + ": " + ex.Message +
                            " (error " + (ex.HResult & 0xFFFF) + ")", ex);
                    }
                    Thread.Sleep(Delays[attempt] + random.Next(Delays[attempt]));
                }
            }
            RemoveLeftovers(path, temporary);
        }
    }

    // File.Replace renames the old file to "name~RFxxxx.TMP" and then deletes it. When another program has the
    // old file open at that moment (a virus scanner, the search indexer, a backup or security tool), the delete
    // fails and the copy stays, holding the previous contents (for secrets.json, the previous PIN records).
    // Our own temporary file can stay the same way when its delete in a finally block is refused.
    // Best effort: a leftover still held open is left for the next write.
    internal static void RemoveLeftovers(string path, string current = null)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path));
        string name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(name)) return;
        string[] candidates;
        try { candidates = Directory.GetFiles(directory, name + "*"); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        DateTime staleBefore = DateTime.UtcNow - StaleTemporaryAge;
        foreach (string candidate in candidates)
        {
            string candidateName = Path.GetFileName(candidate);
            bool replaceLeftover = IsReplaceLeftover(name, candidateName);
            bool ownTemporary = IsOwnTemporary(name, candidateName);
            if (!replaceLeftover && !ownTemporary) continue;
            if (current != null && string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(current),
                StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                // Another writer's temporary file may still be in use; only a stale one is ours to remove.
                if (ownTemporary && File.GetLastWriteTimeUtc(candidate) > staleBefore) continue;
                File.SetAttributes(candidate, FileAttributes.Normal);
                File.Delete(candidate);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // "secrets.json~RF1a2b3c.TMP": the copy File.Replace (ReplaceFile) could not delete.
    internal static bool IsReplaceLeftover(string name, string candidate)
    {
        if (candidate.Length <= name.Length + 7) return false;
        if (!candidate.StartsWith(name + "~RF", StringComparison.OrdinalIgnoreCase)) return false;
        if (!candidate.EndsWith(".TMP", StringComparison.OrdinalIgnoreCase)) return false;
        string middle = candidate.Substring(name.Length + 3, candidate.Length - name.Length - 7);
        foreach (char c in middle) if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    // "secrets.json.0123456789abcdef0123456789abcdef.tmp": PolicyStore.WriteAtomic, enforcement.txt, journal.
    internal static bool IsOwnTemporary(string name, string candidate)
    {
        if (candidate.Length != name.Length + 1 + 32 + 4) return false;
        if (!candidate.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)) return false;
        if (!candidate.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
        for (int i = name.Length + 1; i < name.Length + 33; i++) if (!Uri.IsHexDigit(candidate[i])) return false;
        return true;
    }

    // Names the watchers should ignore: the swap's temporary and leftover files, not the file itself.
    internal static bool IsSwapTemporary(string name)
    {
        return name != null && (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.IndexOf("~RF", StringComparison.OrdinalIgnoreCase) >= 0);
    }
}
