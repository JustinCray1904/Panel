using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PanelApp.Core.Models;
using PanelApp.Desktop.Services;

namespace PanelApp.Desktop.Controls;

public enum SurfaceZone { Left, Center, Right }
public enum ResetTarget { None, Top, Bottom }

/// <summary>
/// Draws comic pages directly: fit modes, one/two-page spreads (LTR or RTL), continuous vertical scroll,
/// cursor-anchored zoom, bounded panning and a sliding window of decoded pages.
/// </summary>
public sealed class PageSurface : Control
{
    PageStore? _store;
    Action? _changedHandler;
    PageLayout _layout = PageLayout.Single;
    FitMode _fit = FitMode.Page;
    ReadDirection _dir = ReadDirection.Ltr;
    IReadOnlyList<int[]> _spreads = Array.Empty<int[]>();
    int _spreadIndex;

    double _zoom = 1, _panX, _panY;
    ResetTarget _reset = ResetTarget.Top;
    readonly List<(int Page, Rect Dest)> _placed = new();
    double[] _tops = Array.Empty<double>();
    double _contentW, _contentH;
    int _dimsSeen = -1;
    int _anchorPage; double _anchorFrac; bool _anchorValid;
    int _reportedPage = -1;
    int _pendingScrollPage = -1; double _pendingScrollFrac;
    int[] _lastKeep = Array.Empty<int>();

    bool _pressed, _dragging;
    Point _pressPoint, _lastPoint;
    DateTime _lastWheelTurn = DateTime.MinValue;
    double? _target;                 // where an eased scroll is heading
    DispatcherTimer? _anim;
    double _columnMax = 900;         // vertical-scroll pages sit in a centred reading column of this width

