using System.Windows;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;

namespace FreeGameLauncher.App.Services;

/// <summary>Launcher questions answered with dialogs on the UI thread.</summary>
public sealed class DialogPrompts : ILaunchPrompts
{
    static Task<T> OnUi<T>(Func<T> f) => Application.Current.Dispatcher.InvokeAsync(f).Task;

    public Task<string?> ChooseAccountAsync(Game game, IReadOnlyList<Account> accounts) =>
        OnUi(() => Views.ChooseAccountWindow.Ask(Application.Current.MainWindow,
            $"Which Steam account owns {game.Title}? Your answer is saved for next time.", accounts));

    public Task<bool> ConfirmSwitchAsync(Game game, Account target) =>
        OnUi(() => Dialogs.Confirm($"Switch Steam to {target.Name} to play {game.Title}?\n\nSteam will close and start again."));

    public Task<bool> ConfirmForceCloseSteamAsync() =>
        OnUi(() => Dialogs.Confirm("Steam did not close within 30 seconds. It may still be saving to the cloud.\n\nForce Steam to close?"));

    public Task<bool> AskCloseRunningGameAsync() =>
        OnUi(() => MessageBox.Show(Application.Current.MainWindow!,
            "A Steam game is running. Free Game Launcher never closes games for you.\n\nClose the game, then press OK to try again, or Cancel.",
            "Free Game Launcher", MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK);
}
