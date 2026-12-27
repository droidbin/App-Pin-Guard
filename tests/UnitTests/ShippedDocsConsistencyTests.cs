using System.Text.RegularExpressions;
using Xunit;

namespace UnitTests;

/// <summary>
/// Text-only checks between documents, scripts, workflows and source. No Windows APIs, so they also run on Linux.
/// </summary>
public sealed class ShippedDocsConsistencyTests
{
    private const string Project = "src/Avalonia/WindowsAppProtector.App.csproj";

    private static string Read(string relative) => Phase1bRepo.Read(relative);

    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(directory!.FullName, "VERSION"))) directory = directory.Parent;
            return directory.FullName;
        }
    }

    private static Version Numeric(string tag) => Version.Parse(tag.TrimStart('v').Split('-')[0]);

    private static string Capture(string file, string pattern)
    {
        var match = Regex.Match(Read(file), pattern, RegexOptions.Multiline);
        Assert.True(match.Success, $"{file} has no match for {pattern}");
        return match.Groups[1].Value;
    }

    // The updater compares the assembly version, so a bump that misses it offers the installed release again.
    [Theory]
    [InlineData("AssemblyVersion")]
    [InlineData("FileVersion")]
    public void NumericAssemblyVersionsFollowTheVersionFile(string element)
    {
        Assert.Equal(Phase1bRepo.Version.Split('-')[0] + ".0", Capture(Project, $"<{element}>([^<]+)</{element}>"));
    }

    // VERSION may run ahead of the published release while the next one is prepared, never behind it.
    [Fact]
    public void ReadmeDoesNotAnnounceAVersionNewerThanTheVersionFile()
    {
        string announced = Capture("README.md", @"최신 공개 버전: \*\*([^*]+)\*\*");
        Assert.True(Numeric(announced) <= Numeric(Phase1bRepo.Version));
        Assert.Contains($"releases/tag/v{announced})", Read("README.md"));
    }

    [Fact]
    public void InstallTestUpgradesBetweenTwoPinnedReleasesInOrder()
    {
        const string workflow = ".github/workflows/install-test.yml";
        string newTag = Capture(workflow, @"^  NEW_TAG: (\S+)");
        string oldTag = Capture(workflow, @"^  OLD_TAG: (\S+)");

        Assert.True(Numeric(oldTag) < Numeric(newTag));
        Assert.True(Numeric(newTag) <= Numeric(Phase1bRepo.Version));
        Assert.Matches("^[0-9a-f]{64}$", Capture(workflow, @"^  NEW_SHA256: (\S+)"));
        Assert.Matches("^[0-9a-f]{64}$", Capture(workflow, @"^  OLD_SHA256: (\S+)"));
    }

    [Theory]
    [InlineData("Avalonia", "Avalonia")]
    [InlineData("CommunityToolkit.Mvvm", "CommunityToolkit.Mvvm")]
    [InlineData(".NET runtime", null)]
    public void ThirdPartyNoticesNameTheShippedVersions(string component, string? package)
    {
        string pattern = package == null
            ? "RuntimeFrameworkVersion=\"([^\"]+)\""
            : $"Include=\"{Regex.Escape(package)}\" Version=\"([^\"]+)\"";
        string listed = Capture("THIRD-PARTY-NOTICES.md", $@"^\| \[{Regex.Escape(component)}\]\([^)]*\) \| ([^ |]+)");

        Assert.Equal(Capture(Project, pattern), listed);
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("THIRD-PARTY-NOTICES.md")]
    [InlineData("CODE_SIGNING_POLICY.md")]
    [InlineData("CONTRIBUTING.md")]
    [InlineData("PRIVACY.md")]
    [InlineData("DESIGN.md")]
    public void RelativeLinksPointAtFilesInTheRepository(string document)
    {
        var broken = Regex.Matches(Read(document), @"\]\((?![a-z]+:|#)([^)#\s]+)")
            .Select(match => match.Groups[1].Value)
            .Where(link => !Path.Exists(Path.Combine(Root, link)))
            .ToList();

        Assert.Empty(broken);
    }

    [Fact]
    public void EveryLicenseFileShippedIsListedInTheNotices()
    {
        string notices = Read("THIRD-PARTY-NOTICES.md");

        Assert.All(Directory.GetFiles(Path.Combine(Root, "licenses")),
            file => Assert.Contains("licenses/" + Path.GetFileName(file), notices));
    }

    [Theory]
    [InlineData("LICENSE")]
    [InlineData("THIRD-PARTY-NOTICES.md")]
    [InlineData("PRIVACY.md")]
    [InlineData("licenses")]
    public void SetupPayloadCarriesTheLegalDocuments(string item)
    {
        string script = Read("build_setup.ps1");
        bool copied = item == "licenses"
            ? script.Contains("Join-Path $root \"licenses\") -Destination $payloadDir -Recurse")
            : Regex.IsMatch(script, $"foreach \\(\\$legalFile in @\\([^)]*\"{Regex.Escape(item)}\"");

        Assert.True(copied, $"build_setup.ps1 no longer copies {item} into the payload");
        Assert.True(Path.Exists(Path.Combine(Root, item)));
    }

    // PRIVACY.md: "The only network connections are to GitHub, to update the program".
    [Fact]
    public void OnlyTheUpdaterOpensNetworkConnections()
    {
        var networkApi = new Regex(@"\b(HttpClient|WebClient|WebRequest|HttpWebRequest|TcpClient|UdpClient|Socket|ClientWebSocket)\b");
        var users = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]"))
            .Where(file => networkApi.IsMatch(File.ReadAllText(file)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Equal(new[] { "GitHubUpdateService.cs" }, users);
        Assert.All(Regex.Matches(Read("src/Avalonia/Services/GitHubUpdateService.cs"), "https://([^/\"]+)"),
            match => Assert.Equal("api.github.com", match.Groups[1].Value));
    }

    [Theory]
    [InlineData("Ctrl+Alt+W")]
    [InlineData("Ctrl+Shift+L")]
    [InlineData("Ctrl+Shift+U")]
    public void ReadmeHotkeysAreTheOnesTheAppStartsWith(string hotkey)
    {
        Assert.Contains($"- `{hotkey}`:", Read("README.md"));
        Assert.Contains($"\"{hotkey}\"", Read("src/Avalonia/ViewModels/MainViewModel.cs"));
    }

    private static IEnumerable<string> RemovalCommands(string script) =>
        Regex.Matches(script, @"^(?:sc (?:stop|delete)|taskkill|schtasks /Delete|reg delete|rmdir|del) [^\r\n]*?(?= >nul|\r?$)",
                RegexOptions.Multiline)
            .Select(match => match.Value);

    // Setup.exe writes one uninstaller and the zip carries another; a removal added to only one leaves leftovers.
    [Fact]
    public void BothUninstallersRemoveTheSameThings()
    {
        string setup = Read("src/Installer/Setup.cs");
        setup = setup.Substring(setup.IndexOf("void WriteUninstaller", StringComparison.Ordinal));
        setup = setup.Substring(0, setup.IndexOf("void TryWriteUninstallRegistry", StringComparison.Ordinal));
        string brand = Capture("src/Shared/ProductBrand.cs", "Name = \"([^\"]+)\"");
        // Turn the C# string concatenation back into the batch text it writes.
        setup = setup.Replace("\" + ProductBrand.Name + \"", brand);
        var installed = string.Concat(Regex.Matches(setup, "\"((?:[^\"\\\\\r\n]|\\\\.)*)\"")
            .Select(match => match.Groups[1].Value))
            .Replace("\\r\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");

        // Only the installed copy removes its own folder by the path it was installed to.
        var expected = RemovalCommands(installed).Where(command => command != "rmdir /s /q \"\"")
            .Order().ToList();
        var packaged = RemovalCommands(Read("src/Installer/Uninstall.bat"))
            .Where(command => command != "rmdir /s /q \"Windows App Protector\"")
            .Order().ToList();

        Assert.True(expected.Count >= 15, $"only {expected.Count} removal commands were read from Setup.cs");
        Assert.Equal(expected, packaged);
    }
}
