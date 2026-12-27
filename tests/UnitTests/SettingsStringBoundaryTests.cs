using Xunit;

namespace UnitTests;

// Non-sensitive settings, string and boundary coverage: language choice,
// rule names, gate eligibility, path equality and UTC parsing.
public sealed class UiLanguageBoundaryTests
{
    [Theory]
    [InlineData("ko", "en", true)]
    [InlineData("KO", "en", true)]
    [InlineData(" ko-KR ", "en", true)]
    [InlineData("korean", "en", true)]
    [InlineData("en", "ko", false)]
    [InlineData("EN-us", "ko", false)]
    [InlineData("", "ko-KR", true)]
    [InlineData("", "ko", true)]
    [InlineData("", "en-US", false)]
    [InlineData("", "", false)]
    [InlineData(null, "ko", true)]
    [InlineData("xx", "ko", true)]   // unknown setting follows the OS language
    [InlineData("xx", "en", false)]
    [InlineData("   ", "ko", true)]  // blank setting follows the OS language
    public void Resolve_PrefersSettingThenOsLanguage(string setting, string os, bool korean)
    {
        Assert.Equal(korean, UiLanguage.Resolve(setting, os));
    }

    [Theory]
    [InlineData("{\"Language\":\"ko\"}", "ko")]
    [InlineData("{ \"Language\" : \"en\" }", "en")]
    [InlineData("{\"Language\":\"\"}", "")]
    [InlineData("{\"UpdateChannel\":\"beta\"}", "")]
    [InlineData("{unclosed", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ParseSetting_ReadsOnlyTheLanguageField(string json, string expected)
    {
        Assert.Equal(expected, UiLanguage.ParseSetting(json));
    }
}

public sealed class PolicyRulesBoundaryTests
{
    [Theory]
    [InlineData("chrome.exe", @"C:\apps\chrome.exe", "window")]
    [InlineData("CHROME.EXE", @"C:\apps\chrome.exe", "window")]
    [InlineData("notepad.exe", @"C:\apps\notepad.exe", "launch")]
    [InlineData("", @"C:\apps\custom.exe", "launch")]
    [InlineData(null, @"C:\apps\custom.exe", "launch")]
    public void GetMode_FollowsExecutableName_OrFileName(string executable, string path, string expected)
    {
        var app = new AppPolicy { ExecutableName = executable, Path = path };
        Assert.Equal(expected, PolicyRules.GetMode(app));
    }

    [Fact]
    public void GetRuleName_FallsBackToFileName_OrEmpty()
    {
        Assert.Equal("tool.exe", PolicyRules.GetRuleName(new AppPolicy { Path = @"C:\tools\tool.exe" }));
        Assert.Equal(string.Empty, PolicyRules.GetRuleName(new AppPolicy { Path = "relative\\tool.exe" }));
        Assert.Equal(string.Empty, PolicyRules.GetRuleName(new AppPolicy()));
        Assert.Equal(string.Empty, PolicyRules.GetRuleName(null));
        Assert.Equal("window", PolicyRules.GetMode(null));
    }

    [Theory]
    [InlineData(@"C:\apps\tool.exe", false, true)]
    [InlineData(@"C:\apps\TOOL.EXE", false, true)]
    [InlineData(@"C:\apps\tool.txt", false, false)]
    [InlineData(@"C:\apps\chrome.exe", false, false)] // window-mode apps never use the gate
    [InlineData("", false, false)]
    public void CanUseGate_RequiresRootedExe_AndLaunchMode(string path, bool packaged, bool expected)
    {
        var app = new AppPolicy { Path = path, IsPackaged = packaged, ExecutableName = string.Empty };
        Assert.Equal(expected, PolicyRules.CanUseGate(app));
    }

    [Fact]
    public void CanUseGate_RejectsNull_AndPackagedApps()
    {
        Assert.False(PolicyRules.CanUseGate(null));
        Assert.False(PolicyRules.CanUseWindowUnlock(null));
        Assert.True(PolicyRules.CanUseWindowUnlock(new AppPolicy { IsPackaged = true, Path = @"C:\x.exe" }));
    }

    [Fact]
    public void SettingsKey_ClampsAllowedMinutes_ToOneDay()
    {
        var launch = new LaunchPolicy { AllowedMinutes = 99999 };
        var app = new AppPolicy { Launch = launch };
        Assert.StartsWith("1440|", PolicyRules.SettingsKey(app));

        app.Launch = new LaunchPolicy { AllowedMinutes = -5 };
        Assert.StartsWith("0|", PolicyRules.SettingsKey(app));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a time")]
    public void ParseUtc_RejectsGarbage(string text)
    {
        Assert.Equal(System.DateTime.MinValue, PolicyRules.ParseUtc(text));
    }

    [Fact]
    public void ParseUtc_AcceptsIso8601_AsUniversal()
    {
        var parsed = PolicyRules.ParseUtc("2026-01-02T03:04:05Z");
        Assert.Equal(System.DateTimeKind.Utc, parsed.Kind);
        Assert.Equal(2026, parsed.Year);
    }

    [Fact]
    public void FindById_IsOrdinal_AndNullSafe()
    {
        var policy = new PolicyDocument();
        policy.Apps.Add(new AppPolicy { Id = "AbC" });
        Assert.NotNull(PolicyRules.FindById(policy, "AbC"));
        Assert.Null(PolicyRules.FindById(policy, "abc"));
        Assert.Null(PolicyRules.FindById(policy, ""));
        Assert.Null(PolicyRules.FindById(policy, null));
        Assert.Null(PolicyRules.FindById(null, "AbC"));
    }
}
