using System.Globalization;
using System.Runtime.Serialization.Json;
using Xunit;

public class UiLanguageTests
{
    [Theory]
    [InlineData("", "ko", true)]
    [InlineData("", "ko-KR", true)]
    [InlineData("", "en", false)]
    [InlineData("", "fr", false)]
    [InlineData("", "", false)]
    [InlineData("en", "ko", false)]
    [InlineData("ko", "en", true)]
    [InlineData("KO-kr", "en", true)]
    [InlineData(" en-US ", "ko", false)]
    [InlineData("xx", "ko", true)]   // unknown setting follows the OS language
    [InlineData("xx", "en", false)]
    [InlineData(null, "ko", true)]
    public void Resolve_PrefersSettingThenOsLanguage(string? setting, string os, bool korean)
    {
        Assert.Equal(korean, UiLanguage.Resolve(setting, os));
    }

    [Theory]
    [InlineData("{\"Language\":\"en\",\"UpdateChannel\":\"\"}", "en")]
    [InlineData("{ \"Language\" : \"ko\" }", "ko")]
    [InlineData("{\"UpdateChannel\":\"beta\"}", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ParseSetting_ReadsLanguageField(string? json, string expected)
    {
        Assert.Equal(expected, UiLanguage.ParseSetting(json));
    }

    [Fact]
    public void UiSettings_LanguageRoundTripsThroughTheSerializerAndParser()
    {
        var settings = new UiSettings { Language = "en" };
        var serializer = new DataContractJsonSerializer(typeof(UiSettings));
        using var stream = new MemoryStream();
        serializer.WriteObject(stream, settings);
        string json = System.Text.Encoding.UTF8.GetString(stream.ToArray());

        Assert.Equal("en", UiLanguage.ParseSetting(json));
        Assert.Equal(string.Empty, new UiSettings().Language);
    }

    [Fact]
    public void T_ReturnsOneOfTheTwoTexts()
    {
        string text = UiLanguage.T("취소", "Cancel");
        Assert.True(text == "취소" || text == "Cancel");
    }
}
