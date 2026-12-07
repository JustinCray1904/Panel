namespace PanelApp.Core.Models;

public sealed class BookmarkRecord
{
    public long Id;
    public string FileHash = "";
    public int Page;
    public string Label = "";
    public DateTime CreatedUtc;
    public string Display => $"{Label}  ·  p. {Page + 1}";
}

public sealed class SeriesSettings
{
    public string ShelfPath = "";
    public int? Direction;
    public int? Fit;
    public int? Layout;
    public bool? CoverOffset;
    public bool? AutoCrop;
}

public sealed class SourceInfo
{
    public long Id { get; set; }
    public string Path { get; set; } = "";
    public bool Exists => Directory.Exists(Path);
    public string StatusText => Exists ? "" : "Not found (is the drive connected?)";
}

public sealed class ScanResult
{
    public int Added, Updated, Removed, Corrupt, Unsupported;
    public bool SourceMissing;
}
