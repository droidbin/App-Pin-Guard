using WindowsAppProtector.Services;
using Xunit;

namespace UnitTests;

public sealed class GitHubUpdateServiceTests
{
    [Theory]
    [InlineData("v2.0.0", 2, 0, 0)]
    [InlineData("2.0.0", 2, 0, 0)]
    [InlineData("  V2.1.3  ", 2, 1, 3)]
    [InlineData("v2.0.0-beta.6", 2, 0, 0)]
    [InlineData("2.0.0-beta.6+sha.abc123", 2, 0, 0)]
    public void TryParseVersion_Parses_Valid_Tags(string tag, int major, int minor, int build)
    {
        var ok = GitHubUpdateService.TryParseVersion(tag, out var version);

        Assert.True(ok);
        Assert.Equal(new Version(major, minor, build), version);
    }

    [Theory]
    [InlineData("v2.0.0-beta.7", "v2.0.0-beta.6", 1)]
    [InlineData("v2.0.0", "v2.0.0-beta.9", 1)]
    [InlineData("v2.0.1-beta.1", "v2.0.0", 1)]
    [InlineData("v2.0.0-beta.6+abc", "v2.0.0-beta.6", 0)]
    [InlineData("v2.0.0-beta.5", "v2.0.0-beta.6", -1)]
    public void CompareRank_Orders_Beta_And_Stable(string left, string right, int expectedSign)
    {
        Assert.True(GitHubUpdateService.TryParseRank(left, out var leftRank));
        Assert.True(GitHubUpdateService.TryParseRank(right, out var rightRank));

        Assert.Equal(expectedSign, Math.Sign(GitHubUpdateService.CompareRank(leftRank, rightRank)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("not-a-version")]
    public void TryParseVersion_Rejects_Invalid_Tags(string tag)
    {
        Assert.False(GitHubUpdateService.TryParseVersion(tag, out _));
    }

    [Fact]
    public void NormalizeVersion_Fills_Unset_Components_With_Zero()
    {
        Assert.Equal(new Version(2, 0, 0, 0), GitHubUpdateService.NormalizeVersion(new Version(2, 0)));
        Assert.Equal(new Version(2, 1, 3, 0), GitHubUpdateService.NormalizeVersion(new Version(2, 1, 3)));
    }

    [Fact]
    public void IsNewerRelease_Treats_Prerelease_As_Older_Than_Stable_Of_Same_Version()
    {
        Assert.True(GitHubUpdateService.TryParseVersion("v2.0.0-beta.6", out var betaVersion));
        Assert.True(GitHubUpdateService.TryParseVersion("v2.0.0", out var stableVersion));

        Assert.True(GitHubUpdateService.IsNewerRelease(stableVersion, betaVersion, isCurrentPrerelease: true));
        Assert.False(GitHubUpdateService.IsNewerRelease(stableVersion, stableVersion, isCurrentPrerelease: false));
    }

    [Fact]
    public void IsNewerRelease_Compares_Higher_And_Lower_Versions()
    {
        Assert.True(GitHubUpdateService.IsNewerRelease(new Version(2, 1, 0), new Version(2, 0, 0), isCurrentPrerelease: false));
        Assert.False(GitHubUpdateService.IsNewerRelease(new Version(1, 9, 9), new Version(2, 0, 0), isCurrentPrerelease: false));
        Assert.False(GitHubUpdateService.IsNewerRelease(new Version(1, 9, 9), new Version(2, 0, 0), isCurrentPrerelease: true));
    }

    private const string HelloSha256 = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";

    private static string TempFile(string content)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("wap-update-").FullName, "Setup.exe");
        File.WriteAllText(path, content);
        return path;
    }

    [Theory]
    [InlineData("sha256:ABC", "ABC")]
    [InlineData("SHA256:abc  ", "abc")]
    [InlineData("md5:abc", "")]
    [InlineData("", "")]
    public void NormalizeSha256_Accepts_Only_The_Sha256_Prefix(string digest, string expected)
    {
        Assert.Equal(expected, GitHubUpdateService.NormalizeSha256(digest));
    }

    [Theory]
    [InlineData(HelloSha256, true)]
    [InlineData("2CF24DBA5FB0A30E26E83B2AC5B9E29E1B161E5C1FA7425E73043362938B9824", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("abc", false)]
    [InlineData("zcf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", false)]
    public void IsValidSha256_Requires_64_Hex_Digits(string? value, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsValidSha256(value));
    }

