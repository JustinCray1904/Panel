using Microsoft.Data.Sqlite;

namespace PanelApp.Core.Data;

/// <summary>Thin, thread-safe wrapper around one SQLite connection (WAL mode).</summary>
public sealed class Database : IDisposable
{
    readonly SqliteConnection _c;
    readonly object _l = new();
    SqliteTransaction? _tx;

    public Database(string path)
    {
        _c = new SqliteConnection($"Data Source={path};Pooling=False");
        _c.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=NORMAL;");
        Migrate();
    }

    SqliteCommand Make(string sql, (string, object?)[] p)
    {
        var cmd = _c.CreateCommand();
        cmd.CommandText = sql;
        if (_tx != null) cmd.Transaction = _tx;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    public int Exec(string sql, params (string, object?)[] p)
    {
        lock (_l) { using var cmd = Make(sql, p); return cmd.ExecuteNonQuery(); }
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] p)
    {
        lock (_l)
        {
            using var cmd = Make(sql, p);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    public long? ScalarLong(string sql, params (string, object?)[] p)
    {
        lock (_l)
        {
            using var cmd = Make(sql, p);
            var o = cmd.ExecuteScalar();
            return o == null || o is DBNull ? null : Convert.ToInt64(o);
        }
    }

    public void Tx(Action work)
    {
        lock (_l)
        {
            if (_tx != null) { work(); return; }
            using var t = _c.BeginTransaction();
            _tx = t;
            try { work(); t.Commit(); }
            catch { t.Rollback(); throw; }
            finally { _tx = null; }
        }
    }

    void Migrate()
    {
        const string schema = @"
CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT);
CREATE TABLE IF NOT EXISTS sources(id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS shelves(id INTEGER PRIMARY KEY AUTOINCREMENT, source_id INTEGER NOT NULL, parent_id INTEGER, path TEXT NOT NULL UNIQUE, name TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS comics(
  id INTEGER PRIMARY KEY AUTOINCREMENT, shelf_id INTEGER NOT NULL, path TEXT NOT NULL UNIQUE, file_hash TEXT NOT NULL,
  format INTEGER NOT NULL, file_size INTEGER NOT NULL, modified_ticks INTEGER NOT NULL, page_count INTEGER NOT NULL DEFAULT 0,
  file_title TEXT NOT NULL, meta_title TEXT, series TEXT, number TEXT, is_manga INTEGER NOT NULL DEFAULT 0,
  added_utc TEXT NOT NULL, is_corrupt INTEGER NOT NULL DEFAULT 0, error TEXT);
CREATE INDEX IF NOT EXISTS ix_comics_hash ON comics(file_hash);
CREATE INDEX IF NOT EXISTS ix_comics_shelf ON comics(shelf_id);
CREATE TABLE IF NOT EXISTS userdata(
  file_hash TEXT PRIMARY KEY, user_title TEXT, online_title TEXT, online_checked_utc TEXT,
  current_page INTEGER NOT NULL DEFAULT 0, scroll_ratio REAL NOT NULL DEFAULT 0, is_read INTEGER NOT NULL DEFAULT 0,
  last_read_utc TEXT, is_favorite INTEGER NOT NULL DEFAULT 0, direction INTEGER);
CREATE TABLE IF NOT EXISTS bookmarks(id INTEGER PRIMARY KEY AUTOINCREMENT, file_hash TEXT NOT NULL, page INTEGER NOT NULL, label TEXT NOT NULL, created_utc TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_bm_hash ON bookmarks(file_hash);
CREATE TABLE IF NOT EXISTS series_settings(shelf_path TEXT PRIMARY KEY, direction INTEGER, fit INTEGER, layout INTEGER, cover_offset INTEGER, auto_crop INTEGER);
CREATE TABLE IF NOT EXISTS excluded(path TEXT PRIMARY KEY);
";
        foreach (var stmt in schema.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (stmt.Length > 0) Exec(stmt);
    }

    public void Dispose() { lock (_l) { _c.Dispose(); } }
}
