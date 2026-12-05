using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PanelApp.Core;
using PanelApp.Desktop.ViewModels;

namespace PanelApp.Desktop.Views;

public partial class MainWindow : Window
{
    MainViewModel? VM => DataContext as MainViewModel;
    bool _hooked;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        var vm = VM;
        if (vm == null || _hooked) return;
        _hooked = true;

        vm.PickFolder = async () =>
        {
            var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add a comics folder", AllowMultiple = false });
            return r.Count > 0 ? r[0].Path.LocalPath : null;
        };
        vm.PickFile = async () =>
        {
            var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open a comic",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Comics and images") { Patterns = Formats.OpenPatterns } }
            });
            return r.Count > 0 ? r[0].Path.LocalPath : null;
        };
        vm.Reader.PropertyChanged += OnReaderPropertyChanged;
    }

    void OnReaderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderViewModel.IsFullscreen) && VM != null)
            WindowState = VM.Reader.IsFullscreen ? WindowState.FullScreen : WindowState.Normal;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        VM?.Shutdown();      // flushes reading progress before the window goes away
    }

    // ------------------------------------------------------------------ keyboard
    void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        var vm = VM;
        if (vm == null) return;

        // Custom prompts: Enter = default button, Esc = cancel.
        if (vm.Prompt is { } prompt)
        {
            if (e.Key == Key.Enter) { prompt.Finish(prompt.DefaultButton); e.Handled = true; return; }
            if (e.Key == Key.Escape) { prompt.Finish(prompt.CancelButton); e.Handled = true; return; }
            if (prompt.IsModal) return;
        }
        if (FocusManager?.GetFocusedElement() is TextBox) return;   // typing in a text box

        if (vm.IsSettingsOpen)
        {
            if (e.Key == Key.Escape) { vm.IsSettingsOpen = false; e.Handled = true; }
            return;
        }
        if (vm.IsReaderOpen)
        {
            if (ReaderHost.HandleKey(e)) e.Handled = true;
            return;
        }

        // Library
        if (e.Key == Key.Escape)
        {
            if (!vm.Library.HandleEscape()) LibraryHost.ClearSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            vm.Library.FocusSearch();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ drag & drop
    void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void OnDrop(object? sender, DragEventArgs e)
    {
        try
        {
            var vm = VM;
            var files = e.Data.GetFiles();
            if (vm == null || files == null) return;
            var paths = files.Select(f => f.Path.LocalPath).ToList();
            foreach (var folder in paths.Where(Directory.Exists)) await vm.Library.AddFolderAsync(folder);
            var file = paths.FirstOrDefault(File.Exists);
            if (file != null) await vm.OpenPathAsync(file);
        }
        catch (Exception ex) { CrashLog.Write(ex); }
    }
}
