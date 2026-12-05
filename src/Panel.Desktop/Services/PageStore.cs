using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PanelApp.Core.Pages;

namespace PanelApp.Desktop.Services;

public sealed class PageEntry
{
    public Bitmap? Bitmap;
    public int RequestedWidth;
    public bool Failed;
    public string? Error;
    public int OrigW, OrigH;
    public bool HasCrop;
    public float CropL, CropT, CropR = 1f, CropB = 1f;
}

/// <summary>
/// Sliding-window page cache: only pages near the viewport stay decoded; the rest are disposed.
/// Pages are decoded at display size and re-decoded larger only when the user zooms in.
/// </summary>
public sealed class PageStore : IDisposable
{
    readonly PageSource _src;
    readonly CancellationTokenSource _cts = new();
    readonly Dictionary<int, PageEntry> _entries = new();
    readonly Dictionary<int, int> _inflight = new();
    readonly SemaphoreSlim _decodeGate = new(2);
    readonly SemaphoreSlim _previewGate = new(1);
    readonly int[] _pw, _ph;
    readonly object _keepLock = new();
    readonly Dictionary<int, Bitmap> _previews = new();
    readonly Queue<int> _previewOrder = new();
    HashSet<int> _keep = new();
    int _dimsVersion, _generation;
    bool _autoCrop, _disposed;

    public PageStore(PageSource src)
    {
        _src = src;
        _pw = new int[src.PageCount];
        _ph = new int[src.PageCount];
    }

    public int PageCount => _src.PageCount;
    public int DimsVersion => _dimsVersion;
    public event Action? Changed;       // a bitmap arrived -> repaint
    public event Action? DimsChanged;   // page sizes learned -> layout may change

    // ---------------------------------------------------------------- sizes
    public (double W, double H) GetDims(int i)
    {
        if (i < 0 || i >= PageCount) return (1000, 1500);
        int w = _pw[i], h = _ph[i];
        if (_entries.TryGetValue(i, out var e))
        {
            if (e.OrigW > 0) { w = e.OrigW; h = e.OrigH; }
            if (_autoCrop && e.HasCrop && w > 0)
                return (Math.Max(1, w * (e.CropR - e.CropL)), Math.Max(1, h * (e.CropB - e.CropT)));
        }
        return w > 0 && h > 0 ? (w, h) : (1000, 1500);
    }

    /// <summary>Double-page scans (aspect wider than 1.35) get a whole spread to themselves.</summary>
    public bool IsWide(int i) => i >= 0 && i < PageCount && _pw[i] > 0 && _ph[i] > 0 && _pw[i] > _ph[i] * 1.35;

    /// <summary>Pages that should never be paired: double-page spreads and tall webtoon strips.</summary>
    public bool IsSolo(int i) => IsWide(i) || (i >= 0 && i < PageCount && _pw[i] > 0 && _ph[i] > _pw[i] * 2.2);

    public void StartProbe(int firstPage)
    {
        int n = PageCount;
        Task.Run(() =>
        {
            int sinceReport = 0;
            for (int k = 0; k < 2 * n && !_disposed; k++)
            {
                // spiral outward from the page the reader is on
                int i = firstPage + ((k % 2 == 0) ? k / 2 : -(k + 1) / 2);
                if (i < 0 || i >= n) continue;
                if (_pw[i] > 0) continue;
                try { var (w, h) = _src.Probe(i); if (w > 0 && h > 0) { _pw[i] = w; _ph[i] = h; } }
                catch { }
                if (++sinceReport >= 25) { sinceReport = 0; PostDims(); }
                Thread.Sleep(1);
            }
            PostDims();
        });
    }

    void PostDims() => Dispatcher.UIThread.Post(() => { if (_disposed) return; _dimsVersion++; DimsChanged?.Invoke(); Changed?.Invoke(); });

    // ---------------------------------------------------------------- cache window
    public void SetAutoCrop(bool on)
    {
        if (_autoCrop == on) return;
        _autoCrop = on;
        _generation++;
        foreach (var e in _entries.Values) e.Bitmap?.Dispose();
        _entries.Clear(); _inflight.Clear();
        _dimsVersion++;
        Changed?.Invoke();
    }

    public PageEntry? TryGet(int i) => _entries.TryGetValue(i, out var e) ? e : null;

