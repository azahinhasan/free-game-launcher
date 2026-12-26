using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Sync;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>
/// Settings, Storage: where the games' disk space goes (by launcher, by drive and folder), the biggest games, the games
/// not played for months, and what the app's own data takes. Uninstalling is done by the game's launcher, never by this app.
/// </summary>
public sealed partial class StorageViewModel : ObservableObject
{
    readonly MainViewModel shell;
    bool loaded;

    public StorageViewModel(MainViewModel shell)
    {
        this.shell = shell;
        // A game was installed, uninstalled or measured while the page is open.
        shell.LibraryChanged += () => { if (loaded) _ = ReloadAsync(); };
    }

    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? NotCounted { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<LauncherShare> Launchers { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DriveShare> Drives { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<GameSpace> Biggest { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<GameSpace> Unplayed { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<GameSpace> AppData { get; private set; } = [];
    public bool HasGames => Launchers.Count > 0;
    public bool NothingUnplayed => Unplayed.Count == 0;
    public string UnplayedTitle => $"Not played for {LibraryCleanup.UnplayedMonths} months";

    public async Task ReloadAsync()
    {
        loaded = true;
        var games = shell.Listed.Select(t => t.Game).ToList();
        var sized = StorageReport.Sized(games).ToList();
        var total = sized.Sum(g => g.SizeBytes ?? 0);
        Summary = sized.Count == 0 ? "No installed game has a known size yet. Sizes are measured after a sync."
            : $"{sized.Count} {(sized.Count == 1 ? "game takes" : "games take")} {LibraryCleanup.Size(total)} on this PC";
        var unknown = games.Count(g => g.Installed && !g.Removed && g.SizeBytes is not > 0);
        NotCounted = unknown == 0 ? null : $"{unknown} {(unknown == 1 ? "game is" : "games are")} not counted: the size is not known (a folder shared by several games, or not measured yet).";

        Launchers = StorageReport.ByLauncher(games).Select((g, i) => new LauncherShare(
            g.Key == SourceIds.Manual ? "Added by hand" : SourceIds.DisplayName(g.Key),
            $"{g.Games} {(g.Games == 1 ? "game" : "games")} \u00B7 {LibraryCleanup.Size(g.Bytes)} \u00B7 {Percent(g.Bytes, total)}",
            g.Bytes, AccountsViewModel.ColourBrush(i < AccountsViewModel.Palette.Length ? AccountsViewModel.Palette[i] : MoreColours[(i - AccountsViewModel.Palette.Length) % MoreColours.Length]))).ToList();

        Drives = StorageReport.ByDrive(games).Select(d => Drive(d, games)).ToList();
        Biggest = sized.OrderByDescending(g => g.SizeBytes).Take(10).Select(Row).ToList();
        Unplayed = LibraryCleanup.BigAndUnplayed(games, DateTime.UtcNow).Select(Row).ToList();
        OnPropertyChanged(nameof(HasGames));
        OnPropertyChanged(nameof(NothingUnplayed));

        // The app's own folders are added up off the window's thread.
        var (covers, backups, logs) = await Task.Run(() => (SyncEngine.FolderSize(AppPaths.Covers) ?? 0, SyncEngine.FolderSize(AppPaths.Backups) ?? 0, SyncEngine.FolderSize(AppPaths.Logs) ?? 0));
        AppData =
        [
            new("Cover pictures", $"{LibraryCleanup.Size(covers)} \u00B7 downloaded again when needed", "Clear", new AsyncRelayCommand(ClearCoversAsync)),
            new("Library backups", $"{LibraryCleanup.Size(backups)} \u00B7 the last {FreeGameLauncher.Core.Settings.AppSettings.BackupsToKeep} are kept", "Open folder", new RelayCommand(() => Open(AppPaths.Backups))),
            new("Logs", $"{LibraryCleanup.Size(logs)} \u00B7 14 days are kept", "Open folder", new RelayCommand(() => Open(AppPaths.Logs))),
        ];
    }

    // The account colours are 7; a PC can have more launchers than that, and two parts of one bar must not look the same.
    static readonly string[] MoreColours = ["#B8C2BD", "#9AD0A5", "#D9B38C"];

    static string Percent(long part, long whole) => whole <= 0 ? "0%" : part * 100 / whole is var p and >= 1 ? $"{p}%" : "under 1%";

    static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        WindowsIntegration.OpenFolder(folder);
    }

    async Task ClearCoversAsync()
    {
        try { await Task.Run(shell.Covers.ClearCache); shell.Toast.Show("Cover cache cleared. Pictures you chose are kept"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Serilog.Log.Warning(e, "Clear covers failed"); shell.Toast.Show("The cover cache could not be cleared."); }
        await ReloadAsync();
    }

    /// <summary>A drive: its games against its other files and its free space, then its folders that hold games.</summary>
    static DriveShare Drive(StorageGroup d, IReadOnlyList<Game> games)
    {
        long size = 0, free = 0;
        var label = "";
        try
        {
            var info = new DriveInfo(d.Key);
            if (info.IsReady) (size, free, label) = (info.TotalSize, info.AvailableFreeSpace, info.VolumeLabel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { /* a drive that is not connected: only the games' size is shown */ }
        var name = d.Key.TrimEnd('\\') + (label.Length > 0 ? $"  {label}" : "");
        var detail = $"Games {LibraryCleanup.Size(d.Bytes)}" + (size > 0 ? $" \u00B7 {LibraryCleanup.Size(free)} free of {LibraryCleanup.Size(size)}" : "");
        var folders = StorageReport.ByFolder(games, d.Key).Select(f => new GameSpace(f.Key,
            $"{f.Games} {(f.Games == 1 ? "game" : "games")} \u00B7 {LibraryCleanup.Size(f.Bytes)}", "Open folder", new RelayCommand(() => WindowsIntegration.OpenFolder(f.Key)))).ToList();
        return new DriveShare(name, detail, d.Bytes, Math.Max(0, size - free - d.Bytes), free, folders);
    }

    /// <summary>A game with what frees its space: Uninstall through its launcher, or its folder when no launcher owns it.</summary>
    GameSpace Row(Game g)
    {
        var played = g.LastPlayed is { } t ? "last played " + GameTileViewModel.Ago(t) : "never played";
        var detail = $"{LibraryCleanup.Size(g.SizeBytes ?? 0)} \u00B7 {(g.IsManual ? "Added by hand" : SourceIds.DisplayName(g.Source))} \u00B7 {played}";
        return g.Source is SourceIds.Folder or SourceIds.Manual
            ? new GameSpace(g.Title, detail, "Open folder", new RelayCommand(() => { if (StorageReport.FolderOf(g) is { } f) WindowsIntegration.OpenFolder(f); }))
            : new GameSpace(g.Title, detail, "Uninstall\u2026", new AsyncRelayCommand(() => shell.UninstallAsync(g)));
    }
}

/// <summary>One launcher's part of the bar, and its line under it.</summary>
public sealed record LauncherShare(string Name, string Detail, double Weight, Brush Colour);

/// <summary>One drive: the three parts of its bar (games, other files, free) and its folders that hold games.</summary>
public sealed record DriveShare(string Name, string Detail, double Games, double Other, double Free, IReadOnlyList<GameSpace> Folders);

/// <summary>A row with one button: a game, a folder, or part of the app's own data.</summary>
public sealed record GameSpace(string Title, string Detail, string Button, System.Windows.Input.ICommand Press);
