using System.Globalization;
using PanelApp.Core.Data;
using PanelApp.Core.Models;
using PanelApp.Core.Pages;

namespace PanelApp.Core.Library;

/// <summary>
/// The library: SQLite persistence + an in-memory snapshot the UI reads from.
/// Reading state is keyed by file hash, so it survives renames and moves.
/// </summary>
public sealed partial class LibraryStore : IDisposable
{
    readonly Database _db;
    public AppSettings Settings { get; }
    Snapshot _snap = new();
    readonly SemaphoreSlim _scanGate = new(1, 1);
    readonly Dictionary<long, FileSystemWatcher> _watchers = new();
    readonly Dictionary<long, Timer> _debounce = new();
    readonly object _watchLock = new();
    bool _disposed;

    public event Action? Changed;                // library content changed (may fire on any thread)

    static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    sealed class Snapshot
    {
        public Dictionary<long, ComicRecord> Comics = new();
        public Dictionary<long, ShelfNode> Shelves = new();
        public List<ShelfNode> Roots = new();
        public List<SourceInfo> Sources = new();
    }

    public LibraryStore(string dbPath)
    {
        _db = new Database(dbPath);
        Settings = new AppSettings(_db);
        Reload();
        foreach (var s in _snap.Sources) StartWatcher(s);
    }

    public IReadOnlyList<ShelfNode> Roots => _snap.Roots;
    public IEnumerable<ComicRecord> AllComics => _snap.Comics.Values;
    public IReadOnlyList<SourceInfo> Sources => _snap.Sources;
    public ShelfNode? GetShelf(long id) => _snap.Shelves.TryGetValue(id, out var s) ? s : null;

