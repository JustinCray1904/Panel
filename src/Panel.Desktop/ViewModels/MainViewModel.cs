using CommunityToolkit.Mvvm.ComponentModel;
using PanelApp.Core;
using PanelApp.Core.Library;
using PanelApp.Core.Models;
using PanelApp.Core.Pages;
using PanelApp.Desktop.Services;

namespace PanelApp.Desktop.ViewModels;

/// <summary>
/// The single-window shell. Library, reader, settings and prompts are all views inside one window.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    public LibraryStore Store { get; }
    public ThumbnailService Thumbs { get; }
    public CoverCache Covers { get; }
    public IPlatformService Platform { get; }
    public LibraryViewModel Library { get; }
    public ReaderViewModel Reader { get; }
    public SettingsViewModel SettingsVm { get; }

    [ObservableProperty] private bool _isReaderOpen;
    [ObservableProperty] private bool _isSettingsOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrompt))]
    private PromptViewModel? _prompt;

    public bool HasPrompt => Prompt != null;

    public Func<Task<string?>>? PickFolder { get; set; }
    public Func<Task<string?>>? PickFile { get; set; }

    readonly SemaphoreSlim _promptGate = new(1, 1);

    public MainViewModel()
    {
        Store = new LibraryStore(AppPaths.DbPath);
        Thumbs = new ThumbnailService();
        Covers = new CoverCache(Thumbs);
        Platform = new PlatformService();
        Library = new LibraryViewModel(this);
        Reader = new ReaderViewModel(this);
        SettingsVm = new SettingsViewModel(this);
        CrashLog.EmergencyFlush = () => Reader.Flush();
        Library.Start();
    }

    // ------------------------------------------------------------------ prompts
    public async Task<PromptResult> ShowPromptAsync(PromptViewModel p)
    {
        await _promptGate.WaitAsync();
        try
        {
            Prompt = p;
            if (p.AutoDismissSeconds > 0) _ = AutoDismissAsync(p);
            var result = await p.Tcs.Task;
            Prompt = null;
            return result;
        }
        finally { _promptGate.Release(); }
    }

    static async Task AutoDismissAsync(PromptViewModel p)
    {
        await Task.Delay(p.AutoDismissSeconds * 1000);
        p.Finish(p.CancelButton);
    }

    // ------------------------------------------------------------------ opening things
    public async Task OpenComicAsync(ComicRecord c, int? page = null)
    {
        if (c.IsCorrupt)
        {
            await ShowPromptAsync(Prompts.Corrupt(c.FullDisplay, c.Error ?? "The file could not be read."));
            return;
        }
        if (!File.Exists(c.Path))
        {
            await ShowPromptAsync(Prompts.Info("File not found", $"\"{c.FileName}\" is no longer where Panel last saw it. " +
                "If you moved it, Panel will pick it up again on the next scan and keep your progress.", "OK", true));
            return;
        }
        IsSettingsOpen = false;
        if (await Reader.OpenAsync(c, page)) IsReaderOpen = true;
    }

    /// <summary>Opens a file or imports a folder (drag-and-drop, command line, "Open file").</summary>
    public async Task OpenPathAsync(string path)
    {
        if (Directory.Exists(path)) { await Library.AddFolderAsync(path); return; }
        if (Formats.IsKnownUnsupported(path) && !ContainerSniffer.IsReadableDespiteExtension(path))
        { _ = ShowPromptAsync(Prompts.Unsupported(Path.GetFileName(path))); return; }
        if (!Formats.IsOpenable(path) && !ContainerSniffer.IsReadableDespiteExtension(path))
        {
            _ = ShowPromptAsync(Prompts.Info("Can't open that file", $"\"{Path.GetFileName(path)}\" isn't a comic format Panel knows.", "OK", false, 8));
            return;
        }
        if (!File.Exists(path)) return;
        await OpenComicAsync(Store.CreateTemporary(path));
    }

    public void CloseReader()
    {
        Reader.Close();
        IsReaderOpen = false;
        Library.OnReaderClosed();
    }

    public void Shutdown()
    {
        try { Reader.Close(); } catch { }
        try { Library.SaveUiSettings(); } catch { }
        try { Store.Dispose(); } catch { }
    }
}
