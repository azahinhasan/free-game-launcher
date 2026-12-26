using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Accounts;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Deals;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;
using Microsoft.Win32;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>
/// Settings, made from one list of definitions (the same list as mockup/settings.js and SETTINGS_REFERENCE.md).
/// A change applies and is saved at once.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    readonly MainViewModel shell;
    readonly ListRow folders, duplicates, removed, sources;
    readonly ButtonRow updates;
    AppSettings S => shell.Settings;

    public SettingsViewModel(MainViewModel shell)
    {
        this.shell = shell;
        folders = new ListRow("scanFolders", "Game folders", "For games without a launcher. Every game in these folders is added by itself, now and when new ones appear. Remove a folder to take its games out",
            "No folders yet", headerButton: new("Add folder", Run: () => _ = AddFolderAsync()));
        duplicates = new ListRow("duplicates", "Same game found twice", "Keep one copy and the others are hidden. Find them again under Hidden in the Library", "No duplicates found");
        removed = new ListRow("removedGames", "Removed games", "Sync will not add these back", "Nothing removed");
        sources = new ListRow("sources", "Launchers on this PC", "On by default when found. Turning one off hides its games and keeps your changes.", "No launchers");
        Accounts = new AccountsViewModel(shell);
        updates = new ButtonRow("updates", "Updates", UpdateHelp(), new("Check for updates", Run: () => _ = CheckUpdatesAsync()));
        Sections = Build();
        shell.SettingsChanged += () => { foreach (var r in Sections.SelectMany(s => s.Rows)) r.Refresh(); };
        foreach (var s in Sections) s.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsSection.IsChecked) && s.IsChecked) Current = s; };
    }

    public IReadOnlyList<SettingsSection> Sections { get; }
    /// <summary>The Accounts section has its own page of launcher cards instead of rows.</summary>
    public AccountsViewModel Accounts { get; }
    [ObservableProperty] public partial SettingsSection? Current { get; set; }

    partial void OnCurrentChanged(SettingsSection? value)
    {
        if (value is not null) value.IsChecked = true;
        _ = ReloadListsAsync();
    }

    public void Open(string? section)
    {
        // Windows can turn the startup entry off too, so read the real value.
        var real = WindowsIntegration.StartsWithWindows();
        if (real != S.StartWithWindows) { S.StartWithWindows = real; shell.SettingsStore.SaveQuietly(); }
        Current = Sections.FirstOrDefault(s => s.Id == section) ?? Current ?? Sections[0];
        foreach (var r in Sections.SelectMany(s => s.Rows)) r.Refresh();
        _ = ReloadListsAsync();
    }

    void Save() => shell.SettingsStore.Save();

    static IReadOnlyList<Choice> C(params (object? Value, string Label)[] list) => list.Select(x => new Choice(x.Value, x.Label)).ToList();

    ToggleRow Toggle(string key, string label, Func<AppSettings, bool> get, Action<AppSettings, bool> set, string? help = null, Func<bool>? needs = null) =>
        new(key, label, () => get(S), v => { set(S, v); Save(); }, help, needs);

    ChoiceRow Pick(string key, string label, IReadOnlyList<Choice> options, Func<AppSettings, object?> get, Action<AppSettings, object?> set, string? help = null, Func<bool>? needs = null) =>
        new(key, label, () => options, () => get(S), v => { set(S, v); Save(); }, help, needs);

    /// <summary>"Same as Windows", then every country Windows knows, by name. Built once, when first shown.</summary>
    static readonly Lazy<IReadOnlyList<Choice>> Countries = new(() =>
        [new Choice(null, $"Same as Windows ({new RegionInfo(DealsHttp.WindowsCountry).EnglishName})"),
         .. CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(c => { try { return new RegionInfo(c.Name); } catch (ArgumentException) { return null; } })
            .OfType<RegionInfo>().Where(r => r.TwoLetterISORegionName.Length == 2 && r.TwoLetterISORegionName.All(char.IsAsciiLetterUpper))
            .DistinctBy(r => r.TwoLetterISORegionName).OrderBy(r => r.EnglishName, StringComparer.CurrentCulture)
            .Select(r => new Choice(r.TwoLetterISORegionName, r.EnglishName))]);

    /// <summary>The stores under "Choose…", each with a switch. Faded unless "Choose…" is picked.</summary>
    ListRow DealsStoreList()
    {
        var row = new ListRow("dealsChosenStores", "Stores", null, "", needs: () => S.DealsEnabled && S.DealsStores == DealsStoreChoice.Chosen);
        foreach (var (id, name) in new[] { (SourceIds.Steam, "Steam"), (SourceIds.Epic, "Epic Games"), (SourceIds.Gog, "GOG"), (SourceIds.Ubisoft, "Ubisoft"), (SourceIds.BattleNet, "Battle.net"), (SourceIds.Ea, "EA app") })
            row.Items.Add(new ListItem
            {
                Title = name,
                GetOn = () => S.DealsChosenStores.Contains(id),
                SetOn = on => { S.DealsChosenStores.Remove(id); if (on) S.DealsChosenStores.Add(id); Save(); },
            });
        return row;
    }

    List<SettingsSection> Build() =>
    [
        new("general", "General",
        [
            Toggle("startWithWindows", "Start with Windows", s => s.StartWithWindows, (s, v) => s.StartWithWindows = v),
            Toggle("startMinimised", "Start minimised to the tray", s => s.StartMinimised, (s, v) => s.StartMinimised = v,
                "Only used when the app starts with Windows", () => S.StartWithWindows),
            Pick("closeButton", "Close button", C((CloseButtonAction.Exit, "Exit the app"), (CloseButtonAction.Tray, "Minimise to the tray")),
                s => s.CloseButton, (s, v) => s.CloseButton = (CloseButtonAction)v!),
        Toggle("minimiseToTray", "Minimise to the tray", s => s.MinimiseToTray, (s, v) => s.MinimiseToTray = v,
            "The minimise button hides the app next to the clock instead of the taskbar. Open it again from the tray icon"),
            Pick("onGameStart", "When a game starts", C((GameStartAction.StayOpen, "Stay open"), (GameStartAction.Minimise, "Minimise"), (GameStartAction.Tray, "Hide in the tray")),
                s => s.OnGameStart, (s, v) => s.OnGameStart = (GameStartAction)v!),
            Toggle("restoreAfterGame", "Show the app again when the game ends", s => s.RestoreAfterGame, (s, v) => s.RestoreAfterGame = v),
            new ChoiceRow("globalShortcut", "Keyboard shortcut for quick launch", ShortcutOptions, () => S.GlobalShortcut, v => _ = SetShortcutAsync(v as string),
                "From anywhere in Windows: a small search box opens. Type a game and press Enter"),
        ]),
        new("library", "Library and sync",
        [
            Toggle("syncOnStart", "Sync when the app starts", s => s.SyncOnStart, (s, v) => s.SyncOnStart = v),
            Toggle("watchInstalls", "Watch for installs and uninstalls", s => s.WatchInstalls, (s, v) => s.WatchInstalls = v,
                "Updates the library when a launcher adds or removes a game"),
            Pick("syncEvery", "Also sync every", C((0, "Off"), (15, "15 minutes"), (30, "30 minutes"), (60, "60 minutes")), s => s.SyncEvery, (s, v) => s.SyncEvery = (int)v!),
            Toggle("showNotInstalled", "Show games that are not installed", s => s.ShowNotInstalled, (s, v) => s.ShowNotInstalled = v,
                "Shows games that were installed before"),
            folders,
            duplicates,
            removed,
            new ButtonRow("freeSpace", "Free up disk space", $"Big installed games you have not played for {LibraryCleanup.UnplayedMonths} months, with Uninstall",
                new("Show\u2026", Run: () => _ = FreeSpaceAsync())),
            new ButtonRow("forgetNotInstalled", "Forget games that are not installed", "Takes them out of the library with their playtime and changes. A backup is made first",
                new("Forget\u2026", Kind: ButtonKind.Danger, Run: () => _ = ForgetNotInstalledAsync())),
            new ButtonRow("clearLibrary", "Clear and scan again", "Takes out every game found by a launcher or game folder, then finds them all again. Games you added yourself stay",
                new("Clear and scan…", Kind: ButtonKind.Danger, Run: () => _ = ClearAndScanAsync())),
        ]),
        new("sources", "Launchers", [sources]),
        new("accounts", "Accounts", [], Accounts),
        new("launching", "Launching",
        [
            Toggle("askBeforeSwitch", "Ask before switching account", s => s.AskBeforeSwitch, (s, v) => s.AskBeforeSwitch = v),
            Pick("gameAlreadyRunning", "If a game is already running", C((AskOrBlock.Ask, "Ask"), (AskOrBlock.Block, "Block")),
                s => s.GameAlreadyRunning, (s, v) => s.GameAlreadyRunning = (AskOrBlock)v!, "The app never closes a game by itself"),
            Pick("forceCloseSteam", "If Steam will not close", C((AskOrNever.Ask, "Ask to force it"), (AskOrNever.Never, "Never force it")),
                s => s.ForceCloseSteam, (s, v) => s.ForceCloseSteam = (AskOrNever)v!),
            Toggle("steamMinimised", "Keep Steam in the tray after a switch", s => s.SteamMinimised, (s, v) => s.SteamMinimised = v),
            Pick("signInWait", "Wait for Steam to sign in", C((60, "60 seconds"), (90, "90 seconds"), (180, "3 minutes")), s => s.SignInWait, (s, v) => s.SignInWait = (int)v!),
            new ChoiceRow("returnToAccount", "After playing, switch back to", ReturnOptions, () => S.ReturnToAccount, v => { S.ReturnToAccount = v as string ?? AppSettings.NoReturn; Save(); },
                "Restarts Steam once more after the game ends"),
            new ButtonRow("testSwitching", "Test account switching", "Switches to another account and back, without starting a game",
                new("Run test", Run: () => _ = TestSwitchAsync()), needs: () => shell.SteamAccounts.Count > 1),
        ]),
        new("deals", "Deals",
        [
            Toggle("dealsEnabled", "Show the Deals page", s => s.DealsEnabled, (s, v) => s.DealsEnabled = v,
                "Free games, sales and discounts from Epic Games, GamerPower, CheapShark and Steam. When off, the app asks none of them"),
            new ChoiceRow("dealsCountry", "Country for Steam prices", () => Countries.Value, () => S.DealsCountry, v => { S.DealsCountry = v as string; Save(); },
                "Steam shows prices in that country's currency. Other stores show US dollars", () => S.DealsEnabled),
            Pick("dealsStores", "Stores to show", C((DealsStoreChoice.All, "All stores"), (DealsStoreChoice.Installed, "Only launchers on this PC"), (DealsStoreChoice.Chosen, "Choose…")),
                s => s.DealsStores, (s, v) => s.DealsStores = (DealsStoreChoice)v!, needs: () => S.DealsEnabled),
            DealsStoreList(),
            Pick("dealsMinPercent", "Smallest discount to show", C((25, "25%"), (50, "50%"), (60, "60%"), (75, "75%")),
                s => s.DealsMinPercent, (s, v) => s.DealsMinPercent = (int)v!, needs: () => S.DealsEnabled),
            Toggle("dealsShowAddOns", "Show free add-ons and items", s => s.DealsShowAddOns, (s, v) => s.DealsShowAddOns = v, needs: () => S.DealsEnabled),
            Toggle("dealsNotifyFree", "Tell me about new free games", s => s.DealsNotifyFree, (s, v) => s.DealsNotifyFree = v,
                "Only while the app is open or in the tray, and never while a game is running", () => S.DealsEnabled),
            Toggle("dealsNotifySales", "Tell me when a big sale starts", s => s.DealsNotifySales, (s, v) => s.DealsNotifySales = v,
                "Only while the app is open or in the tray, and never while a game is running", () => S.DealsEnabled),
        ]),
        new("playtime", "Playtime",
        [
            Toggle("trackPlaytime", "Track playtime", s => s.TrackPlaytime, (s, v) => s.TrackPlaytime = v, "Saved only on this PC"),
            Pick("ignoreShort", "Ignore sessions shorter than", C((0, "Do not ignore"), (1, "1 minute"), (5, "5 minutes")),
                s => s.IgnoreShort, (s, v) => s.IgnoreShort = (int)v!, "Affects new sessions only", () => S.TrackPlaytime),
            new ButtonRow("clearPlaytime", "Clear playtime history", "A backup of the library is made first",
                new("Clear…", Kind: ButtonKind.Danger, Run: () => _ = ClearPlaytimeAsync())),
        ]),
        new("appearance", "Appearance",
        [
            Pick("theme", "Theme", C((ThemeChoice.Dark, "Dark"), (ThemeChoice.Light, "Light"), (ThemeChoice.System, "Same as Windows")), s => s.Theme, (s, v) => s.Theme = (ThemeChoice)v!),
            Pick("openOn", "Open the app on", C((StartPage.Home, "Home"), (StartPage.Library, "Library")), s => s.OpenOn, (s, v) => s.OpenOn = (StartPage)v!),
            Pick("homeHero", "Large game on Home", C((HomeHero.LastPlayed, "Last played"), (HomeHero.RandomFavourite, "A random favourite")),
                s => s.HomeHero, (s, v) => s.HomeHero = (HomeHero)v!),
            Toggle("homePlaytime", "Show weekly playtime on Home", s => s.HomePlaytime, (s, v) => s.HomePlaytime = v, needs: () => S.TrackPlaytime),
            Pick("coverSize", "Cover size in the Library", C((CoverSize.Small, "Small"), (CoverSize.Medium, "Medium"), (CoverSize.Large, "Large")),
                s => s.CoverSize, (s, v) => s.CoverSize = (CoverSize)v!),
            Toggle("showTitles", "Show titles on covers", s => s.ShowTitles, (s, v) => s.ShowTitles = v, "When off, titles show on mouse over and focus"),
            Pick("reduceMotion", "Reduce motion", C((MotionChoice.System, "Same as Windows"), (MotionChoice.On, "On"), (MotionChoice.Off, "Off")),
                s => s.ReduceMotion, (s, v) => s.ReduceMotion = (MotionChoice)v!),
        ]),
        new("data", "Data and privacy",
        [
            Toggle("downloadCovers", "Download cover images", s => s.DownloadCovers, (s, v) => s.DownloadCovers = v,
                "Sends only the game's name or ID to Steam's store, Epic's picture server or Wikipedia. When off, only pictures already on this PC are used"),
            Pick("autoBackup", "Back up the library", C((BackupEvery.Off, "Off"), (BackupEvery.Day, "Every day"), (BackupEvery.Week, "Every week")),
                s => s.AutoBackup, (s, v) => s.AutoBackup = (BackupEvery)v!, $"Keeps the last {AppSettings.BackupsToKeep} backups"),
            new ButtonRow("backupNow", "Back up or restore", null, new("Back up now", Run: () => _ = BackupNowAsync()), new("Restore…", Run: () => _ = RestoreAsync())),
            new ButtonRow("exportImport", "Move the library to another PC", "Saved as a JSON file, without Steam IDs or login names",
                new("Export…", Run: () => _ = ExportAsync()), new("Import…", Run: () => _ = ImportAsync())),
            new ButtonRow("dataFolder", "App data folder", AppPaths.DataDir,
                new("Open folder", Run: () => WindowsIntegration.OpenFolder(AppPaths.DataDir)), new("Clear cover cache", Run: () => _ = ClearCoversAsync())),
        ]),
        new("advanced", "Advanced",
        [
            updates,
            Toggle("detailedLogs", "Detailed logs", s => s.DetailedLogs, (s, v) => { s.DetailedLogs = v; s.DetailedLogsSince = v ? DateTime.UtcNow : null; },
                "Turns off by itself after 7 days"),
            new ButtonRow("logs", "Logs", "The report leaves out login names, Steam IDs and your Windows name",
                new("Open logs", Run: () => { Directory.CreateDirectory(AppPaths.Logs); WindowsIntegration.OpenFolder(AppPaths.Logs); }),
                new("Copy report", Run: () => _ = CopyReportAsync())),
            new ButtonRow("resetSettings", "Reset all settings", "Your games and playtime are kept",
                new("Reset…", Kind: ButtonKind.Danger, Run: () => _ = ResetAsync())),
        ]),
    ];

    // ---- choices that depend on the PC ----

    const string ChooseKeys = "choose";

    IReadOnlyList<Choice> ShortcutOptions()
    {
        var list = new List<Choice> { new(null, "Off"), new("Ctrl+Alt+G", "Ctrl + Alt + G") };
        if (S.GlobalShortcut is { } k && k != "Ctrl+Alt+G") list.Add(new(k, k.Replace("+", " + ")));
        list.Add(new(ChooseKeys, "Choose keys…"));
        return list;
    }

    async Task SetShortcutAsync(string? value)
    {
        if (value == ChooseKeys)
        {
            value = await shell.AskAsync(new DialogViewModel
            {
                Title = "Choose keys", Text = "Press the keys you want, for example Ctrl + Alt + G. Use Ctrl, Alt, Shift or Win with another key.",
                InputLabel = "Keys", CapturesKeys = true,
                Buttons = [new("Cancel"), new("Use these keys", DialogViewModel.InputResult, ButtonKind.Primary)],
            }) as string;
            if (string.IsNullOrWhiteSpace(value) || !HotkeyService.TryParse(value, out _)) { RefreshRows(); return; }
        }
        S.GlobalShortcut = value;
        Save();
    }

    IReadOnlyList<Choice> ReturnOptions() =>
    [
        new(AppSettings.NoReturn, "Do not switch back"), new(AppSettings.ReturnToPrevious, "The previous account"),
        .. shell.SteamAccounts.Select(a => new Choice(a.SourceAccountId, shell.NameOf(a))),
    ];

    void RefreshRows() { foreach (var r in Current?.Rows ?? []) r.Refresh(); }

    // ---- lists ----

    async Task ReloadListsAsync()
    {
        switch (Current?.Id)
        {
            case "library":
                folders.Items.Clear();
                foreach (var f in S.ScanFolders.ToList())
                {
                    // Every game in the folder, whoever found it (a launcher, the folder scan, or you).
                    var n = shell.Shown.Count(t => (t.Game.InstallPath ?? t.Game.ExePath)?.StartsWith(f.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase) == true);
                    folders.Items.Add(new ListItem
                    {
                        Title = f,
                        Detail = Directory.Exists(f) ? $"{n} {(n == 1 ? "game" : "games")}" : "Not found. The drive may not be connected",
                        Buttons = [new("Scan", Run: () => _ = ScanFoldersAsync()), new("Remove", Run: () => _ = RemoveFolderAsync(f))],
                    });
                }
                duplicates.Items.Clear();
                foreach (var group in Duplicates.Find(shell.Shown.Select(t => t.Game), S.NotDuplicates))
                {
                    string Where(Game g) => g.Source == SourceIds.Manual ? "Added .exe" : SourceIds.DisplayName(g.Source);
                    var buttons = group.Select(g => new DialogButton(group.Count(o => Where(o) == Where(g)) > 1
                        ? $"Keep {Where(g)} ({Path.GetFileName((g.ExePath ?? g.InstallPath ?? "").TrimEnd('\\'))})" : $"Keep {Where(g)}",
                        Run: () => _ = KeepOneAsync(g, group))).ToList();
                    buttons.Add(new("Not the same", Run: () => { S.NotDuplicates.Add(Duplicates.GroupKey(group)); Save(); _ = ReloadListsAsync(); }));
                    duplicates.Items.Add(new ListItem { Title = group[0].Title, Detail = string.Join(" \u00B7 ", group.Select(Where)), Buttons = buttons });
                }
                removed.Items.Clear();
                foreach (var r in await shell.Db.GetRemovedAsync())
                    removed.Items.Add(new ListItem
                    {
                        Title = r.Title, Detail = $"{SourceIds.DisplayName(r.Source)} \u00B7 removed {GameTileViewModel.Ago(r.RemovedAt)}",
                        Buttons = [new("Restore", Run: () => _ = RestoreGameAsync(r))],
                    });
                break;
            case "sources":
                await ReloadSourcesAsync();
                break;
            case "accounts":
                await Accounts.ReloadAsync();
                break;
        }
    }

    /// <summary>Hides the other copies (not removed, so Undo and the Hidden filter bring them back).</summary>
    async Task KeepOneAsync(Game keep, List<Game> group)
    {
        var others = group.Where(g => g.Id != keep.Id).Select(g => g.Id).ToHashSet();
        await shell.SetHiddenAsync(shell.Listed.Where(t => others.Contains(t.Id)).ToList(), true);
        await ReloadListsAsync();
    }

    async Task AddFolderAsync()
    {
        var d = new OpenFolderDialog { Title = "Choose a folder with games" };
        if (d.ShowDialog(Application.Current.MainWindow) != true) return;
        await shell.WatchFolderAsync(d.FolderName);
        await ReloadListsAsync();
    }

    async Task ScanFoldersAsync()
    {
        await shell.SyncAsync(SourceIds.Folder, announce: true);
        await ReloadListsAsync();
    }

    /// <summary>The folder's games leave the library with the next scan; their edits come back if the folder is added again.</summary>
    async Task RemoveFolderAsync(string folder)
    {
        S.ScanFolders.Remove(folder);
        Save();
        await shell.SyncAsync(SourceIds.Folder);
        await ReloadListsAsync();
    }

    async Task ClearAndScanAsync()
    {
        if (!await shell.ConfirmAsync("Clear the library and scan again?",
                "Every game found by a launcher or game folder is taken out, with its favourite, tags, changes and playtime recorded by this app, " +
                "and the removed games list is emptied. Then every launcher and folder is scanned again. Games you added yourself stay.\n\n" +
                "A backup is made first, so Restore in Data and privacy can undo this.", "Clear and scan", kind: ButtonKind.Danger)) return;
        try { await Task.Run(() => LibraryTransfer.BackupNow(shell.Db, AppPaths.Backups, AppSettings.BackupsToKeep)); }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Backup before clearing failed");
            shell.Toast.Show("The backup could not be made, so nothing was cleared.");
            return;
        }
        await shell.Db.ClearScannedGamesAsync();
        await shell.SyncAsync(null, announce: true);
        await ReloadListsAsync();
    }

    /// <summary>The biggest games not played for months, each with Uninstall (the game's own launcher removes the files).</summary>
    async Task FreeSpaceAsync()
    {
        var games = LibraryCleanup.BigAndUnplayed(shell.Listed.Select(t => t.Game), DateTime.UtcNow);
        if (games.Count == 0)
        {
            await shell.InfoAsync("Nothing to free up", $"No installed game of a known size has gone unplayed for {LibraryCleanup.UnplayedMonths} months.");
            return;
        }
        var pick = await shell.AskAsync(new DialogViewModel
        {
            Title = "Free up disk space",
            Text = $"Installed games not played for {LibraryCleanup.UnplayedMonths} months or more, biggest first. Together they take {LibraryCleanup.Size(games.Sum(g => g.SizeBytes ?? 0))}.",
            Choices = games.Select(g => new DialogChoice(g.Title,
                $"{LibraryCleanup.Size(g.SizeBytes ?? 0)} \u00B7 {SourceIds.DisplayName(g.Source)} \u00B7 {(g.LastPlayed is { } t ? "last played " + GameTileViewModel.Ago(t) : "never played")}",
                new DialogButton("Uninstall\u2026", g.Id))).ToList(),
            Buttons = [new("Close")],
        });
        if (pick is long id && shell.Tile(id) is { } tile) await shell.UninstallAsync(tile.Game);
    }

    async Task ForgetNotInstalledAsync()
    {
        var n = (await shell.Db.GetGamesAsync()).Count(g => !g.Installed && !g.IsManual && !g.Removed);
        if (n == 0) { await shell.InfoAsync("Nothing to forget", "Every game a launcher or folder found is installed."); return; }
        if (!await shell.ConfirmAsync($"Forget {n} {(n == 1 ? "game that is" : "games that are")} not installed?",
                "They leave the library with their playtime, tags and changes. Installed again, they come back as new games.\n\n" +
                "A backup is made first, so Restore in Data and privacy can undo this.", "Forget", kind: ButtonKind.Danger)) return;
        try { await Task.Run(() => LibraryTransfer.BackupNow(shell.Db, AppPaths.Backups, AppSettings.BackupsToKeep)); }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Backup before forgetting failed");
            shell.Toast.Show("The backup could not be made, so nothing was forgotten.");
            return;
        }
        var gone = await shell.Db.ForgetNotInstalledAsync();
        await shell.RefreshAsync();
        shell.Toast.Show($"{gone} {(gone == 1 ? "game" : "games")} forgotten");
        await ReloadListsAsync();
    }

    async Task RestoreGameAsync(RemovedGame r)
    {
        await shell.Db.RestoreAsync(r.GameId);
        await shell.RefreshAsync();
        shell.Toast.Show($"{r.Title} is back in the library");
        await ReloadListsAsync();
    }

    async Task ReloadSourcesAsync()
    {
        var list = new List<ListItem>();
        foreach (var src in shell.Sync.AllSources())
        {
            if (src.Id == SourceIds.Folder) continue; // game folders live under Library and sync
            var st = await Task.Run(() => src.DetectAsync(default));
            var id = src.Id;
            var cfg = S.Source(id);
            var n = shell.Shown.Count(t => t.Game.Source == id);
            var where = id == SourceIds.Folder ? $"{S.ScanFolders.Count} {(S.ScanFolders.Count == 1 ? "folder" : "folders")}"
                : !st.Installed ? "Not found on this PC" : cfg.Path is { Length: > 0 } p ? p : st.InstallPath ?? "Found automatically";
            var synced = cfg.LastSyncAt is { } at ? $"synced {Ago(at)}" : "not synced yet";
            var buttons = new List<DialogButton> { new("Sync", Run: () => _ = SyncSourceAsync(id)) };
            buttons.Add(new("Change folder", Run: () => _ = ChangeSourceFolderAsync(id)));
            if (cfg.Path is { Length: > 0 }) buttons.Add(new("Reset", Run: () => _ = ChangeSourceFolderAsync(id, reset: true)));
            list.Add(new ListItem
            {
                Title = SourceIds.DisplayName(id),
                Detail = $"{where} \u00B7 {n} {(n == 1 ? "game" : "games")} \u00B7 {synced}",
                Buttons = buttons,
                GetOn = () => S.Source(id).Enabled ?? st.Installed,
                // On: automatic if found (so it keeps working), else forced on. Off: always remembered.
                SetOn = v => { S.Source(id).Enabled = v ? (st.Installed ? null : true) : false; Save(); _ = shell.RefreshAsync(); },
            });
        }
        sources.Items.Clear();
        foreach (var i in list) sources.Items.Add(i);
    }

    static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago" : GameTileViewModel.Ago(utc);
    }

    async Task SyncSourceAsync(string id)
    {
        if (!shell.SourceEnabled(id)) { shell.Toast.Show($"{SourceIds.DisplayName(id)} is off. Turn it on first."); return; }
        await shell.SyncAsync(id, announce: true);
        await ReloadSourcesAsync();
    }

    async Task ChangeSourceFolderAsync(string id, bool reset = false)
    {
        if (reset) S.Source(id).Path = null;
        else
        {
            var d = new OpenFolderDialog { Title = id == SourceIds.Epic ? "Choose the Epic Games manifests folder" : $"Choose the {SourceIds.DisplayName(id)} folder" };
            if (d.ShowDialog(Application.Current.MainWindow) != true) return;
            S.Source(id).Path = d.FolderName;
        }
        Save();
        await shell.SyncAsync(id);
        await ReloadSourcesAsync();
    }

    /// <summary>First run: rename an account in a dialog (the Accounts page renames in place).</summary>
    public static async Task<bool> RenameAccountAsync(MainViewModel shell, Account a)
    {
        var d = new DialogViewModel
        {
            Title = $"Rename {a.Name}", Text = $"Only this app uses the name. Leave it empty to use the name from {SourceIds.DisplayName(a.Source)}.",
            InputLabel = "Name", Input = a.Nickname ?? "",
            Buttons = [new("Cancel"), new("Save", DialogViewModel.InputResult, ButtonKind.Primary)],
        };
        if (await shell.AskAsync(d) is not string name) return false;
        await shell.Db.SetAccountLookAsync(a.Source, a.SourceAccountId, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), a.Colour);
        await shell.RefreshAsync();
        return true;
    }

    /// <summary>Switches to another account and back, showing each step in the launch panel.</summary>
    async Task TestSwitchAsync()
    {
        var steam = shell.Sync.Steam;
        if (!steam.IsInstalled) { await shell.InfoAsync("Steam was not found", "Install Steam, or choose its folder under Launchers."); return; }
        var current = shell.SteamAccounts.FirstOrDefault(a => SteamInstall.ToAccountId(a.SourceAccountId) == steam.ActiveAccountId);
        var others = shell.SteamAccounts.Where(a => a != current).ToList();
        if (others.Count == 0) { await shell.InfoAsync("Only one account", "Add a second Steam account first."); return; }
        var target = others.Count == 1 ? others[0] : null;
        if (target is null)
        {
            var id = await shell.ChooseAccountAsync("Test with which account?", "Steam switches to it, then back.", others);
            target = others.FirstOrDefault(a => a.SourceAccountId == id);
            if (target is null) return;
        }
        if (!await shell.ConfirmAsync("Test account switching?", $"Steam closes and starts again twice: once for {target.Name}, then back to {current?.Name ?? "the current account"}.", "Run test")) return;
        if (!await shell.SwitchSteamAccountAsync(target, quiet: true)) return;
        if (current is not null && !await shell.SwitchSteamAccountAsync(current, quiet: true)) return;
        shell.Toast.Show(current is null ? "Switching works" : "Switching works, both ways");
    }

    // ---- data ----

    async Task ClearPlaytimeAsync()
    {
        if (!await shell.ConfirmAsync("Clear playtime history?", "Every session is deleted. A backup of the library is made first.", "Clear", kind: ButtonKind.Danger)) return;
        await Task.Run(() => LibraryTransfer.BackupNow(shell.Db, AppPaths.Backups, AppSettings.BackupsToKeep));
        await shell.Db.ClearPlaytimeAsync();
        await shell.RefreshAsync();
        shell.Toast.Show("Playtime history cleared");
    }

    async Task BackupNowAsync()
    {
        try
        {
            await Task.Run(() => LibraryTransfer.BackupNow(shell.Db, AppPaths.Backups, AppSettings.BackupsToKeep));
            S.LastBackupAt = DateTime.UtcNow;
            shell.SettingsStore.SaveQuietly();
            shell.Toast.Show("Library backed up");
        }
        catch (Exception e) { Serilog.Log.Warning(e, "Backup failed"); shell.Toast.Show("The backup could not be made. The library was not changed."); }
    }

    async Task RestoreAsync()
    {
        // The backups the app made, newest first, with their date and how many games they hold. Unreadable ones are left out.
        var backups = await Task.Run(() => LibraryTransfer.ListBackups(AppPaths.Backups).Take(8)
            .Select(f => (File: f, Games: LibraryDb.GamesIn(f), At: File.GetLastWriteTime(f))).Where(b => b.Games is not null).ToList());
        const string other = "file";
        var pick = backups.Count == 0 ? other : await shell.AskAsync(new DialogViewModel
        {
            Title = "Restore a backup",
            Text = "The library is replaced with the backup you choose. The current library is backed up first.",
            Choices = backups.Select(b => new DialogChoice(b.At.ToString("d MMM yyyy, HH:mm"), $"{b.Games} {(b.Games == 1 ? "game" : "games")} \u00B7 {GameTileViewModel.Ago(b.At.ToUniversalTime())}",
                new DialogButton("Restore", b.File))).ToList(),
            Buttons = [new("Choose a file\u2026", other), new("Cancel")],
        }) as string;
        if (pick is null) return;
        var chosen = pick;
        if (pick == other)
        {
            var d = new OpenFileDialog { InitialDirectory = AppPaths.Backups, Filter = "Library backups (library-*.db)|library-*.db" };
            if (d.ShowDialog(Application.Current.MainWindow) != true) return;
            chosen = d.FileName;
        }
        if (!await shell.ConfirmAsync("Restore this backup?", $"The library is replaced with {Path.GetFileName(chosen)}. The current library is backed up first.", "Restore")) return;
        try
        {
            await Task.Run(() => LibraryTransfer.BackupNow(shell.Db, AppPaths.Backups, AppSettings.BackupsToKeep + 1));
            shell.Db.RestoreFrom(chosen);
            await shell.RefreshAsync();
            shell.Toast.Show("Library restored");
        }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Restore failed");
            // A bad file says why (not a backup, damaged, from a newer version).
            shell.Toast.Show((e is InvalidDataException ? e.Message : "The backup could not be restored.") + " The library was not changed.");
        }
    }

    async Task ExportAsync()
    {
        var d = new SaveFileDialog { FileName = $"free-game-launcher-{DateTime.Now:yyyy-MM-dd}.json", Filter = "JSON (*.json)|*.json" };
        if (d.ShowDialog(Application.Current.MainWindow) != true) return;
        try { await LibraryTransfer.ExportAsync(shell.Db, d.FileName); shell.Toast.Show("Library exported"); }
        catch (Exception e) { Serilog.Log.Warning(e, "Export failed"); shell.Toast.Show("The library could not be exported."); }
    }

    async Task ImportAsync()
    {
        var d = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (d.ShowDialog(Application.Current.MainWindow) != true) return;
        try
        {
            var (applied, skipped) = await LibraryTransfer.ImportAsync(shell.Db, d.FileName);
            await shell.RefreshAsync();
            shell.Toast.Show($"Imported {applied} games" + (skipped > 0 ? $". {skipped} are not installed here yet" : ""));
        }
        catch (Exception e) { Serilog.Log.Warning(e, "Import failed"); shell.Toast.Show("That file could not be imported. Choose a file made with Export."); }
    }

    async Task ClearCoversAsync()
    {
        try { await Task.Run(shell.Covers.ClearCache); shell.Toast.Show("Cover cache cleared. Pictures you chose are kept"); }
        catch (Exception e) { Serilog.Log.Warning(e, "Clear covers failed"); shell.Toast.Show("The cover cache could not be cleared."); }
    }

    async Task CopyReportAsync()
    {
        var report = await Diagnostics.BuildReportAsync(shell.Db, S, shell.Sync.AllSources(), AppPaths.Logs);
        Clipboard.SetText(report);
        shell.Toast.Show("The report is on the clipboard");
    }

    async Task ResetAsync()
    {
        if (!await shell.ConfirmAsync("Reset all settings?", "Every setting goes back to its default.", "Reset", "Your games, playtime, game folders and launcher folders are kept.", ButtonKind.Danger)) return;
        // Folders are where the games are, not preferences: without them the next sync would mark those games as not installed.
        shell.SettingsStore.Replace(new AppSettings
        {
            FirstRunDone = true, Window = S.Window, ScanFolders = S.ScanFolders, NotDuplicates = S.NotDuplicates,
            Sources = S.Sources.Where(p => !string.IsNullOrWhiteSpace(p.Value.Path)).ToDictionary(p => p.Key, p => new SourceSettings { Path = p.Value.Path }),
        });
        foreach (var r in Sections.SelectMany(s => s.Rows)) r.Refresh();
        shell.Toast.Show("Settings reset");
    }

    static string UpdateHelp(string? status = null) => $"Version {UpdateService.Current.ToString(3)}. " + (status ?? "Checks for a newer release on GitHub");

    bool checkingUpdates;

    async Task CheckUpdatesAsync()
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        try
        {
            updates.Help = UpdateHelp("Checking\u2026");
            var latest = await UpdateService.LatestAsync();
            if (latest is null || !Updates.IsNewer(latest.Version, UpdateService.Current))
            {
                updates.Help = UpdateHelp("You have the latest version");
                return;
            }
            var v = latest.Version.ToString(3);
            updates.Help = UpdateHelp($"Version {v} is available");
            // Portable copies and developer builds were not installed by setup: show the release page instead.
            if (!UpdateService.IsInstalled || latest.SetupUrl is null)
            {
                if (await shell.ConfirmAsync($"Version {v} is available", "This copy was not installed with setup, so it cannot update itself.", "Open the download page"))
                    WindowsIntegration.Open(latest.PageUrl);
                return;
            }
            if (!await shell.ConfirmAsync($"Update to version {v}?", "The update is downloaded from GitHub and installed.", "Update",
                    "The app closes while it installs and opens again when it is done. Your games and settings are kept.")) return;
            updates.Help = UpdateHelp($"Downloading version {v}\u2026");
            var setup = await UpdateService.DownloadAsync(latest.SetupUrl);
            ((App)Application.Current).ExitForUpdate(setup);
        }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Update check failed");
            updates.Help = UpdateHelp("Could not reach GitHub. Check your connection and try again");
        }
        finally { checkingUpdates = false; }
    }
}
