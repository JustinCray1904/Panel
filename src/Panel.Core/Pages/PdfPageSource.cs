using Docnet.Core;
using Docnet.Core.Models;
using SkiaSharp;

namespace PanelApp.Core.Pages;

/// <summary>PDF via PDFium (Docnet.Core). Pages are rendered at the size they are shown, not once at a fixed size.</summary>
public sealed class PdfPageSource : PageSource
{
    // PDFium is not thread-safe, and DocLib is a singleton: serialise everything.
    static readonly object Gate = new();
    readonly string _path;
    readonly int _count;
    readonly Dictionary<int, (int W, int H)> _dims = new();

    public PdfPageSource(string path)
    {
        _path = path;
        lock (Gate)
        {
            using var r = DocLib.Instance.GetDocReader(path, new PageDimensions(1.0));
            _count = r.GetPageCount();
        }
    }

    public override int PageCount => _count;

    public override (int W, int H) Probe(int index)
    {
        lock (Gate)
        {
            if (_dims.TryGetValue(index, out var d)) return d;
            using var r = DocLib.Instance.GetDocReader(_path, new PageDimensions(1.0));
            using var p = r.GetPageReader(index);
            d = (p.GetPageWidth(), p.GetPageHeight());
            _dims[index] = d;
            return d;
        }
    }

    public override SKBitmap DecodeBitmap(int index, int targetWidth, out int origWidth, out int origHeight)
    {
        var (w1, h1) = Probe(index);
        origWidth = w1; origHeight = h1;
        double scale = Math.Clamp(targetWidth / (double)Math.Max(1, w1), 0.5, 6.0);
        byte[] bytes; int w, h;
        lock (Gate)
        {
            using var r = DocLib.Instance.GetDocReader(_path, new PageDimensions(scale));
            using var p = r.GetPageReader(index);
            w = p.GetPageWidth(); h = p.GetPageHeight();
            bytes = p.GetImage();
        }
        if (w <= 0 || h <= 0 || bytes.Length < w * h * 4) throw new InvalidDataException("PDF page could not be rendered.");

        // Flatten any transparency onto white so pages never render on a black background.
        for (int i = 0; i < w * h * 4; i += 4)
        {
            int a = bytes[i + 3];
            if (a == 255) continue;
            bytes[i] = (byte)(bytes[i] * a / 255 + (255 - a));
            bytes[i + 1] = (byte)(bytes[i + 1] * a / 255 + (255 - a));
            bytes[i + 2] = (byte)(bytes[i + 2] * a / 255 + (255 - a));
            bytes[i + 3] = 255;
        }
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bmp.GetPixels(), w * h * 4);
        return bmp;
    }

    public override void Dispose() { }
}

public static class PageSourceFactory
{
    public static PageSource Open(string path)
    {
        var fmt = Formats.FormatOf(path) ?? throw new NotSupportedException("This file type isn't supported yet.");
        return fmt switch
        {
            Models.ComicFormat.Cbz => new ZipPageSource(path),
            Models.ComicFormat.Epub => new ZipPageSource(path, epub: true),
            Models.ComicFormat.Cbt => new TarPageSource(path),
            Models.ComicFormat.Pdf => new PdfPageSource(path),
            Models.ComicFormat.Image => new ImageFileSource(path),
            _ => throw new NotSupportedException()
        };
    }
}
