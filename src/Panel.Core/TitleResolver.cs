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
