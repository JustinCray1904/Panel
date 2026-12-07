using PanelApp.Core;

namespace PanelApp.Desktop;

/// <summary>
/// "Compatibility mode": draw with the CPU instead of the GPU. It's a marker file (read before the UI starts),
/// for machines where GPU drawing misbehaves.
/// </summary>
public static class RenderingPrefs
{
    static string FlagPath => Path.Combine(AppPaths.DataDir, "software-rendering.flag");
    public static bool SoftwareRequested => File.Exists(FlagPath);

    public static void Set(bool software)
    {
        try
        {
            if (software) File.WriteAllText(FlagPath, "1");
            else if (File.Exists(FlagPath)) File.Delete(FlagPath);
        }
        catch { }
    }
}
