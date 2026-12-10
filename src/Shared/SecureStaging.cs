using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

// Where elevated code (Setup.exe, the in-app updater) unpacks or downloads files that it then runs or copies.
//
// The user's %TEMP% must not be used for that: a program running unelevated in the same account can write
// there and swap a DLL or executable between the moment it is checked and the moment it runs elevated.
// A staging folder is instead created under %SystemRoot%\Temp, with a fresh random name and, in the same
// call that creates it, a protected DACL granting only SYSTEM and Administrators. Standard users may create
// their own entries in %SystemRoot%\Temp but cannot list, rename or delete other entries there.
//
// C# 5 (csc of .NET Framework for Setup.exe) and net8.0 (the app and the unit tests) both compile this file.
#if NET5_0_OR_GREATER
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
internal static class SecureStaging
{
    internal static string DefaultRoot
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"); }
    }

    // Production use: only SYSTEM and Administrators may access the folder, and Administrators owns it.
    internal static string CreateDirectory(string prefix)
    {
        var trustees = new[] { WapSecurity.SystemSid, WapSecurity.AdminsSid };
        return CreateDirectory(DefaultRoot, prefix, trustees, WapSecurity.AdminsSid);
    }

    internal static string CreateDirectory(
        string parent, string prefix, IList<SecurityIdentifier> trustees, SecurityIdentifier owner)
    {
        if (string.IsNullOrEmpty(prefix) || prefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Invalid staging folder prefix.", "prefix");

        string path = Path.Combine(parent, prefix + "." + Guid.NewGuid().ToString("N"));
        CreateExclusive(path, trustees, owner);
        return path;
    }

    // Creates exactly this folder with its protected security descriptor; fails if anything is already there.
    internal static void CreateExclusive(string path, IList<SecurityIdentifier> trustees, SecurityIdentifier owner)
    {
        if (Directory.Exists(path) || File.Exists(path))
            throw new IOException("Staging folder already exists: " + path);

        DirectorySecurity security = BuildSecurity(trustees, owner);
#if NET5_0_OR_GREATER
        FileSystemAclExtensions.CreateDirectory(security, path);
#else
        Directory.CreateDirectory(path, security);
#endif
        if (!IsProtected(path, trustees))
        {
            throw new IOException("Staging folder is not protected as expected: " + path);
        }
    }

    internal static DirectorySecurity BuildSecurity(IList<SecurityIdentifier> trustees, SecurityIdentifier owner)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        if (owner != null)
        {
            security.SetOwner(owner);
        }

        foreach (SecurityIdentifier trustee in trustees)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                trustee,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        return security;
    }

    // True when the folder is a real directory (no junction or symlink), does not inherit from its parent,
    // grants access to nobody but the trustees, and is owned by one of them.
    internal static bool IsProtected(string path, IList<SecurityIdentifier> trustees)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;

#if NET5_0_OR_GREATER
            DirectorySecurity security = FileSystemAclExtensions.GetAccessControl(
                info, AccessControlSections.Access | AccessControlSections.Owner);
#else
            DirectorySecurity security = info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
#endif
            if (!security.AreAccessRulesProtected)
                return false;

            var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner == null || !Contains(trustees, owner))
                return false;

            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow &&
                    !Contains(trustees, rule.IdentityReference as SecurityIdentifier))
                {
                    return false;
                }
            }

            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    // Best effort removal of earlier staging folders with this prefix that this code created itself.
    // `keep` (a folder or a file) protects the staging folder that contains it.
    internal static void DeleteStale(string parent, string prefix, IList<SecurityIdentifier> trustees, string keep)
    {
        try
        {
            foreach (string directory in Directory.GetDirectories(parent, prefix + ".*"))
            {
                if (IsSameOrInside(keep, directory))
                    continue;
                if (!IsProtected(directory, trustees))
                    continue;
                try { Directory.Delete(directory, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void DeleteStale(string prefix, string keep)
    {
        DeleteStale(DefaultRoot, prefix, new[] { WapSecurity.SystemSid, WapSecurity.AdminsSid }, keep);
    }

    internal static bool IsSameOrInside(string path, string directory)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Contains(IList<SecurityIdentifier> trustees, SecurityIdentifier sid)
    {
        if (sid == null) return false;
        foreach (SecurityIdentifier trustee in trustees)
        {
            if (trustee.Equals(sid)) return true;
        }

        return false;
    }
}
