using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Accounts;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Core.Sync;
using Microsoft.Win32;

namespace FreeGameLauncher.App.ViewModels;

public enum Tab { Home, Library, Launchers, Deals, Settings }

/// <summary>An entry of the right-click menu. Null Label is a separator.</summary>
public sealed record MenuEntry(string? Label, Func<Task>? Run = null)
{
    public static readonly MenuEntry Separator = new((string?)null);
    public IRelayCommand Command => new AsyncRelayCommand(() => Run?.Invoke() ?? Task.CompletedTask);
}

/// <summary>
/// The shell: which page is shown, the layer above it (details panel, dialogs, launch panel, messages),
/// the library data every page shares, and the actions on games.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    readonly LibraryDb db;
    readonly SyncEngine sync;
    readonly GameLauncher launcher;
    readonly SettingsService settings;
    readonly CoverService covers;
    readonly IRegistry registry;
    readonly IProcesses processes;
    readonly LauncherAccountSet launcherAccounts;

    readonly Dictionary<long, GameTileViewModel> tiles = [];
    List<Game> games = [];
    CancellationTokenSource? launchCts;
    Task<LaunchStatus>? launchTask;
    /// <summary>An account switch (or Add account) started outside a game launch is running. One at a time, and no Play meanwhile:
    /// two would close and start the same launcher and edit its login files together.</summary>
    bool switching;
    TaskCompletionSource<bool>? panelQuestion;
    bool switchedThisLaunch;
    long? launchingId;

    public MainViewModel(LibraryDb db, SyncEngine sync, GameLauncher launcher, SettingsService settings, CoverService covers, IRegistry registry, IProcesses processes, LauncherAccountSet launcherAccounts)
    {
        (this.db, this.sync, this.launcher, this.settings, this.covers, this.registry, this.processes, this.launcherAccounts) = (db, sync, launcher, settings, covers, registry, processes, launcherAccounts);
        Home = new HomeViewModel(this);
        Library = new LibraryViewModel(this);
        Deals = new DealsViewModel(this);
        Launchers = new LaunchersViewModel(this);
        launcher.StatusChanged += st => Application.Current.Dispatcher.Invoke(() => OnLaunchStatus(st));
        settings.Changed += () =>
        {
            SettingsChanged?.Invoke();
            OnPropertyChanged(nameof(ShowDeals));
            if (Page == Home) Home.OnLibraryChanged();
            if (Page == Library) Library.ApplyFilter();
        };
        LibraryChanged += () =>
        {
            if (Page == Home) Home.OnLibraryChanged();
            if (Page == Library) Library.ApplyFilter();
        };
    }

    // ---- services the pages use ----

    public LibraryDb Db => db;
    public SyncEngine Sync => sync;
    public AppSettings Settings => settings.Current;
    public SettingsService SettingsStore => settings;
    public CoverService Covers => covers;
    public IProcesses Processes => processes;
    public event Action? SettingsChanged;
    /// <summary>Raised after the library was reloaded.</summary>
    public event Action? LibraryChanged;

    // ---- pages ----

    public HomeViewModel Home { get; }
    public LibraryViewModel Library { get; }
    public DealsViewModel Deals { get; }
    public LaunchersViewModel Launchers { get; }
    public NoGamesViewModel NoGames { get; } = new();
    SettingsViewModel? settingsPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTabs))]
    public partial object? Page { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHome), nameof(IsLibrary), nameof(IsLaunchers), nameof(IsDeals), nameof(IsSettings))]
    public partial Tab? CurrentTab { get; set; }

    public bool ShowTabs => Page is not SetupViewModel;
    public bool IsHome { get => CurrentTab == Tab.Home; set { if (value) Navigate(Tab.Home); } }
    public bool IsLibrary { get => CurrentTab == Tab.Library; set { if (value) Navigate(Tab.Library); } }
    public bool IsLaunchers { get => CurrentTab == Tab.Launchers; set { if (value) Navigate(Tab.Launchers); } }
    public bool IsDeals { get => CurrentTab == Tab.Deals; set { if (value) Navigate(Tab.Deals); } }
    /// <summary>Settings, "Show the Deals page".</summary>
    public bool ShowDeals => Settings.DealsEnabled;
    public bool IsSettings { get => CurrentTab == Tab.Settings; set { if (value) Navigate(Tab.Settings); } }

    public void Navigate(Tab tab, string? settingsSection = null)
    {
        if (Page is SetupViewModel) return;
        if (tab == Tab.Deals && !ShowDeals) return;
        CurrentTab = tab;
        switch (tab)
        {
            case Tab.Settings:
                settingsPage ??= new SettingsViewModel(this);
                settingsPage.Open(settingsSection);
                Page = settingsPage;
                break;
            case Tab.Home when HasGames:
                Home.OnShown();
                Page = Home;
                break;
            case Tab.Library when HasGames:
                Library.ApplyFilter();
                Page = Library;
                break;
            case Tab.Launchers:
                Launchers.Reload(sort: true);
                Page = Launchers;
                _ = RefreshLauncherAccountsAsync(); // someone may have signed in elsewhere; reloads the page when so
                break;
            case Tab.Deals:
                Page = Deals;
                Deals.OnShown();
                break;
            default:
                Page = NoGames;
                break;
        }
    }

    [RelayCommand]
    void Go(string? tab)
    {
        if (Enum.TryParse<Tab>(tab, out var t)) Navigate(t);
    }

    /// <summary>F5: refreshes the Deals page while it is open, else scans the launchers.</summary>
    [RelayCommand]
    Task F5() => Page == Deals ? Deals.Refresh() : SyncNowAsync();

    /// <summary>A game is starting or running from this app (or its account is switching).</summary>
    public bool IsGameActive => launcher.Current?.IsActive == true;

    public void StartSetup() => (CurrentTab, Page) = (null, new SetupViewModel(this));

    public void FinishSetup()
    {
        settings.Current.FirstRunDone = true;
        settings.Save();
        Page = null;
        Navigate(settings.Current.OpenOn == StartPage.Library ? Tab.Library : Tab.Home);
    }

    // ---- search (works from every page and jumps to the Library) ----

    [ObservableProperty] public partial string Search { get; set; } = "";

    partial void OnSearchChanged(string value)
    {
        if (value.Trim().Length > 0 && CurrentTab is not null && CurrentTab != Tab.Library) Navigate(Tab.Library);
        Library.ApplyFilter();
    }

    // ---- the layer above the page ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverlay))]
    public partial GameDetailsViewModel? Details { get; set; }

    /// <summary>A <see cref="DialogViewModel"/> or the <see cref="AddGameViewModel"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverlay))]
    public partial ObservableObject? Dialog { get; set; }

    public bool HasOverlay => Details is not null || Dialog is not null;
    public LaunchPanelViewModel Launch { get; } = new();
    public ToastViewModel Toast { get; } = new();

    /// <summary>Shows a dialog over the page and waits for the answer. A dialog asked from another one comes back to it after.</summary>
    public async Task<object?> AskAsync(DialogViewModel d)
    {
        var previous = Dialog;
        Dialog = d;
        try { return await d.Result; }
        finally { if (Dialog == d) Dialog = previous; }
    }

    public async Task<bool> ConfirmAsync(string title, string text, string yes, string? text2 = null, ButtonKind kind = ButtonKind.Primary) =>
        await AskAsync(new DialogViewModel
        {
            Title = title, Text = text, Text2 = text2,
            Buttons = [new("Cancel"), new(yes, true, kind)],
        }) is true;

    public Task InfoAsync(string title, string text) => AskAsync(new DialogViewModel { Title = title, Text = text, Buttons = [new("OK", true, ButtonKind.Primary)] });

    /// <summary>Esc: close the top-most thing, else clear the search.</summary>
    [RelayCommand]
    void Escape()
    {
        if (Dialog is not null) CloseOverlay();
        else if (Details is not null) Details = null;
        else if (Search.Length > 0) Search = "";
    }

    [RelayCommand]
    void CloseOverlay()
    {
        if (Dialog is DialogViewModel d) d.Cancel();
        else if (Dialog is not null) Dialog = null;
        else Details = null;
    }

    // ---- library data ----

    /// <summary>Every game not removed whose launcher is on, hidden and not installed ones included. Pages filter further.</summary>
    public IReadOnlyList<GameTileViewModel> Listed { get; private set; } = [];
    /// <summary>What Home and the Library count and show: not hidden, and installed unless Settings shows the rest.</summary>
    public IEnumerable<GameTileViewModel> Shown => Listed.Where(t => !t.Game.Hidden && (Settings.ShowNotInstalled || t.Game.Installed || t.Game.FileMissing));
    public IReadOnlyList<Account> SteamAccounts { get; private set; } = [];
    public uint ActiveSteamAccount { get; private set; }
    public bool HasGames => Listed.Any(t => !t.Game.Hidden);
    [ObservableProperty] public partial bool IsSyncing { get; set; }

    public GameTileViewModel? Tile(long id) => tiles.GetValueOrDefault(id);

    // Game folders have no switch: the folder list in Settings is what turns them on and off.
    public bool SourceEnabled(string source) => source == SourceIds.Folder || settings.Current.Sources.GetValueOrDefault(source)?.Enabled != false;

    /// <summary>Accounts of other launchers the app can switch (Epic, Battle.net), and who is signed in to each.</summary>
    public IReadOnlyList<Account> LauncherAccounts { get; private set; } = [];
    Dictionary<string, string?> activeIn = [];
    public LauncherAccountSet AccountSwitchers => launcherAccounts;

    public IReadOnlyList<Account> AccountsOf(string source) => source == SourceIds.Steam ? SteamAccounts : LauncherAccounts.Where(a => a.Source == source).ToList();

    public bool IsSignedIn(Account a) => a.Source == SourceIds.Steam ? SteamInstall.ToAccountId(a.SourceAccountId) == ActiveSteamAccount : activeIn.GetValueOrDefault(a.Source) == a.SourceAccountId;

    public string? AccountName(string? id) => id is null ? null : SteamAccounts.Concat(LauncherAccounts).FirstOrDefault(a => a.SourceAccountId == id) is { } a ? NameOf(a) : null;

    /// <summary>The account's name, or "Account 2" when names are hidden. The number stays the same while the list is sorted differently.</summary>
    public string NameOf(Account a)
    {
        if (!settings.Current.HideAccountNames) return a.Name;
        var i = AccountsOf(a.Source).ToList().FindIndex(o => o.SourceAccountId == a.SourceAccountId);
        return $"Account {(i < 0 ? 1 : i + 1)}";
    }

    /// <summary>Accounts whose last switch showed that the saved login no longer works.</summary>
    readonly HashSet<(string, string)> needsSignIn = [];
    public bool NeedsSignIn(Account a) => needsSignIn.Contains((a.Source, a.SourceAccountId));

    public async Task RefreshAsync()
    {
        games = await db.GetGamesAsync();
        SteamAccounts = (await db.GetAccountsAsync()).Where(a => a.Source == SourceIds.Steam).ToList();
        LauncherAccounts = (await db.GetAccountsAsync()).Where(a => a.Source != SourceIds.Steam).ToList();
        activeIn = await Task.Run(() => launcherAccounts.All.Where(l => l.IsInstalled).ToDictionary(l => l.Source, l => l.ActiveId()));
        var all = (await db.GetAccountsAsync(true)).ToDictionary(a => a.SourceAccountId);
        ActiveSteamAccount = sync.Steam.ActiveAccountId;

        foreach (var g in games)
        {
            var acc = g.Account is { } id ? all.GetValueOrDefault(id) : null;
            var many = AccountsOf(g.Source).Count > 1;
            var willSwitch = many && g.Account is { } a && (g.Source == SourceIds.Steam ? SteamInstall.ToAccountId(a) != ActiveSteamAccount : activeIn.ContainsKey(g.Source) && activeIn[g.Source] != a);
            var state = launchingId == g.Id && launcher.Current is { IsActive: true } cur ? cur.State : (LaunchState?)null;
            var ctx = new TileContext(g.Source == SourceIds.Steam || many ? (acc is null ? null : NameOf(acc)) : null, willSwitch, state);
            if (!tiles.TryGetValue(g.Id, out var t)) tiles[g.Id] = t = new GameTileViewModel(g, covers, 360);
            t.Update(g, ctx);
        }
        foreach (var gone in tiles.Keys.Except(games.Select(g => g.Id)).ToList()) tiles.Remove(gone);

        Listed = games.Where(g => !g.Removed && SourceEnabled(g.Source)).Select(g => tiles[g.Id]).ToList();
        OnPropertyChanged(nameof(HasGames));
        LibraryChanged?.Invoke();
        if (Details is { } d) Details = tiles.TryGetValue(d.Tile.Id, out var still) && !still.Game.Removed ? d : null;

        // Show "No games yet" in place of Home and the Library, and leave it when games arrive.
        if (CurrentTab is Tab.Home or Tab.Library && (Page == NoGames) == HasGames) Navigate(CurrentTab.Value);
    }

    // ---- sync ----

    [RelayCommand]
    public async Task SyncNowAsync() => await SyncAsync(null, announce: true);

    public async Task SyncAsync(string? source, bool announce = false)
    {
        IsSyncing = true;
        try
        {
            var summary = await sync.SyncAsync(source);
            settings.SaveQuietly(); // keeps each launcher's last sync result
            foreach (var w in summary.Warnings) Serilog.Log.Warning("Sync warning: {Warning}", w);
            if (announce || summary.Added > 0)
                Toast.Show(summary.Added > 0 ? $"{summary.Added} new {(summary.Added == 1 ? "game" : "games")} added"
                    : summary.Warnings.Count > 0 ? summary.Warnings[0] : "Library is up to date");
        }
        catch (Exception e)
        {
            Serilog.Log.Error(e, "Sync failed");
            Toast.Show("Sync did not finish. Try again, or open the logs in Settings, Advanced.");
        }
        finally { IsSyncing = false; }
        await RefreshAsync();
        _ = MeasureSizesAsync();
    }

    bool measuring, measuredAll;

    /// <summary>
    /// After a sync, in the background: the size of games whose launcher tells none (all but Steam and Epic).
    /// The first time since the app started every such game is measured again, later only games with no size yet.
    /// </summary>
    async Task MeasureSizesAsync()
    {
        if (measuring) return;
        measuring = true;
        try
        {
            var all = !measuredAll;
            measuredAll = true;
            if (await sync.MeasureSizesAsync(all) > 0) await RefreshAsync();
        }
        catch (Exception e) { Serilog.Log.Warning(e, "Could not measure game sizes"); }
        finally { measuring = false; }
    }

    // ---- playing ----

    [RelayCommand]
    public async Task PlayAsync(GameTileViewModel? tile)
    {
        if (tile is null || !tile.CanPlay) return;
        var g = tile.Game;
        if (g.FileMissing) { await LocateAsync(tile); return; }
        if (!g.Installed) { OpenInLauncher(g); return; }
        await PlayGameAsync(g, null);
    }

    public async Task PlayByIdAsync(long id)
    {
        if (Tile(id) is { } t) await PlayAsync(t);
        else Toast.Show("That game is no longer in the library. Make the shortcut again.");
    }

    async Task PlayGameAsync(Game game, string? account)
    {
        if (IsSwitching()) return;
        if (launcher.Current is { IsActive: true } cur)
        {
            switch (cur.State)
            {
                // Only waiting to see the game's process (no message on screen): stop waiting and start this one.
                case LaunchState.Checking or LaunchState.Starting:
                    launchCts?.Cancel();
                    if (launchTask is { } previous) await previous;
                    break;
                case LaunchState.Running:
                    ShowProblem($"{cur.Game.Title} is running", "Its playtime is being tracked. Stop tracking it to start another game; it keeps running.",
                        [Close(), new DialogButton("Stop tracking", Kind: ButtonKind.Primary, Run: () => _ = StopThenPlayAsync())]);
                    return;
                default:
                    ShowProblem($"{cur.Game.Title} is still starting", "Wait for it, or press Cancel in its message.", [Close()]);
                    return;
            }
        }
        await RunLaunchAsync(game, account);

        async Task StopThenPlayAsync()
        {
            CancelLaunch();
            if (launchTask is { } previous) await previous;
            await RunLaunchAsync(game, account);
        }
    }

    async Task RunLaunchAsync(Game game, string? account)
    {
        var cts = launchCts = new CancellationTokenSource();
        launchingId = game.Id;
        try { await (launchTask = launcher.LaunchAsync(game, account, cts.Token)); }
        finally
        {
            cts.Dispose();
            // A newer launch may already have taken these over.
            if (launchCts == cts) { launchCts = null; launchingId = null; launchTask = null; }
            Tile(game.Id)?.SetLaunch(null);
        }
        await RefreshAsync();
    }

    void CancelLaunch()
    {
        panelQuestion?.TrySetResult(false);
        launchCts?.Cancel();
        Launch.Hide();
    }

    DialogButton Close() => new("Close", Run: Launch.Hide);

    /// <summary>True, with a message, while an account switch is running.</summary>
    bool IsSwitching()
    {
        if (switching) Toast.Show("An account is switching. Wait for it to finish.");
        return switching;
    }

    void ShowProblem(string title, string? text, IEnumerable<DialogButton> buttons) => Launch.Show(title, text, null, buttons, problem: true);

    static List<LaunchStep> Steps(SwitchStage? stage, bool starting, string account, string? game, string launcherName = "Steam")
    {
        var signIn = stage is SwitchStage.EditingLogin or SwitchStage.StartingSteam or SwitchStage.WaitingForSignIn or SwitchStage.FinishSignIn or SwitchStage.Done;
        var steps = new List<LaunchStep>
        {
            new($"Close {launcherName}", starting || signIn ? StepState.Done : StepState.Current),
            new($"Sign in to {account}", starting || stage == SwitchStage.Done ? StepState.Done : signIn ? StepState.Current : StepState.Todo),
        };
        if (game is not null) steps.Add(new($"Start {game}", starting ? StepState.Current : StepState.Todo));
        return steps;
    }

    /// <summary>Turns each launcher step into what the launch panel and the Play buttons show. The launcher decides; this only shows.</summary>
    void OnLaunchStatus(LaunchStatus s)
    {
        var g = s.Game;
        Tile(g.Id)?.SetLaunch(s.IsActive ? s.State : null);
        var cancel = new DialogButton("Cancel", Run: CancelLaunch);
        var retry = new DialogButton("Try again", Kind: ButtonKind.Primary, Run: () => { Launch.Hide(); _ = PlayGameAsync(g, null); });
        var openSteam = new DialogButton("Open Steam", Run: () => { Launch.Hide(); OpenUrl("steam://open/main"); });
        switch (s.State)
        {
            case LaunchState.Checking:
                switchedThisLaunch = false;
                Launch.Hide();
                break;
            case LaunchState.SwitchingAccount:
                switchedThisLaunch = true;
                Launch.Show(s.Message, null, Steps(s.Stage, false, s.Account ?? "the account", g.Title, SourceIds.DisplayName(g.Source)), [cancel], false);
                break;
            case LaunchState.WaitingForSignIn when s.Stage == SwitchStage.FinishSignIn:
                Launch.Show(s.Message, s.Advice, null, [cancel, new DialogButton("Show Steam", Kind: ButtonKind.Primary, Run: () => OpenUrl("steam://open/main"))], false);
                break;
            case LaunchState.WaitingForSignIn:
                Launch.Show(s.Message, null, Steps(s.Stage, false, s.Account ?? "the account", g.Title), [cancel], false);
                break;
            case LaunchState.Starting when switchedThisLaunch:
                Launch.Show($"Starting {g.Title}", null, Steps(SwitchStage.Done, true, AccountName(g.Account) ?? "the account", g.Title, SourceIds.DisplayName(g.Source)), [cancel], false);
                break;
            case LaunchState.Running:
                Launch.Show($"{g.Title} is running", settings.Current.TrackPlaytime ? "Playtime is being tracked." : null, null, [Close()], false, TimeSpan.FromSeconds(5));
                break;
            case LaunchState.Finished when s.Problem == LaunchProblem.NotTracked:
                ShowProblem(s.Message, s.Advice, [Close(), new DialogButton("Set process name", Kind: ButtonKind.Primary, Run: () => { Launch.Hide(); if (Tile(g.Id) is { } t) OpenDetails(t); })]);
                break;
            case LaunchState.Failed:
                ShowFailure(s, retry, openSteam);
                break;
            default: // Starting without a switch, Finished, Cancelled: the Play button says enough
                if (!Launch.IsProblem || s.State == LaunchState.Cancelled) Launch.Hide();
                break;
        }
    }

    void ShowFailure(LaunchStatus s, DialogButton retry, DialogButton openSteam)
    {
        var g = s.Game;
        // The Steam texts below do not fit other launchers: their switcher already says what went wrong.
        if (g.Source != SourceIds.Steam && s.Problem is LaunchProblem.WrongAccount or LaunchProblem.NoSavedLogin or LaunchProblem.SteamWontClose)
        {
            ShowProblem(s.Message, s.Advice, [Close(), retry]);
            return;
        }
        switch (s.Problem)
        {
            case LaunchProblem.WrongAccount:
                ShowProblem($"{g.Title} did not start", $"Steam signed in to a different account than {s.Account ?? "the one this game needs"}. Nothing was started.", [openSteam, retry]);
                break;
            case LaunchProblem.NoSavedLogin:
                ShowProblem($"{s.Account ?? "This account"} needs to sign in once", "In Steam, choose Change Account and sign in with \u201cRemember password\u201d on.", [Close(), openSteam with { Kind = ButtonKind.Primary }]);
                break;
            case LaunchProblem.SteamWontClose:
                ShowProblem("Steam is still open", "It did not close by itself. Close Steam from its tray icon, then try again.", [Close(), retry]);
                break;
            case LaunchProblem.FileMissing:
                ShowProblem(s.Message, s.Advice, [
                    new DialogButton("Remove", Run: () => { Launch.Hide(); if (Tile(g.Id) is { } t) _ = RemoveAsync([t]); }),
                    new DialogButton("Find file", Kind: ButtonKind.Primary, Run: () => { Launch.Hide(); if (Tile(g.Id) is { } t) _ = LocateAsync(t); })]);
                break;
            case LaunchProblem.NotInstalled:
                ShowProblem(s.Message, s.Advice, [Close(), new DialogButton($"Open {SourceIds.DisplayName(g.Source)}", Kind: ButtonKind.Primary, Run: () => { Launch.Hide(); OpenInLauncher(g); })]);
                break;
            case LaunchProblem.GameRunning:
                ShowProblem(s.Message, s.Advice, [Close()]);
                break;
            default:
                ShowProblem(s.Message, s.Advice, [Close(), retry]);
                break;
        }
    }

    /// <summary>Asks a question in the launch panel (not a dialog: the rest of the app keeps working).</summary>
    public Task<bool> AskInPanelAsync(string title, string text, string no, string yes)
    {
        panelQuestion?.TrySetResult(false);
        var q = panelQuestion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Launch.Show(title, text, null, [
            new DialogButton(no, Run: () => { Launch.Hide(); q.TrySetResult(false); }),
            new DialogButton(yes, Kind: ButtonKind.Primary, Run: () => { Launch.Hide(); q.TrySetResult(true); })], problem: true);
        return q.Task;
    }

    public string? RunningSteamGameTitle()
    {
        var id = sync.Steam.RunningAppId;
        return id == 0 ? null : games.FirstOrDefault(g => g.Source == SourceIds.Steam && g.SourceId == id.ToString())?.Title;
    }

    /// <summary>Which account owns this game? Rows per account, as in 13-choose-account.</summary>
    public async Task<string?> ChooseAccountAsync(string title, string text, IReadOnlyList<Account> accounts, string? exclude = null)
    {
        var choices = accounts.Where(a => a.SourceAccountId != exclude).Select(a =>
        {
            var active = IsSignedIn(a);
            return new DialogChoice(NameOf(a), active ? "Signed in now" : "Saved login", new DialogButton(active ? "Play" : "Switch and play", a.SourceAccountId, ButtonKind.Primary));
        }).ToList();
        return await AskAsync(new DialogViewModel { Title = title, Text = text, Choices = choices, Buttons = [new("Cancel")] }) as string;
    }

    // ---- switching account without a game (Home's Accounts card, tray, Settings) ----

    public Task<bool> SwitchSteamAccountAsync(Account a, bool quiet = false) => OneSwitchAsync(() => SteamSwitchAsync(a, quiet));

    /// <summary>Runs one switch at a time; a second one is refused with a message.</summary>
    async Task<bool> OneSwitchAsync(Func<Task<bool>> run)
    {
        if (IsSwitching()) return false;
        switching = true;
        try { return await run(); }
        finally { switching = false; }
    }

    async Task<bool> SteamSwitchAsync(Account a, bool quiet)
    {
        if (launcher.Current?.IsActive == true) { ShowProblem("A game is starting", "Wait for it to start, then switch.", [Close()]); return false; }
        if (sync.Steam.RunningAppId != 0)
        {
            ShowProblem("A game is already running", $"Close {RunningSteamGameTitle() ?? "it"} first. Switching account restarts Steam, and that could lose your progress.", [Close()]);
            return false;
        }
        var s = settings.Current;
        var name = NameOf(a);
        using var cts = new CancellationTokenSource();
        launchCts = cts;
        var options = new SwitchOptions
        {
            SignInTimeout = TimeSpan.FromSeconds(Math.Max(10, s.SignInWait)),
            StartMinimised = s.SteamMinimised,
            ConfirmForceClose = s.ForceCloseSteam == AskOrNever.Never ? null
                : () => AskInPanelAsync("Steam is still open", "It may be saving to the cloud. Wait, or force it to close.", "Wait", "Force close"),
        };
        var cancel = new DialogButton("Cancel", Run: CancelLaunch);
        var progress = new Progress<SwitchStage>(st =>
        {
            if (cts.IsCancellationRequested) return;
            if (st == SwitchStage.FinishSignIn)
            {
                // Steam asks for the password: its saved login has expired.
                needsSignIn.Add((a.Source, a.SourceAccountId));
                Launch.Show("Finish signing in to Steam", "Steam needs your password or Steam Guard code.", null, [cancel, new DialogButton("Show Steam", Kind: ButtonKind.Primary, Run: () => OpenUrl("steam://open/main"))], false);
            }
            else if (st != SwitchStage.Done)
                Launch.Show($"Switching to {name}", null, Steps(st, false, name, null), [cancel], false);
        });
        var ok = false;
        try
        {
            await new SteamAccountSwitcher(sync.Steam, processes, AppPaths.Backups).SwitchAsync(a.SourceAccountId, options, progress, cts.Token);
            await db.TouchAccountAsync(a.Source, a.SourceAccountId);
            needsSignIn.Remove((a.Source, a.SourceAccountId));
            Launch.Hide();
            if (!quiet) Toast.Show($"Steam is signed in to {name}");
            ok = true;
        }
        catch (OperationCanceledException) { Launch.Hide(); }
        catch (SwitchException e)
        {
            if (e.Problem == SwitchProblem.NoSavedLogin) needsSignIn.Add((a.Source, a.SourceAccountId));
            var title = e.Problem switch
            {
                SwitchProblem.NoSavedLogin => $"{name} needs to sign in once",
                SwitchProblem.WrongAccount => "Steam signed in to a different account",
                SwitchProblem.SteamWontClose => "Steam is still open",
                _ => e.Message,
            };
            ShowProblem(title, e.Advice, [Close()]);
        }
        finally { launchCts = null; }
        await RefreshAsync();
        return ok;
    }

    /// <summary>Reads every launcher's accounts again (when you come back to the app); refreshes the app only when they changed.</summary>
    public async Task RefreshLauncherAccountsAsync()
    {
        // The window can get the focus again while the last read is still running: one at a time.
        if (refreshingAccounts) return;
        refreshingAccounts = true;
        try { await ReadLauncherAccountsAsync(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Serilog.Log.Warning(e, "Could not read the launchers' accounts");
        }
        finally { refreshingAccounts = false; }
    }

    bool refreshingAccounts;

    async Task ReadLauncherAccountsAsync()
    {
        string State(IEnumerable<Account> all, IEnumerable<string?> active) => string.Join(",", all.Select(a => a.SourceAccountId)) + "|" + string.Join(",", active);
        var before = State(SteamAccounts.Concat(LauncherAccounts), activeIn.Values.Append(ActiveSteamAccount.ToString()));
        await sync.SyncSteamAccountsAsync();
        await sync.SyncLauncherAccountsAsync();
        var all = await db.GetAccountsAsync();
        var after = State(all.Where(a => a.Source == SourceIds.Steam).Concat(all.Where(a => a.Source != SourceIds.Steam)),
            (await Task.Run(() => launcherAccounts.All.Where(l => l.IsInstalled).Select(l => l.ActiveId()).ToList())).Append(sync.Steam.ActiveAccountId.ToString()));
        if (after != before) { await RefreshAsync(); AccountsChanged?.Invoke(); }
    }

    public event Action? AccountsChanged;

    /// <summary>Home, Settings: one Switch for every launcher.</summary>
    public Task<bool> SwitchAccountAsync(Account a, bool quiet = false) => a.Source == SourceIds.Steam ? SwitchSteamAccountAsync(a, quiet) : OneSwitchAsync(() => SwitchLauncherAccountAsync(a, quiet));

    /// <summary>Epic, Battle.net: closes the launcher, signs it in to the account and opens it again.</summary>
    async Task<bool> SwitchLauncherAccountAsync(Account a, bool quiet = false)
    {
        var launcherName = SourceIds.DisplayName(a.Source);
        var name = NameOf(a);
        if (launcherAccounts.For(a.Source) is not { } switcher) { ShowProblem($"{launcherName} was not found", "Install it, or check its folder in Settings.", [Close()]); return false; }
        if (launcher.Current?.IsActive == true) { ShowProblem("A game is starting", "Wait for it to start, then switch.", [Close()]); return false; }
        if (await launcher.RunningGameFromAsync(a.Source) is { } running)
        {
            ShowProblem($"{running} is running", $"Close it first. Switching account closes {launcherName}.", [Close()]);
            return false;
        }
        Launch.Show($"Switching {launcherName} to {name}", null, Steps(SwitchStage.ClosingSteam, false, name, null, launcherName), [], false);
        var ok = false;
        try
        {
            await switcher.SwitchAsync(a.SourceAccountId, openLauncher: true);
            await db.TouchAccountAsync(a.Source, a.SourceAccountId);
            needsSignIn.Remove((a.Source, a.SourceAccountId));
            Launch.Hide();
            if (!quiet) Toast.Show($"{launcherName} is signed in to {name}");
            ok = true;
        }
        catch (SwitchException e)
        {
            // No saved login, or the launcher did not take it: the login has expired.
            if (e.Problem is SwitchProblem.NoSavedLogin or SwitchProblem.WrongAccount) needsSignIn.Add((a.Source, a.SourceAccountId));
            ShowProblem(e.Message, e.Advice, [Close()]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Serilog.Log.Warning(e, "Switching {Launcher} failed", launcherName);
            ShowProblem($"Could not switch {launcherName}", e.Message, [Close()]);
        }
        await RefreshAsync();
        return ok;
    }

    /// <summary>Launchers whose accounts this app can show, in the order of the Accounts page. Only those on this PC.</summary>
    public IReadOnlyList<string> AccountLaunchers() =>
        new[] { SourceIds.Steam, SourceIds.Epic, SourceIds.Ea, SourceIds.Riot, SourceIds.Ubisoft, SourceIds.BattleNet }
            .Where(s => s == SourceIds.Steam ? sync.Steam.IsInstalled : launcherAccounts.For(s) is not null).ToList();

    /// <summary>Launchers the Launchers page can open: those with accounts, and GOG Galaxy (it has no account switching).</summary>
    public IReadOnlyList<string> OpenableLaunchers() =>
        [.. AccountLaunchers(), .. FreeGameLauncher.Core.Sources.GogSource.ClientExe(registry) is null ? Array.Empty<string>() : [SourceIds.Gog]];

    /// <summary>Opens the launcher as it is, with whatever account it has.</summary>
    public void OpenLauncher(string source)
    {
        try
        {
            if (source == SourceIds.Steam) WindowsIntegration.Open("steam://open/main");
            else if (source == SourceIds.Gog && FreeGameLauncher.Core.Sources.GogSource.ClientExe(registry) is { } gog) processes.Start(gog);
            else if (launcherAccounts.For(source) is { } l) l.Open();
            else { Toast.Show($"{SourceIds.DisplayName(source)} was not found."); return; }
            Toast.Show($"Opening {SourceIds.DisplayName(source)}");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Serilog.Log.Warning(e, "Could not open {Launcher}", source);
            Toast.Show($"{SourceIds.DisplayName(source)} could not be opened.");
        }
    }

    /// <summary>
    /// The Launchers page: opens the launcher signed in to this account. Signed in already: only opens it.
    /// An expired login: the steps to sign in again. Else switches, which opens the launcher.
    /// </summary>
    public async Task OpenAsAsync(Account a)
    {
        if (IsSignedIn(a)) { OpenLauncher(a.Source); return; }
        if (NeedsSignIn(a)) { await AddAccountAsync(a.Source); return; }
        // Steam may start minimised to the tray after a switch (a setting); here the person asked to see it.
        if (!await SwitchAccountAsync(a, quiet: true)) return;
        if (a.Source == SourceIds.Steam) OpenUrl("steam://open/main");
        Toast.Show($"{SourceIds.DisplayName(a.Source)} is open as {NameOf(a)}");
    }

    public static string Badge(string source) => source switch
    {
        SourceIds.Steam => "St", SourceIds.Epic => "Ep", SourceIds.Ea => "EA", SourceIds.Riot => "Ri", SourceIds.Ubisoft => "Ub", SourceIds.BattleNet => "Bn",
        _ => SourceIds.DisplayName(source)[..2],
    };

    /// <summary>The 3 steps of Add account, true for each launcher: how it keeps its logins and what to tick.</summary>
    static string[] AddSteps(string source, string name) => source switch
    {
        SourceIds.Steam =>
        [
            "Steam opens. In its Steam menu, choose Change Account.",
            "Choose Add Account, sign in and turn on \u201cRemember password\u201d.",
            "Come back. The account appears here by itself.",
        ],
        SourceIds.BattleNet =>
        [
            "Battle.net opens. Log out there; it keeps the account you had.",
            "Sign in with the other account and turn on \u201cKeep me logged in\u201d.",
            "Come back. The account appears here by itself.",
        ],
        SourceIds.Riot =>
        [
            "The Riot Client closes and opens its sign-in page. The account signed in now is saved first.",
            "Sign in there and tick \u201cStay signed in\u201d, or the app cannot switch to it later.",
            "Come back. The account appears here by itself.",
        ],
        _ =>
        [
            $"{name} closes and opens its sign-in page. The account signed in now is saved first.",
            "Sign in there. If it offers \u201cRemember me\u201d, turn it on.",
            "Come back. The account appears here by itself.",
        ],
    };

    /// <summary>Add account (A4, A5): choose the launcher, unless a card's "+" already did, then 3 steps.</summary>
    public async Task AddAccountAsync(string? source = null)
    {
        var launchers = AccountLaunchers();
        if (launchers.Count == 0) { await InfoAsync("No launcher found", "Install Steam, Epic Games, the EA app, the Riot Client, Ubisoft Connect or Battle.net first."); return; }
        while (true)
        {
            var chosen = source ?? (launchers.Count == 1 ? launchers[0] : await AskAsync(new DialogViewModel
            {
                Title = "Add an account", Text = "Which launcher is it for?",
                Tiles = launchers.Select(l => new DialogTile(Badge(l), SourceIds.DisplayName(l), $"{AccountsOf(l).Count} saved", l)).ToList(),
                Buttons = [new("Cancel")],
            }) as string);
            if (chosen is null) return;
            var name = SourceIds.DisplayName(chosen);
            var steps = AddSteps(chosen, name);
            var back = source is null && launchers.Count > 1;
            var answer = await AskAsync(new DialogViewModel
            {
                Title = $"Add an account to {name}",
                Text = string.Join("\n", steps.Select((t, i) => $"{i + 1}. {t}")),
                Text2 = $"You type your password only in {name}. This app never sees it.",
                Buttons = [back ? new("Back", "back") : new("Cancel"), new($"Open {name}", "open", ButtonKind.Primary)],
            });
            if (answer is "back") continue;
            if (answer is "open") await OpenToAddAsync(chosen, name);
            return;
        }
    }

    async Task OpenToAddAsync(string source, string name)
    {
        if (source == SourceIds.Steam) { OpenUrl("steam://open/main"); return; }
        if (source == SourceIds.BattleNet) { OpenUrl("battlenet://"); return; }
        if (launcherAccounts.For(source) is not SavedSignInAccounts switcher) return;
        if (await launcher.RunningGameFromAsync(source) is { } running) { await InfoAsync($"{running} is running", $"Close it first. Adding an account closes {name}."); return; }
        try
        {
            if (!await OneSwitchAsync(async () => { await switcher.AddAccountAsync(); return true; })) return;
            Toast.Show($"Sign in to the other account in {name}");
        }
        catch (SwitchException e) { await InfoAsync(e.Message, e.Advice); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Serilog.Log.Warning(e, "Adding a {Launcher} account failed", name);
            await InfoAsync($"Could not add a {name} account", e.Message);
        }
    }

    // ---- forget, with Undo ----

    /// <summary>Saved logins to delete once the Undo time is over, or when the app closes.</summary>
    readonly Dictionary<(string, string), Account> forgetting = [];

    public async Task ForgetAccountAsync(Account a)
    {
        var games = AccountGames(a);
        var what = games is { } n ? $"{SourceIds.DisplayName(a.Source)} \u00B7 {n} {(n == 1 ? "game" : "games")}" : SourceIds.DisplayName(a.Source);
        var stays = IsSignedIn(a) ? $"You stay signed in to {SourceIds.DisplayName(a.Source)}." : null;
        if (!await ConfirmAsync($"Forget {NameOf(a)}?",
                $"{what}. Its saved login is removed from this app. Your games and the account itself are not deleted.", "Forget account", stays, ButtonKind.Danger)) return;
        var key = (a.Source, a.SourceAccountId);
        forgetting[key] = a;
        await db.SetAccountForgottenAsync(a.Source, a.SourceAccountId, true);
        await RefreshAsync();
        AccountsChanged?.Invoke();
        Toast.Show($"{NameOf(a)} forgotten", async () =>
        {
            if (!forgetting.Remove(key))
            {
                Toast.Show("Its saved login was already removed. Use Add account to sign in to it again.");
                if (launcherAccounts.For(a.Source) is SavedSignInAccounts) return;
            }
            await db.SetAccountForgottenAsync(a.Source, a.SourceAccountId, false);
            await RefreshAsync();
            AccountsChanged?.Invoke();
        });
        await Task.Delay(TimeSpan.FromSeconds(6));
        if (forgetting.Remove(key)) DeleteSavedLogin(a);
    }

    void DeleteSavedLogin(Account a)
    {
        try { (launcherAccounts.For(a.Source) as SavedSignInAccounts)?.Forget(a.SourceAccountId); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Serilog.Log.Warning(e, "Could not delete a saved login"); }
    }

    /// <summary>The app is closing: Undo is no longer possible.</summary>
    public void FinishForgetting()
    {
        foreach (var a in forgetting.Values) DeleteSavedLogin(a);
        forgetting.Clear();
    }

    /// <summary>Games the app knows belong to the account. Null when it cannot know: only Steam says which account owns a game.</summary>
    public int? AccountGames(Account a)
    {
        var n = Shown.Count(t => t.Game.Source == a.Source && t.Game.Account == a.SourceAccountId);
        return a.Source == SourceIds.Steam || n > 0 ? n : null;
    }

    /// <summary>Opens the Library with only the games of this account.</summary>
    public void ShowAccountGames(Account a)
    {
        Search = "";
        Library.ShowAccount(a.Source, a.SourceAccountId);
        Navigate(Tab.Library);
    }

    public void CreateAccountShortcut(Account a)
    {
        try
        {
            WindowsIntegration.CreateAccountShortcut(a.Source, a.SourceAccountId, $"{SourceIds.DisplayName(a.Source)} - {NameOf(a)}");
            Toast.Show($"Shortcut for {NameOf(a)} is on the desktop");
        }
        catch (Exception e) { Serilog.Log.Warning(e, "Shortcut failed"); Toast.Show("The desktop shortcut could not be made."); }
    }

    /// <summary>The desktop shortcut of an account: switches to it.</summary>
    public async Task SwitchByIdAsync(string source, string id)
    {
        if (AccountsOf(source).FirstOrDefault(a => a.SourceAccountId == id) is { } a) await SwitchAccountAsync(a);
        else Toast.Show("That account is no longer saved in this app. Make the shortcut again.");
    }

    // ---- actions on games ----

    [RelayCommand]
    public void OpenDetails(GameTileViewModel? tile)
    {
        if (tile is null) return;
        Details = new GameDetailsViewModel(this, tile);
    }

    [RelayCommand]
    public async Task ToggleFavouriteAsync(GameTileViewModel? tile)
    {
        if (tile is null) return;
        await db.SetFavouriteAsync([tile.Id], !tile.IsFavourite);
        await RefreshAsync();
    }

    public async Task SetFavouriteAsync(IReadOnlyList<GameTileViewModel> list)
    {
        await db.SetFavouriteAsync(list.Select(t => t.Id), !list.All(t => t.IsFavourite));
        await RefreshAsync();
    }

    public async Task SetHiddenAsync(IReadOnlyList<GameTileViewModel> list, bool hidden)
    {
        var ids = list.Select(t => t.Id).ToList();
        await db.SetHiddenAsync(ids, hidden);
        await RefreshAsync();
        var what = list.Count == 1 ? list[0].Title : $"{list.Count} games";
        Toast.Show($"{what} {(hidden ? "hidden" : "shown again")}", async () => { await db.SetHiddenAsync(ids, !hidden); await RefreshAsync(); });
    }

    /// <summary>Asks once, removes, then offers Undo.</summary>
    public async Task<bool> RemoveAsync(IReadOnlyList<GameTileViewModel> list)
    {
        if (list.Count == 0) return false;
        var one = list.Count == 1;
        var what = one ? list[0].Title : $"{list.Count} games";
        if (!await ConfirmAsync($"Remove {what}?",
                $"{(one ? "It" : "They")} will leave this library, and sync will not add {(one ? "it" : "them")} back. The game files stay on your PC.",
                "Remove", $"You can restore {(one ? "it" : "them")} in Settings, under Library and sync.")) return false;
        var ids = list.Select(t => t.Id).ToList();
        await db.RemoveAsync(ids);
        if (Details is { } d && ids.Contains(d.Tile.Id)) Details = null;
        await RefreshAsync();
        Toast.Show($"{what} removed", async () => { foreach (var id in ids) await db.RestoreAsync(id); await RefreshAsync(); });
        return true;
    }

    public async Task AddTagAsync(IReadOnlyList<GameTileViewModel> list)
    {
        if (list.Count == 0) return;
        var tag = await AskAsync(new DialogViewModel
        {
            Title = "Add a tag", Text = $"For {(list.Count == 1 ? list[0].Title : $"{list.Count} games")}. Search finds games by their tags.",
            InputLabel = "Tag", Buttons = [new("Cancel"), new("Add tag", DialogViewModel.InputResult, ButtonKind.Primary)],
        }) as string;
        if (string.IsNullOrWhiteSpace(tag)) return;
        await db.AddTagAsync(list.Select(t => t.Id), tag.Trim());
        await RefreshAsync();
    }

    public async Task LocateAsync(GameTileViewModel tile)
    {
        var dlg = new OpenFileDialog { Title = $"Find {tile.Title}", Filter = "Programs (*.exe)|*.exe" };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
        await db.SetManualExeAsync(tile.Id, dlg.FileName);
        await RefreshAsync();
    }

    public void OpenFolder(Game g)
    {
        var folder = g.InstallPath ?? (g.ExePath is { } exe ? Path.GetDirectoryName(exe) : null);
        if (folder is not null && Directory.Exists(folder)) WindowsIntegration.OpenFolder(folder);
        else Toast.Show("The install folder was not found. The game may not be installed, or its drive is not connected.");
    }

    public void OpenInLauncher(Game g)
    {
        if (LauncherLinks.OpenInLauncher(g) is { } link) OpenUrl(link);
        else OpenFolder(g);
    }

    public void OpenUrl(string target)
    {
        try { WindowsIntegration.Open(target); }
        catch (Exception e) { Serilog.Log.Warning(e, "Could not open {Target}", target); Toast.Show("That could not be opened. The launcher may not be installed."); }
    }

    void CreateShortcut(Game g)
    {
        try
        {
            WindowsIntegration.CreateDesktopShortcut(g);
            Toast.Show($"Shortcut for {g.Title} is on the desktop");
        }
        catch (Exception e) { Serilog.Log.Warning(e, "Shortcut failed"); Toast.Show("The desktop shortcut could not be made."); }
    }

    public async Task UninstallAsync(Game g)
    {
        var launcherName = SourceIds.DisplayName(g.Source);
        if (!await ConfirmAsync($"Uninstall {g.Title}?", $"{launcherName} deletes the game files. Your playtime and changes here are kept.", "Uninstall", kind: ButtonKind.Danger)) return;
        if (LauncherLinks.Uninstall(g, registry) is { } u)
        {
            try { processes.Start(u.Target, u.Args); }
            catch (Exception e) { Serilog.Log.Warning(e, "Uninstaller failed"); Toast.Show($"The uninstaller for {g.Title} did not start."); }
        }
        else
        {
            OpenInLauncher(g);
            Toast.Show($"{launcherName} is open: uninstall {g.Title} there.");
        }
    }

    async Task PlayWithAnotherAsync(GameTileViewModel tile)
    {
        var id = await ChooseAccountAsync($"Play {tile.Title} with which account?", "This time only. The game's saved account stays the same.", AccountsOf(tile.Game.Source), tile.Game.Account);
        if (id is not null) await PlayGameAsync(tile.Game, id);
    }

    /// <summary>The right-click menu for a cover. Items that do not apply are left out.</summary>
    public IReadOnlyList<MenuEntry> MenuFor(GameTileViewModel t, IReadOnlyList<GameTileViewModel>? selection = null)
    {
        var g = t.Game;
        var list = new List<MenuEntry>();
        if (selection is { Count: > 1 } many)
        {
            list.Add(new($"Favourite {many.Count} games", () => SetFavouriteAsync(many)));
            list.Add(new("Add tag…", () => AddTagAsync(many)));
            list.Add(MenuEntry.Separator);
            list.Add(new("Hide", () => SetHiddenAsync(many, true)));
            list.Add(new("Remove from launcher…", () => RemoveAsync(many)));
            return list;
        }
        list.Add(new(t.PlayLabel, () => PlayAsync(t)));
        if (g.Installed && AccountsOf(g.Source).Count > 1) list.Add(new("Play with another account…", () => PlayWithAnotherAsync(t)));
        list.Add(MenuEntry.Separator);
        list.Add(new(g.Favourite ? "Remove from favourites" : "Add to favourites", () => ToggleFavouriteAsync(t)));
        list.Add(new("Edit details", () => { OpenDetails(t); return Task.CompletedTask; }));
        if (g.Installed || g.IsManual) list.Add(new("Create desktop shortcut", () => { CreateShortcut(g); return Task.CompletedTask; }));
        if (g.InstallPath is not null || g.ExePath is not null) list.Add(new("Open install folder", () => { OpenFolder(g); return Task.CompletedTask; }));
        list.Add(MenuEntry.Separator);
        list.Add(new(g.Hidden ? "Show again" : "Hide", () => SetHiddenAsync([t], !g.Hidden)));
        list.Add(new("Remove from launcher…", async () => await RemoveAsync([t])));
        if (g.Installed && !g.IsManual && g.Source != SourceIds.Folder) list.Add(new("Uninstall…", () => UninstallAsync(g)));
        return list;
    }

    // ---- adding games ----

    [RelayCommand]
    public void AddGame() => Dialog = new AddGameViewModel(this, null);

    public void AddGameFromFile(string file) => Dialog = new AddGameViewModel(this, file);

    /// <summary>Adds a game folder: its games are added now and whenever new ones appear.</summary>
    public async Task WatchFolderAsync(string folder)
    {
        var s = settings.Current;
        if (!s.ScanFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) s.ScanFolders.Add(folder);
        settings.Save(); // restarts the watcher with the new folder
        await SyncAsync(SourceIds.Folder);
    }
}

/// <summary>Shown in place of Home and the Library while the library is empty.</summary>
public sealed class NoGamesViewModel;
