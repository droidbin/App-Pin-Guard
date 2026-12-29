using System.Text.RegularExpressions;
using Xunit;

namespace UnitTests;

/// <summary>DESIGN.md section 2: the 4px spacing scale and the 6/8/12 radius tokens.</summary>
public sealed class DesignTokenTests
{
    private static readonly double[] Scale = { 0, 4, 8, 12, 16, 20, 24, 32 };

    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(directory!.FullName, "VERSION"))) directory = directory.Parent;
            return directory.FullName;
        }
    }

    private static IEnumerable<string> Xaml =>
        Directory.EnumerateFiles(Path.Combine(Root, "src", "Avalonia"), "*.axaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Theory]
    [InlineData("InputCornerRadius", "6")]
    [InlineData("ChipCornerRadius", "6")]
    [InlineData("PinSlotCornerRadius", "6")]
    [InlineData("ControlCornerRadius", "8")]
    [InlineData("CardCornerRadius", "12")]
    [InlineData("SurfaceCornerRadius", "12")]
    public void RadiusTokensFollowTheDesignGuide(string key, string value)
    {
        string tokens = Phase1bRepo.Read("src/Avalonia/Themes/Tokens.axaml");

        Assert.Contains($"<CornerRadius x:Key=\"{key}\">{value}</CornerRadius>", tokens);
    }

    [Fact]
    public void XamlTakesEveryCornerRadiusFromATokens()
    {
        var literals = Xaml.SelectMany(path => Regex
            .Matches(File.ReadAllText(path), "(CornerRadius=\"|Property=\"CornerRadius\" Value=\")[0-9][0-9,]*\"")
            .Select(match => $"{Path.GetFileName(path)}: {match.Value}"));

        Assert.Empty(literals);
    }

    // Only literals are checked; {StaticResource} values are covered by the token file itself.
    [Fact]
    public void XamlSpacingStaysOnTheFourPixelScale()
    {
        const string names = "Margin|Padding|Spacing|RowSpacing|ColumnSpacing";
        var pattern = $"(?:\\b(?:{names})=\"|Property=\"(?:{names})\" Value=\"|<Thickness x:Key=\"\\w+\">|<x:Double x:Key=\"Space\\d+\">)(-?[0-9][0-9.,-]*)[\"<]";
        var offScale = Xaml.SelectMany(path => Regex.Matches(File.ReadAllText(path), pattern)
            .Where(match => match.Groups[1].Value.Split(',')
                .Any(part => !Scale.Contains(Math.Abs(double.Parse(part, System.Globalization.CultureInfo.InvariantCulture)))))
            // 48 (Space12) and the title bar's reserved caption width are layout sizes, not spacing steps.
            .Where(match => !match.Value.Contains("Space12") && match.Groups[1].Value != "0,0,144,0")
            .Select(match => $"{Path.GetFileName(path)}: {match.Value}"));

        Assert.Empty(offScale);
    }
}
