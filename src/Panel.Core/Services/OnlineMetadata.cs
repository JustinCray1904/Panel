using System.Net.NetworkInformation;
using System.Text.Json;
using PanelApp.Core.Models;

namespace PanelApp.Core;

public interface IOnlineMetadataProvider
{
    Task<string?> LookupTitleAsync(string query, CancellationToken ct);
}

public static class Connectivity
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    /// <summary>True only if the network is up and the metadata host actually answers.</summary>
    public static async Task<bool> IsOnlineAsync(CancellationToken ct = default)
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return false;
            using var req = new HttpRequestMessage(HttpMethod.Head, "https://www.googleapis.com/");
            using var resp = await Http.SendAsync(req, ct);
            return true; // any HTTP answer means we're online
        }
        catch { return false; }
    }
}

/// <summary>Looks up a title through the Google Books API (no key needed for light use).</summary>
public sealed class GoogleBooksProvider : IOnlineMetadataProvider
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public async Task<string?> LookupTitleAsync(string query, CancellationToken ct)
    {
        var url = "https://www.googleapis.com/books/v1/volumes?maxResults=1&fields=items(volumeInfo(title,subtitle))&q="
                  + Uri.EscapeDataString(query);
        using var resp = await Http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0) return null;
        var info = items[0].GetProperty("volumeInfo");
        var title = info.TryGetProperty("title", out var t) ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (info.TryGetProperty("subtitle", out var st) && !string.IsNullOrWhiteSpace(st.GetString()))
            title += ": " + st.GetString();
        return title;
    }

    public static string BuildQuery(ComicRecord c)
    {
        if (!string.IsNullOrWhiteSpace(c.Series))
            return c.Series + (string.IsNullOrWhiteSpace(c.Number) ? "" : " " + c.Number);
        return c.FileTitle;
    }
}
