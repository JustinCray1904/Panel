using PanelApp.Core;

namespace PanelApp.Desktop;

public static class CrashLog
{
    /// <summary>Set by the main view model so a crash can still flush reading progress.</summary>
    public static Action? EmergencyFlush;

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { EmergencyFlush?.Invoke(); } catch { }
            Write(e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception); e.SetObserved(); };
    }

    public static void Write(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            var file = Path.Combine(AppPaths.LogDir, $"crash-{DateTime.Now:yyyyMMdd}.txt");
            File.AppendAllText(file, $"[{DateTime.Now:O}]\n{ex}\n\n");
        }
        catch { }
    }
}
