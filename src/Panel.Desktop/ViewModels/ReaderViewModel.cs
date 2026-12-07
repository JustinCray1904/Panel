using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PanelApp.Core;
using PanelApp.Core.Library;
using PanelApp.Core.Models;
using PanelApp.Core.Pages;
using PanelApp.Desktop.Services;

namespace PanelApp.Desktop.ViewModels;

public sealed partial class ReaderViewModel : ObservableObject
{
    readonly MainViewModel _main;
    LibraryStore Store => _main.Store;
    List<int[]> _spreads = new();
    int _spreadIndex;
    bool _loading, _dirty;
    readonly DispatcherTimer _saveTimer;
    readonly DispatcherTimer _dimsTimer;
    PromptViewModel? _endPrompt;

    static readonly IBrush DarkBrush = new SolidColorBrush(Color.Parse("#0A0B0D"));
    static readonly IBrush LightBrush = Brushes.White;

    public PageStore? Pages { get; private set; }
    public ComicRecord? Comic { get; private set; }
    public IReadOnlyList<int[]> Spreads => _spreads;
    public int SpreadIndex => _spreadIndex;
    public ObservableCollection<BookmarkRecord> Bookmarks { get; } = new();

    /// <summary>Set by the view: where the scroll position currently is (for crash-safe resume in vertical mode).</summary>
    public Func<(int Page, double Frac)>? ScrollAnchorProvider { get; set; }

    public event Action? Opened;
    public event Action? Closed;
    public event Action? ConfigChanged;
    public event Action<bool>? PageTurned;
    public event Action<int, double>? ScrollRequested;

