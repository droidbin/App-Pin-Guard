using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

/// <summary>
/// Picks the display language for the C# 5 components (LaunchGate, Installer): the Language value in ui.json
/// ("ko" | "en") wins, otherwise the OS UI language decides. Anything that is not Korean shows English.
/// </summary>
internal static class UiLanguage
{
    private static readonly Regex LanguageField = new Regex("\"Language\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.CultureInvariant);

    private static int _cached; // 0 = unresolved, 1 = Korean, 2 = English

    internal static bool IsKorean
    {
        get
        {
            if (_cached == 0) _cached = Resolve(ReadSetting(), CurrentOsLanguage()) ? 1 : 2;
            return _cached == 1;
        }
    }

    /// <summary>Korean text when the UI language is Korean, English otherwise.</summary>
    internal static string T(string korean, string english)
    {
        return IsKorean ? korean : english;
    }

    /// <summary>True for Korean. A recognised setting ("ko"/"en", any region suffix) beats the OS language.</summary>
    internal static bool Resolve(string setting, string osLanguage)
    {
        string chosen = Normalize(setting);
        if (chosen.Length == 0) chosen = Normalize(osLanguage);
        return chosen == "ko";
    }

    internal static string ParseSetting(string json)
    {
        if (string.IsNullOrEmpty(json)) return string.Empty;
        Match match = LanguageField.Match(json);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        string v = value.Trim().ToLowerInvariant();
        if (v.StartsWith("ko")) return "ko";
        if (v.StartsWith("en")) return "en";
        return string.Empty; // unknown values never override the OS language
    }

    private static string ReadSetting()
    {
        try
        {
            string path = WapPaths.UiSettingsFile;
            return File.Exists(path) ? ParseSetting(File.ReadAllText(path)) : string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string CurrentOsLanguage()
    {
        try { return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName; }
        catch (Exception) { return string.Empty; }
    }
}
