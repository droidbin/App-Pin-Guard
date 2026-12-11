using Avalonia.Controls;
using Avalonia.Interactivity;
using WindowsAppProtector.Localization;

namespace WindowsAppProtector.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public ConfirmDialog(
        string title,
        string message,
        string? confirmLabel = null,
        string? cancelLabel = null,
        bool isDanger = true)
    {
        InitializeComponent();

        Title = title;
        DialogTitleText.Text = title;
        DialogMessageText.Text = message;
        ConfirmButton.Content = confirmLabel ?? Loc.T("제거", "Remove");
        CancelButton.Content = cancelLabel ?? Loc.T("취소", "Cancel");
        ConfirmButton.Classes.Set("Danger", isDanger);
        ConfirmButton.Classes.Set("Primary", !isDanger);
    }

    public static async Task<bool> ShowAsync(
        Window owner,
        string title,
        string message,
        string? confirmLabel = null,
        string? cancelLabel = null,
        bool isDanger = true)
    {
        var dialog = new ConfirmDialog(title, message, confirmLabel, cancelLabel, isDanger);
        var result = await dialog.ShowDialog<bool?>(owner);
        return result == true;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }
}
