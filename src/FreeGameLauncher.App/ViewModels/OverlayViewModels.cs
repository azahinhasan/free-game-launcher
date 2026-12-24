using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FreeGameLauncher.App.ViewModels;

public enum ButtonKind { Secondary, Primary, Danger }

/// <summary>A button in a dialog, the launch panel or a row. Result is what a dialog returns when it is pressed.</summary>
public sealed record DialogButton(string Label, object? Result = null, ButtonKind Kind = ButtonKind.Secondary, Action? Run = null)
{
    public bool IsPrimary => Kind == ButtonKind.Primary;
    public bool IsDanger => Kind == ButtonKind.Danger;
}

/// <summary>A row with its own button, e.g. one Steam account in "Which account owns…?".</summary>
public sealed record DialogChoice(string Title, string Detail, DialogButton Button);

/// <summary>A big button in a grid, e.g. one launcher in "Add an account". Pressing it returns Result.</summary>
public sealed record DialogTile(string Badge, string Title, string Detail, object Result);

/// <summary>
/// A question drawn inside the main window (no extra windows). Await <see cref="Result"/>; null means cancelled.
/// </summary>
public sealed partial class DialogViewModel : ObservableObject
{
    readonly TaskCompletionSource<object?> done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public required string Title { get; init; }
    public string? Text { get; init; }
    public string? Text2 { get; init; }
    public IReadOnlyList<DialogChoice> Choices { get; init; } = [];
    public IReadOnlyList<DialogTile> Tiles { get; init; } = [];
    public IReadOnlyList<DialogButton> Buttons { get; init; } = [];
    /// <summary>Not null: show a text box. Its value is returned by buttons whose Result is <see cref="InputResult"/>.</summary>
    public string? InputLabel { get; init; }
    /// <summary>True: the text box records a key combination instead of text.</summary>
    public bool CapturesKeys { get; init; }
    [ObservableProperty] public partial string Input { get; set; } = "";

    public static readonly object InputResult = new();
    public Task<object?> Result => done.Task;
    public bool HasInput => InputLabel is not null;

    [RelayCommand]
    void PressTile(DialogTile? t) { if (t is not null) done.TrySetResult(t.Result); }

    [RelayCommand]
    void Press(DialogButton? b)
    {
        if (b is null) return;
        b.Run?.Invoke();
        done.TrySetResult(ReferenceEquals(b.Result, InputResult) ? Input.Trim() : b.Result);
    }

    [RelayCommand]
    public void Cancel() => done.TrySetResult(null);
}

/// <summary>A short message at the bottom centre, optionally with Undo. Goes away after 6 seconds unless held.</summary>
public sealed partial class ToastViewModel : ObservableObject
{
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial bool IsVisible { get; set; }
    [ObservableProperty] public partial bool CanUndo { get; set; }
    Func<Task>? undo;
    int version;
    bool held, expired;

    public void Show(string text, Func<Task>? undoAction = null)
    {
        Text = text;
        undo = undoAction;
        CanUndo = undoAction is not null;
        IsVisible = true;
        expired = false;
        var v = ++version;
        _ = Task.Delay(TimeSpan.FromSeconds(6)).ContinueWith(_ =>
        {
            if (v != version) return;
            expired = true;
            if (!held) IsVisible = false;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The mouse or keyboard focus is on the message: keep it.</summary>
    public void SetHeld(bool value)
    {
        held = value;
        if (!held && expired) IsVisible = false;
    }

    [RelayCommand]
    async Task UndoAsync()
    {
        IsVisible = false;
        if (undo is { } u) { undo = null; await u(); }
    }

    [RelayCommand]
    void Close() => IsVisible = false;
}

public enum StepState { Todo, Current, Done }

public sealed record LaunchStep(string Text, StepState State)
{
    public bool IsDone => State == StepState.Done;
    public bool IsCurrent => State == StepState.Current;
    public string Mark => State switch { StepState.Done => "\u2713", StepState.Current => "\u25CF", _ => "\u25CB" };
}

/// <summary>What the launch panel shows. It only displays a state; the launcher decides the next step.</summary>
public sealed partial class LaunchPanelViewModel : ObservableObject
{
    [ObservableProperty] public partial bool IsVisible { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string? Text { get; set; }
    [ObservableProperty] public partial bool IsProblem { get; set; }
    public ObservableCollection<LaunchStep> Steps { get; } = [];
    public ObservableCollection<DialogButton> Buttons { get; } = [];
    int version;

    public void Show(string title, string? text, IEnumerable<LaunchStep>? steps, IEnumerable<DialogButton> buttons, bool problem, TimeSpan? autoClose = null)
    {
        Title = title;
        Text = text;
        IsProblem = problem;
        Steps.Clear();
        foreach (var s in steps ?? []) Steps.Add(s);
        Buttons.Clear();
        foreach (var b in buttons) Buttons.Add(b);
        IsVisible = true;
        var v = ++version;
        if (autoClose is { } after)
            _ = Task.Delay(after).ContinueWith(_ => { if (v == version) IsVisible = false; }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void Hide()
    {
        version++;
        IsVisible = false;
    }

    [RelayCommand]
    void Press(DialogButton? b) => b?.Run?.Invoke();
}
