using System.Windows;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;

namespace FreeGameLauncher.App.Services;

/// <summary>Launcher questions, asked inside the main window: account choice as a dialog, Steam questions in the launch panel.</summary>
public sealed class DialogPrompts(Func<MainViewModel> shell) : ILaunchPrompts
{
    static Task<T> OnUi<T>(Func<Task<T>> f) => Application.Current.Dispatcher.InvokeAsync(f).Task.Unwrap();

    public Task<string?> ChooseAccountAsync(Game game, IReadOnlyList<Account> accounts) =>
        OnUi(() => shell().ChooseAccountAsync($"Which account owns {game.Title}?",
            "Your choice is saved for next time. You can change it in the game's details.", accounts));

    public Task<bool> ConfirmSwitchAsync(Game game, Account target) =>
        OnUi(() => shell().ConfirmAsync($"Switch {Core.SourceIds.DisplayName(target.Source)} to {target.Name}?",
            $"{Core.SourceIds.DisplayName(target.Source)} closes and starts again with {target.Name}, then {game.Title} starts.", "Switch and play"));

    public Task<bool> ConfirmForceCloseSteamAsync() =>
        OnUi(() => shell().AskInPanelAsync("Steam is still open", "It may be saving to the cloud. Wait, or force it to close.", "Wait", "Force close"));

    public Task<bool> AskCloseRunningGameAsync() =>
        OnUi(() => shell().AskInPanelAsync("A game is already running",
            $"Close {shell().RunningSteamGameTitle() ?? "it"} first. Switching account restarts Steam, and that could lose your progress.",
            "Cancel", "I closed it, continue"));
}