    // ------------------------------------------------------------------ loading
    static DateTime ParseDate(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    static string Iso(DateTime d) => d.ToString("o", CultureInfo.InvariantCulture);

    public void Reload()
    {
        var s = new Snapshot();
        s.Sources = _db.Query("SELECT id, path FROM sources ORDER BY id",
            r => new SourceInfo { Id = r.GetInt64(0), Path = r.GetString(1) });

        foreach (var sh in _db.Query("SELECT id, parent_id, path, name FROM shelves",
            r => new ShelfNode { Id = r.GetInt64(0), ParentId = r.IsDBNull(1) ? null : r.GetInt64(1), Path = r.GetString(2), Name = r.GetString(3) }))
            s.Shelves[sh.Id] = sh;

        foreach (var sh in s.Shelves.Values)
        {
            if (sh.ParentId is long pid && s.Shelves.TryGetValue(pid, out var parent)) { sh.Parent = parent; parent.Children.Add(sh); }
            else s.Roots.Add(sh);
        }

        var comics = _db.Query(@"SELECT c.id,c.shelf_id,c.path,c.file_hash,c.format,c.file_size,c.modified_ticks,c.page_count,
                c.file_title,c.meta_title,c.series,c.number,c.is_manga,c.added_utc,c.is_corrupt,c.error,
                u.user_title,u.online_title,u.online_checked_utc,u.current_page,u.scroll_ratio,u.is_read,u.last_read_utc,u.is_favorite,u.direction
            FROM comics c LEFT JOIN userdata u ON u.file_hash=c.file_hash", r =>
        {
            string? Str(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            int Int(int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);
            return new ComicRecord
            {
                Id = r.GetInt64(0), ShelfId = r.GetInt64(1), Path = r.GetString(2), FileHash = r.GetString(3),
                Format = (ComicFormat)r.GetInt32(4), FileSize = r.GetInt64(5), ModifiedTicks = r.GetInt64(6), PageCount = r.GetInt32(7),
                FileTitle = r.GetString(8), MetaTitle = Str(9), Series = Str(10), Number = Str(11), IsMangaMeta = r.GetInt32(12) == 1,
                AddedUtc = ParseDate(r.GetString(13)), IsCorrupt = r.GetInt32(14) == 1, Error = Str(15),
                UserTitle = Str(16), OnlineTitle = Str(17),
                OnlineCheckedUtc = Str(18) is { } oc ? ParseDate(oc) : null,
                CurrentPage = Int(19), ScrollRatio = r.IsDBNull(20) ? 0 : r.GetDouble(20), IsRead = Int(21) == 1,
                LastReadUtc = Str(22) is { } lr ? ParseDate(lr) : null, IsFavorite = Int(23) == 1,
                DirectionOverride = r.IsDBNull(24) ? null : r.GetInt32(24)
            };
        });

        foreach (var c in comics)
        {
            c.RefreshTitle(Settings);
            s.Comics[c.Id] = c;
            if (s.Shelves.TryGetValue(c.ShelfId, out var shelf)) shelf.Comics.Add(c);
        }
        foreach (var sh in s.Shelves.Values)
        {
            sh.Comics.Sort((a, b) => NaturalComparer.Instance.Compare(a.FileName, b.FileName));
            sh.Children.Sort((a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name));
        }
        s.Roots.Sort((a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name));
        _snap = s;
    }

    public void RefreshTitles()
    {
        foreach (var c in _snap.Comics.Values) c.RefreshTitle(Settings);
    }

    // ------------------------------------------------------------------ sources & scanning
    public async Task<ScanResult> AddSourceAsync(string path, IProgress<string>? progress = null)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        long id;
        var existing = _db.ScalarLong("SELECT id FROM sources WHERE path=$p", ("$p", path));
        if (existing is long e) id = e;
        else
        {
            _db.Exec("INSERT INTO sources(path) VALUES($p)", ("$p", path));
            id = _db.ScalarLong("SELECT id FROM sources WHERE path=$p", ("$p", path))!.Value;
            // a re-added folder should show everything again
            _db.Exec("DELETE FROM excluded WHERE path LIKE $pre", ("$pre", path + "%"));
        }
        var result = await RescanSourceAsync(id, progress);
        Reload();
        var src = _snap.Sources.FirstOrDefault(x => x.Id == id);
        if (src != null) StartWatcher(src);
        Changed?.Invoke();
        return result;
    }

    public async Task RescanAllAsync(IProgress<string>? progress = null)
    {
        foreach (var s in _snap.Sources.ToList()) await RescanSourceAsync(s.Id, progress);
        Reload();
        Changed?.Invoke();
    }

    public void RemoveSource(long id)
    {
        lock (_watchLock)
        {
            if (_watchers.Remove(id, out var w)) w.Dispose();
            if (_debounce.Remove(id, out var t)) t.Dispose();
        }
        _db.Tx(() =>
        {
            _db.Exec("DELETE FROM comics WHERE shelf_id IN (SELECT id FROM shelves WHERE source_id=$s)", ("$s", id));
            _db.Exec("DELETE FROM shelves WHERE source_id=$s", ("$s", id));
            _db.Exec("DELETE FROM sources WHERE id=$s", ("$s", id));
        });
        Reload();
        Changed?.Invoke();
    }

    public async Task<ScanResult> RescanSourceAsync(long sourceId, IProgress<string>? progress = null)
    {
        var src = _db.Query("SELECT id, path FROM sources WHERE id=$i", r => (r.GetInt64(0), r.GetString(1)), ("$i", sourceId)).FirstOrDefault();
        if (src.Item2 == null) return new ScanResult();
        await _scanGate.WaitAsync();
        try { return await Task.Run(() => ScanSource(src.Item1, src.Item2, progress)); }
        finally { _scanGate.Release(); }
    }

    sealed record Analysis(string Path, string Dir, ComicFormat Format, long Size, long Mod, string Hash, int Pages,
        string FileTitle, string? MetaTitle, string? Series, string? Number, bool Manga, bool Corrupt, string? Error);

    ScanResult ScanSource(long sourceId, string root, IProgress<string>? progress)
    {
        var result = new ScanResult();
        // An unplugged drive or offline share must not wipe the library.
        if (!Directory.Exists(root)) { result.SourceMissing = true; return result; }

        progress?.Report("Scanning folders…");
        var opt = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };
        var excluded = new HashSet<string>(_db.Query("SELECT path FROM excluded", r => r.GetString(0)), PathComparer);

        var dirs = new List<string>();
        var files = new List<(string Dir, string File)>();
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var dir = queue.Dequeue();
            dirs.Add(dir);
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", opt)) queue.Enqueue(sub);
                foreach (var f in Directory.EnumerateFiles(dir, "*", opt))
                {
                    if (Formats.IsLibraryFile(f)) { if (!excluded.Contains(f)) files.Add((dir, f)); }
                    else if (Formats.IsKnownUnsupported(f))
                    {
                        // Many ".cbr" files are really ZIPs in disguise: read what we can, skip real RAR/7z.
                        if (ContainerSniffer.IsReadableDespiteExtension(f)) { if (!excluded.Contains(f)) files.Add((dir, f)); }
                        else result.Unsupported++;
                    }
                }
            }
            catch (Exception) { /* unreadable folder: skip */ }
        }

        // Shelves (parents are always processed before children because the walk is breadth-first).
        var shelfIds = new Dictionary<string, long>(PathComparer);
        _db.Tx(() =>
        {
            foreach (var dir in dirs)
            {
                long? parent = dir.Equals(root, StringComparison.Ordinal) ? null
                    : shelfIds.TryGetValue(Path.GetDirectoryName(dir) ?? "", out var pid) ? pid : null;
                var name = dir.Equals(root, StringComparison.Ordinal) ? (Path.GetFileName(root).Length > 0 ? Path.GetFileName(root) : root) : Path.GetFileName(dir);
                _db.Exec(@"INSERT INTO shelves(source_id,parent_id,path,name) VALUES($s,$p,$path,$n)
                           ON CONFLICT(path) DO UPDATE SET source_id=excluded.source_id,parent_id=excluded.parent_id,name=excluded.name",
                    ("$s", sourceId), ("$p", parent), ("$path", dir), ("$n", name));
                shelfIds[dir] = _db.ScalarLong("SELECT id FROM shelves WHERE path=$p", ("$p", dir))!.Value;
            }
        });

        var known = _db.Query("SELECT path, file_size, modified_ticks, is_corrupt FROM comics WHERE shelf_id IN (SELECT id FROM shelves WHERE source_id=$s)",
            r => (Path: r.GetString(0), Size: r.GetInt64(1), Mod: r.GetInt64(2), Corrupt: r.GetInt32(3) == 1), ("$s", sourceId))
            .ToDictionary(x => x.Path, x => x, PathComparer);

        var toAnalyze = new List<(string Dir, string File, long Size, long Mod)>();
        foreach (var (dir, file) in files)
        {
            try
            {
                var fi = new FileInfo(file);
                if (known.TryGetValue(file, out var k) && !k.Corrupt && k.Size == fi.Length && k.Mod == fi.LastWriteTimeUtc.Ticks) continue;
                toAnalyze.Add((dir, file, fi.Length, fi.LastWriteTimeUtc.Ticks));
            }
            catch { }
        }

        var results = new System.Collections.Concurrent.ConcurrentBag<Analysis>();
        int done = 0, total = toAnalyze.Count;
        Parallel.ForEach(toAnalyze, new ParallelOptions { MaxDegreeOfParallelism = 4 }, item =>
        {
            var a = Analyze(item.Dir, item.File, item.Size, item.Mod);
            if (a != null) results.Add(a);
            var n = Interlocked.Increment(ref done);
            if (n % 5 == 0 || n == total) progress?.Report($"Reading comics… {n} / {total}");
        });

        _db.Tx(() =>
        {
            var now = Iso(DateTime.UtcNow);
            foreach (var a in results)
            {
                bool isNew = !known.ContainsKey(a.Path);
                _db.Exec(@"INSERT INTO comics(shelf_id,path,file_hash,format,file_size,modified_ticks,page_count,file_title,meta_title,series,number,is_manga,added_utc,is_corrupt,error)
                    VALUES($sh,$path,$h,$f,$sz,$m,$pg,$ft,$mt,$se,$nu,$ma,$added,$cor,$err)
                    ON CONFLICT(path) DO UPDATE SET shelf_id=excluded.shelf_id,file_hash=excluded.file_hash,format=excluded.format,
                      file_size=excluded.file_size,modified_ticks=excluded.modified_ticks,page_count=excluded.page_count,file_title=excluded.file_title,
                      meta_title=excluded.meta_title,series=excluded.series,number=excluded.number,is_manga=excluded.is_manga,
                      is_corrupt=excluded.is_corrupt,error=excluded.error",
                    ("$sh", shelfIds[a.Dir]), ("$path", a.Path), ("$h", a.Hash), ("$f", (int)a.Format), ("$sz", a.Size), ("$m", a.Mod),
                    ("$pg", a.Pages), ("$ft", a.FileTitle), ("$mt", a.MetaTitle), ("$se", a.Series), ("$nu", a.Number),
                    ("$ma", a.Manga ? 1 : 0), ("$added", now), ("$cor", a.Corrupt ? 1 : 0), ("$err", a.Error));
                if (isNew) result.Added++; else result.Updated++;
                if (a.Corrupt) result.Corrupt++;
            }

            // Anything we knew about that no longer exists on disk (or is now excluded) goes away.
            var present = new HashSet<string>(files.Select(f => f.File), PathComparer);
            foreach (var path in known.Keys)
                if (!present.Contains(path)) { _db.Exec("DELETE FROM comics WHERE path=$p", ("$p", path)); result.Removed++; }

            var dirSet = new HashSet<string>(dirs, PathComparer);
            foreach (var (id, p) in _db.Query("SELECT id, path FROM shelves WHERE source_id=$s", r => (r.GetInt64(0), r.GetString(1)), ("$s", sourceId)))
                if (!dirSet.Contains(p)) _db.Exec("DELETE FROM shelves WHERE id=$i", ("$i", id));
        });
        progress?.Report("");
        return result;
    }

    static Analysis? Analyze(string dir, string file, long size, long mod)
    {
        var fmt = ContainerSniffer.FormatFor(file) ?? ComicFormat.Cbz;
        string hash;
        try { hash = FileHasher.Hash(file); }
        catch (IOException) { return null; }                    // still being copied / locked: pick it up next scan
        catch (UnauthorizedAccessException) { return null; }

        var fileTitle = FileNameCleaner.Clean(Path.GetFileNameWithoutExtension(file));
        try
        {
            using var src = PageSourceFactory.Open(file);
            int pages = src.PageCount;
            if (pages == 0)
                return new Analysis(file, dir, fmt, size, mod, hash, 0, fileTitle, null, null, null, false, true, src.EmptyReason ?? "No readable pages were found in this file.");
            var info = ComicInfoParser.Parse(src.ReadComicInfoXml());
            return new Analysis(file, dir, fmt, size, mod, hash, pages, fileTitle, ComicInfoParser.Compose(info),
                info?.Series, info?.Number, info?.IsMangaRtl ?? false, false, null);
        }
        catch (Exception ex)
        {
            var msg = ex.Message.Length > 200 ? ex.Message[..200] : ex.Message;
            return new Analysis(file, dir, fmt, size, mod, hash, 0, fileTitle, null, null, null, false, true, msg);
        }
    }

    // ------------------------------------------------------------------ file watching
    void StartWatcher(SourceInfo s)
    {
        lock (_watchLock)
        {
            if (_disposed || _watchers.ContainsKey(s.Id) || !Directory.Exists(s.Path)) return;
            try
            {
                var w = new FileSystemWatcher(s.Path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                FileSystemEventHandler h = (_, _) => Debounce(s.Id);
                w.Created += h; w.Deleted += h; w.Changed += h;
                w.Renamed += (_, _) => Debounce(s.Id);
                w.EnableRaisingEvents = true;
                _watchers[s.Id] = w;
            }
            catch { /* network shares may not support watching */ }
        }
    }

    void Debounce(long sourceId)
    {
        lock (_watchLock)
        {
            if (_disposed) return;
            if (_debounce.TryGetValue(sourceId, out var old)) old.Dispose();
            _debounce[sourceId] = new Timer(async _ =>
            {
                try { await RescanSourceAsync(sourceId); Reload(); Changed?.Invoke(); } catch { }
            }, null, 2000, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        lock (_watchLock)
        {
            _disposed = true;
            foreach (var w in _watchers.Values) w.Dispose();
            foreach (var t in _debounce.Values) t.Dispose();
            _watchers.Clear(); _debounce.Clear();
        }
        _db.Dispose();
    }
}
