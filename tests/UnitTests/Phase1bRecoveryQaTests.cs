using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using Xunit;

namespace UnitTests;

internal static class Phase1bRepo
{
    public static string Read(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "VERSION")))
            directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, relative));
    }

    public static string Version => Read("VERSION").Trim();
}

/// <summary>config.json from a 1.x install: damaged files, and when a migration may run at all.</summary>
public sealed class LegacyMigrationRecoveryTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wap-mig-").FullName;
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Put(string name, byte[] content)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 })] // zero-filled after a power loss
    [InlineData(new byte[] { (byte)'{', (byte)'"' })]     // cut off
    [InlineData(new byte[0])]
    public void DamagedLegacyConfigIsReportedAsInvalidData(byte[] content)
    {
        var error = Assert.Throws<InvalidDataException>(
            () => LegacyMigration.ReadLegacyConfig(Put("config.json", content)));
        Assert.Contains("config.json", error.Message);
    }

    [Fact]
    public void LegacyConfigAloneIsMigrated()
    {
        string legacy = Put("config.json", "{}"u8.ToArray());
        Assert.True(LegacyMigration.IsDue(legacy, Path.Combine(_directory, "policy.json")));
    }

    [Theory]
    [InlineData("policy.json")]
    [InlineData("policy.json.bak")] // deleted policy.json: the backup restores it, the old config must not win
    public void LeftoverLegacyConfigNeverReplacesAnAlreadyMigratedPolicy(string existing)
    {
        string legacy = Put("config.json", "{}"u8.ToArray());
        Put(existing, "{}"u8.ToArray());
        Assert.False(LegacyMigration.IsDue(legacy, Path.Combine(_directory, "policy.json")));
    }
}

/// <summary>The log keeps receiving lines even when it cannot be rotated.</summary>
public sealed class LogRotationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wap-log-").FullName;
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string FullLog()
    {
        string path = Path.Combine(_directory, "service.log");
        File.WriteAllBytes(path, new byte[1024 * 1024]);
        return path;
    }

    [Fact]
    public void AFullLogIsRotatedAndTheNewLineStartsAFreshFile()
    {
        string path = FullLog();
        WapLog.Info("service", path, "after.rotation");
        Assert.Equal(1024 * 1024, new FileInfo(path + ".1").Length);
        Assert.Contains("after.rotation", File.ReadAllText(path));
    }

    [Fact]
    public void ABlockedRotationDoesNotLoseTheLine()
    {
        string path = FullLog();
        File.WriteAllText(path + ".2", "older");
        Directory.CreateDirectory(path + ".3"); // the oldest generation cannot be written
        WapLog.Info("service", path, "still.logged");
        Assert.Contains("still.logged", File.ReadAllText(path));
    }
}

/// <summary>What the release zip and the documents say has to match what is built and installed.</summary>
public sealed class ReleaseConsistencyTests
{
    [Theory]
    [InlineData("src/Installer/Setup.cs", "AppVersion = \"{0}\"")]
    [InlineData("src/Avalonia/WindowsAppProtector.App.csproj", "<Version>{0}</Version>")]
    [InlineData("src/Avalonia/WindowsAppProtector.App.csproj", "<InformationalVersion>{0}</InformationalVersion>")]
    [InlineData("src/Installer/README.txt", "Version: {0}")]
    public void EveryShippedVersionMatchesTheVersionFile(string file, string pattern)
    {
        Assert.Contains(string.Format(pattern, Phase1bRepo.Version), Phase1bRepo.Read(file));
    }

    [Fact]
    public void ZipReadmeNamesTheRepositoryTheUpdaterDownloadsFrom()
    {
        string updater = Phase1bRepo.Read("src/Avalonia/Services/GitHubUpdateService.cs");
        string owner = Regex.Match(updater, "const string Owner = \"([^\"]+)\"").Groups[1].Value;
        string repository = Regex.Match(updater, "const string Repository = \"([^\"]+)\"").Groups[1].Value;
        Assert.Contains($"{owner}/{repository}.", Phase1bRepo.Read("src/Installer/README.txt"));
    }

    [Fact]
    public void ReadmeNamesTheFolderSetupInstallsInto()
    {
        string readme = Phase1bRepo.Read("README.md");
        Assert.Contains(@"`C:\Program Files\Windows App Protector`", readme);
        Assert.DoesNotContain(@"Windows App Protector <버전>", readme);
    }

    [Theory]
    [InlineData("--uninstall-prepare")]                          // hidden locked windows are shown again
    [InlineData("taskkill /IM WindowsAppProtector.WindowAgent.exe")] // the agent holds the install folder open
    [InlineData(@"%LocalAppData%\WindowsAppProtector.WinUI")]    // per-user logs
    public void PackagedUninstallerDoesWhatTheInstalledOneDoes(string step)
    {
        Assert.Contains(step, Phase1bRepo.Read("src/Installer/Uninstall.bat"));
    }

    [Fact]
    public void PackagedUninstallerPreparesOnlyAfterThePinAndBeforeStoppingTheService()
    {
        string script = Phase1bRepo.Read("src/Installer/Uninstall.bat");
        int verify = script.IndexOf("--uninstall-verify", StringComparison.Ordinal);
        int prepare = script.IndexOf("--uninstall-prepare", StringComparison.Ordinal);
        int stop = script.IndexOf("sc stop", StringComparison.Ordinal);
        Assert.True(verify > 0 && verify < prepare && prepare < stop);
    }
}
