using System.IO.Compression;
using PanelApp.Core;
using PanelApp.Core.Models;
using PanelApp.Core.Pages;
using SkiaSharp;
using Xunit;

namespace PanelApp.Tests;

public class CoreTests
{
    [Fact]
    public void NaturalSort_PutsTwoBeforeTen()
    {
        var list = new[] { "10.jpg", "2.jpg", "1.jpg", "02b.jpg" };
        Array.Sort(list, NaturalComparer.Instance);
        Assert.Equal(new[] { "1.jpg", "2.jpg", "02b.jpg", "10.jpg" }, list);
    }

    [Fact]
    public void TitleResolver_FollowsPriorityOrder()
    {
        Assert.Equal("Mine", TitleResolver.Resolve("Mine", "Online", "Meta", "File"));
        Assert.Equal("Online", TitleResolver.Resolve(null, "Online", "Meta", "File"));
        Assert.Equal("Meta", TitleResolver.Resolve(null, null, "Meta", "File"));
        Assert.Equal("File", TitleResolver.Resolve(null, null, null, "File"));
    }

    [Fact]
    public void ComicInfo_ComposesTitleAndDetectsManga()
    {
        var xml = "<ComicInfo><Series>Dragon</Series><Number>5</Number><Title>Rise</Title><Manga>YesAndRightToLeft</Manga></ComicInfo>";
        var info = ComicInfoParser.Parse(xml);
        Assert.NotNull(info);
        Assert.True(info!.IsMangaRtl);
        Assert.Equal("Dragon #5 – Rise", ComicInfoParser.Compose(info));
        Assert.Null(ComicInfoParser.Parse("not xml"));
    }

    [Fact]
    public void FileNameCleaner_StripsReleaseTags()
    {
        Assert.Equal("Jujutsu Kaisen v14", FileNameCleaner.Clean("Jujutsu_Kaisen_v14_(2022)_(Digital)_(Group)"));
    }

    [Theory]
    [InlineData("Overgeared (Team Argo) #228 – Chapter 228", "Overgeared", "Chapter 228")]
    [InlineData("Jujutsu Kaisen v14", "Jujutsu Kaisen", "Vol. 14")]
    [InlineData("Summer Redo 5", "Summer Redo", "#5")]
    [InlineData("Dragon Ball", "Dragon Ball", null)]
    [InlineData("One Piece - Chapter 1090 [Digital] (Viz)", "One Piece", "Chapter 1090")]
    public void TitleCleaner_StripsNoise(string input, string title, string? issue)
    {
        Assert.Equal(title, TitleCleaner.Clean(input, out var label));
        Assert.Equal(issue, label);
    }

    [Fact]
    public void SpreadBuilder_KeepsCoverAndWidePagesAlone()
    {
        var s = SpreadBuilder.Build(7, PageLayout.Dual, true, i => i == 3);
        Assert.Equal(new[] { 0 }, s[0]);
        Assert.Equal(new[] { 1, 2 }, s[1]);
        Assert.Equal(new[] { 3 }, s[2]);
        Assert.Equal(new[] { 4, 5 }, s[3]);
        Assert.Equal(new[] { 6 }, s[4]);
    }

    [Fact]
    public void Zip_ReadsPagesInNaturalOrder_AndComicInfo()
    {
        var path = Path.Combine(Path.GetTempPath(), "panel-test-" + Guid.NewGuid() + ".cbz");
        try
        {
            using (var fs = File.Create(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var n in new[] { 10, 2, 1, 11, 3 })
                {
                    using var bmp = new SKBitmap(20, 30);
                    bmp.Erase(SKColors.Red);
                    using var data = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100);
                    var e = zip.CreateEntry($"{n}.png");
                    using var es = e.Open();
                    data.SaveTo(es);
                }
                var ci = zip.CreateEntry("ComicInfo.xml");
                using (var w = new StreamWriter(ci.Open())) w.Write("<ComicInfo><Title>Hello</Title></ComicInfo>");
            }
            using var src = PageSourceFactory.Open(path);
            Assert.Equal(5, src.PageCount);
            Assert.Equal((20, 30), src.Probe(0));
            Assert.Equal("Hello", ComicInfoParser.Parse(src.ReadComicInfoXml())?.Title);
            var page = src.Decode(0, 10, false);
            Assert.True(page.Width <= 20 && page.Width > 0);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Formats_RarAndSevenZipAreKnownButUnsupported()
    {
        Assert.True(Formats.IsKnownUnsupported("a.cbr"));
        Assert.True(Formats.IsKnownUnsupported("a.7z"));
        Assert.False(Formats.IsLibraryFile("a.cbr"));
        Assert.True(Formats.IsLibraryFile("a.CBZ"));
    }

    static string MakeZip(string path, params string[] names)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var n in names)
        {
            using var bmp = new SKBitmap(20, 30);
            bmp.Erase(SKColors.Blue);
            using var data = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100);
            using var es = zip.CreateEntry(n).Open();
            data.SaveTo(es);
        }
        return path;
    }

    [Fact]
    public void ZipNamedCbr_IsRecognisedByContentNotExtension()
    {
        var path = Path.Combine(Path.GetTempPath(), "panel-test-" + Guid.NewGuid() + ".cbr");
        try
        {
            MakeZip(path, "1.png", "2.png");
            Assert.Equal(Container.Zip, ContainerSniffer.Sniff(path));
            Assert.True(ContainerSniffer.IsReadableDespiteExtension(path));
            using var src = PageSourceFactory.Open(path);
            Assert.Equal(2, src.PageCount);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ZipPagesWithoutExtensions_AreFoundBySignature()
    {
        var path = Path.Combine(Path.GetTempPath(), "panel-test-" + Guid.NewGuid() + ".zip");
        try
        {
            MakeZip(path, "page01", "page02", "page10");
            using var src = PageSourceFactory.Open(path);
            Assert.Equal(3, src.PageCount);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ZipWithNoImages_ExplainsWhy()
    {
        var path = Path.Combine(Path.GetTempPath(), "panel-test-" + Guid.NewGuid() + ".zip");
        try
        {
            using (var fs = File.Create(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                using (var w = new StreamWriter(zip.CreateEntry("notes.txt").Open())) w.Write("hello");
            using var src = PageSourceFactory.Open(path);
            Assert.Equal(0, src.PageCount);
            Assert.Contains(".txt", src.EmptyReason);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RarMasqueradingAsZip_IsReportedClearly()
    {
        var path = Path.Combine(Path.GetTempPath(), "panel-test-" + Guid.NewGuid() + ".zip");
        try
        {
            File.WriteAllBytes(path, new byte[] { (byte)'R', (byte)'a', (byte)'r', (byte)'!', 0x1A, 0x07, 0x00, 0, 0, 0 });
            var ex = Assert.Throws<NotSupportedException>(() => PageSourceFactory.Open(path));
            Assert.Contains("RAR", ex.Message);
        }
        finally { File.Delete(path); }
    }
}
