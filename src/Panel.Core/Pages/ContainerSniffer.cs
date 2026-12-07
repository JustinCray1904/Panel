using PanelApp.Core.Models;

namespace PanelApp.Core.Pages;

public enum Container { Unknown, Zip, Tar, Pdf, Rar, SevenZip, Image }

/// <summary>
/// Looks at a file's first bytes instead of trusting its extension. Many ".cbr" files are really ZIPs,
/// and the odd ".zip" is really a RAR.
/// </summary>
public static class ContainerSniffer
{
    public static Container Sniff(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var b = new byte[1024];
            int n = fs.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
            if (n >= 4 && b[0] == 'P' && b[1] == 'K' && (b[2] == 3 || b[2] == 5 || b[2] == 7)) return Container.Zip;
            if (n >= 6 && b[0] == 'R' && b[1] == 'a' && b[2] == 'r' && b[3] == '!' && b[4] == 0x1A && b[5] == 0x07) return Container.Rar;
            if (n >= 6 && b[0] == 0x37 && b[1] == 0x7A && b[2] == 0xBC && b[3] == 0xAF && b[4] == 0x27 && b[5] == 0x1C) return Container.SevenZip;
            for (int i = 0; i + 4 <= Math.Min(n, 1024); i++)
                if (b[i] == '%' && b[i + 1] == 'P' && b[i + 2] == 'D' && b[i + 3] == 'F') return Container.Pdf;
            if (n >= 262 && b[257] == 'u' && b[258] == 's' && b[259] == 't' && b[260] == 'a' && b[261] == 'r') return Container.Tar;
            if (IsImageHeader(b, n)) return Container.Image;
        }
        catch { }
        return Container.Unknown;
    }

    public static bool IsImageHeader(byte[] b, int n)
    {
        if (n >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return true;                                   // JPEG
        if (n >= 4 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') return true;                      // PNG
        if (n >= 4 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return true;                       // GIF
        if (n >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return true; // WEBP
        if (n >= 2 && b[0] == 'B' && b[1] == 'M') return true;                                                     // BMP
        return false;
    }

    /// <summary>The real format of the file, falling back to the extension when the header isn't recognisable.</summary>
    public static ComicFormat? FormatFor(string path)
    {
        bool epub = string.Equals(Path.GetExtension(path), ".epub", StringComparison.OrdinalIgnoreCase);
        return Sniff(path) switch
        {
            Container.Zip => epub ? ComicFormat.Epub : ComicFormat.Cbz,
            Container.Tar => ComicFormat.Cbt,
            Container.Pdf => ComicFormat.Pdf,
            Container.Image => ComicFormat.Image,
            _ => Formats.FormatOf(path)
        };
    }

    /// <summary>True for files with an unsupported extension (.cbr, .7z...) that are actually readable (e.g. a ZIP named .cbr).</summary>
    public static bool IsReadableDespiteExtension(string path)
    {
        var c = Sniff(path);
        return c is Container.Zip or Container.Tar or Container.Pdf;
    }
}
