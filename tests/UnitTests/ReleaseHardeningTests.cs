using WindowsAppProtector.Services;
using Xunit;

namespace UnitTests;

/// <summary>v2.2.0: where the updater may download from, and how Setup.exe starts system tools.</summary>
public sealed class ReleaseHardeningTests
{
    [Theory]
    [InlineData("https://github.com/droidbin/App-Pin-Guard/releases/download/v2.2.0/Setup.exe", true)]
    [InlineData("https://github.com/DroidBin/app-pin-guard/releases/download/v2.2.0/Setup.exe", true)]
    [InlineData("http://github.com/droidbin/App-Pin-Guard/releases/download/v2.2.0/Setup.exe", false)]
    [InlineData("https://github.com/someone/App-Pin-Guard/releases/download/v2.2.0/Setup.exe", false)]
    [InlineData("https://github.com/droidbin/App-Pin-Guard/releases/download/../../../../evil/x/releases/download/v1/Setup.exe", false)]
    [InlineData("https://github.com.example.com/droidbin/App-Pin-Guard/releases/download/v2.2.0/Setup.exe", false)]
    [InlineData("https://example.com/droidbin/App-Pin-Guard/releases/download/v2.2.0/Setup.exe", false)]
    [InlineData("https://github.com:8443/droidbin/App-Pin-Guard/releases/download/v2.2.0/Setup.exe", false)]
    [InlineData("", false)]
    public void Only_This_Repositorys_Release_Assets_May_Be_Requested(string url, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsAllowedDownloadUrl(url));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/1/a?sig=x", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/1/a", true)]
    [InlineData("https://github.com/droidbin/App-Pin-Guard/releases/download/v2.2.0/Setup.exe", true)]
    [InlineData("http://release-assets.githubusercontent.com/a", false)]
    [InlineData("https://githubusercontent.com.example.com/a", false)]
    [InlineData("https://evilgithubusercontent.com/a", false)]
    [InlineData("https://example.com/a", false)]
    public void A_Redirect_Must_End_On_A_GitHub_Asset_Host(string url, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsAllowedFinalUri(new Uri(url)));
    }

    [Fact]
    public async Task DownloadInstaller_Refuses_A_Url_Outside_The_Allowlist_Before_Downloading()
    {
        var release = new GitHubReleaseInfo(new Version(2, 2, 0), "v2.2.0", "", "", "Setup.exe",
            "https://example.com/Setup.exe", new string('a', 64));

        await Assert.ThrowsAsync<InvalidDataException>(() => new GitHubUpdateService().DownloadInstallerAsync(release));
    }

    // Setup.exe runs elevated, often from Downloads: a bare name would run a sc.exe planted next to it.
    [Fact]
    public void Setup_Starts_System_Tools_By_Full_Path()
    {
        string setup = Phase1bRepo.Read("src/Installer/Setup.cs");

        // Every system tool goes through RunHidden, which resolves the name under System32.
        Assert.Contains("FileName = Path.Combine(Environment.SystemDirectory, fileName)", setup);
        Assert.DoesNotMatch("FileName = \"[^\"]+\\.exe\"", setup);
    }
}
