using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using SharpCompress.Archives.Tar;
using SkiaSharp;

namespace PanelApp.Core.Pages;

public abstract class ArchivePageSource : PageSource
{
    protected abstract int EntryCount { get; }
    protected abstract byte[] ReadEntry(int index);

    public override int PageCount => EntryCount;

    public override SKBitmap DecodeBitmap(int index, int targetWidth, out int origWidth, out int origHeight) =>
        ImageDecoder.Decode(ReadEntry(index), targetWidth, out origWidth, out origHeight);

    public override (int W, int H) Probe(int index) => ImageDecoder.Probe(ReadEntry(index));

    protected static bool IsJunk(string name)
    {
        var n = name.Replace('\\', '/');
        var file = n.Substring(n.LastIndexOf('/') + 1);
        return n.Contains("__MACOSX/", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("._", StringComparison.Ordinal)
            || file.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase);
    }

    protected static string ReadText(Stream s)
    {
        using var reader = new StreamReader(s, Encoding.UTF8, true);
        return reader.ReadToEnd();
    }
}

/// <summary>CBZ / ZIP, and EPUB (images only, in reading order).</summary>
public sealed class ZipPageSource : ArchivePageSource
{
    readonly ZipArchive _zip;
    readonly List<ZipArchiveEntry> _entries;
    readonly ZipArchiveEntry? _info;

    public ZipPageSource(string path, bool epub = false)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try { _zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false); }
        catch { fs.Dispose(); throw; }

        List<ZipArchiveEntry>? ordered = null;
        if (epub) ordered = EpubOrder.TryOrder(_zip);
        _entries = ordered ?? _zip.Entries
            .Where(e => e.Length > 0 && Formats.IsImage(e.FullName) && !IsJunk(e.FullName))
            .OrderBy(e => e.FullName, NaturalComparer.Instance)
            .ToList();
        _info = _zip.Entries.FirstOrDefault(e => string.Equals(e.Name, "ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
    }

    protected override int EntryCount => _entries.Count;

    protected override byte[] ReadEntry(int index)
    {
        var e = _entries[index];
        lock (_zip)
        {
            using var s = e.Open();
            using var ms = new MemoryStream((int)Math.Min(Math.Max(e.Length, 0), int.MaxValue));
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    public override string? ReadComicInfoXml()
    {
        if (_info == null) return null;
        try { lock (_zip) { using var s = _info.Open(); return ReadText(s); } }
        catch { return null; }
    }

    public override void Dispose() { lock (_zip) _zip.Dispose(); }
}

/// <summary>Finds the page images of an image-based EPUB by walking the spine.</summary>
static class EpubOrder
{
    static readonly Regex ImgRef = new(
        @"(?:src|href)\s*=\s*[""']([^""']+\.(?:jpe?g|png|gif|webp|bmp))(?:\?[^""']*)?[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<ZipArchiveEntry>? TryOrder(ZipArchive zip)
    {
        try
        {
            var container = zip.GetEntry("META-INF/container.xml");
            if (container == null) return null;
            string containerXml; using (var s = container.Open()) containerXml = new StreamReader(s).ReadToEnd();
            var opfPath = System.Xml.Linq.XDocument.Parse(containerXml.TrimStart('\uFEFF')).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
            if (opfPath == null) return null;
            var opfEntry = zip.GetEntry(opfPath); if (opfEntry == null) return null;
            string opfXml; using (var s = opfEntry.Open()) opfXml = new StreamReader(s).ReadToEnd();
            var opf = System.Xml.Linq.XDocument.Parse(opfXml.TrimStart('\uFEFF'));
            var baseDir = opfPath.Contains('/') ? opfPath[..opfPath.LastIndexOf('/')] : "";

            var manifest = opf.Descendants().Where(e => e.Name.LocalName == "item")
                .ToDictionary(e => e.Attribute("id")?.Value ?? "", e => e.Attribute("href")?.Value ?? "", StringComparer.Ordinal);
            var result = new List<ZipArchiveEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddImage(string fullPath)
            {
                var e = zip.GetEntry(fullPath) ?? zip.Entries.FirstOrDefault(x => x.FullName.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
                if (e != null && e.Length > 0 && seen.Add(e.FullName)) result.Add(e);
            }

            foreach (var itemref in opf.Descendants().Where(e => e.Name.LocalName == "itemref"))
            {
                var id = itemref.Attribute("idref")?.Value;
                if (id == null || !manifest.TryGetValue(id, out var href) || string.IsNullOrEmpty(href)) continue;
                var docPath = Resolve(baseDir, href);
                if (Formats.IsImage(docPath)) { AddImage(docPath); continue; }
                var docEntry = zip.GetEntry(docPath); if (docEntry == null) continue;
                string html; using (var s = docEntry.Open()) html = new StreamReader(s).ReadToEnd();
                var docDir = docPath.Contains('/') ? docPath[..docPath.LastIndexOf('/')] : "";
                foreach (Match m in ImgRef.Matches(html)) AddImage(Resolve(docDir, m.Groups[1].Value));
            }
            return result.Count > 0 ? result : null;
        }
        catch { return null; }
    }

    static string Resolve(string baseDir, string href)
    {
        href = Uri.UnescapeDataString(href.Split('#')[0]);
        var parts = new List<string>();
        foreach (var seg in (baseDir.Length > 0 ? baseDir + "/" + href : href).Split('/'))
        {
            if (seg == "" || seg == ".") continue;
            if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else parts.Add(seg);
        }
        return string.Join('/', parts);
    }
}

/// <summary>CBT / TAR via SharpCompress.</summary>
public sealed class TarPageSource : ArchivePageSource
{
    readonly TarArchive _archive;
    readonly List<SharpCompress.Archives.IArchiveEntry> _entries;
    readonly SharpCompress.Archives.IArchiveEntry? _info;

    public TarPageSource(string path)
    {
        _archive = TarArchive.Open(path);
        _entries = _archive.Entries
            .Where(e => !e.IsDirectory && e.Key != null && Formats.IsImage(e.Key) && !IsJunk(e.Key))
            .OrderBy(e => e.Key!, NaturalComparer.Instance)
            .ToList();
        _info = _archive.Entries.FirstOrDefault(e => !e.IsDirectory && e.Key != null &&
            e.Key.EndsWith("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
    }

    protected override int EntryCount => _entries.Count;

    protected override byte[] ReadEntry(int index)
    {
        lock (_archive)
        {
            using var s = _entries[index].OpenEntryStream();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    public override string? ReadComicInfoXml()
    {
        if (_info == null) return null;
        try { lock (_archive) { using var s = _info.OpenEntryStream(); return ReadText(s); } }
        catch { return null; }
    }

    public override void Dispose() { lock (_archive) _archive.Dispose(); }
}

/// <summary>A single image file opened directly (JPEG, PNG, GIF, BMP, WEBP).</summary>
public sealed class ImageFileSource : ArchivePageSource
{
    readonly string _path;
    public ImageFileSource(string path) { _path = path; }
    protected override int EntryCount => 1;
    protected override byte[] ReadEntry(int index) => File.ReadAllBytes(_path);
    public override void Dispose() { }
}
