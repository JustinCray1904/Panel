using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PanelApp.Core;
using PanelApp.Core.Library;
using PanelApp.Core.Models;

namespace PanelApp.Desktop.ViewModels;

public enum LibraryScope { Home, All, Shelf }
public enum StatusFilter { All, Unread, InProgress, Read, Favorites }

public sealed partial class LibraryViewModel : ObservableObject
{
    const int PageSize = 400;
    readonly MainViewModel _main;
    readonly DispatcherTimer _searchTimer;
    LibraryStore Store => _main.Store;
    CancellationTokenSource? _loadCts;
    readonly List<CardVm> _checked = new();     // ticked cards: the only way to select several
    CardVm? _active;                            // the one clicked card: drives the backdrop, never selects
    List<CardVm>? _overrideTargets;             // right-click on a card acts on that card alone
    bool _bulkChecking;
    ShelfNode? _currentShelf;
    bool _navigating;
    int _limit = PageSize;

    public ObservableCollection<CardVm> Cards { get; } = new();
    public ObservableCollection<CardVm> ContinueCards { get; } = new();
    public ObservableCollection<ShelfNodeVm> ShelfTree { get; } = new();
    public ObservableCollection<BreadcrumbItem> Breadcrumbs { get; } = new();
    public ObservableCollection<BookmarkRecord> DrawerBookmarks { get; } = new();
    public CoverCacheAccessor Covers => new(_main);

    public event Action<ComicRecord?>? BackdropRequested;
    public event Action? FocusSearchRequested;

    [ObservableProperty] private LibraryScope _scope = LibraryScope.Home;
    [ObservableProperty] private ShelfNodeVm? _selectedShelfNode;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private StatusFilter _filter = StatusFilter.All;
    [ObservableProperty] private int _sortIndex;
    [ObservableProperty] private double _thumbSize = 185;
    [ObservableProperty] private bool _sidebarCollapsed;
    [ObservableProperty] private GridLength _sidebarWidth = new(248);
    double _sidebarCurrent = 248;
    readonly DispatcherTimer _sidebarTimer;
    [ObservableProperty] private string _heading = "Library";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private bool _showContinue;
    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string _moreText = "";
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _hasSources;
    [ObservableProperty] private bool _hasCards;
    [ObservableProperty] private bool _showBrowseLabel;

    // details drawer
    [ObservableProperty] private bool _drawerOpen;
    [ObservableProperty] private string _drawerTitle = "";
    [ObservableProperty] private string _drawerTitleEdit = "";
    [ObservableProperty] private string _drawerInfo = "";
    [ObservableProperty] private bool _drawerNoTitle;
    [ObservableProperty] private Bitmap? _drawerCover;
    [ObservableProperty] private bool _drawerHasProgress;
    [ObservableProperty] private string _drawerResumeText = "Start reading";
    ComicRecord? _drawerComic;

    public bool HasSelection => SelectedCount > 0;
    public bool ShowOnboarding => IsEmpty && !HasSources;
    public bool ShowNoMatches => IsEmpty && HasSources;
    public bool IsHome => Scope == LibraryScope.Home;
    public bool IsAll => Scope == LibraryScope.All;
    public bool IsFilterAll => Filter == StatusFilter.All;
    public bool IsFilterUnread => Filter == StatusFilter.Unread;
    public bool IsFilterInProgress => Filter == StatusFilter.InProgress;
    public bool IsFilterRead => Filter == StatusFilter.Read;
    public bool IsFilterFavorites => Filter == StatusFilter.Favorites;
    public bool SidebarExpanded => !SidebarCollapsed;
    public HorizontalAlignment NavAlignment => SidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    public SettingsViewModel SettingsVm => _main.SettingsVm;
    public bool SettingsOpen => _main.IsSettingsOpen;
    public bool HasBookmarks => DrawerBookmarks.Count > 0;

