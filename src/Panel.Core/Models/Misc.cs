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
    public long Id;
    public string Path = "";
    public bool Exists => Directory.Exists(Path);
}

public sealed class ScanResult
{
    public int Added, Updated, Removed, Corrupt, Unsupported;
    public bool SourceMissing;
}
