using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace UnitTests;

/// <summary>Restoring policy.json and secrets.json from the copy kept beside them.</summary>
public sealed class SettingsHealingTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wap-heal-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PolicyPath => Path.Combine(_directory, "policy.json");
    private string SecretsPath => Path.Combine(_directory, "secrets.json");

    private void StorePolicyWithBackup(long revision)
    {
        PolicyStore.WriteAtomic(PolicyPath, new PolicyDocument { Revision = revision });
        PolicyStore.BackUp<PolicyDocument>(PolicyPath);
    }

    [Fact]
    public void DeletedSecretsAreRestoredWithTheSamePin()
    {
        PolicyStore.WriteAtomic(SecretsPath, new SecretsDocument { AppPin = PinHash.Create("482913") });
        PolicyStore.BackUp<SecretsDocument>(SecretsPath);
        File.Delete(SecretsPath);

        Assert.True(PolicyStore.Heal<SecretsDocument>(SecretsPath));
        Assert.True(PinHash.Verify("482913", PolicyStore.Read<SecretsDocument>(SecretsPath)!.AppPin));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    public void DamagedPolicyIsRestoredAndKeptAside(string damage)
    {
        StorePolicyWithBackup(7);
        File.WriteAllText(PolicyPath, damage);

        Assert.True(PolicyStore.Heal<PolicyDocument>(PolicyPath));
        Assert.Equal(7, PolicyStore.Read<PolicyDocument>(PolicyPath)!.Revision);
        Assert.Equal(damage, File.ReadAllText(PolicyPath + ".damaged"));
    }

    [Fact]
    public void SecretsWithABrokenPinRecordCountAsDamaged()
    {
        PolicyStore.WriteAtomic(SecretsPath, new SecretsDocument { AppPin = PinHash.Create("482913") });
        PolicyStore.BackUp<SecretsDocument>(SecretsPath);
        PolicyStore.WriteAtomic(SecretsPath, new SecretsDocument { AppPin = new PinRecord { Salt = "x", Hash = "y" } });

        Assert.True(PolicyStore.Heal<SecretsDocument>(SecretsPath));
        Assert.True(PinHash.Verify("482913", PolicyStore.Read<SecretsDocument>(SecretsPath)!.AppPin));
    }

    [Fact]
    public void AGoodFileIsLeftAlone()
    {
        StorePolicyWithBackup(1);
        PolicyStore.WriteAtomic(PolicyPath, new PolicyDocument { Revision = 2 });

        Assert.False(PolicyStore.Heal<PolicyDocument>(PolicyPath));
        Assert.Equal(2, PolicyStore.Read<PolicyDocument>(PolicyPath)!.Revision);
    }

    [Fact]
    public void AFileFromANewerVersionIsNeverOverwritten()
    {
        StorePolicyWithBackup(1);
        PolicyStore.WriteAtomic(PolicyPath, new PolicyDocument { SchemaVersion = 99, Revision = 5 });

        Assert.False(PolicyStore.Heal<PolicyDocument>(PolicyPath));
        Assert.Equal(99, PolicyStore.Read<PolicyDocument>(PolicyPath)!.SchemaVersion);
    }

    [Fact]
    public void AnUnchangedFileIsNotCopiedAgain()
    {
        // The service backs up on every apply and watches the folder: a needless write would trigger the next apply.
        StorePolicyWithBackup(1);
        var earlier = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(PolicyPath + ".bak", earlier);

        PolicyStore.BackUp<PolicyDocument>(PolicyPath);

        Assert.Equal(earlier, File.GetLastWriteTimeUtc(PolicyPath + ".bak"));
    }

    [Fact]
    public void ADamagedFileNeverReplacesTheGoodBackup()
    {
        StorePolicyWithBackup(3);
        File.WriteAllText(PolicyPath, "{ not json");

        PolicyStore.BackUp<PolicyDocument>(PolicyPath);

        Assert.Equal(3, PolicyStore.Read<PolicyDocument>(PolicyPath + ".bak")!.Revision);
    }

    [Fact]
    public void NothingIsRestoredWithoutAUsableBackup()
    {
        Assert.False(PolicyStore.Heal<PolicyDocument>(PolicyPath));
        File.WriteAllText(PolicyPath + ".bak", "{ not json");
        Assert.False(PolicyStore.Heal<PolicyDocument>(PolicyPath));
        Assert.False(File.Exists(PolicyPath));
    }
}

/// <summary>The PIN check in front of Uninstall.bat.</summary>
public sealed class UninstallGuardTests
{
    private readonly PinRecord _record = PinHash.Create("482913");
    private readonly Queue<string> _typed = new();
    private readonly List<TimeSpan> _waits = new();
    private LaunchAttemptState _stored = new();
    private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private int _prompts;

    private bool Run(PinRecord? record, params string[] typed)
    {
        foreach (string pin in typed) _typed.Enqueue(pin);
        return UninstallGuard.Verify(record!,
            () => new LaunchAttemptState { Failed = _stored.Failed, DeadlineUtcTicks = _stored.DeadlineUtcTicks },
            state => _stored = state,
            () => { _prompts++; return _typed.Count == 0 ? string.Empty : _typed.Dequeue(); },
            () => _now,
            wait => { _waits.Add(wait); _now += wait; },
            _ => { });
    }

    [Fact]
    public void NoPinMeansNoPrompt()
    {
        Assert.True(Run(null));
        Assert.True(Run(new PinRecord()));
        Assert.Equal(0, _prompts);
    }

