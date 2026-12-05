using System.Diagnostics;

namespace PanelApp.Core;

/// <summary>OS-specific actions. Windows is implemented and tested first; macOS/Linux are best-effort.</summary>
public interface IPlatformService
{
    void RevealInFileManager(string path);
    void MoveToTrash(string path);
}

public sealed class PlatformService : IPlatformService
{
    public void RevealInFileManager(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", new[] { "-R", path });
            else
                Process.Start("xdg-open", Path.GetDirectoryName(path) ?? "/");
        }
        catch { }
    }

    public void MoveToTrash(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else if (OperatingSystem.IsMacOS())
        {
            var trash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash", Path.GetFileName(path));
            File.Move(path, trash, true);
        }
        else
        {
            using var p = Process.Start("gio", new[] { "trash", path });
            p?.WaitForExit();
        }
    }
}
