using PanelApp.Core.Models;
using PanelApp.Core.Pages;

namespace PanelApp.Core.Library;

public sealed partial class LibraryStore
{
    void EnsureUser(string hash) =>
        _db.Exec("INSERT OR IGNORE INTO userdata(file_hash) VALUES($h)", ("$h", hash));

    IEnumerable<ComicRecord> SameHash(string hash) => _snap.Comics.Values.Where(c => c.FileHash == hash);

    // ------------------------------------------------------------------ reading progress
    public void SaveProgress(ComicRecord c)
    {
        if (c.IsTemporary) return;
        EnsureUser(c.FileHash);
        _db.Exec("UPDATE userdata SET current_page=$p, scroll_ratio=$s, is_read=$r, last_read_utc=$t WHERE file_hash=$h",
            ("$p", c.CurrentPage), ("$s", c.ScrollRatio), ("$r", c.IsRead ? 1 : 0),
            ("$t", (c.LastReadUtc ?? DateTime.UtcNow).ToString("o")), ("$h", c.FileHash));
        foreach (var d in SameHash(c.FileHash))
        {
            if (ReferenceEquals(d, c)) continue;
            d.CurrentPage = c.CurrentPage; d.ScrollRatio = c.ScrollRatio; d.IsRead = c.IsRead; d.LastReadUtc = c.LastReadUtc;
        }
    }

    public void SetRead(IEnumerable<ComicRecord> comics, bool read)
    {
        var list = comics.Where(c => !c.IsTemporary).ToList();
        _db.Tx(() =>
        {
            foreach (var h in list.Select(c => c.FileHash).Distinct())
            {
                EnsureUser(h);
                if (read) _db.Exec("UPDATE userdata SET is_read=1 WHERE file_hash=$h", ("$h", h));
                else _db.Exec("UPDATE userdata SET is_read=0, current_page=0, scroll_ratio=0 WHERE file_hash=$h", ("$h", h));
            }
        });
        foreach (var c in list)
            foreach (var d in SameHash(c.FileHash))
            {
                d.IsRead = read;
                if (!read) { d.CurrentPage = 0; d.ScrollRatio = 0; }
            }
    }

    public void ResetProgress(IEnumerable<ComicRecord> comics)
    {
        var list = comics.Where(c => !c.IsTemporary).ToList();
        _db.Tx(() =>
        {
            foreach (var h in list.Select(c => c.FileHash).Distinct())
                _db.Exec("UPDATE userdata SET is_read=0, current_page=0, scroll_ratio=0, last_read_utc=NULL WHERE file_hash=$h", ("$h", h));
        });
        foreach (var c in list)
            foreach (var d in SameHash(c.FileHash)) { d.IsRead = false; d.CurrentPage = 0; d.ScrollRatio = 0; d.LastReadUtc = null; }
    }

    public void SetFavorite(IEnumerable<ComicRecord> comics, bool fav)
    {
        var list = comics.Where(c => !c.IsTemporary).ToList();
        _db.Tx(() =>
        {
            foreach (var h in list.Select(c => c.FileHash).Distinct())
            { EnsureUser(h); _db.Exec("UPDATE userdata SET is_favorite=$f WHERE file_hash=$h", ("$f", fav ? 1 : 0), ("$h", h)); }
        });
        foreach (var c in list) foreach (var d in SameHash(c.FileHash)) d.IsFavorite = fav;
    }

    /// <summary>direction: 0 = left-to-right, 1 = right-to-left, null = automatic.</summary>
    public void SetDirection(IEnumerable<ComicRecord> comics, int? direction)
    {
        var list = comics.Where(c => !c.IsTemporary).ToList();
        _db.Tx(() =>
        {
            foreach (var h in list.Select(c => c.FileHash).Distinct())
            { EnsureUser(h); _db.Exec("UPDATE userdata SET direction=$d WHERE file_hash=$h", ("$d", direction), ("$h", h)); }
        });
        foreach (var c in list) foreach (var d in SameHash(c.FileHash)) d.DirectionOverride = direction;
    }

    // ------------------------------------------------------------------ titles
    public void SetUserTitle(ComicRecord c, string? title)
    {
        title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (!c.IsTemporary)
        {
            EnsureUser(c.FileHash);
            _db.Exec("UPDATE userdata SET user_title=$t WHERE file_hash=$h", ("$t", title), ("$h", c.FileHash));
        }
        foreach (var d in SameHash(c.FileHash).Append(c)) { d.UserTitle = title; d.RefreshTitle(Settings); }
    }

    public void SetOnlineTitle(ComicRecord c, string? title)
    {
        EnsureUser(c.FileHash);
        var now = DateTime.UtcNow;
        _db.Exec("UPDATE userdata SET online_title=$t, online_checked_utc=$n WHERE file_hash=$h",
            ("$t", title), ("$n", now.ToString("o")), ("$h", c.FileHash));
        foreach (var d in SameHash(c.FileHash)) { d.OnlineTitle = title; d.OnlineCheckedUtc = now; d.RefreshTitle(Settings); }
    }

    // ------------------------------------------------------------------ removal
    /// <summary>Hides entries (and keeps them hidden across rescans) without touching the files.</summary>
    public void RemoveFromLibrary(IEnumerable<ComicRecord> comics)
    {
        var list = comics.Where(c => !c.IsTemporary).ToList();
        _db.Tx(() =>
        {
            foreach (var c in list)
            {
                _db.Exec("DELETE FROM comics WHERE id=$i", ("$i", c.Id));
                _db.Exec("INSERT OR IGNORE INTO excluded(path) VALUES($p)", ("$p", c.Path));
            }
        });
        Reload();
        RaiseChanged();
    }

