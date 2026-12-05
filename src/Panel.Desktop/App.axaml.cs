using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PanelApp.Desktop.ViewModels;
using PanelApp.Desktop.Views;

namespace PanelApp.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            desktop.MainWindow = new MainWindow { DataContext = vm };
            // A file passed on the command line (e.g. "Open with") opens straight into the reader.
            var arg = Program.StartupArgs.FirstOrDefault(a => !a.StartsWith("--") && (File.Exists(a) || Directory.Exists(a)));
            if (arg != null) _ = vm.OpenPathAsync(arg);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
