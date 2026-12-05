using PanelApp.Core.Models;

namespace PanelApp.Core;

/// <summary>
/// Single source of truth for supported formats. To add RAR / 7z support later,
/// move the extensions from KnownUnsupported to LibraryExtensions and add a PageSource.
/// </summary>
public static class Formats
{
    public static readonly string[] LibraryExtensions = { ".cbz", ".zip", ".cbt", ".tar", ".pdf", ".epub" };
    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };
    public static readonly string[] KnownUnsupported = { ".cbr", ".rar", ".7z", ".cb7" };

    static string Ext(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant();

    public static bool IsLibraryFile(string path) => LibraryExtensions.Contains(Ext(path));
    public static bool IsImage(string path) => ImageExtensions.Contains(Ext(path));
    public static bool IsOpenable(string path) => IsLibraryFile(path) || IsImage(path);
    public static bool IsKnownUnsupported(string path) => KnownUnsupported.Contains(Ext(path));

    public static ComicFormat? FormatOf(string path) => Ext(path) switch
    {
        ".cbz" or ".zip" => ComicFormat.Cbz,
        ".cbt" or ".tar" => ComicFormat.Cbt,
        ".pdf" => ComicFormat.Pdf,
        ".epub" => ComicFormat.Epub,
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" => ComicFormat.Image,
        _ => null
    };

    public static string[] OpenPatterns =>
        LibraryExtensions.Concat(ImageExtensions).Select(e => "*" + e).ToArray();
}
