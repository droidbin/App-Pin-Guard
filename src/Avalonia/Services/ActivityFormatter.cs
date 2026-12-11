using System.Globalization;
using System.Text.RegularExpressions;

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
        ActivityEvent.EventUnlocked => "잠금 해제",
        ActivityEvent.EventRelocked => "다시 잠금",
        ActivityEvent.EventBlocked => "차단됨",
        ActivityEvent.EventTamper => "변조 감지",
        ActivityEvent.EventRateLimited => "시도 제한",
        _ => string.IsNullOrWhiteSpace(eventType) ? "활동" : eventType,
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
        string.IsNullOrWhiteSpace(appName) ? "전체 / 시스템" : appName.Trim();

    // The service writes short English tokens; show them in Korean. Unknown text is shown as it is.
    public static string Detail(string? eventType, string? detail)
    {
        string value = (detail ?? string.Empty).Trim();
        if (value.Length == 0) return string.Empty;

        switch (value)
        {
            case "window": return "창 잠금 해제";
            case "launch": return "실행 허용";
            case "all-sessions": return "모든 세션";
        }

        Match session = Regex.Match(value, @"^session=(\d+)$");
        if (session.Success) return "세션 " + session.Groups[1].Value;

        Match retry = Regex.Match(value, @"^retry=(\d+)s$");
        if (retry.Success) return retry.Groups[1].Value + "초 후 다시 시도 가능";

        const string ifeoRestored = "IFEO rule restored: ";
        if (value.StartsWith(ifeoRestored, StringComparison.Ordinal))
            return "실행 차단 규칙 복구: " + value.Substring(ifeoRestored.Length);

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

    // 오늘 / 어제 / "12월 9일 (수)"; a different year adds the year.
    public static string DayLabel(DateTime localDay, DateTime today)
    {
        DateTime day = localDay.Date;
        if (day == today.Date) return "오늘";
        if (day == today.Date.AddDays(-1)) return "어제";
        string format = day.Year == today.Year ? "M월 d일 (ddd)" : "yyyy년 M월 d일 (ddd)";
        return day.ToString(format, Korean);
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

        if (total == 0) return "기록 없음";

        var parts = new List<string> { total.ToString(CultureInfo.InvariantCulture) + "건" };
        foreach (string type in KnownEventTypes)
        {
            if (counts.TryGetValue(type, out int count)) parts.Add(Label(type) + " " + count.ToString(CultureInfo.InvariantCulture));
        }

        int other = counts.Where(pair => !KnownEventTypes.Contains(pair.Key)).Sum(pair => pair.Value);
        if (other > 0) parts.Add("기타 " + other.ToString(CultureInfo.InvariantCulture));
        return string.Join(" · ", parts);
    }
}
