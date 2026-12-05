using Avalonia.Controls;
using Avalonia.Input;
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

    LibraryViewModel? VM => DataContext as LibraryViewModel;

    public LibraryView()
    {
        InitializeComponent();
        // Debounced so arrowing through covers doesn't flicker the background.
        _backdropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _backdropTimer.Tick += async (_, _) => { _backdropTimer.Stop(); await ApplyBackdropAsync(_pendingBackdrop); };

        CardList.SelectionChanged += (_, _) => VM?.SetSelection(CardList.SelectedItems!.Cast<CardVm>().ToList());
        CardList.DoubleTapped += OnCardDoubleTapped;
        CardList.PointerReleased += OnCardPointerReleased;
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
        int token = ++_backdropToken;
        if (c == null || VM == null) { SetBackdrop(null); return; }
        Bitmap? bmp = null;
        try { bmp = await VM.Covers.LoadSmallAsync(c); } catch { }
        if (token != _backdropToken) return;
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

    void OnCardPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Right) return;
        if ((e.Source as Control)?.DataContext is not CardVm card || VM == null) return;
        // Right-click inside a multi-selection acts on the whole selection; otherwise on that one card.
        if (CardList.SelectedItems == null || !CardList.SelectedItems.Contains(card)) CardList.SelectedItem = card;
        ShowMenu(card);
        e.Handled = true;
    }

    void ShowMenu(CardVm card)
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

        var menu = new ContextMenu { ItemsSource = items };
        menu.Open(CardList);
    }
}
