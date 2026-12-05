using Avalonia;

namespace PanelApp.Desktop;

internal static class Program
{
    public static string[] StartupArgs = Array.Empty<string>();

    [STAThread]
    public static void Main(string[] args)
    {
        CrashLog.Install();
        StartupArgs = args;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
