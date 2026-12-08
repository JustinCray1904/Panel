using Avalonia.Controls;
using PanelApp.Desktop.Services;
using PanelApp.Desktop.ViewModels;

namespace PanelApp.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        _ = new SmoothScroller(SettingsScroll);
        CopyInfoButton.Click += async (_, _) =>
        {
            try
            {
                if (DataContext is SettingsViewModel vm && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(vm.SystemInfo);
                    CopyInfoText.Text = "Copied to clipboard";
                    await Task.Delay(2000);
                    CopyInfoText.Text = "Copy system info";
                }
            }
            catch { }
        };
    }
}
