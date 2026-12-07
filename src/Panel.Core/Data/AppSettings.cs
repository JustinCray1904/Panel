using System.Globalization;

namespace PanelApp.Core.Data;

/// <summary>Key/value settings stored in SQLite, with typed accessors.</summary>
public sealed class AppSettings
{
    readonly Database _db;
    readonly Dictionary<string, string> _cache = new();
    public event Action? Changed;

    public AppSettings(Database db)
    {
        _db = db;
        foreach (var (k, v) in _db.Query("SELECT key, value FROM settings", r => (r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1))))
            _cache[k] = v;
    }

    public string? Get(string key) => _cache.TryGetValue(key, out var v) ? v : null;

    public void Set(string key, string value)
    {
        _cache[key] = value;
        _db.Exec("INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
            ("$k", key), ("$v", value));
        Changed?.Invoke();
    }

    bool GetBool(string key, bool def) => Get(key) is { } v ? v == "1" : def;
    void SetBool(string key, bool v) => Set(key, v ? "1" : "0");
    int GetInt(string key, int def) => int.TryParse(Get(key), out var v) ? v : def;
    double GetDouble(string key, double def) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;

    /// <summary>Online title lookup. Off by default: nothing leaves the machine unless the user opts in.</summary>
    public bool OnlineEnabled { get => GetBool("online_enabled", false); set => SetBool("online_enabled", value); }
    public bool AutoOnline { get => GetBool("auto_online", false); set => SetBool("auto_online", value); }
    public bool OfflineNoticeHidden { get => GetBool("offline_notice_hidden", false); set => SetBool("offline_notice_hidden", value); }
    public bool PageAnimation { get => GetBool("page_anim", false); set => SetBool("page_anim", value); }
    public int BackdropMode { get => GetInt("backdrop", 0); set => Set("backdrop", value.ToString()); }
    public bool SidebarCollapsed { get => GetBool("sidebar_collapsed", false); set => SetBool("sidebar_collapsed", value); }
    public int ScrollColumnMode { get => GetInt("scroll_column", 1); set => Set("scroll_column", value.ToString()); }
    public bool CleanTitles { get => GetBool("clean_titles", true); set => SetBool("clean_titles", value); }
    public double ThumbSize { get => GetDouble("thumb_size_v2", 185); set => Set("thumb_size_v2", value.ToString(CultureInfo.InvariantCulture)); }
}
