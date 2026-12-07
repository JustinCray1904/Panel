using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace PanelApp.Desktop.Services;

/// <summary>Eased mouse-wheel scrolling for a ScrollViewer (the stock one jumps in steps).</summary>
public sealed class SmoothScroller
{
    readonly ScrollViewer _sv;
    readonly DispatcherTimer _timer;
    double? _target;
    bool _self;

    public SmoothScroller(ScrollViewer sv)
    {
        _sv = sv;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
        _timer.Tick += OnTick;
        sv.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        sv.ScrollChanged += (_, _) => { if (!_self && _target != null) _target = null; };   // user dragged the scrollbar: stop easing
    }

    void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        double max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
        if (max <= 0) return;
        e.Handled = true;
        double cur = _target ?? _sv.Offset.Y;
        _target = Math.Clamp(cur - e.Delta.Y * 130, 0, max);
        if (!_timer.IsEnabled) _timer.Start();
    }

    void OnTick(object? sender, EventArgs e)
    {
        if (_target is not double t) { _timer.Stop(); return; }
        double cur = _sv.Offset.Y, d = t - cur;
        _self = true;
        try
        {
            if (Math.Abs(d) < 0.5) { _sv.Offset = new Vector(_sv.Offset.X, t); _target = null; _timer.Stop(); }
            else _sv.Offset = new Vector(_sv.Offset.X, cur + d * 0.2);
        }
        finally { _self = false; }
    }
}
