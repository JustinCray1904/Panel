using PanelApp.Core.Data;

namespace PanelApp.Core.Models;

/// <summary>One comic file in the library (or a temporary one opened straight from disk).</summary>
public sealed class ComicRecord
{
    public long Id;
    public long ShelfId;
    public string Path = "";
    public string FileHash = "";
    public ComicFormat Format;
    public long FileSize;
    public long ModifiedTicks;
    public int PageCount;

    // Title sources
    public string FileTitle = "";          // cleaned file name (last resort)
    public string? MetaTitle;              // composed from ComicInfo.xml
    public string? Series;
    public string? Number;
    public bool IsMangaMeta;               // ComicInfo says manga + right-to-left
    public string? OnlineTitle;            // cached online lookup
    public DateTime? OnlineCheckedUtc;
    public string? UserTitle;              // set by the user

    public DateTime AddedUtc;
    public bool IsCorrupt;
    public string? Error;

    // Reading state (keyed by file hash, so it survives renames/moves)
    public int CurrentPage;
    public double ScrollRatio;
    public bool IsRead;
    public DateTime? LastReadUtc;
    public bool IsFavorite;
    public int? DirectionOverride;         // null = automatic

    public bool IsTemporary;               // opened directly, not part of the library

    /// <summary>Full resolved title (user > online > ComicInfo > file name).</summary>
    public string Title { get; private set; } = "";
    /// <summary>Tidied title for cards, e.g. "Overgeared".</summary>
    public string DisplayTitle { get; private set; } = "";
    /// <summary>What was stripped out of the title, e.g. "Chapter 228".</summary>
    public string? IssueLabel { get; private set; }
    public string FullDisplay => IssueLabel != null ? DisplayTitle + " · " + IssueLabel : DisplayTitle;
    public bool HasEmbeddedTitle => !string.IsNullOrWhiteSpace(MetaTitle);

    public void RefreshTitle(AppSettings settings)
    {
        Title = TitleResolver.Resolve(UserTitle, settings.OnlineEnabled ? OnlineTitle : null, MetaTitle, FileTitle);
        if (!string.IsNullOrWhiteSpace(UserTitle) || !settings.CleanTitles)
        {
            DisplayTitle = Title; IssueLabel = null;   // titles you typed yourself are never touched
            return;
        }
        DisplayTitle = TitleCleaner.Clean(Title, out var label);
        IssueLabel = label;
    }

    public ReadStatus Status => IsRead ? ReadStatus.Read : CurrentPage > 0 ? ReadStatus.InProgress : ReadStatus.Unread;

    public double Progress =>
        IsRead ? 1.0 : (PageCount > 0 && CurrentPage > 0 ? Math.Clamp((CurrentPage + 1) / (double)PageCount, 0, 1) : 0);

    public string FileName => System.IO.Path.GetFileName(Path);
}
