using SkiaSharp;

namespace PanelApp.Core.Pages;

public static class ImageDecoder
{
    /// <summary>Decodes at (or near) the requested width, using the codec's native downscaling where possible
    /// so a 6000 px scan never costs 100 MB of RAM when shown on a 1080p screen.</summary>
    public static SKBitmap Decode(byte[] data, int targetWidth, out int origW, out int origH)
    {
        try { return DecodeWithCodec(data, targetWidth, out origW, out origH); }
        catch (Exception first)
        {
            // Last resort: Skia's general decoder copes with some odd JPEG/PNG variants the codec path rejects.
            using var full = SKBitmap.Decode(data);
            if (full == null || full.Width <= 0 || full.Height <= 0)
                throw new InvalidDataException("Unsupported or corrupt image (" + first.Message + ")");
            origW = full.Width; origH = full.Height;
            int tw = Math.Max(16, targetWidth);
            if (full.Width > tw)
            {
                int th = Math.Max(1, (int)Math.Round(full.Height * (double)tw / full.Width));
                var r = full.Resize(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
                if (r != null) return r;
            }
            return full.Copy(SKColorType.Bgra8888) ?? throw new InvalidDataException("Could not convert image.");
        }
    }

    static SKBitmap DecodeWithCodec(byte[] data, int targetWidth, out int origW, out int origH)
    {
        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData) ?? throw new InvalidDataException("Unsupported or corrupt image.");
        var info = codec.Info;
        origW = info.Width; origH = info.Height;
        if (origW <= 0 || origH <= 0) throw new InvalidDataException("Image has no size.");

        int tw = Math.Max(16, targetWidth);
        SKSizeI dims = tw >= origW ? new SKSizeI(origW, origH) : codec.GetScaledDimensions((float)tw / origW);
        var ci = new SKImageInfo(dims.Width, dims.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bmp = new SKBitmap(ci);
        var rc = codec.GetPixels(ci, bmp.GetPixels());
        if (rc != SKCodecResult.Success && rc != SKCodecResult.IncompleteInput)
        {
            bmp.Dispose();
            throw new InvalidDataException("Could not decode image (" + rc + ").");
        }
        if (dims.Width > tw * 1.3)
        {
            int th = Math.Max(1, (int)Math.Round(dims.Height * (double)tw / dims.Width));
            var resized = bmp.Resize(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
            if (resized != null) { bmp.Dispose(); bmp = resized; }
        }
        return bmp;
    }

    public static (int W, int H) Probe(byte[] data)
    {
        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData) ?? throw new InvalidDataException("Unsupported or corrupt image.");
        return (codec.Info.Width, codec.Info.Height);
    }
}

/// <summary>Detects flat white/black scanner borders and letterbox bars. Returns crop as fractions 0..1.</summary>
public static class BorderCropper
{
    public static (float L, float T, float R, float B) Detect(byte[] bgra, int w, int h, int rowBytes)
    {
        if (w < 40 || h < 40) return (0, 0, 1, 1);

        // Class of a pixel: 1 = near white, -1 = near black, 0 = content.
        int Cls(int x, int y)
        {
            int i = y * rowBytes + x * 4;
            int lum = (bgra[i + 2] * 299 + bgra[i + 1] * 587 + bgra[i] * 114) / 1000;
            return lum >= 238 ? 1 : lum <= 18 ? -1 : 0;
        }

        bool RowIsBorder(int y, int cls)
        {
            int bad = 0, total = 0;
            for (int x = 0; x < w; x += 3) { total++; if (Cls(x, y) != cls) bad++; }
            return bad <= total * 0.015;
        }
        bool ColIsBorder(int x, int cls)
        {
            int bad = 0, total = 0;
            for (int y = 0; y < h; y += 3) { total++; if (Cls(x, y) != cls) bad++; }
            return bad <= total * 0.015;
        }

        int maxY = (int)(h * 0.3), maxX = (int)(w * 0.3);
        int top = 0, bottom = 0, left = 0, right = 0;

        int cls0 = Cls(w / 2, 0);
        if (cls0 != 0 && RowIsBorder(0, cls0)) while (top < maxY && RowIsBorder(top, cls0)) top++;
        int cls1 = Cls(w / 2, h - 1);
        if (cls1 != 0 && RowIsBorder(h - 1, cls1)) while (bottom < maxY && RowIsBorder(h - 1 - bottom, cls1)) bottom++;
        int cls2 = Cls(0, h / 2);
        if (cls2 != 0 && ColIsBorder(0, cls2)) while (left < maxX && ColIsBorder(left, cls2)) left++;
        int cls3 = Cls(w - 1, h / 2);
        if (cls3 != 0 && ColIsBorder(w - 1, cls3)) while (right < maxX && ColIsBorder(w - 1 - right, cls3)) right++;

        // Leave a hair of margin so we never shave artwork.
        top = Math.Max(0, top - 1); bottom = Math.Max(0, bottom - 1);
        left = Math.Max(0, left - 1); right = Math.Max(0, right - 1);

        if (w - left - right < w * 0.5 || h - top - bottom < h * 0.5) return (0, 0, 1, 1);
        return ((float)left / w, (float)top / h, 1f - (float)right / w, 1f - (float)bottom / h);
    }
}