    [ObservableProperty] private string _title = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageLabel))] private int _pageCount;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageLabel)), NotifyPropertyChangedFor(nameof(ScrubFraction))] private int _currentPage;
    [ObservableProperty] private PageLayout _layout = PageLayout.Single;
    [ObservableProperty] private FitMode _fit = FitMode.Page;
    [ObservableProperty] private ReadDirection _direction = ReadDirection.Ltr;
    [ObservableProperty] private bool _coverOffset = true;
    [ObservableProperty] private bool _autoCrop;
    [ObservableProperty] private Backdrop _backdrop = Backdrop.Black;
    [ObservableProperty] private bool _pageAnimation;
    [ObservableProperty] private bool _hudVisible = true;
    [ObservableProperty] private bool _displayOpen;
    [ObservableProperty] private bool _bookmarksOpen;
    [ObservableProperty] private bool _isFullscreen;
    [ObservableProperty] private ScrollColumn _scrollColumn = ScrollColumn.Medium;

    public IBrush BackdropBrush => Backdrop == Backdrop.White ? LightBrush : DarkBrush;
    public double NightDim => Backdrop == Backdrop.Night ? 0.32 : 0.0;
    public double ScrubFraction => PageCount > 1 ? Math.Clamp(CurrentPage / (double)(PageCount - 1), 0, 1) : 1;
    public bool HasBookmarks => Bookmarks.Count > 0;

    public bool IsSingle => Layout == PageLayout.Single;
    public bool IsDual => Layout == PageLayout.Dual;
    public bool IsScroll => Layout == PageLayout.Scroll;
    public double ColumnWidthPx => ScrollColumn switch { ScrollColumn.Narrow => 640, ScrollColumn.Medium => 900, _ => 100000 };
    public bool IsColNarrow => ScrollColumn == ScrollColumn.Narrow;
    public bool IsColMedium => ScrollColumn == ScrollColumn.Medium;
    public bool IsColFull => ScrollColumn == ScrollColumn.Full;
    /// <summary>Direction and fit only mean something for paged layouts; scroll mode has its own column-width choice.</summary>
    public bool ShowPagedControls => Layout != PageLayout.Scroll;
    public bool ShowScrollControls => Layout == PageLayout.Scroll;
    public bool IsFitPage => Fit == FitMode.Page;
    public bool IsFitWidth => Fit == FitMode.Width;
    public bool IsFitHeight => Fit == FitMode.Height;
    public bool IsBackdropBlack => Backdrop == Backdrop.Black;
    public bool IsBackdropWhite => Backdrop == Backdrop.White;
    public bool IsBackdropNight => Backdrop == Backdrop.Night;
    public bool IsLtr => Direction == ReadDirection.Ltr;
    public bool IsRtlActive => Direction == ReadDirection.Rtl;

    public bool IsRtl
    {
        get => Direction == ReadDirection.Rtl;
        set => Direction = value ? ReadDirection.Rtl : ReadDirection.Ltr;
    }
    public bool IsDualToggle
    {
        get => Layout == PageLayout.Dual;
        set => Layout = value ? PageLayout.Dual : PageLayout.Single;
    }

    public string PageLabel
    {
        get
        {
            if (PageCount == 0) return "";
            if (Layout == PageLayout.Dual && _spreadIndex < _spreads.Count && _spreads[_spreadIndex].Length == 2)
            {
                var s = _spreads[_spreadIndex];
                return $"Page {s[0] + 1}–{s[1] + 1} / {PageCount}";
            }
            return $"Page {CurrentPage + 1} / {PageCount}";
        }
    }

    public ReaderViewModel(MainViewModel main)
    {
        _main = main;
        _pageAnimation = Store.Settings.PageAnimation;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _saveTimer.Tick += (_, _) => Flush();
        _dimsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _dimsTimer.Tick += (_, _) => { _dimsTimer.Stop(); OnDimsSettled(); };
        Bookmarks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasBookmarks));
    }

    // ------------------------------------------------------------------ open / close
    public async Task<bool> OpenAsync(ComicRecord comic, int? startPage)
    {
        Close();
        PageSource src;
        try
        {
            src = await Task.Run(() => PageSourceFactory.Open(comic.Path));
            if (src.PageCount == 0) { var why = src.EmptyReason ?? "No pages were found in this file."; src.Dispose(); throw new InvalidDataException(why); }
        }
        catch (Exception ex)
        {
            comic.IsCorrupt = true; comic.Error = ex.Message;
            await _main.ShowPromptAsync(Prompts.Corrupt(comic.Title, ex.Message));
            return false;
        }

        // Tall strips (webtoons / manhwa) read as one continuous column, never as pairs.
        bool webtoon = false;
        try { webtoon = await Task.Run(() => LooksLikeWebtoon(src)); } catch { }

        _loading = true;
        Comic = comic;
        Pages = new PageStore(src);
        PageCount = src.PageCount;
        Title = comic.FullDisplay;
        ResolveSettings(comic, webtoon);
        _loading = false;

        int start = Math.Clamp(startPage ?? (comic.IsRead ? 0 : comic.CurrentPage), 0, PageCount - 1);
        Pages.SetAutoCrop(AutoCrop);
        RebuildSpreads();
        SetSpreadByPage(start);
        Pages.DimsChanged += OnDimsChanged;
        ReloadBookmarks();
        HudVisible = true; DisplayOpen = false; BookmarksOpen = false;
        _dirty = false;
        Opened?.Invoke();
        ConfigChanged?.Invoke();
        if (Layout == PageLayout.Scroll) ScrollRequested?.Invoke(start, startPage == null ? comic.ScrollRatio : 0);
        Pages.StartProbe(start);
        _saveTimer.Start();
        OnPropertyChanged(nameof(PageLabel));
        return true;
    }

    static bool LooksLikeWebtoon(PageSource src)
    {
        int n = src.PageCount, tall = 0, seen = 0;
        foreach (var i in new[] { 0, Math.Min(1, n - 1), n / 2, Math.Max(0, n - 2) }.Distinct())
        {
            var (w, h) = src.Probe(i);
            if (w <= 0) continue;
            seen++;
            if (h > w * 2.2) tall++;
        }
        return seen > 0 && tall * 2 >= seen;
    }

    void ResolveSettings(ComicRecord c, bool webtoon)
    {
        SeriesSettings? series = null;
        if (!c.IsTemporary && Store.GetShelf(c.ShelfId) is { } shelf) series = Store.GetSeriesSettings(shelf.Path);
        // Priority: per-comic override > remembered per-series choice > ComicInfo manga flag > left-to-right
        Direction = c.DirectionOverride is int d ? (ReadDirection)d
                  : series?.Direction is int sd ? (ReadDirection)sd
                  : c.IsMangaMeta ? ReadDirection.Rtl : ReadDirection.Ltr;
        var layout = series?.Layout is int l ? (PageLayout)l : PageLayout.Single;
        if (webtoon && (series?.Layout == null || layout == PageLayout.Dual)) layout = PageLayout.Scroll;
        Layout = layout;
        Fit = series?.Fit is int f ? (FitMode)f : (webtoon ? FitMode.Width : FitMode.Page);
        CoverOffset = series?.CoverOffset ?? true;
        AutoCrop = series?.AutoCrop ?? false;
        Backdrop = (Backdrop)Math.Clamp(Store.Settings.BackdropMode, 0, 2);
        PageAnimation = Store.Settings.PageAnimation;
        ScrollColumn = (ScrollColumn)Math.Clamp(Store.Settings.ScrollColumnMode, 0, 2);
    }

    public void Close()
    {
        if (Comic == null && Pages == null) return;
        _dirty = true;
        Flush();
        _saveTimer.Stop(); _dimsTimer.Stop();
        var pages = Pages;
        if (pages != null) pages.DimsChanged -= OnDimsChanged;
        Pages = null; Comic = null; _spreads = new List<int[]>(); _spreadIndex = 0;
        Closed?.Invoke();
        pages?.Dispose();
        IsFullscreen = false; DisplayOpen = false; BookmarksOpen = false;
        Bookmarks.Clear();
    }

    // ------------------------------------------------------------------ settings reactions
    partial void OnLayoutChanged(PageLayout value)
    {
        OnPropertyChanged(nameof(IsSingle)); OnPropertyChanged(nameof(IsDual)); OnPropertyChanged(nameof(IsScroll));
        OnPropertyChanged(nameof(IsDualToggle));
        OnPropertyChanged(nameof(ShowPagedControls)); OnPropertyChanged(nameof(ShowScrollControls));
        if (_loading || Pages == null) return;
        int page = CurrentPage;
        RebuildSpreads();
        SetSpreadByPage(page);
        ConfigChanged?.Invoke();
        if (value == PageLayout.Scroll) ScrollRequested?.Invoke(page, 0);
        OnPropertyChanged(nameof(PageLabel));
        SaveSeries();
    }

    partial void OnScrollColumnChanged(ScrollColumn value)
    {
        OnPropertyChanged(nameof(ColumnWidthPx)); OnPropertyChanged(nameof(IsColNarrow)); OnPropertyChanged(nameof(IsColMedium)); OnPropertyChanged(nameof(IsColFull));
        if (_loading) return;
        Store.Settings.ScrollColumnMode = (int)value;
        if (Pages != null) ConfigChanged?.Invoke();
    }

    partial void OnFitChanged(FitMode value)
    {
        OnPropertyChanged(nameof(IsFitPage)); OnPropertyChanged(nameof(IsFitWidth)); OnPropertyChanged(nameof(IsFitHeight));
        if (_loading || Pages == null) return;
        ConfigChanged?.Invoke();
        SaveSeries();
    }

    partial void OnDirectionChanged(ReadDirection value)
    {
        OnPropertyChanged(nameof(IsRtl)); OnPropertyChanged(nameof(IsLtr)); OnPropertyChanged(nameof(IsRtlActive));
        if (_loading || Pages == null) return;
        ConfigChanged?.Invoke();
        SaveSeries();
        // If this comic had a fixed direction from a batch action, keep it in step with the user's choice.
        if (Comic is { IsTemporary: false } c && c.DirectionOverride != null) Store.SetDirection(new[] { c }, (int)value);
    }

    partial void OnCoverOffsetChanged(bool value)
    {
        if (_loading || Pages == null) return;
        int page = CurrentPage;
        RebuildSpreads(); SetSpreadByPage(page);
        ConfigChanged?.Invoke();
        OnPropertyChanged(nameof(PageLabel));
        SaveSeries();
    }

    partial void OnAutoCropChanged(bool value)
    {
        if (_loading || Pages == null) return;
        Pages.SetAutoCrop(value);
        ConfigChanged?.Invoke();
        SaveSeries();
    }

    partial void OnPageAnimationChanged(bool value) { if (!_loading) Store.Settings.PageAnimation = value; }

    partial void OnBackdropChanged(Backdrop value)
    {
        OnPropertyChanged(nameof(BackdropBrush)); OnPropertyChanged(nameof(NightDim));
        OnPropertyChanged(nameof(IsBackdropBlack)); OnPropertyChanged(nameof(IsBackdropWhite)); OnPropertyChanged(nameof(IsBackdropNight));
        if (!_loading) Store.Settings.BackdropMode = (int)value;
    }

    void SaveSeries()
    {
        if (_loading || Comic == null || Comic.IsTemporary) return;
        var shelf = Store.GetShelf(Comic.ShelfId);
        if (shelf == null) return;
        Store.SaveSeriesSettings(new SeriesSettings
        {
            ShelfPath = shelf.Path, Direction = (int)Direction, Fit = (int)Fit, Layout = (int)Layout,
            CoverOffset = CoverOffset, AutoCrop = AutoCrop
        });
    }

    // ------------------------------------------------------------------ spreads
    void RebuildSpreads() =>
        _spreads = SpreadBuilder.Build(PageCount, Layout, CoverOffset, i => Pages?.IsSolo(i) ?? false);

    void SetSpreadByPage(int page)
    {
        _spreadIndex = SpreadBuilder.IndexOfPage(_spreads, page);
        CurrentPage = _spreads.Count > 0 ? _spreads[_spreadIndex][0] : 0;
        OnPropertyChanged(nameof(PageLabel));
    }

    void OnDimsChanged()
    {
        if (Layout != PageLayout.Dual) return;
        _dimsTimer.Stop(); _dimsTimer.Start();
    }

    void OnDimsSettled()
    {
        if (Pages == null || Layout != PageLayout.Dual) return;
        int page = CurrentPage;
        RebuildSpreads(); SetSpreadByPage(page);
        ConfigChanged?.Invoke();
    }

    // ------------------------------------------------------------------ navigation
    public void Next()
    {
        if (Pages == null) return;
        if (Layout == PageLayout.Scroll)
        {
            if (CurrentPage < PageCount - 1) ScrollTo(CurrentPage + 1); else EndReached();
            return;
        }
        if (_spreadIndex + 1 < _spreads.Count) SetSpread(_spreadIndex + 1, false); else EndReached();
    }

    public void Prev(bool atBottom = false)
    {
        if (Pages == null) return;
        if (Layout == PageLayout.Scroll) { ScrollTo(Math.Max(0, CurrentPage - 1)); return; }
        if (_spreadIndex > 0) SetSpread(_spreadIndex - 1, atBottom);
    }

    /// <summary>Arrow/zone on the left: previous page in LTR, next page in manga (RTL) mode.</summary>
    public void StepLeft() { if (Direction == ReadDirection.Ltr) Prev(); else Next(); }
    public void StepRight() { if (Direction == ReadDirection.Ltr) Next(); else Prev(); }

    public void First() { if (Pages != null) GoToPage(0); }
    public void Last() { if (Pages != null) GoToPage(PageCount - 1); }

    public void GoToPage(int page)
    {
        if (Pages == null) return;
        page = Math.Clamp(page, 0, PageCount - 1);
        if (Layout == PageLayout.Scroll) { ScrollTo(page); return; }
        SetSpread(SpreadBuilder.IndexOfPage(_spreads, page), false);
    }

    void SetSpread(int idx, bool atBottom)
    {
        _spreadIndex = idx;
        CurrentPage = _spreads[idx][0];
        OnPropertyChanged(nameof(PageLabel));
        PageTurned?.Invoke(atBottom);
        Touch();
    }

    void ScrollTo(int page)
    {
        CurrentPage = page; _spreadIndex = page;
        ScrollRequested?.Invoke(page, 0);
        Touch();
    }

    /// <summary>Called by the surface in vertical-scroll mode when the visible page changes.</summary>
    public void OnVisiblePage(int page)
    {
        if (Layout != PageLayout.Scroll || Pages == null || page == CurrentPage) return;
        CurrentPage = page; _spreadIndex = page;
        Touch();
    }

    // ------------------------------------------------------------------ progress (crash-safe)
    void Touch()
    {
        if (Comic == null) return;
        _dirty = true;
        int last = Layout == PageLayout.Scroll ? CurrentPage : (_spreadIndex < _spreads.Count ? _spreads[_spreadIndex].Max() : CurrentPage);
        if (last >= PageCount - 1) Comic.IsRead = true;
    }

    /// <summary>Writes progress at most every few seconds, on close, and on crash.</summary>
    public void Flush()
    {
        var c = Comic;
        if (c == null || !_dirty) return;
        _dirty = false;
        if (c.IsTemporary) return;
        int page = CurrentPage; double ratio = 0;
        if (Layout == PageLayout.Scroll && ScrollAnchorProvider != null)
        {
            var a = ScrollAnchorProvider();
            page = Math.Clamp(a.Page, 0, Math.Max(0, PageCount - 1)); ratio = a.Frac;
        }
        c.CurrentPage = page; c.ScrollRatio = ratio; c.LastReadUtc = DateTime.UtcNow;
        try { Store.SaveProgress(c); } catch (Exception ex) { CrashLog.Write(ex); }
    }

    async void EndReached()
    {
        try
        {
            Touch();
            if (_endPrompt is { IsCompleted: false } p) { p.Finish(p.DefaultButton); return; }   // pressed "next" again: go
            var c = Comic;
            if (c == null) return;
            var next = Store.GetNextIssue(c);
            if (next == null)
            {
                _ = _main.ShowPromptAsync(Prompts.Info("The end", "That was the last issue in this folder.", "OK", false, 4));
                return;
            }
            var prompt = Prompts.NextIssue(next.FullDisplay);
            _endPrompt = prompt;
            var r = await _main.ShowPromptAsync(prompt);
            _endPrompt = null;
            if (r.ButtonId == "next" && Comic == c) await _main.OpenComicAsync(next, 0);
        }
        catch (Exception ex) { CrashLog.Write(ex); }
    }

    // ------------------------------------------------------------------ bookmarks
    void ReloadBookmarks()
    {
        Bookmarks.Clear();
        if (Comic == null) return;
        foreach (var b in Store.GetBookmarks(Comic.FileHash)) Bookmarks.Add(b);
    }

    [RelayCommand]
    private async Task AddBookmark()
    {
        if (Comic == null) return;
        var p = Prompts.Input("Add bookmark", "Give this page a name so you can jump back to it.", $"Page {CurrentPage + 1}", "Save bookmark");
        var r = await _main.ShowPromptAsync(p);
        if (r.ButtonId != "ok" || Comic == null) return;
        var label = string.IsNullOrWhiteSpace(r.Input) ? $"Page {CurrentPage + 1}" : r.Input.Trim();
        Store.AddBookmark(Comic.FileHash, CurrentPage, label);
        ReloadBookmarks();
    }

    [RelayCommand] private void GoBookmark(BookmarkRecord? b) { if (b != null) GoToPage(b.Page); }

    [RelayCommand]
    private void DeleteBookmark(BookmarkRecord? b)
    {
        if (b == null) return;
        Store.DeleteBookmark(b.Id);
        Bookmarks.Remove(b);
    }

    // ------------------------------------------------------------------ commands used by the HUD
    [RelayCommand] private void Back() => _main.CloseReader();
    [RelayCommand] private void ToggleDisplay() { DisplayOpen = !DisplayOpen; if (DisplayOpen) BookmarksOpen = false; }
    [RelayCommand] private void ToggleBookmarks() { BookmarksOpen = !BookmarksOpen; if (BookmarksOpen) DisplayOpen = false; }
    [RelayCommand] private void ToggleFullscreen() => IsFullscreen = !IsFullscreen;

    [RelayCommand] private void SetLayout(string? v) { if (Enum.TryParse<PageLayout>(v, out var l)) Layout = l; }
    [RelayCommand] private void SetColumn(string? v) { if (Enum.TryParse<ScrollColumn>(v, out var c)) ScrollColumn = c; }
    [RelayCommand] private void SetFit(string? v) { if (Enum.TryParse<FitMode>(v, out var f)) Fit = f; }
    [RelayCommand] private void SetBackdropMode(string? v) { if (Enum.TryParse<Backdrop>(v, out var b)) Backdrop = b; }
    [RelayCommand] private void SetDirectionMode(string? v) { if (Enum.TryParse<ReadDirection>(v, out var d)) Direction = d; }
    public void CycleBackdrop() => Backdrop = (Backdrop)(((int)Backdrop + 1) % 3);
    public void FlipDirection() => Direction = Direction == ReadDirection.Ltr ? ReadDirection.Rtl : ReadDirection.Ltr;
    public void CycleLayoutTo(PageLayout l) => Layout = l;

    public async void PromptGoToPage()
    {
        try
        {
            if (Pages == null) return;
            var r = await _main.ShowPromptAsync(Prompts.Input("Go to page", $"Enter a page number (1–{PageCount}).", (CurrentPage + 1).ToString(), "Go", "Page number"));
            if (r.ButtonId == "ok" && int.TryParse(r.Input.Trim(), out var n)) GoToPage(n - 1);
        }
        catch (Exception ex) { CrashLog.Write(ex); }
    }

    public const string HelpText =
        "← → or A / D   Turn pages (flipped in manga mode)\n" +
        "Space / Shift+Space   Scroll, then next / previous page\n" +
        "↑ ↓ or W / S   Scroll the page\n" +
        "PgUp / PgDn, Home / End   Previous / next page, first / last\n" +
        "G   Go to page         B   Add bookmark\n" +
        "M   Flip manga direction (RTL / LTR)\n" +
        "1 / 2 / 3   Single page / Two pages / Vertical scroll\n" +
        "O   Cover offset       C   Auto-crop borders\n" +
        "T   Cycle black / white / night background\n" +
        "+ / − / 0, Ctrl+wheel   Zoom in / out / reset\n" +
        "F or F11   Full screen       H   Show / hide toolbars\n" +
        "Esc   Exit full screen, then back to the library\n" +
        "?   This list";

    [RelayCommand]
    private void ShowHelp() => _ = _main.ShowPromptAsync(Prompts.Info("Keyboard shortcuts", HelpText, "Close", true));

    public Task<Bitmap?> GetPreviewAsync(int page) =>
        Pages != null ? Pages.GetPreviewAsync(page) : Task.FromResult<Bitmap?>(null);
}
