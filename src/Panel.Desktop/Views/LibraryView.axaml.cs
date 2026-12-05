using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PanelApp.Core.Models;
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
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_hooked || VM == null) return;
        _hooked = true;
        VM.BackdropRequested += c => { _pendingBackdrop = c; _backdropTimer.Stop(); _backdropTimer.Start(); };
        VM.FocusSearchRequested += () => { SearchBox.Focus(); SearchBox.SelectAll(); };
    }

    public void ClearSelection() => CardList.SelectedItems?.Clear();

    // ------------------------------------------------------------------ backdrop
    async Task ApplyBackdropAsync(ComicRecord? c)
    {
        // Same cover as before (e.g. switching filters)? Do nothing, so there's no dip or flicker.
        if (c == null || VM == null || c.FileHash == _backdropHash) return;
        int token = ++_backdropToken;
        Bitmap? bmp = null;
        try { bmp = await VM.Covers.LoadSmallAsync(c); } catch { }
        if (token != _backdropToken || bmp == null) return;
        _backdropHash = c.FileHash;
        SetBackdrop(bmp);
    }

    void SetBackdrop(Bitmap? bmp)
    {
        var front = _useA ? BackA : BackB;
        var back = _useA ? BackB : BackA;
        back.Source = bmp;
        back.Opacity = bmp == null ? 0 : 1;
        front.Opacity = 0;
        _useA = !_useA;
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
        if ((e.Source as Control)?.DataContext is CardVm card) VM?.OpenCard(card);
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

    List<object> BuildMenu(CardVm card)
    {
        var vm = VM!;
        bool multi = vm.SelectedCount > 1;
        var items = new List<object>();

        MenuItem Item(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            return mi;
        }

        if (!multi)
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
        items.Add(Item("Mark as read", () => vm.MarkReadCommand.Execute(null)));
        items.Add(Item("Mark as unread", () => vm.MarkUnreadCommand.Execute(null)));
        items.Add(Item("Reset progress", () => vm.ResetProgressCommand.Execute(null)));
        items.Add(new Separator());
        items.Add(Item("Favorite", () => vm.FavoriteCommand.Execute(null)));
        items.Add(Item("Unfavorite", () => vm.UnfavoriteCommand.Execute(null)));
        items.Add(Item("Read as manga (right-to-left)", () => vm.SetRtlCommand.Execute(null)));
        items.Add(Item("Read as comic (left-to-right)", () => vm.SetLtrCommand.Execute(null)));
        items.Add(new Separator());
        items.Add(Item("Fetch titles online", () => vm.FetchOnlineSelectedCommand.Execute(null)));
        items.Add(Item("Remove from library", () => vm.RemoveFromLibraryCommand.Execute(null)));
        items.Add(Item("Delete from disk…", () => vm.DeleteFromDiskCommand.Execute(null)));
        return items;
    }
}