    public void SetWindow(IEnumerable<int> keep)
    {
        var set = new HashSet<int>(keep);
        lock (_keepLock) _keep = set;
        foreach (var k in _entries.Keys.ToList())
            if (!set.Contains(k)) { _entries[k].Bitmap?.Dispose(); _entries.Remove(k); }
    }

    public void Want(int page, int width)
    {
        if (_disposed || page < 0 || page >= PageCount) return;
        lock (_keepLock) { if (!_keep.Contains(page)) return; }
        if (_entries.TryGetValue(page, out var e) && (e.Failed || e.RequestedWidth >= width)) return;
        if (_inflight.TryGetValue(page, out var w) && w >= width) return;
        _inflight[page] = width;
        bool crop = _autoCrop;
        int gen = _generation;

        _ = Task.Run(async () =>
        {
            try { await _decodeGate.WaitAsync(_cts.Token); } catch { return; }
            try
            {
                bool stillWanted; lock (_keepLock) stillWanted = _keep.Contains(page);
                if (_disposed || gen != _generation || !stillWanted)
                {
                    Dispatcher.UIThread.Post(() => ClearInflight(page, width));
                    return;
                }
                var d = _src.Decode(page, width, crop);
                var bmp = ToBitmap(d);
                Dispatcher.UIThread.Post(() => Complete(page, width, gen, d, bmp, null));
            }
            catch (Exception ex)
            {
                var msg = ex.Message;
                Dispatcher.UIThread.Post(() => Complete(page, width, gen, null, null, msg));
            }
            finally { _decodeGate.Release(); }
        });
    }

    void ClearInflight(int page, int width)
    {
        if (_inflight.TryGetValue(page, out var w) && w == width) _inflight.Remove(page);
    }

    void Complete(int page, int width, int gen, DecodedPage? d, Bitmap? bmp, string? error)
    {
        ClearInflight(page, width);
        bool keep; lock (_keepLock) keep = _keep.Contains(page);
        if (_disposed || gen != _generation || !keep) { bmp?.Dispose(); return; }

        if (error != null || d == null || bmp == null)
        {
            _entries[page] = new PageEntry { Failed = true, Error = error ?? "Could not load this page." };
            Changed?.Invoke();
            return;
        }
        if (_entries.TryGetValue(page, out var old)) old.Bitmap?.Dispose();
        _entries[page] = new PageEntry
        {
            Bitmap = bmp, RequestedWidth = width, OrigW = d.OrigWidth, OrigH = d.OrigHeight,
            HasCrop = d.HasCrop, CropL = d.CropL, CropT = d.CropT, CropR = d.CropR, CropB = d.CropB
        };
        if (_pw[page] != d.OrigWidth || _ph[page] != d.OrigHeight)
        {
            _pw[page] = d.OrigWidth; _ph[page] = d.OrigHeight;
            _dimsVersion++;
            DimsChanged?.Invoke();
        }
        Changed?.Invoke();
    }

    static Bitmap ToBitmap(DecodedPage d)
    {
        var wb = new WriteableBitmap(new PixelSize(d.Width, d.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = wb.Lock())
        {
            for (int y = 0; y < d.Height; y++)
                Marshal.Copy(d.Bgra, y * d.RowBytes, fb.Address + y * fb.RowBytes, d.Width * 4);
        }
        return wb;
    }

    // ---------------------------------------------------------------- scrubber previews
    public async Task<Bitmap?> GetPreviewAsync(int page)
    {
        if (_disposed || page < 0 || page >= PageCount) return null;
        if (_previews.TryGetValue(page, out var hit)) return hit;
        await _previewGate.WaitAsync();
        try
        {
            if (_disposed) return null;
            if (_previews.TryGetValue(page, out hit)) return hit;
            var bmp = await Task.Run(() => { try { return ToBitmap(_src.Decode(page, 180, false)); } catch { return null; } });
            if (bmp == null || _disposed) { bmp?.Dispose(); return null; }
            _previews[page] = bmp; _previewOrder.Enqueue(page);
            while (_previewOrder.Count > 60) { var old = _previewOrder.Dequeue(); _previews.Remove(old); }
            return bmp;
        }
        finally { _previewGate.Release(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        foreach (var e in _entries.Values) e.Bitmap?.Dispose();
        _entries.Clear();
        foreach (var b in _previews.Values) b.Dispose();
        _previews.Clear();
        try { _src.Dispose(); } catch { }
    }
}
