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

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
        // Compatibility mode (Settings): CPU drawing, for machines where GPU drawing crashes or freezes.
        if (OperatingSystem.IsWindows() && RenderingPrefs.SoftwareRequested)
            builder = builder.With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.Software } });
        return builder;
    }
}
