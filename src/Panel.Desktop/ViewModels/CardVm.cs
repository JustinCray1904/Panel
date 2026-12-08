using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using PanelApp.Core.Models;
using PanelApp.Desktop.Services;

namespace PanelApp.Desktop.ViewModels;

/// <summary>One tile in the library grid: either a single issue or a folder/series stack.</summary>
public sealed partial class CardVm : ObservableObject
{
    readonly CoverCache _covers;
    int _total, _read, _unread;

    public ComicRecord? Comic { get; }
    public ShelfNode? Shelf { get; }

    public CardVm(ComicRecord comic, CoverCache covers, double width)
    {
        Comic = comic; _covers = covers; _cardWidth = width; Compute();
    }

    public CardVm(ShelfNode shelf, CoverCache covers, double width)
    {
        Shelf = shelf; _covers = covers; _cardWidth = width; Compute();
    }

    public bool IsStack => Shelf != null;
    public ComicRecord? CoverComic => Comic ?? Shelf?.FirstComic();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverHeight))]
    private double _cardWidth;

    public double CoverHeight => CardWidth * 1.24;     // wider, shorter tiles
    public Avalonia.Thickness CoverMargin => IsStack ? new Avalonia.Thickness(0, 12, 0, 0) : new Avalonia.Thickness(0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoCover))]
    private Bitmap? _cover;

    public bool NoCover => Cover == null;

    /// <summary>Flips to true a moment after the card is created, which plays its fade-and-rise animation.</summary>
    [ObservableProperty] private bool _shown;

    /// <summary>Ticked via the card's checkbox. This (not a plain click) is what multi-selection means.</summary>
    [ObservableProperty] private bool _isChecked;
    /// <summary>True on every card while at least one is ticked, so the checkboxes stay visible.</summary>
    [ObservableProperty] private bool _selectionActive;
    public bool AllowCheck { get; set; }
    public Action<CardVm>? CheckedChanged { get; set; }
    partial void OnIsCheckedChanged(bool value) => CheckedChanged?.Invoke(this);

    public string Title => Comic?.DisplayTitle ?? Shelf?.Name ?? "";

    public string Subtitle
    {
        get
        {
            if (Shelf != null) return _unread > 0 ? $"{_total} issues · {_unread} unread" : $"{_total} issues";
            var c = Comic!;
            if (c.IsCorrupt) return "Can't open";
            var status = c.Status switch
            {
                ReadStatus.InProgress => $"Page {c.CurrentPage + 1} / {c.PageCount}",
                ReadStatus.Read => "Read",
                _ => $"{c.PageCount} pages"
            };
            return c.IssueLabel != null ? c.IssueLabel + " · " + status : status;
        }
    }

    public double Progress => Shelf != null ? (_total > 0 ? _read / (double)_total : 0) : Comic!.Progress;
    public bool ShowProgress => Progress > 0;
    public bool IsUnread => Comic != null && !Comic.IsCorrupt && Comic.Status == ReadStatus.Unread;
    public bool IsRead => Comic != null && Comic.IsRead;
    public bool IsFavorite => Comic?.IsFavorite ?? false;
    public bool IsCorrupt => Comic?.IsCorrupt ?? false;
    public string BadgeText => _total.ToString();
    public string? ErrorText => Comic?.Error;

    void Compute()
    {
        if (Shelf == null) return;
        var all = Shelf.AllComics().ToList();
        _total = all.Count;
        _read = all.Count(c => c.IsRead);
        _unread = all.Count(c => c.Status == ReadStatus.Unread && !c.IsCorrupt);
    }

    public void Refresh()
    {
        Compute();
        OnPropertyChanged(string.Empty);   // every bound property re-reads
    }

    public async void StartLoad(CancellationToken ct)
    {
        try
        {
            var c = CoverComic;
            if (c == null) return;
            var hit = _covers.TryGet(c.FileHash);
            if (hit != null) { Cover = hit; return; }
            var bmp = await _covers.GetAsync(c, ct);
            if (bmp != null && !ct.IsCancellationRequested) Cover = bmp;
        }
        catch { }
    }
}

public sealed partial class ShelfNodeVm : ObservableObject
{
    public ShelfNode Shelf { get; }
    public ObservableCollection<ShelfNodeVm> Children { get; } = new();
    [ObservableProperty] private bool _isExpanded;

    public ShelfNodeVm(ShelfNode shelf) { Shelf = shelf; }
    public string Name => Shelf.Name;
    public string CountText => Shelf.TotalCount.ToString();
}

public sealed record BreadcrumbItem(string Text, ShelfNode? Shelf, bool ShowSeparator);
