using WindowsAppProtector.Services;
using Xunit;

namespace UnitTests;

public sealed class ActivityFormatterTests
{
    [Theory]
    [InlineData("unlocked", "window", "창 잠금 해제")]
    [InlineData("unlocked", "launch", "실행 허용")]
    [InlineData("relocked", "all-sessions", "모든 세션")]
    [InlineData("relocked", "session=3", "세션 3")]
    [InlineData("rate_limited", "retry=30s", "30초 후 다시 시도 가능")]
    [InlineData("tamper", "IFEO rule restored: chrome.exe", "실행 차단 규칙 복구: chrome.exe")]
    [InlineData("blocked", "", "")]
    [InlineData("blocked", null, "")]
    [InlineData("tamper", "something new", "something new")]
    public void Detail_Is_Shown_In_Korean(string type, string? detail, string expected)
    {
        Assert.Equal(expected, ActivityFormatter.Detail(type, detail));
    }

    [Theory]
    [InlineData("unlocked", "잠금 해제", ActivityFormatter.ToneSuccess)]
    [InlineData("relocked", "다시 잠금", ActivityFormatter.ToneLock)]
    [InlineData("blocked", "차단됨", ActivityFormatter.ToneDanger)]
    [InlineData("tamper", "변조 감지", ActivityFormatter.ToneDanger)]
    [InlineData("rate_limited", "시도 제한", ActivityFormatter.ToneWarning)]
    [InlineData("future", "future", ActivityFormatter.ToneNeutral)]
    [InlineData("", "활동", ActivityFormatter.ToneNeutral)]
    public void Each_Type_Has_A_Label_And_A_Tone(string type, string label, string tone)
    {
        Assert.Equal(label, ActivityFormatter.Label(type));
        Assert.Equal(tone, ActivityFormatter.Tone(type));
    }

    [Fact]
    public void Day_Label_Says_Today_Yesterday_Or_The_Date()
    {
        var today = new DateTime(2026, 12, 11, 9, 30, 0);
        Assert.Equal("오늘", ActivityFormatter.DayLabel(new DateTime(2026, 12, 11, 0, 5, 0), today));
        Assert.Equal("어제", ActivityFormatter.DayLabel(new DateTime(2026, 12, 10, 23, 59, 0), today));
        Assert.Equal("12월 9일 (수)", ActivityFormatter.DayLabel(new DateTime(2026, 12, 9), today));
        Assert.Equal("2025년 12월 31일 (수)", ActivityFormatter.DayLabel(new DateTime(2025, 12, 31), today));
    }

    [Fact]
    public void Summary_Counts_Known_Types_In_Filter_Order()
    {
        var types = new[] { "blocked", "unlocked", "unlocked", "weird", "tamper" };
        Assert.Equal("5건 · 잠금 해제 2 · 차단됨 1 · 변조 감지 1 · 기타 1", ActivityFormatter.Summary(types));
        Assert.Equal("기록 없음", ActivityFormatter.Summary(Array.Empty<string>()));
    }

    [Fact]
    public void Utc_Time_Is_Converted_To_Local()
    {
        var utc = new DateTime(2026, 12, 11, 3, 4, 0, DateTimeKind.Utc);
        Assert.True(ActivityFormatter.TryParseLocal(utc.ToString("o"), out var local));
        Assert.Equal(utc.ToLocalTime(), local);
        Assert.Equal(utc.ToLocalTime().ToString("HH:mm"), ActivityFormatter.TimeText(local));
        Assert.False(ActivityFormatter.TryParseLocal("not a time", out _));
        Assert.Equal("전체 / 시스템", ActivityFormatter.AppName(" "));
    }
}