    public LibraryViewModel(MainViewModel main)
    {
        _main = main;
        _thumbSize = Store.Settings.ThumbSize;
        _sidebarCollapsed = Store.Settings.SidebarCollapsed;
        _sidebarCurrent = _sidebarCollapsed ? 68 : 248;
        _sidebarWidth = new GridLength(_sidebarCurrent);
        _sidebarTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
        _sidebarTimer.Tick += (_, _) => StepSidebar();
        main.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.IsSettingsOpen)) OnPropertyChanged(nameof(SettingsOpen)); };
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); _limit = PageSize; Rebuild(); };
        DrawerBookmarks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasBookmarks));
        Store.Changed += () => Dispatcher.UIThread.Post(RefreshAll);
    }

    /// <summary>Called once the window exists: fill the UI, then quietly rescan in the background.</summary>
    public void Start()
    {
        RefreshAll();
        _ = RescanAsync();
    }

    public void SaveUiSettings() => Store.Settings.ThumbSize = ThumbSize;

    // ------------------------------------------------------------------ property hooks
    partial void OnSearchChanged(string value) { _searchTimer.Stop(); _searchTimer.Start(); }
    partial void OnFilterChanged(StatusFilter value)
    {
        OnPropertyChanged(nameof(IsFilterAll)); OnPropertyChanged(nameof(IsFilterUnread)); OnPropertyChanged(nameof(IsFilterInProgress));
        OnPropertyChanged(nameof(IsFilterRead)); OnPropertyChanged(nameof(IsFilterFavorites));
        _limit = PageSize; Rebuild();
    }
    partial void OnSortIndexChanged(int value) { Rebuild(); }
    partial void OnIsEmptyChanged(bool value) { OnPropertyChanged(nameof(ShowOnboarding)); OnPropertyChanged(nameof(ShowNoMatches)); }
    partial void OnHasSourcesChanged(bool value) { OnPropertyChanged(nameof(ShowOnboarding)); OnPropertyChanged(nameof(ShowNoMatches)); }
    partial void OnScopeChanged(LibraryScope value) { OnPropertyChanged(nameof(IsHome)); OnPropertyChanged(nameof(IsAll)); }
    partial void OnSelectedCountChanged(int value) => OnPropertyChanged(nameof(HasSelection));
    partial void OnSidebarCollapsedChanged(bool value) { OnPropertyChanged(nameof(SidebarExpanded)); OnPropertyChanged(nameof(NavAlignment)); }
    partial void OnThumbSizeChanged(double value)
    {
        foreach (var c in Cards) c.CardWidth = value;
        foreach (var c in ContinueCards) c.CardWidth = value;
    }
    partial void OnSelectedShelfNodeChanged(ShelfNodeVm? value)
    {
        if (_navigating || value == null) return;
        _main.IsSettingsOpen = false;
        _currentShelf = value.Shelf;
        Scope = LibraryScope.Shelf;
        _searchTimer.Stop(); Search = ""; _searchTimer.Stop();
        _limit = PageSize;
        Rebuild();
    }

    // ------------------------------------------------------------------ navigation
    [RelayCommand]
    private void GoHome()
    {
        _main.IsSettingsOpen = false;
        _navigating = true; SelectedShelfNode = null; _currentShelf = null; Scope = LibraryScope.Home; _navigating = false;
        ClearSearchSilently(); _limit = PageSize; Rebuild();
    }

    [RelayCommand]
    private void GoAll()
    {
        _main.IsSettingsOpen = false;
        _navigating = true; SelectedShelfNode = null; _currentShelf = null; Scope = LibraryScope.All; _navigating = false;
        ClearSearchSilently(); _limit = PageSize; Rebuild();
    }

    void ClearSearchSilently() { Search = ""; _searchTimer.Stop(); }

    public void NavigateTo(ShelfNode shelf)
    {
        _main.IsSettingsOpen = false;
        _navigating = true;
        _currentShelf = shelf; Scope = LibraryScope.Shelf;
        ClearSearchSilently();
        SelectedShelfNode = FindNode(shelf, expand: true);
        _navigating = false;
        _limit = PageSize;
        Rebuild();
    }

    [RelayCommand]
    private void NavigateCrumb(BreadcrumbItem? item)
    {
        if (item?.Shelf != null) NavigateTo(item.Shelf); else GoHome();
    }

    [RelayCommand] private void SetFilter(string? name)
    {
        if (Enum.TryParse<StatusFilter>(name, out var f)) Filter = f;
    }

    [RelayCommand] private void ShowMore() { _limit += PageSize; Rebuild(); }
    [RelayCommand]
    private void OpenSettings()
    {
        if (_main.IsSettingsOpen) { _main.IsSettingsOpen = false; return; }
        _main.SettingsVm.Refresh();
        _main.IsSettingsOpen = true;
    }

    [RelayCommand]
    private void ToggleSidebar()
    {
        SidebarCollapsed = !SidebarCollapsed;
        Store.Settings.SidebarCollapsed = SidebarCollapsed;
        if (!_sidebarTimer.IsEnabled) _sidebarTimer.Start();
    }

    void StepSidebar()
    {
        double target = SidebarCollapsed ? 68 : 248;
        double d = target - _sidebarCurrent;
        if (Math.Abs(d) < 1) { _sidebarCurrent = target; _sidebarTimer.Stop(); }
        else _sidebarCurrent += d * 0.28;
        SidebarWidth = new GridLength(_sidebarCurrent);
    }

    [RelayCommand] private void SelectAll() => CheckAll();
    public void FocusSearch() => FocusSearchRequested?.Invoke();

    ShelfNodeVm? FindNode(ShelfNode shelf, bool expand)
    {
        ShelfNodeVm? Find(IEnumerable<ShelfNodeVm> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.Shelf.Id == shelf.Id) return n;
                var inner = Find(n.Children);
                if (inner != null) { if (expand) n.IsExpanded = true; return inner; }
            }
            return null;
        }
        return Find(ShelfTree);
    }

    // ------------------------------------------------------------------ rebuilding
    public void RefreshAll()
    {
        CloseDrawer();
        if (_currentShelf != null)
        {
            _currentShelf = Store.GetShelf(_currentShelf.Id);
            if (_currentShelf == null) Scope = LibraryScope.Home;
        }
        BuildTree();
        HasSources = Store.Sources.Count > 0;
        Rebuild();
    }

    void BuildTree()
    {
        var expandedIds = new HashSet<long>();
        void Collect(IEnumerable<ShelfNodeVm> nodes) { foreach (var n in nodes) { if (n.IsExpanded) expandedIds.Add(n.Shelf.Id); Collect(n.Children); } }
        Collect(ShelfTree);
        bool first = ShelfTree.Count == 0;

        ShelfNodeVm Make(ShelfNode s)
        {
            var vm = new ShelfNodeVm(s) { IsExpanded = first || expandedIds.Contains(s.Id) };
            foreach (var ch in s.Children.Where(c => c.TotalCount > 0)) vm.Children.Add(Make(ch));
            return vm;
        }
        _navigating = true;
        ShelfTree.Clear();
        foreach (var r in Store.Roots) ShelfTree.Add(Make(r));
        if (_currentShelf != null) SelectedShelfNode = FindNode(_currentShelf, true);
        _navigating = false;
    }

    bool Pass(ComicRecord c) => Filter switch
    {
        StatusFilter.Unread => c.Status == ReadStatus.Unread,
        StatusFilter.InProgress => c.Status == ReadStatus.InProgress,
        StatusFilter.Read => c.Status == ReadStatus.Read,
        StatusFilter.Favorites => c.IsFavorite,
        _ => true
    };

    public void Rebuild()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        _checked.Clear();
        _active = null;
        SelectedCount = 0;

        string q = Search?.Trim() ?? "";
        bool searching = q.Length > 0;
        var stacks = new List<ShelfNode>();
        IEnumerable<ComicRecord> comics;

        if (searching)
        {
            comics = Store.AllComics.Where(c => c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                                             || c.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                                             || c.FileName.Contains(q, StringComparison.OrdinalIgnoreCase));
            Heading = $"Results for “{q}”";
        }
        else if (Scope == LibraryScope.All)
        {
            comics = Store.AllComics;
            Heading = "All comics";
        }
        else if (Scope == LibraryScope.Shelf && _currentShelf != null)
        {
            stacks = _currentShelf.Children.ToList();
            comics = _currentShelf.Comics;
            Heading = _currentShelf.Name;
        }
        else
        {
            // Home. With a single library folder, show what's inside it rather than one lonely stack.
            if (Store.Roots.Count == 1) { stacks = Store.Roots[0].Children.ToList(); comics = Store.Roots[0].Comics; }
            else { stacks = Store.Roots.ToList(); comics = Array.Empty<ComicRecord>(); }
            Heading = "Library";
        }

        var list = comics.Where(Pass).ToList();
        stacks = Filter == StatusFilter.All
            ? stacks.Where(s => s.TotalCount > 0).ToList()
            : stacks.Where(s => s.AllComics().Any(Pass)).ToList();
        stacks.Sort((a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name));

        switch (SortIndex)
        {
            case 1: list = list.OrderByDescending(c => c.LastReadUtc ?? DateTime.MinValue).ToList(); break;
            case 2: list = list.OrderByDescending(c => c.AddedUtc).ToList(); break;
            case 3: list = list.OrderByDescending(c => c.Progress).ToList(); break;
            default: list.Sort((a, b) => NaturalComparer.Instance.Compare(a.Title, b.Title)); break;
        }

        var all = stacks.Select(s => (object)s).Concat(list).ToList();
        int total = all.Count;
        Cards.Clear();
        foreach (var o in all.Take(_limit))
        {
            var card = o is ShelfNode s ? new CardVm(s, _main.Covers, ThumbSize) : new CardVm((ComicRecord)o, _main.Covers, ThumbSize);
            card.AllowCheck = true;
            card.CheckedChanged = OnCardChecked;
            Cards.Add(card);
        }
        HasMore = total > Cards.Count;
        CountText = total == 1 ? "1 item" : $"{total} items";
        MoreText = $"Show more ({total - Cards.Count} remaining)";

        ContinueCards.Clear();
        if (ContinueAllowed(searching))
            foreach (var c in Store.ContinueReading()) ContinueCards.Add(new CardVm(c, _main.Covers, ThumbSize));
        ShowContinue = ContinueCards.Count > 0;
        HasCards = Cards.Count > 0;
        ShowBrowseLabel = ShowContinue && HasCards;
        IsEmpty = total == 0 && !ShowContinue;

        BuildBreadcrumbs();
        foreach (var c in Cards) c.StartLoad(ct);
        foreach (var c in ContinueCards) c.StartLoad(ct);
        RaiseBackdrop();
        _ = RevealAsync(Cards.Concat(ContinueCards).ToList(), ct);
    }

    /// <summary>Cards rise and fade in a few at a time (the first screenful only), so a whole view settles in well under a quarter second.</summary>
    static async Task RevealAsync(List<CardVm> cards, CancellationToken ct)
    {
        try
        {
            // Wait until the new cards have actually been laid out, so even the first row animates.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            int i = 0;
            foreach (var c in cards)
            {
                if (ct.IsCancellationRequested) return;
                c.Shown = true;
                if (++i % 4 == 0 && i < 28) await Task.Delay(14, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    void BuildBreadcrumbs()
    {
        Breadcrumbs.Clear();
        Breadcrumbs.Add(new BreadcrumbItem("Library", null, false));
        if (Scope == LibraryScope.All) Breadcrumbs.Add(new BreadcrumbItem("All comics", null, true));
        else if (Scope == LibraryScope.Shelf && _currentShelf != null)
            foreach (var s in _currentShelf.AncestorsAndSelf()) Breadcrumbs.Add(new BreadcrumbItem(s.Name, s, true));
    }

    /// <summary>The Continue Reading row belongs to the plain Home view only: not under a filter, a search, or inside a folder.</summary>
    bool ContinueAllowed(bool searching) => Scope == LibraryScope.Home && !searching && Filter == StatusFilter.All;

    void RebuildContinue()
    {
        ContinueCards.Clear();
        if (ContinueAllowed(!string.IsNullOrWhiteSpace(Search)))
            foreach (var c in Store.ContinueReading()) { var card = new CardVm(c, _main.Covers, ThumbSize) { Shown = true }; ContinueCards.Add(card); card.StartLoad(_loadCts?.Token ?? CancellationToken.None); }
        ShowContinue = ContinueCards.Count > 0;
        ShowBrowseLabel = ShowContinue && HasCards;
    }

    public void OnReaderClosed()
    {
        // Progress changed while reading: refresh badges and the Continue row without losing the view.
        if (Filter != StatusFilter.All || SortIndex == 1 || SortIndex == 3) Rebuild();
        else { foreach (var c in Cards) c.Refresh(); RebuildContinue(); }
    }

    void AfterMutation()
    {
        if (Filter != StatusFilter.All || SortIndex == 1 || SortIndex == 3) Rebuild();
        else { foreach (var c in Cards) c.Refresh(); RebuildContinue(); }
        if (_drawerComic != null) ShowDetails(_drawerComic);
    }

    // ------------------------------------------------------------------ selection & backdrop
    /// <summary>The clicked card: shows its cover as the backdrop. Only ever one, and it is not "selected".</summary>
    public void SetActive(CardVm? card)
    {
        _active = card;
        RaiseBackdrop();
        if (DrawerOpen && card?.Comic != null) ShowDetails(card.Comic);
    }

    void OnCardChecked(CardVm card)
    {
        if (_bulkChecking) return;
        if (card.IsChecked) { if (!_checked.Contains(card)) _checked.Add(card); }
        else _checked.Remove(card);
        RefreshCheckState();
    }

    void RefreshCheckState()
    {
        SelectedCount = _checked.Count;
        bool any = _checked.Count > 0;
        foreach (var c in Cards) c.SelectionActive = any;
        RaiseBackdrop();
    }

    void CheckAll()
    {
        _bulkChecking = true;
        try
        {
            _checked.Clear();
            foreach (var c in Cards) { c.IsChecked = true; _checked.Add(c); }
        }
        finally { _bulkChecking = false; }
        RefreshCheckState();
    }

    void UncheckAll()
    {
        _bulkChecking = true;
        try { foreach (var c in _checked) c.IsChecked = false; _checked.Clear(); }
        finally { _bulkChecking = false; }
        RefreshCheckState();
    }

    [RelayCommand] private void DeselectAll() => UncheckAll();
    public void CheckEverything() => CheckAll();

    /// <summary>Runs an action on one specific card (right-click), unless that card is part of the ticked set, in which case it acts on all of them.</summary>
    public void RunOn(CardVm card, Action action)
    {
        _overrideTargets = card.IsChecked && _checked.Count > 0 ? null : new List<CardVm> { card };
        try { action(); }
        finally { _overrideTargets = null; }
    }

    void RaiseBackdrop()
    {
        var c = _active?.CoverComic
                ?? _checked.LastOrDefault()?.CoverComic
                ?? ContinueCards.FirstOrDefault()?.CoverComic
                ?? Cards.FirstOrDefault()?.CoverComic;
        BackdropRequested?.Invoke(c);
    }

    List<ComicRecord> Targets()
    {
        IEnumerable<CardVm> cards = _overrideTargets ?? (_checked.Count > 0 ? _checked : (_active != null ? new List<CardVm> { _active } : new List<CardVm>()));
        return cards.SelectMany(c => c.Comic != null ? new[] { c.Comic } : c.Shelf!.AllComics()).Distinct().ToList();
    }

    // ------------------------------------------------------------------ opening
    public async void OpenCard(CardVm? card)
    {
        if (card == null) return;
        try
        {
            if (card.IsStack) NavigateTo(card.Shelf!);
            else await _main.OpenComicAsync(card.Comic!);
        }
        catch (Exception ex) { CrashLog.Write(ex); }
    }

    public async void StartFromBeginning(CardVm? card)
    {
        if (card?.Comic == null) return;
        try { await _main.OpenComicAsync(card.Comic, 0); } catch (Exception ex) { CrashLog.Write(ex); }
    }

    public void Reveal(CardVm? card)
    {
        var path = card?.Comic?.Path ?? card?.Shelf?.Path;
        if (path != null) _main.Platform.RevealInFileManager(path);
    }

    // ------------------------------------------------------------------ adding folders / scanning
    [RelayCommand]
    private async Task AddFolder()
    {
        if (_main.PickFolder == null) return;
        var path = await _main.PickFolder();
        if (!string.IsNullOrEmpty(path)) await AddFolderAsync(path);
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        if (_main.PickFile == null) return;
        var path = await _main.PickFile();
        if (!string.IsNullOrEmpty(path)) await _main.OpenPathAsync(path);
    }

    public async Task AddFolderAsync(string path)
    {
        if (IsScanning) return;
        IsScanning = true; StatusText = "Scanning…";
        try
        {
            var progress = new Progress<string>(s => StatusText = s);
            var r = await Store.AddSourceAsync(path, progress);
            RefreshAll();
            var parts = new List<string> { $"{r.Added} comics added." };
            if (r.Unsupported > 0) parts.Add($"{r.Unsupported} RAR/7z file(s) were skipped because those formats aren't supported yet.");
            if (r.Corrupt > 0) parts.Add($"{r.Corrupt} file(s) couldn't be read and are marked with a warning.");
            _ = _main.ShowPromptAsync(Prompts.Info("Folder added", string.Join(" ", parts), "OK", false, 10));
            await MaybeAutoLookupAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            _ = _main.ShowPromptAsync(Prompts.Info("Couldn't add that folder", ex.Message, "OK", true));
        }
        finally { IsScanning = false; StatusText = ""; }
    }

    public async Task RescanAsync()
    {
        if (IsScanning || Store.Sources.Count == 0) return;
        IsScanning = true;
        try
        {
            var progress = new Progress<string>(s => StatusText = s);
            await Store.RescanAllAsync(progress);
            RefreshAll();
            await MaybeAutoLookupAsync();
        }
        catch (Exception ex) { CrashLog.Write(ex); }
        finally { IsScanning = false; StatusText = ""; }
    }

    async Task MaybeAutoLookupAsync()
    {
        if (!Store.Settings.OnlineEnabled || !Store.Settings.AutoOnline) return;
        var todo = Store.AllComics.Where(c => !c.HasEmbeddedTitle && c.UserTitle == null && c.OnlineCheckedUtc == null && !c.IsCorrupt).Take(60).ToList();
        if (todo.Count > 0) await FetchOnlineAsync(todo, auto: true);
    }

    // ------------------------------------------------------------------ online titles
    public async Task FetchOnlineAsync(IList<ComicRecord> targets, bool auto = false)
    {
        if (targets.Count == 0) return;
        if (!Store.Settings.OnlineEnabled)
        {
            if (auto) return;
            var ask = await _main.ShowPromptAsync(Prompts.Confirm("Online lookup is off",
                "Panel works fully offline. Turning this on sends only series and file names to Google Books to find nicer titles.",
                "Turn on", "Not now", danger: false, modal: false));
            if (ask.ButtonId != "ok") return;
            Store.Settings.OnlineEnabled = true;
            _main.SettingsVm.Refresh();
        }
        if (!await Connectivity.IsOnlineAsync())
        {
            // Offline-first: fall back to local info and tell the user once, politely.
            if (!Store.Settings.OfflineNoticeHidden)
            {
                var r = await _main.ShowPromptAsync(Prompts.Offline());
                if (r.Checked) { Store.Settings.OfflineNoticeHidden = true; _main.SettingsVm.Refresh(); }
            }
            return;
        }
        var provider = new GoogleBooksProvider();
        IsScanning = true;
        int n = 0;
        try
        {
            foreach (var t in targets)
            {
                StatusText = $"Looking up titles… {++n} / {targets.Count}";
                string? title = null;
                try { title = await provider.LookupTitleAsync(GoogleBooksProvider.BuildQuery(t), CancellationToken.None); }
                catch { continue; }                      // network hiccup: try again next time
                Store.SetOnlineTitle(t, title);           // cached, so it's never fetched twice
                await Task.Delay(400);
            }
        }
        finally { IsScanning = false; StatusText = ""; }
        AfterMutation();
    }

    // ------------------------------------------------------------------ batch actions
    [RelayCommand] private void MarkRead() { Store.SetRead(Targets(), true); AfterMutation(); }
    [RelayCommand] private void MarkUnread() { Store.SetRead(Targets(), false); AfterMutation(); }
    [RelayCommand] private void ResetProgress() { Store.ResetProgress(Targets()); AfterMutation(); }
    [RelayCommand] private void Favorite() { Store.SetFavorite(Targets(), true); AfterMutation(); }
    [RelayCommand] private void Unfavorite() { Store.SetFavorite(Targets(), false); AfterMutation(); }
    [RelayCommand] private void SetRtl() { Store.SetDirection(Targets(), 1); AfterMutation(); Notify("Manga (right-to-left) set"); }
    [RelayCommand] private void SetLtr() { Store.SetDirection(Targets(), 0); AfterMutation(); Notify("Left-to-right set"); }
    [RelayCommand] private void SetAutoDirection() { Store.SetDirection(Targets(), null); AfterMutation(); Notify("Reading direction is automatic again"); }

    void Notify(string text) => _ = _main.ShowPromptAsync(Prompts.Info(text, $"Applied to {Targets().Count} issue(s).", "OK", false, 4));

    [RelayCommand]
    private void RegenerateThumbnails()
    {
        foreach (var c in Targets()) { _main.Thumbs.Delete(c.FileHash); _main.Covers.Invalidate(c.FileHash); }
        Rebuild();
    }

    [RelayCommand]
    private async Task FetchOnlineSelected() => await FetchOnlineAsync(Targets().Where(c => !c.IsCorrupt).ToList());

    [RelayCommand]
    private async Task RemoveFromLibrary()
    {
        var t = Targets();
        var r = await _main.ShowPromptAsync(Prompts.Confirm("Remove from library?",
            $"{t.Count} issue(s) will be hidden from Panel. The files stay on your disk.", "Remove", "Cancel", danger: false, modal: true));
        if (r.ButtonId != "ok") return;
        Store.RemoveFromLibrary(t);
    }

    [RelayCommand]
    private async Task DeleteFromDisk()
    {
        var t = Targets();
        var bin = OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";
        var r = await _main.ShowPromptAsync(Prompts.Confirm($"Move to {bin}?",
            $"{t.Count} file(s) will be moved to the {bin}. They will disappear from your disk too.",
            $"Move to {bin}", "Cancel", danger: true));
        if (r.ButtonId != "ok") return;
        var done = new List<ComicRecord>(); int failed = 0;
        foreach (var c in t)
        {
            try { _main.Platform.MoveToTrash(c.Path); done.Add(c); } catch { failed++; }
        }
        Store.ForgetDeleted(done);
        if (failed > 0)
            _ = _main.ShowPromptAsync(Prompts.Info("Some files couldn't be moved", $"{failed} file(s) are still on disk (in use or no permission).", "OK", true));
    }

    // ------------------------------------------------------------------ details drawer
    public void ShowDetails(ComicRecord c)
    {
        _drawerComic = c;
        DrawerTitle = c.FullDisplay;
        DrawerTitleEdit = c.UserTitle ?? "";
        DrawerNoTitle = !c.HasEmbeddedTitle && string.IsNullOrWhiteSpace(c.UserTitle)
                        && !(Store.Settings.OnlineEnabled && !string.IsNullOrWhiteSpace(c.OnlineTitle));
        DrawerCover = _main.Covers.TryGet(c.FileHash);
        DrawerInfo = $"Format: {c.Format.ToString().ToUpperInvariant()}\nPages: {c.PageCount}\nSize: {FormatSize(c.FileSize)}\nFile: {c.FileName}\nFolder: {Path.GetDirectoryName(c.Path)}";
        DrawerHasProgress = c.Status == ReadStatus.InProgress;
        DrawerResumeText = c.Status == ReadStatus.InProgress ? $"Resume at page {c.CurrentPage + 1}" : c.IsRead ? "Read again" : "Start reading";
        DrawerBookmarks.Clear();
        foreach (var b in Store.GetBookmarks(c.FileHash)) DrawerBookmarks.Add(b);
        DrawerOpen = true;
    }

    static string FormatSize(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1L << 20 ? $"{b / (double)(1L << 20):0.0} MB" : $"{b / 1024.0:0} KB";

    public void ShowDetailsFor(CardVm? card) { if (card?.Comic != null) ShowDetails(card.Comic); }

    [RelayCommand] private void CloseDrawer() { DrawerOpen = false; _drawerComic = null; }

    [RelayCommand]
    private void SaveTitle()
    {
        if (_drawerComic == null) return;
        Store.SetUserTitle(_drawerComic, DrawerTitleEdit);
        foreach (var c in Cards) c.Refresh();
        ShowDetails(_drawerComic);
    }

    [RelayCommand]
    private async Task DrawerResume()
    {
        if (_drawerComic == null) return;
        int? page = _drawerComic.IsRead ? 0 : null;
        await _main.OpenComicAsync(_drawerComic, page);
    }

    [RelayCommand]
    private async Task DrawerStartOver()
    {
        if (_drawerComic != null) await _main.OpenComicAsync(_drawerComic, 0);
    }

    [RelayCommand]
    private async Task DrawerFetchOnline()
    {
        if (_drawerComic != null) await FetchOnlineAsync(new List<ComicRecord> { _drawerComic });
    }

    [RelayCommand]
    private async Task GoBookmark(BookmarkRecord? b)
    {
        if (b != null && _drawerComic != null) await _main.OpenComicAsync(_drawerComic, b.Page);
    }

    [RelayCommand]
    private void DeleteBookmark(BookmarkRecord? b)
    {
        if (b == null) return;
        Store.DeleteBookmark(b.Id);
        DrawerBookmarks.Remove(b);
    }

    public bool HandleEscape()
    {
        if (DrawerOpen) { CloseDrawer(); return true; }
        if (_checked.Count > 0) { UncheckAll(); return true; }
        return false;
    }
}

/// <summary>Small accessor so the view can reach the cover cache through the view-model.</summary>
public readonly struct CoverCacheAccessor
{
    readonly MainViewModel _main;
    public CoverCacheAccessor(MainViewModel main) { _main = main; }
    public Task<Bitmap?> LoadSmallAsync(ComicRecord c) => _main.Covers.LoadSmallAsync(c);
}
