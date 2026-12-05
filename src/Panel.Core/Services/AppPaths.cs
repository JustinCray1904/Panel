namespace PanelApp.Core;

public static class AppPaths
{
    public static string DataDir { get; }
    public static string DbPath => Path.Combine(DataDir, "panel.db");
    public static string ThumbDir { get; }
    public static string LogDir { get; }

    static AppPaths()
    {
        // Portable mode: a panel.db next to the executable wins (handy for a USB drive).
        var portable = Path.Combine(AppContext.BaseDirectory, "panel.db");
        DataDir = File.Exists(portable)
            ? AppContext.BaseDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Panel");
        ThumbDir = Path.Combine(DataDir, "Thumbnails");
        LogDir = Path.Combine(DataDir, "logs");
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(ThumbDir);
        Directory.CreateDirectory(LogDir);
    }
}
