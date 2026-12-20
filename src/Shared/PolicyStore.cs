using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Threading;

// Reads and atomically writes policy.json, secrets.json and ui.json.
internal static class PolicyStore
{
    private const int LockTimeoutMilliseconds = 10000;
    private static readonly int[] RetryDelays = { 50, 100, 200 };

    // The policy, secrets and ui files are a few kilobytes; a file this large is damaged or not ours.
    internal const long MaxFileBytes = 16L * 1024 * 1024;

    // Returns null when the file does not exist. Throws InvalidDataException when it cannot be parsed.
    internal static T Read<T>(string path) where T : class
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return null;
                byte[] bytes;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > MaxFileBytes)
                        throw new InvalidDataException("File is too large: " + Path.GetFileName(path));
                    bytes = new byte[stream.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int count = stream.Read(bytes, offset, bytes.Length - offset);
                        if (count == 0) break;
                        offset += count;
                    }
                    if (offset != bytes.Length) Array.Resize(ref bytes, offset);
                }

                int start = 0;
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) start = 3;
                if (bytes.Length - start == 0) throw new InvalidDataException("File is empty: " + path);
                using (var memory = new MemoryStream(bytes, start, bytes.Length - start))
                {
                    var serializer = new DataContractJsonSerializer(typeof(T));
                    T value;
                    try { value = serializer.ReadObject(memory) as T; }
                    catch (Exception ex)
                    {
                        // Bytes that are not JSON at all (a file of zeros after a power loss) raise an XmlException.
                        // Matched by name: the C# 5 components that share this file do not reference System.Xml.
                        if (ex.GetType().FullName != "System.Xml.XmlException") throw;
                        throw new InvalidDataException("Cannot parse " + Path.GetFileName(path) + ": " + ex.Message, ex);
                    }
                    if (value == null) throw new InvalidDataException("File has no content: " + path);
                    return value;
                }
            }
            catch (FileNotFoundException) { return null; }      // removed between the check and the open
            catch (DirectoryNotFoundException) { return null; }
            catch (InvalidDataException) { throw; }
            catch (IOException)
            {
                if (attempt >= RetryDelays.Length) throw;
                Thread.Sleep(RetryDelays[attempt]);
            }
            catch (System.Runtime.Serialization.SerializationException ex)
            {
                throw new InvalidDataException("Cannot parse " + Path.GetFileName(path) + ": " + ex.Message, ex);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("Cannot parse " + Path.GetFileName(path) + ": " + ex.Message, ex);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException("Cannot parse " + Path.GetFileName(path) + ": " + ex.Message, ex);
            }
            catch (InvalidCastException ex)
            {
                throw new InvalidDataException("Cannot parse " + Path.GetFileName(path) + ": " + ex.Message, ex);
            }
        }
    }

    // Temp file in the same folder, flushed to disk, then swapped in so readers never see a partial file.
    internal static void WriteAtomic<T>(string path, T value) where T : class
    {
        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                stream.Flush(true);
            }
            FileSwap.SwapIn(temporary, path);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // ---- policy.json -------------------------------------------------------------------------------

    // Null when policy.json does not exist yet. Throws on an unknown SchemaVersion.
    internal static PolicyDocument LoadPolicy()
    {
        var policy = Read<PolicyDocument>(WapPaths.PolicyFile);
        if (policy == null) return null;
        if (policy.SchemaVersion != PolicyDocument.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported policy schema version " + policy.SchemaVersion + ".");
        if (policy.Apps == null) policy.Apps = new System.Collections.Generic.List<AppPolicy>();
        policy.Apps.RemoveAll(delegate(AppPolicy app) { return app == null; });
        foreach (AppPolicy app in policy.Apps)
        {
            if (string.IsNullOrEmpty(app.Id)) app.Id = Guid.NewGuid().ToString("N");
            if (app.Launch == null) app.Launch = new LaunchPolicy();
        }
        return policy;
    }

    internal static SecretsDocument LoadSecrets()
    {
        var secrets = Read<SecretsDocument>(WapPaths.SecretsFile);
        if (secrets == null) return new SecretsDocument();
        if (secrets.SchemaVersion != SecretsDocument.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported secrets schema version " + secrets.SchemaVersion + ".");
        if (secrets.AppPin == null) secrets.AppPin = new PinRecord();
        if (secrets.AppPins == null) secrets.AppPins = new System.Collections.Generic.List<AppPinEntry>();
        if (!PinHash.IsValid(secrets.AppPin))
            throw new InvalidDataException("secrets.json contains an invalid PIN record.");
        foreach (AppPinEntry entry in secrets.AppPins)
            if (entry == null || entry.Pin == null || !PinHash.IsValid(entry.Pin))
                throw new InvalidDataException("secrets.json contains an invalid app PIN record.");
        return secrets;
    }

    // Bumps the revision under the write lock and returns the revision that was stored.
    internal static long SavePolicy(PolicyDocument policy)
    {
        return Save(policy, null);
    }

    // Writes secrets first, then the policy that references them, under one lock.
    internal static long Save(PolicyDocument policy, SecretsDocument secrets)
    {
        if (policy == null) throw new ArgumentNullException("policy");
        policy.SchemaVersion = PolicyDocument.CurrentSchemaVersion;
        using (WapSecurity.AcquirePolicyLock(LockTimeoutMilliseconds))
        {
            long current = 0;
            try
            {
                var stored = Read<PolicyDocument>(WapPaths.PolicyFile);
                if (stored != null) current = stored.Revision;
            }
            catch (InvalidDataException) { }
            if (secrets != null)
            {
                WriteAtomic(WapPaths.SecretsFile, secrets);
                BackUp<SecretsDocument>(WapPaths.SecretsFile);
            }
            policy.Revision = Math.Max(current, policy.Revision) + 1;
            WriteAtomic(WapPaths.PolicyFile, policy);
            BackUp<PolicyDocument>(WapPaths.PolicyFile);
            return policy.Revision;
        }
    }

    internal static void SaveSecrets(SecretsDocument secrets)
    {
        using (WapSecurity.AcquirePolicyLock(LockTimeoutMilliseconds))
        {
            WriteAtomic(WapPaths.SecretsFile, secrets);
            BackUp<SecretsDocument>(WapPaths.SecretsFile);
        }
    }

    // ---- self-healing ------------------------------------------------------------------------------
    // policy.json and secrets.json each keep a copy of their last usable contents in "<name>.bak", in the same
    // SYSTEM-and-Administrators folder. It undoes accidents and damage (a deleted or half-written file), not an
    // administrator: whoever can delete the file can delete the copy too.

    internal const string BackupSuffix = ".bak";
    internal const string DamagedSuffix = ".damaged";

    // Foreign is a readable file of another schema version: it is neither copied nor replaced.
    private enum FileState { Missing, Damaged, Foreign, Usable }

    // Restores both files where needed and returns the names of those that were restored.
    internal static System.Collections.Generic.List<string> HealDocuments()
    {
        var restored = new System.Collections.Generic.List<string>();
        using (WapSecurity.AcquirePolicyLock(LockTimeoutMilliseconds))
        {
            if (Heal<SecretsDocument>(WapPaths.SecretsFile)) restored.Add(Path.GetFileName(WapPaths.SecretsFile));
            if (Heal<PolicyDocument>(WapPaths.PolicyFile)) restored.Add(Path.GetFileName(WapPaths.PolicyFile));
        }
        return restored;
    }

    internal static void BackUpDocuments()
    {
        using (WapSecurity.AcquirePolicyLock(LockTimeoutMilliseconds))
        {
            BackUp<SecretsDocument>(WapPaths.SecretsFile);
            BackUp<PolicyDocument>(WapPaths.PolicyFile);
        }
    }

    // Copies a usable file over its backup. Best effort: a failed copy must not fail the save it follows.
    internal static void BackUp<T>(string path) where T : class
    {
        try
        {
            if (Probe<T>(path) == FileState.Usable && !SameContent(path, path + BackupSuffix))
                CopyAtomic(path, path + BackupSuffix);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Puts the backup back when the file is gone or cannot be used. The damaged file is kept beside it.
    internal static bool Heal<T>(string path) where T : class
    {
        try
        {
            FileState state = Probe<T>(path);
            if (state == FileState.Usable || state == FileState.Foreign) return false;
            if (Probe<T>(path + BackupSuffix) != FileState.Usable) return false;
            if (state == FileState.Damaged) File.Copy(path, path + DamagedSuffix, true);
            CopyAtomic(path + BackupSuffix, path);
            return true;
        }
        // A file that is only held by another program right now is not damaged; try again later.
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static FileState Probe<T>(string path) where T : class
    {
        T value;
        try { value = Read<T>(path); }
        catch (InvalidDataException) { return FileState.Damaged; }
        if (value == null) return FileState.Missing;

        var policy = value as PolicyDocument;
        if (policy != null)
            return policy.SchemaVersion == PolicyDocument.CurrentSchemaVersion ? FileState.Usable : FileState.Foreign;

        var secrets = value as SecretsDocument;
        if (secrets != null)
        {
            if (secrets.SchemaVersion != SecretsDocument.CurrentSchemaVersion) return FileState.Foreign;
            if (secrets.AppPin != null && !PinHash.IsValid(secrets.AppPin)) return FileState.Damaged;
            if (secrets.AppPins != null)
                foreach (AppPinEntry entry in secrets.AppPins)
                    if (entry == null || entry.Pin == null || !PinHash.IsValid(entry.Pin)) return FileState.Damaged;
        }
        return FileState.Usable;
    }

    private static bool SameContent(string first, string second)
    {
        if (!File.Exists(second)) return false;
        byte[] a = File.ReadAllBytes(first);
        byte[] b = File.ReadAllBytes(second);
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    private static void CopyAtomic(string source, string target)
    {
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] bytes = File.ReadAllBytes(source);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            FileSwap.SwapIn(temporary, target);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // ---- ui.json -----------------------------------------------------------------------------------

    // False when ui.json cannot be used: the prompt then looks as it does by default.
    internal static bool RandomizePinPad()
    {
        try { return LoadUi().RandomizePinPad; }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static UiSettings LoadUi()
    {
        var ui = Read<UiSettings>(WapPaths.UiSettingsFile);
        if (ui == null) return new UiSettings();
        if (ui.GlobalHotkeys == null) ui.GlobalHotkeys = new System.Collections.Generic.List<HotkeyEntry>();
        return ui;
    }

    internal static void SaveUi(UiSettings ui)
    {
        using (WapSecurity.AcquirePolicyLock(LockTimeoutMilliseconds))
            WriteAtomic(WapPaths.UiSettingsFile, ui);
    }
}