    static readonly IBrush PlaceholderBrush = new SolidColorBrush(Color.FromArgb(34, 128, 128, 128));
    static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(200, 90, 80));

    public event Action<SurfaceZone>? ZoneClicked;
    public event Action<int>? VisiblePageChanged;
    public event Action? NextRequested;
    public event Action<bool>? PrevRequested;     // true = arrive at the bottom of the previous page

    public PageSurface()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    // ------------------------------------------------------------------ configuration
    public void SetStore(PageStore? store)
    {
        if (_store != null && _changedHandler != null) _store.Changed -= _changedHandler;
        _store = store;
        _target = null;
        _zoom = 1; _reset = ResetTarget.Top; _dimsSeen = -1; _anchorValid = false; _reportedPage = -1;
        _lastKeep = Array.Empty<int>();
        _panX = 0; _panY = 0;
        if (store != null)
        {
            _changedHandler = () => InvalidateVisual();
            store.Changed += _changedHandler;
        }
        InvalidateVisual();
    }

    public void Configure(PageLayout layout, FitMode fit, ReadDirection dir, double columnWidth)
    {
        _columnMax = columnWidth <= 0 ? 900 : columnWidth;
        if (layout != _layout) { _target = null; _zoom = 1; _reset = ResetTarget.Top; _anchorValid = false; _reportedPage = -1; _panX = 0; _panY = 0; }
        _layout = layout; _fit = fit; _dir = dir;
        InvalidateVisual();
    }

    public void SetSpreads(IReadOnlyList<int[]> spreads, int index)
    {
        _spreads = spreads; _spreadIndex = index;
        InvalidateVisual();
    }

    public void ResetView(ResetTarget target)
    {
        _target = null; _zoom = 1; _reset = target;
        InvalidateVisual();
    }

    public void ScrollToPage(int page, double frac = 0)
    {
        _target = null; _pendingScrollPage = page; _pendingScrollFrac = frac;
        InvalidateVisual();
    }

    public (int Page, double Frac) ScrollAnchor => (_anchorPage, _anchorFrac);
    public double ViewportHeight => Bounds.Height;

    // ------------------------------------------------------------------ scrolling / zoom API
    /// <summary>Eased (smooth) vertical scroll. Returns false when already at the edge / nothing to scroll.</summary>
    public bool ScrollBy(double dy, double dx = 0)
    {
        if (_store == null) return false;
        ComputeLayout(Bounds.Width, Bounds.Height);
        if (_contentH <= Bounds.Height + 1) return false;
        double min = Math.Min(0, Bounds.Height - _contentH);
        double cur = _target ?? _panY;
        double next = Math.Clamp(cur - dy, min, 0);
        if (Math.Abs(next - cur) < 0.5) return false;
        _target = next;
        StartAnimation();
        return true;
    }

    void StartAnimation()
    {
        _anim ??= new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
        _anim.Tick -= OnAnimTick;
        _anim.Tick += OnAnimTick;
        if (!_anim.IsEnabled) _anim.Start();
    }

    void OnAnimTick(object? sender, EventArgs e)
    {
        if (_target is not double t) { _anim?.Stop(); return; }
        double d = t - _panY;
        if (Math.Abs(d) < 0.4) { _panY = t; _target = null; _anim?.Stop(); }
        else _panY += d * 0.2;
        InvalidateVisual();
    }

    public void ZoomAt(Point p, double factor)
    {
        if (_store == null) return;
        ComputeLayout(Bounds.Width, Bounds.Height);
        _target = null;
        double oldZ = _zoom, nz = Math.Clamp(oldZ * factor, 1.0, 8.0);
        if (Math.Abs(nz - oldZ) < 1e-6) return;
        double r = nz / oldZ;
        _panX = p.X - (p.X - _panX) * r;      // keep the pixel under the pointer fixed
        _panY = p.Y - (p.Y - _panY) * r;
        _zoom = nz;
        InvalidateVisual();
    }

    public void ZoomCenter(double factor) => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), factor);
    public void ZoomReset() { _zoom = 1; _reset = ResetTarget.Top; InvalidateVisual(); }

    // ------------------------------------------------------------------ layout
    static void ClampAxis(double view, double content, ref double pan)
    {
        if (content <= view) pan = (view - content) / 2;
        else pan = Math.Clamp(pan, view - content, 0);
    }

    void ComputeLayout(double vw, double vh)
    {
        _placed.Clear();
        if (_store == null || vw < 2 || vh < 2) return;
        if (_layout == PageLayout.Scroll) LayoutScroll(vw, vh); else LayoutPaged(vw, vh);
    }

    void LayoutPaged(double vw, double vh)
    {
        if (_spreads.Count == 0 || _spreadIndex < 0 || _spreadIndex >= _spreads.Count) return;
        var pages = _spreads[_spreadIndex];
        var order = pages.Length == 2 && _dir == ReadDirection.Rtl ? new[] { pages[1], pages[0] } : pages;
        var dims = order.Select(p => _store!.GetDims(p)).ToArray();
        double H = dims.Max(d => d.H);
        var ws = dims.Select(d => d.W * H / d.H).ToArray();
        double W = ws.Sum();
        double baseScale = _fit switch { FitMode.Width => vw / W, FitMode.Height => vh / H, _ => Math.Min(vw / W, vh / H) };
        double s = baseScale * _zoom, cw = W * s, ch = H * s;
        _contentW = cw; _contentH = ch;
        if (_reset != ResetTarget.None)
        {
            _panX = (vw - cw) / 2;
            _panY = _reset == ResetTarget.Top ? 0 : vh - ch;
            _reset = ResetTarget.None;
        }
        ClampAxis(vw, cw, ref _panX);
        ClampAxis(vh, ch, ref _panY);
        double x = _panX;
        for (int i = 0; i < order.Length; i++)
        {
            _placed.Add((order[i], new Rect(x, _panY, ws[i] * s, ch)));
            x += ws[i] * s;
        }
    }

    void LayoutScroll(double vw, double vh)
    {
        int n = _store!.PageCount;
        if (n == 0) return;
        if (_tops.Length != n + 1) _tops = new double[n + 1];
        double w = Math.Min(vw, _columnMax) * _zoom, y = 0;
        for (int i = 0; i < n; i++)
        {
            var d = _store.GetDims(i);
            _tops[i] = y;
            y += w * d.H / d.W;
        }
        _tops[n] = y;
        _contentW = w; _contentH = y;

        // Page sizes were learned: keep the same spot on screen instead of jumping.
        if (_dimsSeen != _store.DimsVersion)
        {
            if (_anchorValid && _anchorPage < n)
                _panY = -(_tops[_anchorPage] + _anchorFrac * (_tops[_anchorPage + 1] - _tops[_anchorPage]));
            _dimsSeen = _store.DimsVersion;
        }
        if (_pendingScrollPage >= 0)
        {
            int p = Math.Clamp(_pendingScrollPage, 0, n - 1);
            _panY = -(_tops[p] + _pendingScrollFrac * (_tops[p + 1] - _tops[p]));
            _pendingScrollPage = -1;
        }
        if (_reset != ResetTarget.None) { _panX = (vw - w) / 2; _reset = ResetTarget.None; }
        ClampAxis(vw, w, ref _panX);
        ClampAxis(vh, y, ref _panY);

        double top = -_panY;
        int a = FindPage(top, n);
        double len = _tops[a + 1] - _tops[a];
        _anchorPage = a; _anchorFrac = len > 0 ? Math.Clamp((top - _tops[a]) / len, 0, 1) : 0; _anchorValid = true;

        for (int i = Math.Max(0, a); i < n && _tops[i] < top + vh; i++)
            _placed.Add((i, new Rect(_panX, _panY + _tops[i], w, _tops[i + 1] - _tops[i])));

        int vp = (top + vh >= y - 1) ? n - 1 : FindPage(top + vh * 0.25, n);
        if (vp != _reportedPage)
        {
            _reportedPage = vp;
            Dispatcher.UIThread.Post(() => VisiblePageChanged?.Invoke(vp));
        }
    }

    int FindPage(double y, int n)
    {
        int lo = 0, hi = n - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_tops[mid] <= y) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var s = base.ArrangeOverride(finalSize);
        InvalidateVisual();
        return s;
    }

    // ------------------------------------------------------------------ rendering
    static int Bucket(double px) => (int)Math.Clamp(Math.Ceiling(px / 64.0) * 64.0, 256, 4096);

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        var b = Bounds;
        ctx.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, b.Width, b.Height));   // keep the surface hit-testable
        ComputeLayout(b.Width, b.Height);
        if (_store == null || _placed.Count == 0) return;

        double rs = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int maxPx = 0;
        foreach (var (page, dest) in _placed) maxPx = Math.Max(maxPx, Bucket(dest.Width * rs));
        UpdateWindow(maxPx);

        try
        {
            using var clip = ctx.PushClip(new Rect(0, 0, b.Width, b.Height));
            foreach (var (page, dest) in _placed)
            {
                _store.Want(page, Bucket(dest.Width * rs));
                var e = _store.TryGet(page);
                if (e != null && e.Loaded) DrawEntry(ctx, e, dest);
                else
                {
                    ctx.DrawRectangle(PlaceholderBrush, null, dest);
                    if (e?.Failed == true)
                    {
                        var ft = new FormattedText($"Page {page + 1} couldn't be loaded", CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight, Typeface.Default, 15, ErrorBrush);
                        ctx.DrawText(ft, new Point(dest.X + Math.Max(8, (dest.Width - ft.Width) / 2), dest.Y + Math.Min(dest.Height / 2, 200)));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // A single bad frame (e.g. an image released a moment too early) must never take the app down.
            CrashLog.Write(ex);
        }
    }

    static void DrawEntry(DrawingContext ctx, PageEntry e, Rect dest)
    {
        if (e.HasCrop && e.Tiles.Count == 1)
        {
            var t = e.Tiles[0];
            int bw = t.Bitmap.PixelSize.Width, bh = t.Bitmap.PixelSize.Height;
            var src = new Rect(e.CropL * bw, e.CropT * bh, Math.Max(1, (e.CropR - e.CropL) * bw), Math.Max(1, (e.CropB - e.CropT) * bh));
            ctx.DrawImage(t.Bitmap, src, dest);
            return;
        }
        double sy = dest.Height / Math.Max(1, e.PixelHeight);
        for (int i = 0; i < e.Tiles.Count; i++)
        {
            var t = e.Tiles[i];
            // Slices butt against each other; overlap by a pixel so scaling never leaves a hairline seam.
            double overlap = i < e.Tiles.Count - 1 ? 1 : 0;
            var td = new Rect(dest.X, dest.Y + t.Y * sy, dest.Width, t.Height * sy + overlap);
            ctx.DrawImage(t.Bitmap, new Rect(0, 0, t.Bitmap.PixelSize.Width, t.Height), td);
        }
    }

    void UpdateWindow(int maxPx)
    {
        if (_store == null) return;
        var keep = new List<int>();
        if (_layout == PageLayout.Scroll)
        {
            int first = _placed.Min(p => p.Page), last = _placed.Max(p => p.Page);
            for (int i = Math.Max(0, first - 2); i <= Math.Min(_store.PageCount - 1, last + 2); i++) keep.Add(i);
        }
        else
        {
            for (int s = _spreadIndex - 1; s <= _spreadIndex + 2; s++)
                if (s >= 0 && s < _spreads.Count) keep.AddRange(_spreads[s]);
        }
        var arr = keep.Distinct().OrderBy(x => x).ToArray();
        if (!arr.SequenceEqual(_lastKeep)) { _lastKeep = arr; _store.SetWindow(arr); }

        // Pre-fetch the neighbours so the next turn is instant.
        if (_layout != PageLayout.Scroll)
        {
            int w = maxPx > 0 ? maxPx : 1024;
            foreach (var pg in arr) if (!_placed.Any(p => p.Page == pg)) _store.Want(pg, w);
        }
    }

    // ------------------------------------------------------------------ input
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _pressed = true; _dragging = false;
        _pressPoint = pt.Position; _lastPoint = pt.Position;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_pressed) return;
        var p = e.GetPosition(this);
        if (!_dragging && (Math.Abs(p.X - _pressPoint.X) > 6 || Math.Abs(p.Y - _pressPoint.Y) > 6)) _dragging = true;
        if (_dragging)
        {
            _target = null;
            _panX += p.X - _lastPoint.X;
            _panY += p.Y - _lastPoint.Y;
            ComputeLayout(Bounds.Width, Bounds.Height);
            InvalidateVisual();
        }
        _lastPoint = p;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed) return;
        _pressed = false;
        e.Pointer.Capture(null);
        if (!_dragging && e.InitialPressMouseButton == MouseButton.Left)
        {
            double x = e.GetPosition(this).X / Math.Max(1, Bounds.Width);
            ZoneClicked?.Invoke(x < 0.25 ? SurfaceZone.Left : x > 0.75 ? SurfaceZone.Right : SurfaceZone.Center);
        }
        _dragging = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_store == null) return;
        e.Handled = true;
        double d = e.Delta.Y;
        if (d == 0) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) { ZoomAt(e.GetPosition(this), d > 0 ? 1.15 : 1 / 1.15); return; }

        ComputeLayout(Bounds.Width, Bounds.Height);
        if (_layout == PageLayout.Scroll)
        {
            ScrollBy(-d * 130);
            return;
        }
        bool overflowY = _contentH > Bounds.Height + 1;
        if (overflowY && ScrollBy(-d * 110)) return;
        // Scrolled to the edge (or nothing to scroll): chain into a page turn.
        var now = DateTime.UtcNow;
        if ((now - _lastWheelTurn).TotalMilliseconds < 250) return;
        _lastWheelTurn = now;
        if (d < 0) NextRequested?.Invoke(); else PrevRequested?.Invoke(overflowY);
    }
}