    [Fact]
    public void TheRightPinAllowsAndClearsTheFailureCount()
    {
        _stored.Failed = 3;
        Assert.True(Run(_record, "482913"));
        Assert.Equal(0, _stored.Failed);
    }

    [Fact]
    public void CancellingRefusesAndIsNotCounted()
    {
        Assert.False(Run(_record));
        Assert.Equal(0, _stored.Failed);
    }

    [Fact]
    public void EveryWrongPinWaitsLonger()
    {
        Assert.True(Run(_record, "1", "2", "3", "482913"));
        Assert.Equal(new[] { 1d, 2d, 4d }, _waits.Select(w => w.TotalSeconds));
    }

    [Fact]
    public void FiveWrongPinsBlockEvenTheRightOneOnTheNextRun()
    {
        Assert.False(Run(_record, "1", "2", "3", "4", "5"));
        Assert.Equal(5, _stored.Failed);

        _typed.Clear();
        _prompts = 0;
        Assert.False(Run(_record, "482913"));
        Assert.Equal(0, _prompts);

        _now = new DateTime(_stored.DeadlineUtcTicks, DateTimeKind.Utc).AddSeconds(1);
        Assert.True(Run(_record));
    }

    [Fact]
    public void TheAttemptIsStoredBeforeThePinIsChecked()
    {
        // Closing the console during the check must not give a free guess.
        var saved = new List<int>();
        UninstallGuard.Verify(_record, () => new LaunchAttemptState(), state => saved.Add(state.Failed),
            () => "482913", () => _now, _ => { }, _ => { });
        Assert.Equal(new[] { 1, 0 }, saved);
    }

    [Fact]
    public void AClockMovedBackCannotBlockForLongerThanTheLongestLockout()
    {
        _stored = new LaunchAttemptState { Failed = 9, DeadlineUtcTicks = _now.AddDays(30).Ticks };
        Assert.False(Run(_record, "482913"));
        _now = _now.AddSeconds(901);
        Assert.True(Run(_record));
    }
}

/// <summary>The service's access rights and the two uninstall scripts.</summary>
public sealed class ServiceProtectionTests
{
    private const int ChangeConfig = 0x2, Start = 0x10, Stop = 0x20, Pause = 0x40, Delete = 0x10000, WriteDac = 0x40000;

    private static int Rights(string sddl, WellKnownSidType type)
    {
        var sid = new SecurityIdentifier(type, null);
        return new RawSecurityDescriptor(sddl).DiscretionaryAcl!.Cast<CommonAce>()
            .Where(ace => ace.SecurityIdentifier == sid && ace.AceQualifier == AceQualifier.AccessAllowed)
            .Aggregate(0, (mask, ace) => mask | ace.AccessMask);
    }

    [Fact]
    public void HardenedServiceCannotBeStoppedOrDeletedDirectly()
    {
        int admins = Rights(WapSecurity.ServiceSddlHardened, WellKnownSidType.BuiltinAdministratorsSid);
        Assert.Equal(0, admins & (Stop | Pause | Delete | ChangeConfig));
        // Setup.exe and Uninstall.bat need these two to start the service and to give the rights back.
        Assert.Equal(Start | WriteDac, admins & (Start | WriteDac));
        Assert.NotEqual(0, Rights(WapSecurity.ServiceSddlHardened, WellKnownSidType.LocalSystemSid) & Stop);
        foreach (var type in new[] { WellKnownSidType.InteractiveSid, WellKnownSidType.ServiceSid })
            Assert.Equal(0, Rights(WapSecurity.ServiceSddlHardened, type) & (Start | Stop | Delete | WriteDac));
    }

    [Fact]
    public void RestoredRightsAllowStopAndDelete()
    {
        int admins = Rights(WapSecurity.ServiceSddlRestored, WellKnownSidType.BuiltinAdministratorsSid);
        Assert.Equal(Stop | Delete, admins & (Stop | Delete));
    }

    private static string Source(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "VERSION"))) directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, relative));
    }

    [Fact]
    public void PackagedUninstallScriptChecksThePinBeforeRemovingAnything()
    {
        string script = Source("src/Installer/Uninstall.bat");
        int verify = script.IndexOf("--uninstall-verify", StringComparison.Ordinal);
        int restore = script.IndexOf(WapSecurity.ServiceSddlRestored, StringComparison.Ordinal);
        int stop = script.IndexOf("sc stop", StringComparison.Ordinal);
        Assert.True(verify > 0 && verify < restore && restore < stop);
        Assert.Contains("exit /b 1", script.Substring(verify, restore - verify));
    }

    [Fact]
    public void InstalledUninstallScriptChecksThePinBeforeRemovingAnything()
    {
        string setup = Source("src/Installer/Setup.cs");
        setup = setup.Substring(setup.IndexOf("void WriteUninstaller", StringComparison.Ordinal));
        int verify = setup.IndexOf("--uninstall-verify", StringComparison.Ordinal);
        int prepare = setup.IndexOf("--uninstall-prepare", StringComparison.Ordinal);
        int restore = setup.IndexOf("WapSecurity.ServiceSddlRestored", StringComparison.Ordinal);
        int stop = setup.IndexOf("sc stop", StringComparison.Ordinal);
        Assert.True(verify > 0 && verify < prepare && prepare < restore && restore < stop);
        Assert.Contains("exit /b 1", setup.Substring(verify, prepare - verify));
    }
}
