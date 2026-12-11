using System.Runtime.Serialization.Json;
using System.Text;
using WindowsAppProtector.Localization;
using Xunit;

namespace WindowsAppProtector.Tests;

[Collection("Localization")]
public sealed class LocalizationTests : IDisposable
{
    private readonly string _previousLanguage = Loc.Language;

    public void Dispose()
    {
        Loc.Set(_previousLanguage);
    }

    [Theory]
    [InlineData("", "ko-KR", "ko")]
    [InlineData(null, "ko", "ko")]
    [InlineData("", "en-US", "en")]
    [InlineData("", "ja-JP", "en")]
    [InlineData("", "kok-IN", "en")] // Konkani is not Korean
    [InlineData("en", "ko-KR", "en")]
    [InlineData("ko", "en-US", "ko")]
    [InlineData("fr", "ko-KR", "ko")]
    public void SavedChoiceWinsOtherwiseWindowsLanguage(string? saved, string windows, string expected)
    {
        Assert.Equal(expected, Loc.Resolve(saved, windows));
    }

    [Fact]
    public void LanguageSurvivesSaveAndDefaultsToUnsetInOldFiles()
    {
        var serializer = new DataContractJsonSerializer(typeof(UiSettings));
        using var stream = new MemoryStream();
        serializer.WriteObject(stream, new UiSettings { Language = "en" });
        stream.Position = 0;
        Assert.Equal("en", ((UiSettings)serializer.ReadObject(stream)!).Language);

        using var old = new MemoryStream(Encoding.UTF8.GetBytes("{\"SchemaVersion\":1}"));
        Assert.Equal(string.Empty, ((UiSettings)serializer.ReadObject(old)!).Language);
    }

    [Fact]
    public void SetSwitchesLanguageAndNotifiesLocTextBindings()
    {
        Loc.Set(Loc.Korean);
        Assert.True(Loc.IsKorean);
        Assert.Equal("설정", Loc.T("설정", "Settings"));

        var text = LocText.Get("설정", "Settings");
        Assert.Equal("설정", text.Value);

        var raised = 0;
        text.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LocText.Value)) raised++;
        };

        Loc.Set(Loc.English);
        Assert.False(Loc.IsKorean);
        Assert.Equal("Settings", Loc.T("설정", "Settings"));
        Assert.Equal("Settings", text.Value);
        Assert.Equal(1, raised);
        Assert.Equal("1 app", Loc.Apps(1));
        Assert.Equal("3 apps", Loc.Apps(3));
    }
}
