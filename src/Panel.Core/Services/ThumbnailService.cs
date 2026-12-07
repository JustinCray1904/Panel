using PanelApp.Core.Models;
using PanelApp.Core.Pages;
using SkiaSharp;

namespace PanelApp.Core;

/// <summary>Generates 420 px-wide cover thumbnails into %LocalAppData%\Panel\Thumbnails\{hash}.jpg, on demand.</summary>
public sealed class ThumbnailService
{
    readonly SemaphoreSlim _gate = new(2);
    public string PathFor(string hash) => Path.Combine(AppPaths.ThumbDir, hash + "-420.jpg");
    public bool Exists(string hash) => File.Exists(PathFor(hash));

    public async Task<string?> EnsureAsync(ComicRecord c, bool force = false, CancellationToken ct = default)
    {
        var p = PathFor(c.FileHash);
        if (!force && File.Exists(p)) return p;
        if (c.IsCorrupt) return null;
        await _gate.WaitAsync(ct);
        try
        {
            if (!force && File.Exists(p)) return p;
            return await Task.Run(() => Generate(c, p), ct);
        }
        finally { _gate.Release(); }
    }

    public void Delete(string hash)
    {
        try { var p = PathFor(hash); if (File.Exists(p)) File.Delete(p); } catch { }
    }

    static string? Generate(ComicRecord c, string outPath)
    {
        try
        {
            using var src = PageSourceFactory.Open(c.Path);
            if (src.PageCount == 0) return null;
            using var bmp = src.DecodeBitmap(0, 420, out _, out _);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Jpeg, 90);
            var tmp = outPath + ".tmp";
            using (var fs = File.Create(tmp)) data.SaveTo(fs);
            File.Move(tmp, outPath, true);
            return outPath;
        }
        catch { return null; }
    }
}
