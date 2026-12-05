using System.Collections.ObjectModel;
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
    public string DataFolder => AppPaths.DataDir;
    public string VersionText => "Panel " + (typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        Refresh();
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
