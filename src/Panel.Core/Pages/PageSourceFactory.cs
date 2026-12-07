using PanelApp.Core.Models;

namespace PanelApp.Core.Pages;

public static class PageSourceFactory
{
    public static PageSource Open(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var kind = ContainerSniffer.Sniff(path);

        if (kind == Container.Rar || kind == Container.SevenZip)
            throw new NotSupportedException(
                $"This is a {(kind == Container.Rar ? "RAR" : "7z")} archive (whatever its extension says). " +
                "Panel can't read those yet. Re-saving it as a CBZ (a ZIP file) will make it work.");

        switch (kind)
        {
            case Container.Zip: return OpenZip(path, ext == ".epub");
            case Container.Tar: return new SharpArchivePageSource(path, zip: false);
            case Container.Pdf: return new PdfPageSource(path);
            case Container.Image: return new ImageFileSource(path);
        }

        // Unrecognised header: fall back to the extension.
        return (Formats.FormatOf(path)) switch
        {
            ComicFormat.Cbz => OpenZip(path, false),
            ComicFormat.Epub => OpenZip(path, true),
            ComicFormat.Cbt => new SharpArchivePageSource(path, zip: false),
            ComicFormat.Pdf => new PdfPageSource(path),
            ComicFormat.Image => new ImageFileSource(path),
            _ => throw new NotSupportedException("Panel doesn't recognise this file as a comic archive.")
        };
    }

    /// <summary>The built-in ZIP reader first; SharpCompress for the odd ones it can't handle (LZMA, PPMd, bad headers...).</summary>
    static PageSource OpenZip(string path, bool epub)
    {
        PageSource? first = null;
        try
        {
            first = new ZipPageSource(path, epub);
            if (first.PageCount > 0 || epub) return first;
        }
        catch { first?.Dispose(); first = null; }

        try
        {
            var alt = new SharpArchivePageSource(path, zip: true);
            if (alt.PageCount > 0) { first?.Dispose(); return alt; }
            alt.Dispose();
        }
        catch { }
        if (first != null) return first;                      // opened, but empty: caller shows why
        throw new InvalidDataException("The ZIP file is damaged or uses a format Panel can't read.");
    }
}
