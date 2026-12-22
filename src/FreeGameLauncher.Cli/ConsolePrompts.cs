using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;

sealed class ConsolePrompts : ILaunchPrompts
{
    static bool Yes(string q) { Console.Write($"{q} [y/N] "); return Console.ReadLine()?.Trim().ToLowerInvariant() == "y"; }

    public Task<string?> ChooseAccountAsync(Game game, IReadOnlyList<Account> accounts)
    {
        Console.WriteLine($"Which Steam account owns {game.Title}?");
        for (var i = 0; i < accounts.Count; i++) Console.WriteLine($"  {i + 1}. {accounts[i].Name} ({accounts[i].LoginName})");
        Console.Write("Number (empty to cancel): ");
        return Task.FromResult(int.TryParse(Console.ReadLine(), out var n) && n >= 1 && n <= accounts.Count ? accounts[n - 1].SourceAccountId : null);
    }

    public Task<bool> ConfirmSwitchAsync(Game game, Account target) => Task.FromResult(Yes($"Switch Steam to {target.Name}?"));
    public Task<bool> ConfirmForceCloseSteamAsync() => Task.FromResult(Yes("Steam did not close in 30 seconds. Force it to close?"));
    public Task<bool> AskCloseRunningGameAsync() => Task.FromResult(Yes("A Steam game is running. Close it, then answer y to try again."));
}
