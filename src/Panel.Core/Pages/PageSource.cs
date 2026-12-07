using SkiaSharp;

namespace PanelApp.Core.Pages;

/// <summary>A decoded page: BGRA pixels (premultiplied) plus original size and optional crop fractions.</summary>
public sealed class DecodedPage
{
    public int Width, Height, RowBytes;
    public byte[] Bgra = Array.Empty<byte>();
    public int OrigWidth, OrigHeight;
    public bool HasCrop;
    public float CropL, CropT, CropR = 1f, CropB = 1f;
}

public abstract class PageSource : IDisposable
{
    public abstract int PageCount { get; }

    /// <summary>Decode a page, scaled so it is at most <paramref name="targetWidth"/> pixels wide.</summary>
    public abstract SKBitmap DecodeBitmap(int index, int targetWidth, out int origWidth, out int origHeight);

    /// <summary>Cheap size lookup (no full decode).</summary>
    public abstract (int W, int H) Probe(int index);

    public virtual string? ReadComicInfoXml() => null;

    /// <summary>When PageCount is 0, a human-readable reason (e.g. which file types the archive held instead).</summary>
    public virtual string? EmptyReason => null;

    public DecodedPage Decode(int index, int targetWidth, bool detectCrop)
    {
        using var bmp = DecodeBitmap(index, targetWidth, out var ow, out var oh);
        var page = new DecodedPage
        {
            Width = bmp.Width, Height = bmp.Height, RowBytes = bmp.RowBytes,
            Bgra = bmp.Bytes, OrigWidth = ow, OrigHeight = oh
        };
        if (detectCrop)
        {
            var (l, t, r, b) = BorderCropper.Detect(page.Bgra, page.Width, page.Height, page.RowBytes);
            page.CropL = l; page.CropT = t; page.CropR = r; page.CropB = b;
            page.HasCrop = true;
        }
        return page;
    }

    public abstract void Dispose();
}
