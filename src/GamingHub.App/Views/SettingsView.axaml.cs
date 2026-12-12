using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GamingHub.App.ViewModels;

namespace GamingHub.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private async void ExportSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
            return;

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Gaming-Hub-Einstellungen exportieren",
            SuggestedFileName = $"gaminghub-settings-{DateTime.Now:yyyy-MM-dd}.json",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("JSON-Datei") { Patterns = new[] { "*.json" } }
            }
        });
        if (file is null)
            return;

        vm.ExportSettingsTo(file.Path.LocalPath);
    }

    private async void ImportSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
            return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Gaming-Hub-Einstellungen importieren",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("JSON-Datei") { Patterns = new[] { "*.json" } }
            }
        });
        if (files.Count == 0)
            return;

        vm.ImportSettingsFrom(files[0].Path.LocalPath);
    }

    private async void CopyDiscordClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var window = TopLevel.GetTopLevel(this) as Window;
            if (window?.Clipboard is not { } clipboard)
            {
                DiscordCopyHint.Text = "Kopieren nicht möglich.";
                return;
            }

            await clipboard.SetValueAsync(DataFormat.Text, "jlg09");
            DiscordCopyHint.Text = "Discord-Name kopiert.";
        }
        catch
        {
            DiscordCopyHint.Text = "Kopieren nicht möglich.";
        }
    }
}
