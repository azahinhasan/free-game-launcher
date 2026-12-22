using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Core.Sync;
using Microsoft.Win32;

namespace FreeGameLauncher.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    readonly LibraryDb db;
    readonly SyncEngine sync;
    readonly GameLauncher launcher;
    readonly SettingsService settings;
    readonly CoverService covers;
    readonly IRegistry registry;
    readonly IProcesses processes;

    List<Game> games = [];
    readonly Dictionary<long, GameTileViewModel> tileCache = [];
    List<GameTileViewModel> visible = [];
    GameTileViewModel? anchor;
    int columns = 5;
    double gridWidth = 800;
    CancellationTokenSource? launchCts;
    bool loading;

    public MainViewModel(LibraryDb db, SyncEngine sync, GameLauncher launcher, SettingsService settings, CoverService covers, IRegistry registry, IProcesses processes)
    {
        (this.db, this.sync, this.launcher, this.settings, this.covers, this.registry, this.processes) = (db, sync, launcher, settings, covers, registry, processes);
        var s = settings.Current;
        loading = true;
        Sort = s.SortBy;
        FavouritesFirst = s.FavouritesFirst;
        Installed = s.ShowNotInstalled ? InstalledFilter.Any : InstalledFilter.Installed;
        SelectedView = Views[0];
        loading = false;
        launcher.StatusChanged += st => Application.Current.Dispatcher.Invoke(() => Launch = st);
        settings.Changed += OnSettingsChanged;
    }

    // ---- sidebar and toolbar ----

    public ObservableCollection<GameRow> Rows { get; } = [];
    public ObservableCollection<SidebarItem> Views { get; } =
    [
        new("All games", LibraryView.All), new("Favourites", LibraryView.Favourites), new("New", LibraryView.New),
        new("Never played", LibraryView.NeverPlayed), new("Hidden", LibraryView.Hidden), new("Removed", LibraryView.Removed),
    ];
    public ObservableCollection<SidebarItem> SourceItems { get; } = [];
    public ObservableCollection<AccountItem> Accounts { get; } = [];
    public ObservableCollection<SidebarItem> Tags { get; } = [];
    public IReadOnlyList<SortBy> SortOptions { get; } = Enum.GetValues<SortBy>();
    public IReadOnlyList<InstalledFilter> InstalledOptions { get; } = Enum.GetValues<InstalledFilter>();

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial SidebarItem? SelectedView { get; set; }
    [ObservableProperty] public partial SidebarItem? SelectedSource { get; set; }
    [ObservableProperty] public partial AccountItem? SelectedAccount { get; set; }
    [ObservableProperty] public partial SidebarItem? SelectedTag { get; set; }
    [ObservableProperty] public partial SortBy Sort { get; set; }
    [ObservableProperty] public partial bool FavouritesFirst { get; set; }
    [ObservableProperty] public partial InstalledFilter Installed { get; set; }
    [ObservableProperty] public partial GameTileViewModel? Details { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool IsSyncing { get; set; }
    [ObservableProperty] public partial int VisibleCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchVisible), nameof(LaunchActive))]
    public partial LaunchStatus? Launch { get; set; }

    public bool LaunchVisible => Launch is not null;
    public bool LaunchActive => Launch?.IsActive == true;
    public bool IsRemovedView => SelectedView?.Value is LibraryView.Removed;

    public int TileWidth => settings.Current.CoverSize switch { CoverSize.Small => 110, CoverSize.Large => 200, _ => 150 };
    public int TileHeight => TileWidth * 3 / 2;
    public bool ShowTitles => settings.Current.ShowTitlesUnderCovers;

    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnSelectedViewChanged(SidebarItem? value) { OnPropertyChanged(nameof(IsRemovedView)); ApplyFilter(); }
    partial void OnSelectedSourceChanged(SidebarItem? value) => ApplyFilter();
    partial void OnSelectedAccountChanged(AccountItem? value) => ApplyFilter();
    partial void OnSelectedTagChanged(SidebarItem? value) => ApplyFilter();
    partial void OnInstalledChanged(InstalledFilter value) => ApplyFilter();
    partial void OnSortChanged(SortBy value) { if (!loading) { settings.Current.SortBy = value; settings.Save(); } ApplyFilter(); }
    partial void OnFavouritesFirstChanged(bool value) { if (!loading) { settings.Current.FavouritesFirst = value; settings.Save(); } ApplyFilter(); }

    void OnSettingsChanged()
    {
        OnPropertyChanged(nameof(TileWidth));
        OnPropertyChanged(nameof(TileHeight));
        OnPropertyChanged(nameof(ShowTitles));
        // Cover size changes the decode width, so rebuild tiles.
        tileCache.Clear();
        _ = RefreshAsync();
    }

    // ---- loading and filtering ----

    public async Task RefreshAsync()
    {
        games = await db.GetGamesAsync();
        var accounts = (await db.GetAccountsAsync()).Where(a => a.Source == SourceIds.Steam).ToList();
        var names = (await db.GetAccountsAsync(true)).ToDictionary(a => a.SourceAccountId);
        var active = sync.Steam.ActiveAccountId;

        foreach (var g in games)
        {
            if (tileCache.TryGetValue(g.Id, out var t)) t.Update(g);
            else tileCache[g.Id] = t = new GameTileViewModel(g, covers, TileWidth);
            var acc = g.Account is { } id ? names.GetValueOrDefault(id) : null;
            t.AccountName = g.Source != SourceIds.Steam ? null : acc?.Name ?? (g.Account is null ? "Account unknown" : g.Account);
            t.AccountBrush = Colours.Brush(acc?.Colour);
        }
        foreach (var gone in tileCache.Keys.Except(games.Select(g => g.Id)).ToList()) tileCache.Remove(gone);

        var listed = games.Where(g => !g.Removed && !g.Hidden).ToList();
        var selectedAccount = SelectedAccount?.Id;
        Accounts.Clear();
        Accounts.Add(new AccountItem(null, "All accounts") { Count = listed.Count });
        foreach (var a in accounts)
            Accounts.Add(new AccountItem(a, a.Name) { IsActive = SteamInstall.ToAccountId(a.SourceAccountId) == active, Count = listed.Count(g => g.Account == a.SourceAccountId) });
        SelectedAccount = Accounts.FirstOrDefault(a => a.Id == selectedAccount) ?? Accounts[0];

        var selectedSource = SelectedSource?.Value as string;
        SourceItems.Clear();
        SourceItems.Add(new SidebarItem("All sources", null) { Count = listed.Count });
        foreach (var s in SourceIds.All.Where(s => games.Any(g => g.Source == s)))
            SourceItems.Add(new SidebarItem(SourceIds.DisplayName(s), s) { Count = listed.Count(g => g.Source == s) });
        SelectedSource = SourceItems.FirstOrDefault(s => (s.Value as string) == selectedSource) ?? SourceItems[0];

        var selectedTag = SelectedTag?.Value as string;
        Tags.Clear();
        Tags.Add(new SidebarItem("All tags", null));
        foreach (var t in await db.GetTagsAsync()) Tags.Add(new SidebarItem(t, t) { Count = listed.Count(g => g.Tags.Contains(t)) });
        SelectedTag = Tags.FirstOrDefault(t => (t.Value as string) == selectedTag) ?? Tags[0];

        foreach (var v in Views) v.Count = new LibraryQuery { View = (LibraryView)v.Value!, Installed = Installed }.Apply(games).Count;
        ApplyFilter();
        if (Details is not null) Details = tileCache.GetValueOrDefault(Details.Game.Id);
    }

    LibraryQuery Query => new()
    {
        Search = Search,
        View = SelectedView?.Value as LibraryView? ?? LibraryView.All,
        Source = SelectedSource?.Value as string,
        Account = SelectedAccount?.Id,
        Tag = SelectedTag?.Value as string,
        Installed = Installed,
        Sort = Sort,
        FavouritesFirst = FavouritesFirst,
    };

    void ApplyFilter()
    {
        if (loading) return;
        visible = Query.Apply(games).Select(g => tileCache[g.Id]).ToList();
        foreach (var t in tileCache.Values.Except(visible)) t.IsSelected = false;
        VisibleCount = visible.Count;
        RebuildRows();
    }

    /// <summary>Covers sit in rows inside a virtualising list (WrapPanel does not virtualise).</summary>
    void RebuildRows()
    {
        Rows.Clear();
        foreach (var chunk in visible.Chunk(columns)) Rows.Add(new GameRow(chunk));
    }

    public void SetGridWidth(double width)
    {
        gridWidth = width;
        var c = Math.Max(1, (int)((width - 24) / (TileWidth + 12)));
        if (c == columns) return;
        columns = c;
        RebuildRows();
    }

    // ---- selection ----

    public void Select(GameTileViewModel tile, bool ctrl, bool shift)
    {
        if (shift && anchor is not null && visible.Contains(anchor))
        {
            var (a, b) = (visible.IndexOf(anchor), visible.IndexOf(tile));
            if (!ctrl) foreach (var t in visible) t.IsSelected = false;
            for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) visible[i].IsSelected = true;
        }
        else if (ctrl) { tile.IsSelected = !tile.IsSelected; anchor = tile; }
        else
        {
            foreach (var t in visible) t.IsSelected = false;
            tile.IsSelected = true;
            anchor = tile;
        }
        Details = tile.IsSelected ? tile : visible.FirstOrDefault(t => t.IsSelected);
    }

    /// <summary>Right-click keeps a multi-selection if the tile is part of it.</summary>
    public void SelectForMenu(GameTileViewModel tile)
    {
        if (!tile.IsSelected) Select(tile, false, false);
        else Details = tile;
    }

    public void SelectAll()
    {
        foreach (var t in visible) t.IsSelected = true;
    }

    List<Game> Targets => visible.Where(t => t.IsSelected).Select(t => t.Game).DefaultIfEmpty(Details?.Game).OfType<Game>().ToList();

    // ---- sync ----

    [RelayCommand]
    public async Task SyncNowAsync() => await SyncAsync(null);

    public async Task SyncAsync(string? source)
    {
        IsSyncing = true;
        Status = "Syncing...";
        try
        {
            var summary = await sync.SyncAsync(source);
            settings.Save(); // keeps per-source last sync result
            Status = $"Sync: {summary}" + (summary.Warnings.Count > 0 ? $" · {summary.Warnings[0]}" : "");
            foreach (var w in summary.Warnings) Serilog.Log.Warning("Sync warning: {Warning}", w);
        }
        catch (Exception e)
        {
            Serilog.Log.Error(e, "Sync failed");
            Status = $"Sync failed: {e.Message}. Try again, or check the logs in Settings > Advanced.";
        }
        finally { IsSyncing = false; }
        await RefreshAsync();
    }

    // ---- playing ----

    [RelayCommand]
    async Task PlayAsync(GameTileViewModel? tile) => await PlayGameAsync((tile ?? Details)?.Game, null);

    [RelayCommand]
    async Task PlayWithAsync(string? accountId)
    {
        if (Details?.Game is { Source: SourceIds.Steam } g && accountId is not null) await PlayGameAsync(g, accountId);
    }

    public async Task PlayByIdAsync(long id)
    {
        if (await db.GetGameAsync(id) is { } g) await PlayGameAsync(g, null);
        else Dialogs.Error("That game is no longer in the library.", "Sync, or create the shortcut again.");
    }

    async Task PlayGameAsync(Game? game, string? account)
    {
        if (game is null) return;
        if (launcher.Current?.IsActive == true)
        {
            Launch = new LaunchStatus(game, LaunchState.Failed, $"Already starting {launcher.Current.Game.Title}.", "Wait for it, or press Cancel.");
            return;
        }
        launchCts = new CancellationTokenSource();
        try { await launcher.LaunchAsync(game, account, launchCts.Token); }
        finally { launchCts.Dispose(); launchCts = null; }
        await RefreshAsync();
    }

    [RelayCommand]
    void CancelLaunch() => launchCts?.Cancel();

    [RelayCommand]
    void CloseLaunchPanel() { if (!LaunchActive) Launch = null; }

    [RelayCommand]
    void RandomGame()
    {
        var pool = visible.Where(t => t.Game.Installed).ToList();
        if (pool.Count == 0) return;
        Select(pool[Random.Shared.Next(pool.Count)], false, false);
        Status = $"Random pick: {Details!.Title}. Press Play to start it.";
    }

    // ---- game actions ----

    [RelayCommand]
    async Task ToggleFavouriteAsync()
    {
        var t = Targets;
        if (t.Count == 0) return;
        await db.SetFavouriteAsync(t.Select(g => g.Id), !t.All(g => g.Favourite));
        await RefreshAsync();
    }

    [RelayCommand]
    async Task ToggleHiddenAsync()
    {
        var t = Targets;
        if (t.Count == 0) return;
        await db.SetHiddenAsync(t.Select(g => g.Id), !t.All(g => g.Hidden));
        await RefreshAsync();
    }

    [RelayCommand]
    async Task RemoveAsync()
    {
        var t = Targets;
        if (t.Count == 0) return;
        var what = t.Count == 1 ? t[0].Title : $"{t.Count} games";
        if (!Dialogs.Confirm($"Remove {what} from Free Game Launcher?\n\nThe game files stay on disk, and sync will not add {(t.Count == 1 ? "it" : "them")} back. You can restore {(t.Count == 1 ? "it" : "them")} from Removed.")) return;
        await db.RemoveAsync(t.Select(g => g.Id));
        Details = null;
        await RefreshAsync();
    }

    [RelayCommand]
    async Task RestoreAsync()
    {
        foreach (var g in Targets.Where(g => g.Removed)) await db.RestoreAsync(g.Id);
        await RefreshAsync();
    }

    [RelayCommand]
    async Task EditAsync()
    {
        if (Details?.Game is not { } g) return;
        var accounts = (await db.GetAccountsAsync()).Where(a => a.Source == SourceIds.Steam).ToList();
        if (await FreeGameLauncher.App.Views.EditGameWindow.ShowAsync(Application.Current.MainWindow, g, accounts, db)) await RefreshAsync();
    }

    [RelayCommand]
    async Task ResetEditsAsync()
    {
        if (Details?.Game is not { } g) return;
        if (!Dialogs.Confirm($"Reset the title, cover, notes, account, arguments, working folder and process name of {g.Title} to the scanned values?\n\nFavourite, hidden, tags and playtime are kept.")) return;
        await db.ResetEditsAsync(g.Id);
        await RefreshAsync();
    }

    [RelayCommand]
    void OpenFolder()
    {
        var folder = Details?.Game.InstallPath;
        if (folder is not null && Directory.Exists(folder)) WindowsIntegration.OpenFolder(folder);
        else Dialogs.Error("The install folder was not found.", "The game may not be installed, or its drive is disconnected.");
    }

    [RelayCommand]
    void OpenInLauncher()
    {
        if (Details?.Game is not { } g) return;
        if (LauncherLinks.OpenInLauncher(g) is { } link) Try(() => WindowsIntegration.Open(link), $"Could not open {SourceIds.DisplayName(g.Source)}.");
        else OpenFolder();
    }

    [RelayCommand]
    void CreateShortcut()
    {
        if (Details?.Game is not { } g) return;
        Try(() =>
        {
            var path = WindowsIntegration.CreateDesktopShortcut(g);
            Status = $"Shortcut created: {Path.GetFileName(path)}";
        }, "Could not create the desktop shortcut.");
    }

    [RelayCommand]
    void Uninstall()
    {
        if (Details?.Game is not { } g) return;
        if (g.IsManual || g.Source == SourceIds.Folder)
        {
            Dialogs.Info($"{g.Title} was not installed by a launcher, so it has no launcher to uninstall it.\n\nUse the game's own uninstaller, then Remove it from Free Game Launcher.");
            return;
        }
        if (!Dialogs.Confirm($"Uninstall {g.Title} through {SourceIds.DisplayName(g.Source)}?\n\nThis deletes the game files.")) return;
        if (LauncherLinks.Uninstall(g, registry) is { } u)
            Try(() => processes.Start(u.Target, u.Args), $"Could not start the uninstaller for {g.Title}.");
        else
        {
            OpenInLauncher();
            Dialogs.Info($"{SourceIds.DisplayName(g.Source)} has no direct uninstall link. It is now open: uninstall {g.Title} there, then sync.");
        }
    }

    [RelayCommand]
    async Task AddTagAsync()
    {
        var t = Targets;
        if (t.Count == 0) return;
        if (Dialogs.AskText($"Tag for {(t.Count == 1 ? t[0].Title : $"{t.Count} games")}:") is { Length: > 0 } tag)
        {
            await db.AddTagAsync(t.Select(g => g.Id), tag);
            await RefreshAsync();
        }
    }

    [RelayCommand]
    async Task RemoveTagAsync(string? tag)
    {
        if (Details?.Game is not { } g || tag is null) return;
        await db.RemoveTagAsync(g.Id, tag);
        await RefreshAsync();
    }

    [RelayCommand]
    async Task LocateAsync()
    {
        if (Details?.Game is not { IsManual: true } g) return;
        var dlg = new OpenFileDialog { Title = $"Locate {g.Title}", Filter = "Programs (*.exe)|*.exe" };
        if (dlg.ShowDialog() != true) return;
        await db.SetManualExeAsync(g.Id, dlg.FileName);
        await RefreshAsync();
    }

    [RelayCommand]
    async Task AddGameAsync() => await AddGameFromFileAsync(null);

    public async Task AddGameFromFileAsync(string? file)
    {
        if (await FreeGameLauncher.App.Views.AddGameWindow.ShowAsync(Application.Current.MainWindow, db, settings.Current, file, WatchFolderAsync)) await RefreshAsync();
    }

    /// <summary>Adds a game folder: its games are added now and whenever new ones appear.</summary>
    async Task WatchFolderAsync(string folder)
    {
        var s = settings.Current;
        if (!s.ManualScanFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) s.ManualScanFolders.Add(folder);
        if (s.Source(SourceIds.Folder).Enabled == false) s.Source(SourceIds.Folder).Enabled = null;
        settings.Save(); // restarts the watcher with the new folder
        await SyncAsync(SourceIds.Folder);
    }

    [RelayCommand]
    async Task OpenSettingsAsync()
    {
        FreeGameLauncher.App.Views.SettingsWindow.Show(Application.Current.MainWindow, App.Services);
        await RefreshAsync();
    }

    [RelayCommand]
    async Task MarkAllSeenAsync()
    {
        await db.MarkAllSeenAsync();
        await RefreshAsync();
    }

    // ---- accounts ----

    [RelayCommand]
    async Task SwitchAccountAsync(AccountItem? item)
    {
        if (item?.Account is not { } a) return;
        if (launcher.Current?.IsActive == true) { Dialogs.Error($"Already starting {launcher.Current.Game.Title}.", "Wait for it, or press Cancel."); return; }
        Status = $"Switching Steam to {a.Name}...";
        try
        {
            var s = settings.Current;
            var options = new SwitchOptions
            {
                SignInTimeout = TimeSpan.FromSeconds(s.SignInWaitSeconds),
                StartMinimised = s.StartSteamMinimised,
                ConfirmForceClose = s.ForceCloseSteam == AskOrNever.Never ? null : new DialogPrompts().ConfirmForceCloseSteamAsync,
            };
            var progress = new Progress<SwitchStage>(st => Status = st == SwitchStage.FinishSignIn ? "Finish signing in to Steam." : $"Switching Steam to {a.Name}: {st}...");
            await new SteamAccountSwitcher(sync.Steam, processes, AppPaths.Backups).SwitchAsync(a.SourceAccountId, options, progress, default);
            await db.TouchAccountAsync(a.Source, a.SourceAccountId);
            Status = $"Steam is signed in as {a.Name}.";
        }
        catch (SwitchException e) { Status = e.Message; Dialogs.Error(e.Message, e.Advice); }
        await RefreshAsync();
    }

    [RelayCommand]
    async Task EditAccountAsync(AccountItem? item)
    {
        if (item?.Account is not { } a) return;
        if (FreeGameLauncher.App.Views.AccountWindow.Ask(Application.Current.MainWindow, a) is not { } r) return;
        await db.SetAccountLookAsync(a.Source, a.SourceAccountId, r.Nickname, r.Colour);
        await RefreshAsync();
    }

    [RelayCommand]
    async Task ForgetAccountAsync(AccountItem? item)
    {
        if (item?.Account is not { } a) return;
        if (!Dialogs.Confirm($"Forget {a.Name} in Free Game Launcher?\n\nThis does not sign out of Steam. The account is hidden here until you show it again in Settings.")) return;
        await db.SetAccountForgottenAsync(a.Source, a.SourceAccountId, true);
        await RefreshAsync();
    }

    static void Try(Action a, string what)
    {
        try { a(); }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "{What}", what);
            Dialogs.Error($"{what} ({e.Message})", "Try again, or check the logs in Settings > Advanced.");
        }
    }
}
