using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace UnitTests;

/// <summary>
/// Setup.exe and the in-app updater stage files they run with administrator rights. The staging folder must be
/// created already protected (no window in which another account member can write to it) and must refuse a
/// folder that somebody else prepared. The tests use the current user as the only trustee, so they also run
/// unelevated; production uses SYSTEM and Administrators.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SecureStagingTests : IDisposable
{
    private readonly string _parent = Directory.CreateTempSubdirectory("wap-staging-").FullName;
    private readonly SecurityIdentifier _me = WindowsIdentity.GetCurrent().User!;

    public void Dispose()
    {
        try { Directory.Delete(_parent, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private SecurityIdentifier[] Trustees => new[] { _me };

    [Fact]
    public void ProductionStagingIsNotUnderTheUsersTemp()
    {
        var userTemp = Path.GetFullPath(Path.GetTempPath());
        var root = Path.GetFullPath(SecureStaging.DefaultRoot);

        Assert.False(SecureStaging.IsSameOrInside(root, userTemp));
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"),
            SecureStaging.DefaultRoot,
            ignoreCase: true);
    }

    [Fact]
    public void CreatedFolderIsProtectedAndGrantsOnlyTheTrustees()
    {
        var path = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Test", Trustees, _me);

        Assert.StartsWith(Path.Combine(_parent, "WindowsAppProtector.Test."), path);
        var security = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        Assert.True(security.AreAccessRulesProtected);
        Assert.Equal(_me, security.GetOwner(typeof(SecurityIdentifier)));
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        Assert.NotEmpty(rules);
        Assert.All(rules, rule => Assert.Equal(_me, rule.IdentityReference));
        Assert.True(SecureStaging.IsProtected(path, Trustees));
    }

    [Fact]
    public void FilesUnpackedIntoTheFolderInheritOnlyTheTrustees()
    {
        var path = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Test", Trustees, _me);
        var nested = Directory.CreateDirectory(Path.Combine(path, "payload")).FullName;
        var file = Path.Combine(nested, "Setup.exe");
        File.WriteAllText(file, "x");

        var rules = new FileInfo(file).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        Assert.NotEmpty(rules);
        Assert.All(rules, rule => Assert.Equal(_me, rule.IdentityReference));
    }

    [Fact]
    public void EachCallGetsItsOwnFolder()
    {
        var first = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Test", Trustees, _me);
        var second = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Test", Trustees, _me);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AFolderPreparedBySomebodyElseIsRefused()
    {
        var path = Path.Combine(_parent, "WindowsAppProtector.Test.prepared");
        Directory.CreateDirectory(path);

        Assert.Throws<IOException>(() => SecureStaging.CreateExclusive(path, Trustees, _me));
    }

    [Fact]
    public void AFolderThatInheritsOrGrantsOthersIsNotProtected()
    {
        // A plain folder inherits its parent's (here: the user's temp) access rules.
        var plain = Directory.CreateDirectory(Path.Combine(_parent, "plain")).FullName;
        Assert.False(SecureStaging.IsProtected(plain, Trustees));

        // A protected folder that also lets Users in.
        var path = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Test", Trustees, _me);
        var info = new DirectoryInfo(path);
        var security = info.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Modify, AccessControlType.Allow));
        info.SetAccessControl(security);

        Assert.False(SecureStaging.IsProtected(path, Trustees));
    }

    [Fact]
    public void AMissingFolderIsNotProtected()
    {
        Assert.False(SecureStaging.IsProtected(Path.Combine(_parent, "missing"), Trustees));
    }

    [Fact]
    public void DeleteStaleRemovesOnlyOurEarlierFoldersAndKeepsTheRunningOne()
    {
        var old = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Update", Trustees, _me);
        var running = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Update", Trustees, _me);
        var runningSetup = Path.Combine(running, "package", "Setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(runningSetup)!);
        File.WriteAllText(runningSetup, "x");
        var foreign = Directory.CreateDirectory(Path.Combine(_parent, "WindowsAppProtector.Update.foreign")).FullName;
        var other = SecureStaging.CreateDirectory(_parent, "WindowsAppProtector.Setup", Trustees, _me);

        SecureStaging.DeleteStale(_parent, "WindowsAppProtector.Update", Trustees, runningSetup);

        Assert.False(Directory.Exists(old));
        Assert.True(File.Exists(runningSetup));
        Assert.True(Directory.Exists(foreign));
        Assert.True(Directory.Exists(other));
    }

    [Theory]
    [InlineData(@"C:\Windows\Temp\WindowsAppProtector.Update.1\Setup.exe", @"C:\Windows\Temp\WindowsAppProtector.Update.1", true)]
    [InlineData(@"C:\Windows\Temp\WindowsAppProtector.Update.1", @"C:\Windows\Temp\WindowsAppProtector.Update.1\", true)]
    [InlineData(@"C:\Windows\Temp\WindowsAppProtector.Update.10\Setup.exe", @"C:\Windows\Temp\WindowsAppProtector.Update.1", false)]
    [InlineData(null, @"C:\Windows\Temp\WindowsAppProtector.Update.1", false)]
    public void IsSameOrInsideMatchesWholePathSegments(string? path, string directory, bool expected)
    {
        Assert.Equal(expected, SecureStaging.IsSameOrInside(path!, directory));
    }

    // The production call (SYSTEM and Administrators, owned by Administrators) needs an elevated process, as
    // Setup.exe and the app always are. CI runners are elevated; an unelevated local run checks nothing here.
    [Fact]
    public void ProductionStagingIsOwnedByAdministratorsWhenElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            return;
        }

        var path = SecureStaging.CreateDirectory("WindowsAppProtector.UnitTest");
        try
        {
            Assert.True(SecureStaging.IsSameOrInside(path, SecureStaging.DefaultRoot));
            var security = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            Assert.Equal(WapSecurity.AdminsSid, security.GetOwner(typeof(SecurityIdentifier)));
            Assert.True(SecureStaging.IsProtected(path, new[] { WapSecurity.SystemSid, WapSecurity.AdminsSid }));
            Assert.False(SecureStaging.IsProtected(path, new[] { _me }));
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [Fact]
    public void InvalidPrefixIsRejected()
    {
        Assert.Throws<ArgumentException>(() => SecureStaging.CreateDirectory(_parent, @"..\x", Trustees, _me));
        Assert.Throws<ArgumentException>(() => SecureStaging.CreateDirectory(_parent, "", Trustees, _me));
    }
}