    [Fact]
    public async Task VerifySha256_Accepts_Matching_File_In_Either_Case()
    {
        var path = TempFile("hello");
        await GitHubUpdateService.VerifySha256Async(path, HelloSha256);
        await GitHubUpdateService.VerifySha256Async(path, HelloSha256.ToUpperInvariant());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task VerifySha256_Deletes_And_Rejects_A_Mismatching_File()
    {
        var path = TempFile("tampered");
        await Assert.ThrowsAsync<InvalidDataException>(() => GitHubUpdateService.VerifySha256Async(path, HelloSha256));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task VerifySha256_Rejects_An_Empty_File_And_A_Missing_Digest()
    {
        var path = TempFile(string.Empty);
        await Assert.ThrowsAsync<InvalidDataException>(() => GitHubUpdateService.VerifySha256Async(path, HelloSha256));

        var other = TempFile("hello");
        await Assert.ThrowsAsync<InvalidDataException>(() => GitHubUpdateService.VerifySha256Async(other, string.Empty));
        Assert.True(File.Exists(other));
    }

    [Theory]
    [InlineData("Setup.exe", true)]
    [InlineData("WindowsAppProtector.zip", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData(@"..\Setup.exe", false)]
    [InlineData("sub/Setup.exe", false)]
    [InlineData(@"C:\Windows\Setup.exe", false)]
    [InlineData("Setup?.exe", false)]
    public void IsSafeAssetName_Rejects_Paths(string name, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsSafeAssetName(name));
    }

    [Theory]
    [InlineData("https://github.com/droidbin/App-Pin-Guard/releases/download/v2.1.0/Setup.exe", true)]
    [InlineData("http://github.com/x/Setup.exe", false)]
    [InlineData("file:///C:/Setup.exe", false)]
    [InlineData("Setup.exe", false)]
    [InlineData("", false)]
    public void IsHttpsUrl_Requires_Https(string url, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsHttpsUrl(url));
    }

    [Fact]
    public void ExtractSetupIfPackaged_Returns_Exe_Asset_As_Is_And_Finds_Setup_In_Zip()
    {
        var exe = TempFile("x");
        Assert.Equal(exe, GitHubUpdateService.ExtractSetupIfPackaged(exe, Path.GetDirectoryName(exe)!));

        var directory = Directory.CreateTempSubdirectory("wap-update-zip-").FullName;
        var source = Directory.CreateDirectory(Path.Combine(directory, "src", "installer")).FullName;
        File.WriteAllText(Path.Combine(source, "Setup.exe"), "x");
        var zip = Path.Combine(directory, "WindowsAppProtector.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(directory, "src"), zip);

        var setup = GitHubUpdateService.ExtractSetupIfPackaged(zip, directory);
        Assert.Equal("Setup.exe", Path.GetFileName(setup));
        Assert.True(File.Exists(setup));
    }

    [Fact]
    public void ExtractSetupIfPackaged_Reports_Damaged_Zip_Missing_Setup_And_Unknown_Type()
    {
        var directory = Directory.CreateTempSubdirectory("wap-update-bad-").FullName;
        var damaged = Path.Combine(directory, "WindowsAppProtector.zip");
        File.WriteAllText(damaged, "not a zip");
        Assert.Throws<InvalidDataException>(() => GitHubUpdateService.ExtractSetupIfPackaged(damaged, directory));

        var noSetupSource = Directory.CreateDirectory(Path.Combine(directory, "empty")).FullName;
        File.WriteAllText(Path.Combine(noSetupSource, "readme.txt"), "x");
        var noSetupZip = Path.Combine(directory, "NoSetup.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(noSetupSource, noSetupZip);
        Assert.Throws<InvalidOperationException>(() => GitHubUpdateService.ExtractSetupIfPackaged(noSetupZip, directory));

        var other = Path.Combine(directory, "Setup.msi");
        File.WriteAllText(other, "x");
        Assert.Throws<InvalidOperationException>(() => GitHubUpdateService.ExtractSetupIfPackaged(other, directory));
    }

    [Fact]
    public async Task DownloadInstaller_Refuses_Before_Downloading_When_Release_Data_Is_Invalid()
    {
        var service = new GitHubUpdateService();
        var version = new Version(2, 1, 0);
        const string url = "https://github.com/droidbin/App-Pin-Guard/releases/download/v2.1.0/Setup.exe";

        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadInstallerAsync(
            new GitHubReleaseInfo(version, "v2.1.0", "", "", "Setup.exe", url, string.Empty)));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadInstallerAsync(
            new GitHubReleaseInfo(version, "v2.1.0", "", "", @"..\Setup.exe", url, HelloSha256)));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadInstallerAsync(
            new GitHubReleaseInfo(version, "v2.1.0", "", "", "Setup.exe", "http://example.com/Setup.exe", HelloSha256)));
    }
}
