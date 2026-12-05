using PanelApp.Core.Models;

namespace PanelApp.Core;

public static class SpreadBuilder
{
    /// <summary>
    /// Groups pages into spreads. Single/Scroll: one page each. Dual: pairs, with the cover
    /// optionally alone (coverAlone) and wide (already-a-spread) pages always alone.
    /// </summary>
    public static List<int[]> Build(int pageCount, PageLayout layout, bool coverAlone, Func<int, bool> isWide)
    {
        var list = new List<int[]>();
        if (layout != PageLayout.Dual)
        {
            for (int i = 0; i < pageCount; i++) list.Add(new[] { i });
            return list;
        }
        int p = 0;
        if (coverAlone && pageCount > 0) { list.Add(new[] { 0 }); p = 1; }
        while (p < pageCount)
        {
            if (isWide(p) || p == pageCount - 1 || isWide(p + 1)) { list.Add(new[] { p }); p++; }
            else { list.Add(new[] { p, p + 1 }); p += 2; }
        }
        return list;
    }

    public static int IndexOfPage(IReadOnlyList<int[]> spreads, int page)
    {
        for (int i = 0; i < spreads.Count; i++)
            if (Array.IndexOf(spreads[i], page) >= 0) return i;
        return Math.Max(0, spreads.Count - 1);
    }
}
