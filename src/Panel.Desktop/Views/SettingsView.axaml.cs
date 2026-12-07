using Avalonia.Controls;
using PanelApp.Desktop.Services;

namespace PanelApp.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        _ = new SmoothScroller(SettingsScroll);
    }
}
