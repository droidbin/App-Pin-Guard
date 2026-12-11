using Avalonia.Data;

namespace WindowsAppProtector.Localization;

/// <summary>XAML: <c>{l:Tr '설정', 'Settings'}</c>.</summary>
public sealed class TrExtension
{
    private readonly string _korean;
    private readonly string _english;

    public TrExtension(string korean, string english)
    {
        _korean = korean;
        _english = english;
    }

    public IBinding ProvideValue(IServiceProvider serviceProvider) => new Binding(nameof(LocText.Value))
    {
        Source = LocText.Get(_korean, _english),
        Mode = BindingMode.OneWay,
    };
}
