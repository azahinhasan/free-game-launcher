using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>A Steam account found during first run, with Rename.</summary>
public sealed record AccountRow(string Title, string Detail, bool IsActive, bool CanSwitch, IRelayCommand? Switch, string? SwitchName = null);

/// <summary>A launcher on step 1 of the first run.</summary>
public sealed partial class SetupLauncher(string id, string name, bool found, string status) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public bool Found { get; } = found;
    [ObservableProperty] public partial string Status { get; set; } = status;
    [ObservableProperty] public partial bool On { get; set; } = found;
}

/// <summary>First run in three steps: launchers, Steam accounts, ready. Scanning starts in the background at step 1.</summary>
public sealed partial class SetupViewModel : ObservableObject
{
    readonly MainViewModel shell;
    Task? firstSync;

    public SetupViewModel(MainViewModel shell)
    {
        this.shell = shell;
        _ = LoadAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(StepText))]
    public partial int Step { get; set; } = 1;

    public bool IsStep1 => Step == 1;
    public bool IsStep2 => Step == 2;
    public bool IsStep3 => Step == 3;
    public string StepText => $"Step {Step} of 3";

    public ObservableCollection<SetupLauncher> Launchers { get; } = [];
    public ObservableCollection<AccountRow> Accounts { get; } = [];
    public ObservableCollection<GameTileViewModel> Preview { get; } = [];
    [ObservableProperty] public partial string ReadyText { get; set; } = "Looking for games…";
    [ObservableProperty] public partial bool Busy { get; set; }

    async Task LoadAsync()
    {
        var steamAccounts = SteamAccounts.Read(shell.Sync.Steam.LoginUsersFile).Count;
        foreach (var s in shell.Sync.AllSources().Where(s => s.Id != SourceIds.Folder))
        {
            var st = await s.DetectAsync(default);
            var status = !st.Installed ? "Not found on this PC"
                : s.Id == SourceIds.Steam && steamAccounts > 0 ? $"Found \u00B7 {steamAccounts} {(steamAccounts == 1 ? "account" : "accounts")}" : "Found";
            Launchers.Add(new SetupLauncher(s.Id, SourceIds.DisplayName(s.Id), st.Installed, status));
        }
        // Scan now, while the user reads; the choices on this page are applied after.
        firstSync = shell.SyncAsync(null);
    }

    void SaveChoices()
    {
        // Only remember a choice the user could make: a launcher not found stays automatic, so installing it later works.
        foreach (var l in Launchers) shell.Settings.Source(l.Id).Enabled = l.Found ? (l.On ? null : false) : null;
        shell.SettingsStore.Save();
    }

    [RelayCommand]
    async Task ContinueAsync()
    {
        if (Step == 1)
        {
            SaveChoices();
            Step = 2;
            await WaitForSyncAsync();
            FillAccounts();
        }
        else if (Step == 2)
        {
            Step = 3;
            await WaitForSyncAsync();
            var shown = shell.Listed.Where(t => !t.Game.Hidden && t.Game.Installed).ToList();
            ReadyText = shown.Count == 0
                ? "No games were found yet. Install a game in a launcher, or add any game by choosing its .exe file."
                : $"{shown.Count} {(shown.Count == 1 ? "game" : "games")} found. You can add any other game by choosing its .exe file.";
            Preview.Clear();
            foreach (var t in shown.OrderByDescending(t => t.Game.LastPlayed ?? DateTime.MinValue).Take(5)) Preview.Add(t);
        }
    }

    async Task WaitForSyncAsync()
    {
        Busy = true;
        try { if (firstSync is not null) await firstSync; }
        finally { Busy = false; }
    }

    void FillAccounts()
    {
        Accounts.Clear();
        foreach (var a in shell.SteamAccounts)
        {
            var active = SteamInstall.ToAccountId(a.SourceAccountId) == shell.ActiveSteamAccount;
            Accounts.Add(new AccountRow(a.Name, active ? "Signed in now" : "Saved login", active, false,
                new AsyncRelayCommand(async () => { if (await SettingsViewModel.RenameAccountAsync(shell, a)) FillAccounts(); })));
        }
    }

    [RelayCommand]
    async Task CheckAgainAsync()
    {
        firstSync = shell.SyncAsync(SourceIds.Steam);
        await WaitForSyncAsync();
        FillAccounts();
    }

    [RelayCommand]
    void Back() { if (Step > 1) Step--; }

    [RelayCommand]
    void Finish() => shell.FinishSetup();
}
