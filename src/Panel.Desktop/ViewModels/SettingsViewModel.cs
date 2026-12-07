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
    [ObservableProperty] private bool _showOfflineNotice = true;

    public ObservableCollection<SourceInfo> Sources { get; } = new();
    public bool HasSources => Sources.Count > 0;
    public string DataFolder => AppPaths.DataDir;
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
