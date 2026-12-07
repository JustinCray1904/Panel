using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using PanelApp.Core.Models;
using PanelApp.Desktop.Controls;
using PanelApp.Desktop.ViewModels;

namespace PanelApp.Desktop.Views;

public partial class ReaderView : UserControl
{
    readonly DispatcherTimer _hudTimer;
    readonly Transitions _fade;
    bool _scrubbing, _hooked;
    int _previewToken;

    ReaderViewModel? VM => DataContext as ReaderViewModel;

    public ReaderView()
    {
        InitializeComponent();
        _fade = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(110) } };
        _hudTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hudTimer.Tick += (_, _) =>
        {
            _hudTimer.Stop();
            if (VM != null && !VM.DisplayOpen && !VM.BookmarksOpen && !_scrubbing) VM.HudVisible = false;
        };

        Surface.ZoneClicked += OnZoneClicked;
        Surface.VisiblePageChanged += p => VM?.OnVisiblePage(p);
        Surface.NextRequested += () => VM?.Next();
        Surface.PrevRequested += atBottom => VM?.Prev(atBottom);

        Root.PointerMoved += OnRootPointerMoved;
        ScrubHost.PointerPressed += OnScrubPressed;
        ScrubHost.PointerMoved += OnScrubMoved;
        ScrubHost.PointerReleased += OnScrubReleased;
        ScrubHost.PointerExited += (_, _) => { if (!_scrubbing) HidePreview(); };
        ScrubHost.SizeChanged += (_, _) => UpdateScrub();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        var vm = VM;
        if (vm == null || _hooked) return;
        _hooked = true;
        vm.Opened += () => { Surface.SetStore(vm.Pages); SyncSurface(); ShowHud(); UpdateScrub(); };
        vm.Closed += () => { Surface.SetStore(null); HidePreview(); };
        vm.ConfigChanged += () => { SyncSurface(); UpdateScrub(); };
        vm.PageTurned += OnPageTurned;
        vm.ScrollRequested += (page, frac) => Surface.ScrollToPage(page, frac);
        vm.ScrollAnchorProvider = () => Surface.ScrollAnchor;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReaderViewModel.CurrentPage) or nameof(ReaderViewModel.PageCount) or nameof(ReaderViewModel.Direction))
            UpdateScrub();
    }

    void SyncSurface()
    {
        var vm = VM;
        if (vm == null) return;
        Surface.Configure(vm.Layout, vm.Fit, vm.Direction, vm.ColumnWidthPx);
        Surface.SetSpreads(vm.Spreads, vm.SpreadIndex);
    }

    void OnPageTurned(bool atBottom)
    {
        SyncSurface();
        Surface.ResetView(atBottom ? ResetTarget.Bottom : ResetTarget.Top);
        PlayTurnAnimation();
        UpdateScrub();
        if (VM is { DisplayOpen: false, BookmarksOpen: false }) VM.HudVisible = false;   // controls get out of the way on page turn
    }

    void PlayTurnAnimation()
    {
        if (VM?.PageAnimation != true) return;
        Surface.Transitions = null;
        Surface.Opacity = 0.25;
        Dispatcher.UIThread.Post(() => { Surface.Transitions = _fade; Surface.Opacity = 1; }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ HUD
    void ShowHud()
    {
        if (VM == null) return;
        VM.HudVisible = true;
        _hudTimer.Stop(); _hudTimer.Start();
    }

    void OnRootPointerMoved(object? sender, PointerEventArgs e)
    {
        var p = e.GetPosition(Root);
        if (p.Y < 90 || p.Y > Root.Bounds.Height - 190) ShowHud();
    }

    void OnZoneClicked(SurfaceZone zone)
    {
        var vm = VM;
        if (vm == null) return;
        if (vm.DisplayOpen || vm.BookmarksOpen) { vm.DisplayOpen = false; vm.BookmarksOpen = false; return; }
        switch (zone)
        {
            case SurfaceZone.Left:
                if (vm.Layout == PageLayout.Scroll) Surface.ScrollBy(-Surface.ViewportHeight * 0.85); else vm.StepLeft();
                break;
            case SurfaceZone.Right:
                if (vm.Layout == PageLayout.Scroll) Surface.ScrollBy(Surface.ViewportHeight * 0.85); else vm.StepRight();
                break;
            default:
                vm.HudVisible = !vm.HudVisible;
                if (vm.HudVisible) { _hudTimer.Stop(); _hudTimer.Start(); }
                break;
        }
    }

    // ------------------------------------------------------------------ scrubber
    int PageAt(double x)
    {
        var vm = VM!;
        double f = Math.Clamp(x / Math.Max(1, ScrubHost.Bounds.Width), 0, 1);
        if (vm.Direction == ReadDirection.Rtl) f = 1 - f;
        return (int)Math.Round(f * Math.Max(0, vm.PageCount - 1));
    }

    void UpdateScrub()
    {
        var vm = VM;
        if (vm == null) return;
        double w = ScrubHost.Bounds.Width;
        double fillW = w * vm.ScrubFraction;
        bool rtl = vm.Direction == ReadDirection.Rtl;
        ScrubFill.Width = Math.Max(0, fillW);
        ScrubFill.HorizontalAlignment = rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        ScrubThumb.HorizontalAlignment = rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        double off = Math.Clamp(fillW - 7, 0, Math.Max(0, w - 14));
        ScrubThumb.Margin = rtl ? new Thickness(0, 0, off, 0) : new Thickness(off, 0, 0, 0);
    }

    void OnScrubPressed(object? sender, PointerPressedEventArgs e)
    {
        if (VM == null || !e.GetCurrentPoint(ScrubHost).Properties.IsLeftButtonPressed) return;
        _scrubbing = true;
        e.Pointer.Capture(ScrubHost);
        ShowPreview(e.GetPosition(ScrubHost).X);
        e.Handled = true;
    }

    void OnScrubMoved(object? sender, PointerEventArgs e)
    {
        if (VM == null) return;
        ShowPreview(e.GetPosition(ScrubHost).X);
        _hudTimer.Stop(); _hudTimer.Start();
    }

    void OnScrubReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_scrubbing || VM == null) return;
        _scrubbing = false;
        e.Pointer.Capture(null);
        VM.GoToPage(PageAt(e.GetPosition(ScrubHost).X));
        HidePreview();
        e.Handled = true;
    }

    async void ShowPreview(double x)
    {
        var vm = VM;
        if (vm == null || vm.PageCount == 0) return;
        int page = PageAt(x);
        PreviewText.Text = $"Page {page + 1}";
        var pt = ScrubHost.TranslatePoint(new Point(x, 0), Root) ?? new Point(x, 0);
        Preview.Margin = new Thickness(Math.Clamp(pt.X - 75, 8, Math.Max(8, Root.Bounds.Width - 160)), 0, 0, 150);
        Preview.IsVisible = true;
        int token = ++_previewToken;
        try
        {
            var bmp = await vm.GetPreviewAsync(page);
            if (token == _previewToken) PreviewImage.Source = bmp;
        }
        catch { }
    }

    void HidePreview() { Preview.IsVisible = false; _previewToken++; }

    // ------------------------------------------------------------------ keyboard
    /// <summary>Returns true when the key was used.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        var vm = VM;
        if (vm == null || vm.Pages == null) return false;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        double vh = Surface.ViewportHeight;

        switch (e.Key)
        {
            case Key.Left: case Key.A: vm.StepLeft(); return true;
            case Key.Right: case Key.D: vm.StepRight(); return true;
            case Key.PageDown: vm.Next(); return true;
            case Key.PageUp: vm.Prev(); return true;
            case Key.Home: vm.First(); return true;
            case Key.End: vm.Last(); return true;

            case Key.Space:
                if (shift) { if (!Surface.ScrollBy(-vh * 0.9)) vm.Prev(true); }
                else if (!Surface.ScrollBy(vh * 0.9)) vm.Next();
                return true;
            case Key.Down: case Key.S:
                if (!Surface.ScrollBy(110)) { if (e.Key == Key.Down && !ctrl) vm.Next(); }
                return true;
            case Key.Up: case Key.W:
                if (!Surface.ScrollBy(-110)) { if (e.Key == Key.Up && !ctrl) vm.Prev(true); }
                return true;

            case Key.M: vm.FlipDirection(); return true;
            case Key.F: case Key.F11: vm.ToggleFullscreenCommand.Execute(null); return true;
            case Key.G: vm.PromptGoToPage(); return true;
            case Key.B: vm.AddBookmarkCommand.Execute(null); return true;
            case Key.D1: case Key.NumPad1: vm.CycleLayoutTo(PageLayout.Single); return true;
            case Key.D2: case Key.NumPad2: vm.CycleLayoutTo(PageLayout.Dual); return true;
            case Key.D3: case Key.NumPad3: vm.CycleLayoutTo(PageLayout.Scroll); return true;
            case Key.O: vm.CoverOffset = !vm.CoverOffset; return true;
            case Key.C: vm.AutoCrop = !vm.AutoCrop; return true;
            case Key.T: vm.CycleBackdrop(); return true;
            case Key.H:
                vm.HudVisible = !vm.HudVisible;
                if (vm.HudVisible) { _hudTimer.Stop(); _hudTimer.Start(); }
                return true;
            case Key.F1: vm.ShowHelpCommand.Execute(null); return true;

            case Key.OemPlus: case Key.Add: Surface.ZoomCenter(1.2); return true;
            case Key.OemMinus: case Key.Subtract: Surface.ZoomCenter(1 / 1.2); return true;
            case Key.D0: case Key.NumPad0: Surface.ZoomReset(); return true;

            case Key.OemQuestion when shift:
                vm.ShowHelpCommand.Execute(null); return true;

            case Key.Escape:
                if (vm.DisplayOpen || vm.BookmarksOpen) { vm.DisplayOpen = false; vm.BookmarksOpen = false; }
                else if (vm.IsFullscreen) vm.IsFullscreen = false;
                else vm.BackCommand.Execute(null);
                return true;
        }
        if (e.KeySymbol == "?") { vm.ShowHelpCommand.Execute(null); return true; }
        return false;
    }
}
