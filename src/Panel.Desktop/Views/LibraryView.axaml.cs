using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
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

        // A click makes a card the *active* one (backdrop only). Ticking its checkbox is what selects.
        CardList.SelectionChanged += (_, _) => VM?.SetActive(CardList.SelectedItem as CardVm);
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
    }

    public void ClearSelection() => CardList.SelectedItem = null;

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
        if (VM == null) return;
        // Double-clicking a checkbox is just two ticks; it must never open the comic.
        if (e.Source is ToggleButton || (e.Source as Visual)?.FindAncestorOfType<ToggleButton>() != null) return;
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
        // Right-clicking makes that card the active one (so its menu and backdrop line up).
        if (_pressedCard != null && e.GetCurrentPoint(CardList).Properties.IsRightButtonPressed)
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
        bool batch = card.IsChecked && vm.SelectedCount > 1;     // right-click inside the ticked set acts on all of it
        if (!batch)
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
        items.AddRange(BatchItems(vm, card, includeReadAndFavorite: true));
        return items;
    }

    void ShowMoreMenu()
    {
        if (VM == null) return;
        var menu = new ContextMenu { ItemsSource = BatchItems(VM, null, includeReadAndFavorite: false) };
        menu.Open(MoreButton);
    }

    /// <summary>The batch actions, shared by the selection bar's "More" menu and the right-click menu.
    /// With a target card, each action runs on that card (or the whole ticked set if it's part of it).</summary>
    static List<object> BatchItems(LibraryViewModel vm, CardVm? target, bool includeReadAndFavorite)
    {
        Action W(Action a) => target == null ? a : () => vm.RunOn(target, a);
        var items = new List<object>();
        if (includeReadAndFavorite) items.Add(Item("Mark as read", W(() => vm.MarkReadCommand.Execute(null))));
        items.Add(Item("Mark as unread", W(() => vm.MarkUnreadCommand.Execute(null))));
        items.Add(Item("Reset progress", W(() => vm.ResetProgressCommand.Execute(null))));
        items.Add(new Separator());
        if (includeReadAndFavorite) items.Add(Item("Add to favorites", W(() => vm.FavoriteCommand.Execute(null))));
        items.Add(Item("Remove from favorites", W(() => vm.UnfavoriteCommand.Execute(null))));
        items.Add(new MenuItem
        {
            Header = "Reading direction",
            ItemsSource = new object[]
            {
                Item("Manga (right-to-left)", W(() => vm.SetRtlCommand.Execute(null))),
                Item("Comic (left-to-right)", W(() => vm.SetLtrCommand.Execute(null))),
                Item("Automatic", W(() => vm.SetAutoDirectionCommand.Execute(null))),
            }
        });
        items.Add(new Separator());
        items.Add(Item("Fetch titles online", W(() => vm.FetchOnlineSelectedCommand.Execute(null))));
        items.Add(Item("Refresh covers", W(() => vm.RegenerateThumbnailsCommand.Execute(null))));
        items.Add(new Separator());
        items.Add(Item("Remove from library", W(() => vm.RemoveFromLibraryCommand.Execute(null))));
        items.Add(Item("Delete from disk…", W(() => vm.DeleteFromDiskCommand.Execute(null))));
        return items;
    }
}
