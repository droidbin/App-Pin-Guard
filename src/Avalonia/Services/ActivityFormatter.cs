using System.Globalization;
using System.Text.RegularExpressions;
using WindowsAppProtector.Localization;

namespace WindowsAppProtector.Services;

// How a recorded activity reads in Settings > 최근 활동 기록: label, colour tone, Korean detail, day heading, summary.
// Pure functions over status.json values so they can be unit-tested without the UI.
public static class ActivityFormatter
{
    public const string ToneSuccess = "success";
    public const string ToneLock = "lock";
    public const string ToneWarning = "warning";
    public const string ToneDanger = "danger";
    public const string ToneNeutral = "neutral";

    // Filter order in the type ComboBox.
    public static readonly IReadOnlyList<string> KnownEventTypes =
    [
        ActivityEvent.EventUnlocked,
        ActivityEvent.EventRelocked,
        ActivityEvent.EventBlocked,
        ActivityEvent.EventTamper,
        ActivityEvent.EventRateLimited,
    ];

    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");

    public static string Label(string? eventType) => eventType switch
    {
        ActivityEvent.EventUnlocked => Loc.T("잠금 해제", "Unlocked"),
        ActivityEvent.EventRelocked => Loc.T("다시 잠금", "Locked again"),
        ActivityEvent.EventBlocked => Loc.T("차단됨", "Blocked"),
        ActivityEvent.EventTamper => Loc.T("변조 감지", "Tampering"),
        ActivityEvent.EventRateLimited => Loc.T("시도 제한", "Rate limited"),
        _ => string.IsNullOrWhiteSpace(eventType) ? Loc.T("활동", "Activity") : eventType,
    };

    public static string Tone(string? eventType) => eventType switch
    {
        ActivityEvent.EventUnlocked => ToneSuccess,
        ActivityEvent.EventRelocked => ToneLock,
        ActivityEvent.EventRateLimited => ToneWarning,
        ActivityEvent.EventBlocked or ActivityEvent.EventTamper => ToneDanger,
        _ => ToneNeutral,
    };

    public static string AppName(string? appName) =>
        string.IsNullOrWhiteSpace(appName) ? Loc.T("전체 / 시스템", "All / system") : appName.Trim();

    // The service writes short English tokens; show them in the selected language. Unknown text is shown as it is.
    public static string Detail(string? eventType, string? detail)
    {
        string value = (detail ?? string.Empty).Trim();
        if (value.Length == 0) return string.Empty;

        switch (value)
        {
            case "window": return Loc.T("창 잠금 해제", "Window unlocked");
            case "launch": return Loc.T("실행 허용", "Launch allowed");
            case "all-sessions": return Loc.T("모든 세션", "All sessions");
        }

        Match session = Regex.Match(value, @"^session=(\d+)$");
        if (session.Success) return Loc.T("세션 " + session.Groups[1].Value, "Session " + session.Groups[1].Value);

        Match retry = Regex.Match(value, @"^retry=(\d+)s$");
        if (retry.Success)
        {
            return Loc.T(
                retry.Groups[1].Value + "초 후 다시 시도 가능",
                "Try again in " + retry.Groups[1].Value + "s");
        }

        const string ifeoRestored = "IFEO rule restored: ";
        if (value.StartsWith(ifeoRestored, StringComparison.Ordinal))
        {
            string app = value.Substring(ifeoRestored.Length);
            return Loc.T("실행 차단 규칙 복구: " + app, "IFEO rule restored: " + app);
        }

        return value;
    }

    public static bool TryParseLocal(string? utcText, out DateTime local)
    {
        if (DateTime.TryParse(utcText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            local = parsed.Kind == DateTimeKind.Local ? parsed : parsed.ToLocalTime();
            return true;
        }

        local = default;
        return false;
    }

    public static string TimeText(DateTime local) => local.ToString("HH:mm", CultureInfo.InvariantCulture);

    // 오늘 / 어제 / "12월 9일 (수)" (or Today / Yesterday / "Dec 9 (Wed)"); a different year adds the year.
    public static string DayLabel(DateTime localDay, DateTime today)
    {
        DateTime day = localDay.Date;
        if (day == today.Date) return Loc.T("오늘", "Today");
        if (day == today.Date.AddDays(-1)) return Loc.T("어제", "Yesterday");
        if (Loc.IsKorean)
        {
            string format = day.Year == today.Year ? "M월 d일 (ddd)" : "yyyy년 M월 d일 (ddd)";
            return day.ToString(format, Korean);
        }

        string enFormat = day.Year == today.Year ? "MMM d (ddd)" : "yyyy MMM d (ddd)";
        return day.ToString(enFormat, CultureInfo.InvariantCulture);
    }

    // "12건 · 잠금 해제 5 · 차단됨 2": known types in filter order, then anything else.
    public static string Summary(IEnumerable<string?> eventTypes)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = 0;
        foreach (string? type in eventTypes)
        {
            total++;
            string key = type ?? string.Empty;
            counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        if (total == 0) return Loc.T("기록 없음", "No activity");

        var parts = new List<string>
        {
            Loc.T(
                total.ToString(CultureInfo.InvariantCulture) + "건",
                total == 1 ? "1 event" : total.ToString(CultureInfo.InvariantCulture) + " events"),
        };
        foreach (string type in KnownEventTypes)
        {
            if (counts.TryGetValue(type, out int count)) parts.Add(Label(type) + " " + count.ToString(CultureInfo.InvariantCulture));
        }

        int other = counts.Where(pair => !KnownEventTypes.Contains(pair.Key)).Sum(pair => pair.Value);
        if (other > 0) parts.Add(Loc.T("기타 ", "Other ") + other.ToString(CultureInfo.InvariantCulture));
        return string.Join(" · ", parts);
    }
}
