using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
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

    protected static string DescribeExtensions(IEnumerable<string> names)
    {
        var groups = names.Select(n => Path.GetExtension(n).ToLowerInvariant())
            .Select(e => e.Length == 0 ? "(no extension)" : e)
            .GroupBy(e => e).OrderByDescending(g => g.Count()).Take(4).Select(g => g.Key);
        return string.Join(", ", groups);
    }
}

/// <summary>CBZ / ZIP, and EPUB (images only, in reading order).</summary>
public sealed class ZipPageSource : ArchivePageSource
{
    readonly string _path;
    readonly ZipArchive _zip;
    readonly List<ZipArchiveEntry> _entries;
    readonly ZipArchiveEntry? _info;
    readonly object _fallbackLock = new();
    SharpCompress.Archives.Zip.ZipArchive? _fallback;
    string? _emptyReason;

    public ZipPageSource(string path, bool epub = false)
    {
        _path = path;
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try { _zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false); }
        catch { fs.Dispose(); throw; }

        var all = _zip.Entries.Where(e => e.Length > 0 && !IsJunk(e.FullName)).ToList();
        List<ZipArchiveEntry>? ordered = epub ? EpubOrder.TryOrder(_zip) : null;
        _entries = ordered ?? all.Where(e => Formats.IsImage(e.FullName))
                                 .OrderBy(e => e.FullName, NaturalComparer.Instance).ToList();

        if (_entries.Count == 0 && all.Count > 0)
        {
            // Pages with no (or an odd) extension: recognise them by their first bytes instead.
            var sniffed = new List<ZipArchiveEntry>();
            foreach (var e in all.Take(4000)) if (LooksLikeImage(e)) sniffed.Add(e);
            _entries = sniffed.OrderBy(e => e.FullName, NaturalComparer.Instance).ToList();
            if (_entries.Count == 0)
                _emptyReason = $"The archive holds {all.Count} file(s) but none are images Panel can read (found: {DescribeExtensions(all.Select(e => e.FullName))}).";
        }
        else if (all.Count == 0) _emptyReason = "The archive is empty.";

        _info = _zip.Entries.FirstOrDefault(e => string.Equals(e.Name, "ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
    }

    static bool LooksLikeImage(ZipArchiveEntry e)
    {
        try
        {
            using var s = e.Open();
            var b = new byte[16];
            int n = s.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
            return ContainerSniffer.IsImageHeader(b, n);
        }
        catch { return false; }
    }

    protected override int EntryCount => _entries.Count;
    public override string? EmptyReason => _emptyReason;

    protected override byte[] ReadEntry(int index)
    {
        var e = _entries[index];
        try
        {
            lock (_zip)
            {
                using var s = e.Open();
                using var ms = new MemoryStream((int)Math.Min(Math.Max(e.Length, 0), int.MaxValue));
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or IOException)
        {
            // Compression method the built-in reader doesn't know (LZMA, PPMd, Deflate64...): let SharpCompress try.
            return ReadViaSharpCompress(e.FullName, ex);
        }
    }

    byte[] ReadViaSharpCompress(string key, Exception original)
    {
        try
        {
            lock (_fallbackLock)
            {
                _fallback ??= SharpCompress.Archives.Zip.ZipArchive.Open(_path);
                string Norm(string? k) => (k ?? "").Replace('\\', '/');
                var entry = _fallback.Entries.FirstOrDefault(x => string.Equals(Norm(x.Key), Norm(key), StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw original;
                using var s = entry.OpenEntryStream();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }
        catch { throw original; }
    }

    public override string? ReadComicInfoXml()
    {
        if (_info == null) return null;
        try { lock (_zip) { using var s = _info.Open(); return ReadText(s); } }
        catch { return null; }
    }

    public override void Dispose()
    {
        lock (_zip) _zip.Dispose();
        lock (_fallbackLock) { _fallback?.Dispose(); _fallback = null; }
    }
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

/// <summary>CBT / TAR, and ZIPs the built-in reader couldn't handle, via SharpCompress.</summary>
public sealed class SharpArchivePageSource : ArchivePageSource
{
    readonly IArchive _archive;
    readonly List<IArchiveEntry> _entries;
    readonly IArchiveEntry? _info;
    readonly string? _emptyReason;

    public SharpArchivePageSource(string path, bool zip)
    {
        _archive = zip ? (IArchive)SharpCompress.Archives.Zip.ZipArchive.Open(path) : TarArchive.Open(path);
        var files = _archive.Entries.Where(e => !e.IsDirectory && e.Key != null && !IsJunk(e.Key)).ToList();
        _entries = files.Where(e => Formats.IsImage(e.Key!)).OrderBy(e => e.Key!, NaturalComparer.Instance).ToList();
        if (_entries.Count == 0)
            _emptyReason = files.Count == 0 ? "The archive is empty."
                : $"The archive holds {files.Count} file(s) but none are images Panel can read (found: {DescribeExtensions(files.Select(f => f.Key!))}).";
        _info = files.FirstOrDefault(e => e.Key!.EndsWith("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
    }

    protected override int EntryCount => _entries.Count;
    public override string? EmptyReason => _emptyReason;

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
