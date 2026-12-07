using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PanelApp.Core.Models;
using PanelApp.Desktop.Services;
using PanelApp.Desktop.ViewModels;

namespace PanelApp.Desktop.Views;

public partial class LibraryView : UserControl
{
    readonly DispatcherTimer _backdropTimer;
    ComicRecord? _pendingBackdrop;
    int _backdropToken;
    bool _useA = true;
    bool _hooked;
    string? _backdropHash;
    int _fadeToken;
    CardVm? _pressedCard;

    LibraryViewModel? VM => DataContext as LibraryViewModel;

    public LibraryView()
    {
        InitializeComponent();
        // Debounced so arrowing through covers doesn't flicker the background.
        _backdropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _backdropTimer.Tick += async (_, _) => { _backdropTimer.Stop(); await ApplyBackdropAsync(_pendingBackdrop); };

        CardList.SelectionChanged += (_, _) => VM?.SetSelection(CardList.SelectedItems!.Cast<CardVm>().ToList());
        CardList.DoubleTapped += OnCardDoubleTapped;
        // Track which card is under the pointer (even if the list already handled the click),
        // and let a real ContextMenu build itself when it opens.
        CardList.AddHandler(PointerPressedEvent, OnCardPointerPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        var menu = new ContextMenu();
        menu.Opening += OnMenuOpening;
        CardList.ContextMenu = menu;
        CardList.KeyDown += OnCardKeyDown;
        ContinueList.SelectionChanged += OnContinueSelected;
        MoreButton.Click += (_, _) => ShowMoreMenu();
        _ = new SmoothScroller(MainScroll);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_hooked || VM == null) return;
        _hooked = true;
        VM.BackdropRequested += c => { _pendingBackdrop = c; _backdropTimer.Stop(); _backdropTimer.Start(); };
        VM.FocusSearchRequested += () => { SearchBox.Focus(); SearchBox.SelectAll(); };
        VM.ClearSelectionRequested += () => CardList.SelectedItems?.Clear();
        VM.SelectAllRequested += () => CardList.SelectAll();
    }

    public void ClearSelection() => CardList.SelectedItems?.Clear();

    // ------------------------------------------------------------------ backdrop
    async Task ApplyBackdropAsync(ComicRecord? c)
    {
        if (VM == null) return;
        if (c == null) { _backdropToken++; SetBackdrop(null); return; }       // nothing to show: greyed-out logo
        if (c.FileHash == _backdropHash) return;                               // same cover: no flicker
        int token = ++_backdropToken;
        Bitmap? bmp = null;
        try { bmp = await VM.Covers.LoadSmallAsync(c); } catch { }
        if (token != _backdropToken || bmp == null) return;
        _backdropHash = c.FileHash;
        SetBackdrop(bmp);
    }

    async void SetBackdrop(Bitmap? bmp)
    {
        int token = ++_fadeToken;
        if (bmp == null)
        {
            _backdropHash = null;
            BackLogo.Opacity = 0.55; BackA.Opacity = 0; BackB.Opacity = 0; BackA.Source = null;
            return;
        }
        BackLogo.Opacity = 0;
        BackA.Opacity = 1;
        BackB.Source = bmp;
        BackB.Opacity = 1;                 // the new cover fades in on top of the old one, so there's no dark dip in between
        await Task.Delay(450);
        if (token != _fadeToken) return;
        BackA.Source = bmp;
        var transitions = BackB.Transitions;
        BackB.Transitions = null; BackB.Opacity = 0; BackB.Transitions = transitions;
    }

    // ------------------------------------------------------------------ interaction
    void OnContinueSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (ContinueList.SelectedItem is CardVm card)
        {
            ContinueList.SelectedItem = null;
            VM?.OpenCard(card);
        }
    }

    void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (VM == null || VM.SelectedCount > 1) return;   // with several selected, a double-click shouldn't open anything
        if ((e.Source as Control)?.DataContext is CardVm card) VM.OpenCard(card);
    }

    void OnCardKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && CardList.SelectedItems?.Count == 1 && CardList.SelectedItem is CardVm card)
        {
            VM?.OpenCard(card);
            e.Handled = true;
        }
    }

    void OnCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedCard = (e.Source as Control)?.DataContext as CardVm;
        // Right-clicking a card outside the current selection selects just that card first.
        if (_pressedCard != null && e.GetCurrentPoint(CardList).Properties.IsRightButtonPressed
            && (CardList.SelectedItems == null || !CardList.SelectedItems.Contains(_pressedCard)))
            CardList.SelectedItem = _pressedCard;
    }

    void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_pressedCard == null || VM == null || sender is not ContextMenu menu) { e.Cancel = true; return; }
        menu.ItemsSource = BuildMenu(_pressedCard);
    }

    static MenuItem Item(string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        return mi;
    }

    List<object> BuildMenu(CardVm card)
    {
        var vm = VM!;
        var items = new List<object>();
        if (vm.SelectedCount <= 1)
        {
            string open = card.IsStack ? "Open" : card.Comic!.Status == ReadStatus.InProgress ? "Resume reading" : "Start reading";
            items.Add(Item(open, () => vm.OpenCard(card)));
            if (!card.IsStack)
            {
                items.Add(Item("Start from page 1", () => vm.StartFromBeginning(card)));
                items.Add(Item("Details…", () => vm.ShowDetailsFor(card)));
            }
            items.Add(Item("Reveal in file explorer", () => vm.Reveal(card)));
            items.Add(new Separator());
        }
        items.AddRange(BatchItems(vm, includeReadAndFavorite: true));
        return items;
    }

    void ShowMoreMenu()
    {
        if (VM == null) return;
        var menu = new ContextMenu { ItemsSource = BatchItems(VM, includeReadAndFavorite: false) };
        menu.Open(MoreButton);
    }

    /// <summary>The batch actions, shared by the selection bar's "More" menu and the right-click menu.</summary>
    static List<object> BatchItems(LibraryViewModel vm, bool includeReadAndFavorite)
    {
        var items = new List<object>();
        if (includeReadAndFavorite) items.Add(Item("Mark as read", () => vm.MarkReadCommand.Execute(null)));
        items.Add(Item("Mark as unread", () => vm.MarkUnreadCommand.Execute(null)));
        items.Add(Item("Reset progress", () => vm.ResetProgressCommand.Execute(null)));
        items.Add(new Separator());
        if (includeReadAndFavorite) items.Add(Item("Add to favorites", () => vm.FavoriteCommand.Execute(null)));
        items.Add(Item("Remove from favorites", () => vm.UnfavoriteCommand.Execute(null)));
        items.Add(new MenuItem
        {
            Header = "Reading direction",
            ItemsSource = new object[]
            {
                Item("Manga (right-to-left)", () => vm.SetRtlCommand.Execute(null)),
                Item("Comic (left-to-right)", () => vm.SetLtrCommand.Execute(null)),
                Item("Automatic", () => vm.SetAutoDirectionCommand.Execute(null)),
            }
        });
        items.Add(new Separator());
        items.Add(Item("Fetch titles online", () => vm.FetchOnlineSelectedCommand.Execute(null)));
        items.Add(Item("Refresh covers", () => vm.RegenerateThumbnailsCommand.Execute(null)));
        items.Add(new Separator());
        items.Add(Item("Remove from library", () => vm.RemoveFromLibraryCommand.Execute(null)));
        items.Add(Item("Delete from disk…", () => vm.DeleteFromDiskCommand.Execute(null)));
        return items;
    }
}
