using System.ComponentModel;
using System.Globalization;

namespace WindowsAppProtector.Localization;

/// <summary>
/// Two languages (Korean, English). Every string is written as a pair next to its use, so a missing
/// translation cannot compile. The saved choice (ui.json) wins; without one the Windows display language
/// decides: Korean for Korean Windows, English for everything else.
/// </summary>
public static class Loc
{
    public const string Korean = "ko";
    public const string English = "en";

    public static string Language { get; private set; } = Resolve(null, CultureInfo.CurrentUICulture.Name);

    public static bool IsKorean => Language == Korean;

    /// <summary>Raised on the thread that called <see cref="Set"/> (the UI thread in the app).</summary>
    public static event Action? Changed;

    public static string T(string korean, string english) => IsKorean ? korean : english;

    /// <summary>"1 app" / "3 apps".</summary>
    public static string Apps(int count) => count == 1 ? "1 app" : $"{count} apps";

    public static string Resolve(string? saved, string? windowsCultureName)
    {
        if (string.Equals(saved, Korean, StringComparison.OrdinalIgnoreCase)) return Korean;
        if (string.Equals(saved, English, StringComparison.OrdinalIgnoreCase)) return English;
        var name = windowsCultureName ?? string.Empty;
        return name.Equals("ko", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("ko-", StringComparison.OrdinalIgnoreCase)
            ? Korean
            : English;
    }

    public static void Set(string? saved)
    {
        var next = Resolve(saved, CultureInfo.CurrentUICulture.Name);
        if (next == Language) return;
        Language = next;
        Changed?.Invoke();
    }
}

/// <summary>Binding source for XAML strings, so open views follow a language change without a restart.</summary>
public sealed class LocText : INotifyPropertyChanged
{
    private static readonly Dictionary<(string, string), LocText> Cache = new();

    private readonly string _korean;
    private readonly string _english;

    private LocText(string korean, string english)
    {
        _korean = korean;
        _english = english;
        Loc.Changed += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
    }

    public string Value => Loc.T(_korean, _english);

    public event PropertyChangedEventHandler? PropertyChanged;

    public static LocText Get(string korean, string english)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue((korean, english), out var text))
            {
                Cache[(korean, english)] = text = new LocText(korean, english);
            }

            return text;
        }
    }
}
