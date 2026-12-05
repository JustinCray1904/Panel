namespace PanelApp.Core.Models;

/// <summary>A folder in the library. Mirrors the real folder structure.</summary>
public sealed class ShelfNode
{
    public long Id;
    public long? ParentId;
    public string Name = "";
    public string Path = "";
    public ShelfNode? Parent;
    public List<ShelfNode> Children { get; } = new();
    public List<ComicRecord> Comics { get; } = new();

    public IEnumerable<ComicRecord> AllComics()
    {
        foreach (var c in Comics) yield return c;
        foreach (var ch in Children)
            foreach (var c in ch.AllComics()) yield return c;
    }

    public int TotalCount => Comics.Count + Children.Sum(c => c.TotalCount);

    public ComicRecord? FirstComic() => Comics.FirstOrDefault(c => !c.IsCorrupt)
        ?? Children.Select(c => c.FirstComic()).FirstOrDefault(c => c != null)
        ?? Comics.FirstOrDefault();

    public IEnumerable<ShelfNode> AncestorsAndSelf()
    {
        var stack = new Stack<ShelfNode>();
        for (var n = this; n != null; n = n.Parent) stack.Push(n);
        return stack;
    }
}
