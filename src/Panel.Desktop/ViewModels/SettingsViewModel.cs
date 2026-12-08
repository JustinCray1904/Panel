using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PanelApp.Core;
using PanelApp.Core.Models;

namespace PanelApp.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    readonly MainViewModel _main;
    bool _loading;

    [ObservableProperty] private bool _onlineEnabled;
    [ObservableProperty] private bool _autoOnline;
    [ObservableProperty] private bool _pageAnimation;
    [ObservableProperty] private bool _cleanTitles = true;
    [ObservableProperty] private bool _softwareRendering;
    [ObservableProperty] private int _coverSizeIndex = 1;

    static readonly double[] CoverSizes = { 150, 185, 220, 260 };
    public bool IsCover0 => CoverSizeIndex == 0;
    public bool IsCover1 => CoverSizeIndex == 1;
    public bool IsCover2 => CoverSizeIndex == 2;
    public bool IsCover3 => CoverSizeIndex == 3;
    [ObservableProperty] private bool _showOfflineNotice = true;

    public ObservableCollection<SourceInfo> Sources { get; } = new();
    public bool HasSources => Sources.Count > 0;
    public string DataFolder => AppPaths.DataDir;
    /// <summary>Plain-text summary for bug reports.</summary>
    public string SystemInfo =>
        $"Panel {AppVersion}\n" +
        $"OS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n" +
        $".NET: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}\n" +
        $"Rendering: {(RenderingPrefs.SoftwareRequested ? "software (compatibility mode)" : "graphics card")}\n" +
        $"Comics in library: {_main.Store.AllComics.Count()}\n" +
        $"Data folder: {AppPaths.DataDir}";
    public string AppVersion => typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    public string PlatformText => OsText + "  ·  " + RuntimeText;
    public string OsText => System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    public string RuntimeText => System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    public string VersionText => "Panel " + (typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        Sources.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSources));
        Refresh();
        main.Store.Changed += () => Dispatcher.UIThread.Post(Refresh);   // folder list stays current after adding / rescanning
    }

    public void Refresh()
    {
        _loading = true;
        var s = _main.Store.Settings;
        CleanTitles = s.CleanTitles;
        SoftwareRendering = RenderingPrefs.SoftwareRequested;
        var size = s.ThumbSize; int best = 0;
        for (int i = 1; i < CoverSizes.Length; i++) if (Math.Abs(CoverSizes[i] - size) < Math.Abs(CoverSizes[best] - size)) best = i;
        CoverSizeIndex = best;
        OnlineEnabled = s.OnlineEnabled; AutoOnline = s.AutoOnline; PageAnimation = s.PageAnimation;
        ShowOfflineNotice = !s.OfflineNoticeHidden;
        Sources.Clear();
        foreach (var src in _main.Store.Sources) Sources.Add(src);
        _loading = false;
    }

    partial void OnOnlineEnabledChanged(bool value)
    {
        if (_loading) return;
        _main.Store.Settings.OnlineEnabled = value;
        _main.Store.RefreshTitles();
        _main.Library.Rebuild();
    }
    partial void OnCoverSizeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsCover0)); OnPropertyChanged(nameof(IsCover1)); OnPropertyChanged(nameof(IsCover2)); OnPropertyChanged(nameof(IsCover3));
        if (_loading) return;
        _main.Library.ThumbSize = CoverSizes[value];
        _main.Store.Settings.ThumbSize = CoverSizes[value];
    }

    [RelayCommand]
    private void SetCoverSize(string? index)
    {
        if (int.TryParse(index, out var i)) CoverSizeIndex = Math.Clamp(i, 0, CoverSizes.Length - 1);
    }

    partial void OnSoftwareRenderingChanged(bool value)
    {
        if (_loading) return;
        RenderingPrefs.Set(value);
        _ = _main.ShowPromptAsync(Prompts.Info("Restart Panel to apply",
            value ? "Compatibility mode draws with your CPU instead of your graphics card. Close and reopen Panel to switch."
                  : "Panel will use your graphics card again the next time it starts.", "OK", false, 10));
    }

    partial void OnCleanTitlesChanged(bool value)
    {
        if (_loading) return;
        _main.Store.Settings.CleanTitles = value;
        _main.Store.RefreshTitles();
        _main.Library.Rebuild();
    }
    partial void OnAutoOnlineChanged(bool value) { if (!_loading) _main.Store.Settings.AutoOnline = value; }
    partial void OnPageAnimationChanged(bool value) { if (!_loading) { _main.Store.Settings.PageAnimation = value; _main.Reader.PageAnimation = value; } }
    partial void OnShowOfflineNoticeChanged(bool value) { if (!_loading) _main.Store.Settings.OfflineNoticeHidden = !value; }

    [RelayCommand] private void Close() => _main.IsSettingsOpen = false;

    [RelayCommand] private void AddFolder() => _main.Library.AddFolderCommand.Execute(null);

    [RelayCommand]
    private async Task RestoreHidden()
    {
        int n = _main.Store.ClearExcluded();
        await _main.ShowPromptAsync(Prompts.Info(n == 0 ? "Nothing was hidden" : "Hidden comics restored",
            n == 0 ? "You haven't removed anything from the library." : $"{n} comic(s) will reappear after a rescan.", "OK", false, 5));
        if (n > 0) await _main.Library.RescanAsync();
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.LogDir) { UseShellExecute = true }); }
        catch { }
    }

    [RelayCommand] private void OpenDataFolder() => _main.Platform.RevealInFileManager(AppPaths.DbPath);

    [RelayCommand]
    private async Task ClearCoverCache()
    {
        var r = await _main.ShowPromptAsync(Prompts.Confirm("Clear the cover cache?",
            "Covers are rebuilt automatically the next time you browse. Your comics and progress aren't affected.", "Clear cache", "Cancel", danger: false));
        if (r.ButtonId != "ok") return;
        try { foreach (var f in Directory.EnumerateFiles(AppPaths.ThumbDir)) { try { File.Delete(f); } catch { } } } catch { }
        _main.Covers.ClearAll();
        _main.Library.Rebuild();
    }

    [RelayCommand]
    private async Task RemoveSource(SourceInfo? src)
    {
        if (src == null) return;
        var r = await _main.ShowPromptAsync(Prompts.Confirm("Remove this folder?",
            $"\"{src.Path}\" will disappear from Panel. Your files are not touched, and reading progress is kept in case you add it back.",
            "Remove", "Cancel", danger: true));
        if (r.ButtonId != "ok") return;
        _main.Store.RemoveSource(src.Id);
        Refresh();
        _main.Library.RefreshAll();
    }

    [RelayCommand]
    private async Task RescanAll()
    {
        await _main.Library.RescanAsync();
        Refresh();
    }
}
