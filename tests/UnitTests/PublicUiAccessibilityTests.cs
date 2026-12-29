using System.Text.RegularExpressions;
using Xunit;

namespace UnitTests;

/// <summary>
/// Public, non-sensitive UI/accessibility/docs consistency checks.
/// Text-only: parses XAML and Markdown as text, so these run on any OS.
/// Covers AutomationProperties names, Korean/English phrase parity ({l:Tr}),
/// light/dark theme dictionary parity, and the presence of the design documents.
/// </summary>
public sealed class PublicUiAccessibilityTests
{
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

    private static IEnumerable<string> AllAxamlFiles() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src/Avalonia"), "*.axaml", SearchOption.AllDirectories)
            .Where(file => !Regex.IsMatch(Path.GetRelativePath(Root, file), @"[\\/](bin|obj)[\\/]"));

    /// <summary>
    /// Finds the full opening tag containing the given x:Name declaration.
    /// </summary>
    private static string OpeningTagOf(string xaml, string name)
    {
        string marker = $"x:Name=\"{name}\"";
        int at = xaml.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, $"x:Name=\"{name}\" not found.");
        int open = xaml.LastIndexOf('<', at);
        int close = xaml.IndexOf('>', at);
        Assert.True(open >= 0 && close > open, $"Could not isolate the tag for {name}.");
        return xaml.Substring(open, close - open + 1);
    }

    // Key interactive controls keep a screen-reader name so Korean/English
    // assistive tech can announce them. (Spot-checks on controls verified in review.)
    [Theory]
    [InlineData("src/Avalonia/MainWindow.axaml", "LockNowButton")]
    [InlineData("src/Avalonia/MainWindow.axaml", "NavAppsButton")]
    [InlineData("src/Avalonia/MainWindow.axaml", "NavSettingsButton")]
    [InlineData("src/Avalonia/MainWindow.axaml", "InfoBarCloseButton")]
    [InlineData("src/Avalonia/Views/AppsPage.axaml", "ServiceWarningInfoBar")]
    [InlineData("src/Avalonia/Views/AppsPage.axaml", "RestartServiceButton")]
    [InlineData("src/Avalonia/Views/AppsPage.axaml", "AddAppSplitButton")]
    [InlineData("src/Avalonia/Views/SettingsPage.axaml", "ChangePinButton")]
    [InlineData("src/Avalonia/Controls/PinInput.axaml", "PinTextBox")]
    public void KeyInteractiveControlsHaveAccessibleNames(string file, string control)
    {
        string tag = OpeningTagOf(Read(file), control);
        Assert.Contains("AutomationProperties.Name", tag);
    }

    // Every bilingual markup extension must carry both languages, non-empty and distinct.
    [Fact]
    public void BilingualMarkupAlwaysCarriesBothLanguages()
    {
        var single = new Regex(@"\{l:Tr\s+'([^']*)'\s*,\s*'([^']*)'\s*\}");
        var quoted = new Regex("\\{l:Tr\\s+\"([^\"]*)\"\\s*,\\s*\"([^\"]*)\"\\s*\\}");
        var bad = new List<string>();
        int checkedCount = 0;

        foreach (string file in AllAxamlFiles())
        {
            string text = File.ReadAllText(file);
            var matches = single.Matches(text).Concat(quoted.Matches(text)).ToList();

            // A use the patterns cannot parse (one language only, stray quote) must not slip through.
            // "{l:Tr}" without arguments only appears in comments.
            int uses = Regex.Matches(text, @"\{l:Tr\s").Count;
            if (uses != matches.Count)
                bad.Add($"{Path.GetFileName(file)}: {uses - matches.Count} unparsed {{l:Tr}} use(s)");
            checkedCount += matches.Count;

            foreach (Match m in matches)
            {
                string korean = m.Groups[1].Value;
                string english = m.Groups[2].Value;
                if (string.IsNullOrWhiteSpace(korean) || string.IsNullOrWhiteSpace(english) || korean == english)
                    bad.Add($"{Path.GetFileName(file)}: '{korean}' / '{english}'");
            }
        }

        Assert.True(checkedCount > 0, "Expected bilingual strings in the AXAML files.");
        Assert.Empty(bad);
    }

    // Every toggle switch carries its own accessible name; counting names per file
    // would let a named button hide an unnamed switch.
    [Fact]
    public void EveryToggleSwitchHasAnAccessibleName()
    {
        var toggles = AllAxamlFiles()
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"<ToggleSwitch\b(?:[^>""]|""[^""]*"")*>")
                .Select(match => (File: Path.GetFileName(file), Tag: match.Value)))
            .ToList();

        Assert.NotEmpty(toggles);
        Assert.All(toggles, toggle => Assert.True(toggle.Tag.Contains("AutomationProperties.Name"),
            $"{toggle.File}: {toggle.Tag}"));
    }

    // Light (Default) and Dark dictionaries must define the same key set so no
    // control loses its brush when the OS theme changes.
    [Fact]
    public void LightAndDarkThemeDictionariesStayInParity()
    {
        string tokens = Read("src/Avalonia/Themes/Tokens.axaml");

        Match def = Regex.Match(tokens, @"<ResourceDictionary\s+x:Key=""Default"">(.*?)</ResourceDictionary>",
            RegexOptions.Singleline);
        Match dark = Regex.Match(tokens, @"<ResourceDictionary\s+x:Key=""Dark"">(.*?)</ResourceDictionary>",
            RegexOptions.Singleline);
        Assert.True(def.Success, "Default theme dictionary missing.");
        Assert.True(dark.Success, "Dark theme dictionary missing.");

        static HashSet<string> Keys(string section) =>
            Regex.Matches(section, @"x:Key=""([^""]+)""").Select(m => m.Groups[1].Value).ToHashSet();

        var defaultKeys = Keys(def.Groups[1].Value);
        var darkKeys = Keys(dark.Groups[1].Value);
        Assert.True(defaultKeys.Count > 0 && darkKeys.Count > 0, "Theme dictionaries must define keys.");
        Assert.Equal(defaultKeys.OrderBy(k => k), darkKeys.OrderBy(k => k));
    }

    // Core brushes referenced across Views must exist in the shared tokens.
    [Theory]
    [InlineData("InkBrush")]
    [InlineData("InkMutedBrush")]
    [InlineData("CanvasBrush")]
    [InlineData("DividerBrush")]
    [InlineData("DangerBrush")]
    [InlineData("LatchBrush")]
    [InlineData("TransparentBrush")]
    public void CoreThemeBrushesAreDefined(string brush)
    {
        Assert.Contains($"x:Key=\"{brush}\"", Read("src/Avalonia/Themes/Tokens.axaml"));
    }

    // Public design docs referenced by contributors exist and are non-empty.
    [Theory]
    [InlineData("DESIGN.md")]
    [InlineData("docs/DESIGN-ui-overhaul.md")]
    [InlineData("docs/DESIGN-app-lock-redesign.md")]
    public void PublicDesignDocsExist(string document)
    {
        string path = Path.Combine(Root, document);
        Assert.True(File.Exists(path), $"{document} is missing.");
        Assert.True(new FileInfo(path).Length > 0, $"{document} is empty.");
    }
}