    /// <summary>Forget rows for files that were deleted from disk.</summary>
    public void ForgetDeleted(IEnumerable<ComicRecord> comics)
    {
        var list = comics.ToList();
        _db.Tx(() => { foreach (var c in list) _db.Exec("DELETE FROM comics WHERE id=$i", ("$i", c.Id)); });
        Reload();
        RaiseChanged();
    }

    void RaiseChanged() => Changed?.Invoke();

    /// <summary>Un-hides everything that "Remove from library" excluded.</summary>
    public int ClearExcluded()
    {
        int n = (int)(_db.ScalarLong("SELECT COUNT(*) FROM excluded") ?? 0);
        _db.Exec("DELETE FROM excluded");
        return n;
    }

    // ------------------------------------------------------------------ bookmarks
    public List<BookmarkRecord> GetBookmarks(string hash) =>
        _db.Query("SELECT id, page, label, created_utc FROM bookmarks WHERE file_hash=$h ORDER BY page",
            r => new BookmarkRecord { Id = r.GetInt64(0), FileHash = hash, Page = r.GetInt32(1), Label = r.GetString(2), CreatedUtc = ParseDate(r.GetString(3)) },
            ("$h", hash));

    public void AddBookmark(string hash, int page, string label) =>
        _db.Exec("INSERT INTO bookmarks(file_hash,page,label,created_utc) VALUES($h,$p,$l,$c)",
            ("$h", hash), ("$p", page), ("$l", label), ("$c", Iso(DateTime.UtcNow)));

    public void DeleteBookmark(long id) => _db.Exec("DELETE FROM bookmarks WHERE id=$i", ("$i", id));

    // ------------------------------------------------------------------ per-series reader settings
    public SeriesSettings? GetSeriesSettings(string shelfPath) =>
        _db.Query("SELECT direction, fit, layout, cover_offset, auto_crop FROM series_settings WHERE shelf_path=$p", r =>
            new SeriesSettings
            {
                ShelfPath = shelfPath,
                Direction = r.IsDBNull(0) ? null : r.GetInt32(0),
                Fit = r.IsDBNull(1) ? null : r.GetInt32(1),
                Layout = r.IsDBNull(2) ? null : r.GetInt32(2),
                CoverOffset = r.IsDBNull(3) ? null : r.GetInt32(3) == 1,
                AutoCrop = r.IsDBNull(4) ? null : r.GetInt32(4) == 1
            }, ("$p", shelfPath)).FirstOrDefault();

    public void SaveSeriesSettings(SeriesSettings s) =>
        _db.Exec(@"INSERT INTO series_settings(shelf_path,direction,fit,layout,cover_offset,auto_crop) VALUES($p,$d,$f,$l,$c,$a)
                   ON CONFLICT(shelf_path) DO UPDATE SET direction=excluded.direction,fit=excluded.fit,layout=excluded.layout,
                   cover_offset=excluded.cover_offset,auto_crop=excluded.auto_crop",
            ("$p", s.ShelfPath), ("$d", s.Direction), ("$f", s.Fit), ("$l", s.Layout),
            ("$c", s.CoverOffset is bool b ? (b ? 1 : 0) : null), ("$a", s.AutoCrop is bool a ? (a ? 1 : 0) : null));

    // ------------------------------------------------------------------ navigation helpers
    public ComicRecord? GetNextIssue(ComicRecord c)
    {
        if (c.IsTemporary) return null;
        var shelf = GetShelf(c.ShelfId);
        if (shelf == null) return null;
        int i = shelf.Comics.FindIndex(x => x.Id == c.Id);
        if (i < 0) return null;
        for (int j = i + 1; j < shelf.Comics.Count; j++)
            if (!shelf.Comics[j].IsCorrupt) return shelf.Comics[j];
        return null;
    }

    public IEnumerable<ComicRecord> ContinueReading(int take = 14) =>
        _snap.Comics.Values.Where(c => c.Status == ReadStatus.InProgress)
            .OrderByDescending(c => c.LastReadUtc ?? DateTime.MinValue).Take(take);

    public ComicRecord CreateTemporary(string path)
    {
        var fmt = ContainerSniffer.FormatFor(path) ?? ComicFormat.Image;
        var c = new ComicRecord
        {
            Id = 0, Path = path, Format = fmt, IsTemporary = true, AddedUtc = DateTime.UtcNow,
            FileTitle = FileNameCleaner.Clean(Path.GetFileNameWithoutExtension(path)),
            FileSize = new FileInfo(path).Length
        };
        try { c.FileHash = FileHasher.Hash(path); } catch { c.FileHash = FileHasher.HashOfString(path); }
        var known = _snap.Comics.Values.FirstOrDefault(x => x.FileHash == c.FileHash);
        if (known != null) return known;   // already in the library: use its reading state
        try
        {
            using var src = Pages.PageSourceFactory.Open(path);
            c.PageCount = src.PageCount;
            var info = ComicInfoParser.Parse(src.ReadComicInfoXml());
            c.MetaTitle = ComicInfoParser.Compose(info);
            c.IsMangaMeta = info?.IsMangaRtl ?? false;
        }
        catch { }
        c.RefreshTitle(Settings);
        return c;
    }
}
