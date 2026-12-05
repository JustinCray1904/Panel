using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PanelApp.Core;

public sealed record ComicInfoData(string? Title, string? Series, string? Number, string? Volume, bool IsMangaRtl);

public static class ComicInfoParser
{
    public static ComicInfoData? Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var doc = XDocument.Parse(xml.TrimStart('\uFEFF'));
            var root = doc.Root;
            if (root == null) return null;
            string? Get(string name) => root.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();
            string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
            var manga = Get("Manga");
            return new ComicInfoData(NullIfEmpty(Get("Title")), NullIfEmpty(Get("Series")), NullIfEmpty(Get("Number")),
                NullIfEmpty(Get("Volume")), string.Equals(manga, "YesAndRightToLeft", StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    /// <summary>"Series #12 – Title", or whatever subset of that exists. Null if nothing useful.</summary>
    public static string? Compose(ComicInfoData? d)
    {
        if (d == null) return null;
        var sb = new StringBuilder();
        if (d.Series != null)
        {
            sb.Append(d.Series);
            if (d.Number != null) sb.Append(" #").Append(d.Number);
            else if (d.Volume != null) sb.Append(" Vol. ").Append(d.Volume);
        }
        if (d.Title != null && !string.Equals(d.Title, d.Series, StringComparison.OrdinalIgnoreCase))
        {
            if (sb.Length > 0) sb.Append(" – ");
            sb.Append(d.Title);
        }
        var s = sb.ToString().Trim();
        return s.Length == 0 ? null : s;
    }
}

public static class FileNameCleaner
{
    static readonly Regex Brackets = new(@"[\(\[\{][^\)\]\}]*[\)\]\}]", RegexOptions.Compiled);
    static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);

    public static string Clean(string nameWithoutExtension)
    {
        var s = Brackets.Replace(nameWithoutExtension, " ");
        s = s.Replace('_', ' ');
        // dots between letters are separators ("Spider.Man"), dots between digits are not ("1.5")
        s = Regex.Replace(s, @"(?<=\D)\.(?=\S)|(?<=\S)\.(?=\D)", " ");
        s = Spaces.Replace(s, " ").Trim(' ', '-', '.');
        return s.Length == 0 ? nameWithoutExtension : s;
    }
}

public static class TitleResolver
{
    /// <summary>
    /// Order: title the user set → online lookup (if enabled) → ComicInfo.xml → cleaned file name.
    /// </summary>
    public static string Resolve(string? userTitle, string? onlineTitle, string? metaTitle, string fileTitle)
    {
        if (!string.IsNullOrWhiteSpace(userTitle)) return userTitle.Trim();
        if (!string.IsNullOrWhiteSpace(onlineTitle)) return onlineTitle.Trim();
        if (!string.IsNullOrWhiteSpace(metaTitle)) return metaTitle.Trim();
        return fileTitle;
    }
}


/// <summary>
/// Turns "Overgeared (Team Argo) #228 – Chapter 228" into "Overgeared" + issue label "Chapter 228".
/// Removes release groups in brackets, chapter/volume/issue markers, and common scene tags.
/// </summary>
public static class TitleCleaner
{
    static readonly Regex Brackets = new(@"[\(\[\{][^\)\]\}]*[\)\]\}]", RegexOptions.Compiled);
    static readonly Regex ChapterRx = new(@"(?<![A-Za-z])(chapter|chap|ch|episode|ep|issue|iss)\.?\s*#?\s*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex VolumeRx = new(@"(?<![A-Za-z])(?:volume|vol|v)\.?\s*#?\s*(\d+(?:\.\d+)?)(?![A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex HashRx = new(@"#\s*(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    static readonly Regex TrailingNumRx = new(@"(?:^|[\s\-–—:_])(\d{1,4}(?:\.\d+)?)\s*$", RegexOptions.Compiled);
    static readonly Regex NoiseRx = new(@"\b(?:digital|web-?rip|scanlat(?:ion|ed)|hq|c2c|official|colou?red|uncensored|decensored|english|eng)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);
    static readonly char[] Edge = { ' ', '-', '–', '—', ':', '_', ',', '.', '|' };

    static string Num(string v) => v.Contains('.') ? v : (v.TrimStart('0').Length == 0 ? "0" : v.TrimStart('0'));

    public static string Clean(string input, out string? issueLabel)
    {
        issueLabel = null;
        if (string.IsNullOrWhiteSpace(input)) return input ?? "";
        var s = Brackets.Replace(input, " ").Replace('_', ' ');

        string? chapter = null, volume = null, hash = null;
        var m = ChapterRx.Match(s);
        if (m.Success)
        {
            var word = m.Groups[1].Value.ToLowerInvariant();
            var label = word.StartsWith("ep") ? "Episode" : word.StartsWith("iss") ? "Issue" : "Chapter";
            chapter = $"{label} {Num(m.Groups[2].Value)}";
            s = ChapterRx.Replace(s, " ");
        }
        var v = VolumeRx.Match(s);
        if (v.Success) { volume = "Vol. " + Num(v.Groups[1].Value); s = VolumeRx.Replace(s, " "); }
        var h = HashRx.Match(s);
        if (h.Success) { hash = "#" + Num(h.Groups[1].Value); s = HashRx.Replace(s, " "); }
        s = NoiseRx.Replace(s, " ");
        s = Spaces.Replace(s, " ").Trim(Edge);

        if (chapter == null && volume == null && hash == null)
        {
            var t = TrailingNumRx.Match(s);
            if (t.Success && t.Index > 0)
            {
                hash = "#" + Num(t.Groups[1].Value);
                s = s.Substring(0, t.Index).Trim(Edge);
            }
        }

        var parts = new List<string>();
        if (volume != null) parts.Add(volume);
        if (chapter != null) parts.Add(chapter); else if (hash != null && volume == null) parts.Add(hash);
        issueLabel = parts.Count > 0 ? string.Join(" · ", parts) : null;

        s = Spaces.Replace(s, " ").Trim(Edge);
        if (s.Length == 0) { issueLabel = null; return input.Trim(); }
        return s;
    }
}
