using Avalonia.Media.Imaging;
using PanelApp.Core;
using PanelApp.Core.Models;

namespace PanelApp.Desktop.Services;

/// <summary>Loads thumbnails as Avalonia bitmaps with a bounded LRU so big libraries stay light on RAM.</summary>
public sealed class CoverCache
{
    const int Max = 300;
    readonly ThumbnailService _thumbs;
    readonly Dictionary<string, Bitmap> _map = new();
    readonly LinkedList<string> _lru = new();
    readonly object _l = new();
    readonly SemaphoreSlim _decode = new(4);

    public CoverCache(ThumbnailService thumbs) { _thumbs = thumbs; }

    public Bitmap? TryGet(string hash)
    {
        lock (_l)
        {
            if (!_map.TryGetValue(hash, out var b)) return null;
            _lru.Remove(hash); _lru.AddFirst(hash);
            return b;
        }
    }

    public async Task<Bitmap?> GetAsync(ComicRecord c, CancellationToken ct)
    {
        var hit = TryGet(c.FileHash);
        if (hit != null) return hit;
        var path = await _thumbs.EnsureAsync(c, false, ct);
        if (path == null || ct.IsCancellationRequested) return null;
        await _decode.WaitAsync(ct);
        try
        {
            var bmp = await Task.Run(() => LoadFile(path, 340), ct);
            if (bmp == null) return null;
            lock (_l)
            {
                _map[c.FileHash] = bmp;
                _lru.Remove(c.FileHash); _lru.AddFirst(c.FileHash);
                while (_lru.Count > Max) { var last = _lru.Last!.Value; _lru.RemoveLast(); _map.Remove(last); }
            }
            return bmp;
        }
        catch (OperationCanceledException) { return null; }
        finally { _decode.Release(); }
    }

    /// <summary>Tiny version used for the blurred library backdrop. Blurred anyway, so 64 px is plenty.</summary>
    public async Task<Bitmap?> LoadSmallAsync(ComicRecord c)
    {
        var path = await _thumbs.EnsureAsync(c);
        if (path == null) return null;
        return await Task.Run(() => LoadFile(path, 64));
    }

    public Bitmap? LoadLarge(ComicRecord c, int width)
    {
        var p = _thumbs.PathFor(c.FileHash);
        return File.Exists(p) ? LoadFile(p, width) : null;
    }

    static Bitmap? LoadFile(string path, int width)
    {
        try { using var fs = File.OpenRead(path); return Bitmap.DecodeToWidth(fs, width); }
        catch { return null; }
    }

    public void ClearAll()
    {
        lock (_l) { _map.Clear(); _lru.Clear(); }
    }

    public void Invalidate(string hash)
    {
        lock (_l) { _map.Remove(hash); _lru.Remove(hash); }
    }
}
