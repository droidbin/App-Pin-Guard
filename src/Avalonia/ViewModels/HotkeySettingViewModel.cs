using CommunityToolkit.Mvvm.ComponentModel;

namespace WindowsAppProtector.ViewModels;

public class HotkeySettingViewModel : ObservableObject
{
    private string hotkeyText;
    private bool hasDuplicate;
    private string validationMessage = string.Empty;
    private readonly Func<string> displayName;
    private readonly Func<string> description;

    public HotkeySettingViewModel(string actionKey, Func<string> displayName, Func<string> description, string hotkeyText)
    {
        ActionKey = actionKey;
        this.displayName = displayName;
        this.description = description;
        this.hotkeyText = hotkeyText;
    }

    public string ActionKey { get; }

    public string DisplayName => displayName();

    public string Description => description();

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Description));
    }

    public string HotkeyText
    {
        get => hotkeyText;
        set => SetProperty(ref hotkeyText, value);
    }

    public bool HasDuplicate
    {
        get => hasDuplicate;
        set => SetProperty(ref hasDuplicate, value);
    }

    public string ValidationMessage
    {
        get => validationMessage;
        set
        {
            if (SetProperty(ref validationMessage, value))
            {
                OnPropertyChanged(nameof(HasValidationMessage));
            }
        }
    }

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(validationMessage);
}
