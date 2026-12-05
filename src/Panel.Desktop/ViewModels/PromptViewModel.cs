using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PanelApp.Desktop.ViewModels;

public sealed record PromptButton(string Id, string Text, bool IsPrimary = false, bool IsDanger = false);
public sealed record PromptResult(string ButtonId, bool Checked, string Input);

/// <summary>A custom, in-window prompt. Info prompts are non-blocking cards; destructive ones dim the window.</summary>
public sealed partial class PromptViewModel : ObservableObject
{
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public IReadOnlyList<PromptButton> Buttons { get; init; } = Array.Empty<PromptButton>();
    public PromptButton DefaultButton { get; init; } = new("ok", "OK", true);
    public PromptButton CancelButton { get; init; } = new("cancel", "Cancel");
    public bool IsModal { get; init; }
    public bool IsDanger { get; init; }
    public bool ShowCheckbox { get; init; }
    public string CheckboxText { get; init; } = "";
    public bool ShowInput { get; init; }
    public string InputWatermark { get; init; } = "";
    public int AutoDismissSeconds { get; init; }

    [ObservableProperty] private bool _checkboxValue;
    [ObservableProperty] private string _inputText = "";

    public VerticalAlignment CardAlignment => IsModal ? VerticalAlignment.Center : VerticalAlignment.Bottom;
    public IBrush AccentBrush => IsDanger ? new SolidColorBrush(Color.Parse("#C23B2E")) : new SolidColorBrush(Color.Parse("#F1B93A"));
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    internal TaskCompletionSource<PromptResult> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool IsCompleted => Tcs.Task.IsCompleted;

    [RelayCommand]
    private void Complete(PromptButton? button) => Finish(button ?? DefaultButton);

    public void Finish(PromptButton button) =>
        Tcs.TrySetResult(new PromptResult(button.Id, CheckboxValue, InputText ?? ""));
}

/// <summary>Factory methods for every prompt the app shows.</summary>
public static class Prompts
{
    public static PromptViewModel Info(string title, string message, string ok = "OK", bool modal = false, int autoDismiss = 0)
    {
        var okBtn = new PromptButton("ok", ok, true);
        return new PromptViewModel { Title = title, Message = message, Buttons = new[] { okBtn },
            DefaultButton = okBtn, CancelButton = okBtn, IsModal = modal, AutoDismissSeconds = autoDismiss };
    }

    public static PromptViewModel Confirm(string title, string message, string confirm, string cancel = "Cancel",
        bool danger = false, bool modal = true)
    {
        var yes = new PromptButton("ok", confirm, !danger, danger);
        var no = new PromptButton("cancel", cancel, danger);
        return new PromptViewModel { Title = title, Message = message, Buttons = new[] { no, yes },
            DefaultButton = danger ? no : yes, CancelButton = no, IsModal = modal, IsDanger = danger };
    }

    public static PromptViewModel Input(string title, string message, string initial, string okText, string watermark = "")
    {
        var ok = new PromptButton("ok", okText, true);
        var cancel = new PromptButton("cancel", "Cancel");
        return new PromptViewModel { Title = title, Message = message, Buttons = new[] { cancel, ok }, DefaultButton = ok,
            CancelButton = cancel, ShowInput = true, InputText = initial, InputWatermark = watermark, IsModal = true };
    }

    public static PromptViewModel Offline()
    {
        var ok = new PromptButton("ok", "Dismiss", true);
        return new PromptViewModel
        {
            Title = "You're offline",
            Message = "Using local info instead (ComicInfo.xml and file names). Nothing was lost.",
            Buttons = new[] { ok }, DefaultButton = ok, CancelButton = ok,
            ShowCheckbox = true, CheckboxText = "Don't show this again", AutoDismissSeconds = 12
        };
    }

    public static PromptViewModel Unsupported(string fileName)
    {
        var ok = new PromptButton("ok", "OK", true);
        return new PromptViewModel
        {
            Title = "This format isn't supported yet",
            Message = $"\"{fileName}\" is a RAR or 7z archive. Panel currently reads CBZ/ZIP, CBT/TAR, PDF, EPUB and plain images. " +
                      "Converting the file to CBZ (it's just a ZIP) will make it work.",
            Buttons = new[] { ok }, DefaultButton = ok, CancelButton = ok
        };
    }

    public static PromptViewModel Corrupt(string name, string detail)
    {
        var ok = new PromptButton("ok", "OK", true);
        return new PromptViewModel
        {
            Title = "Couldn't open this file",
            Message = $"\"{name}\" looks damaged or isn't a readable comic.\n{detail}",
            Buttons = new[] { ok }, DefaultButton = ok, CancelButton = ok
        };
    }

    public static PromptViewModel NextIssue(string nextTitle)
    {
        var go = new PromptButton("next", "Open next issue", true);
        var stay = new PromptButton("cancel", "Stay here");
        return new PromptViewModel
        {
            Title = "End of issue", Message = $"Up next: {nextTitle}",
            Buttons = new[] { stay, go }, DefaultButton = go, CancelButton = stay, AutoDismissSeconds = 20
        };
    }
}
