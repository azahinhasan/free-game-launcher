using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core.Sources;
using Microsoft.Win32;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>A program found by a folder scan, ticked to add.</summary>
public sealed partial class FoundGame(string exe) : ObservableObject
{
    public string Exe { get; } = exe;
    [ObservableProperty] public partial bool Add { get; set; } = true;
    [ObservableProperty] public partial string Title { get; set; } = ManualGames.SuggestTitle(exe);
}

/// <summary>"Add a game": one program by its file, or the games found in a folder.</summary>
public sealed partial class AddGameViewModel : ObservableObject
{
    readonly MainViewModel shell;

    public AddGameViewModel(MainViewModel shell, string? file)
    {
        this.shell = shell;
        if (file is not null) ExePath = file;
    }

    // ---- one game ----

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string ExePath { get; set; } = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "";
    [ObservableProperty] public partial bool RunAsAdmin { get; set; }
    /// <summary>Set when the same file was already added.</summary>
    [ObservableProperty] public partial GameTileViewModel? Duplicate { get; set; }

    partial void OnExePathChanged(string value)
    {
        var path = value.Trim().Trim('"');
        Duplicate = File.Exists(path) ? shell.Listed.FirstOrDefault(t => string.Equals(t.Game.ExePath, path, StringComparison.OrdinalIgnoreCase)) : null;
        // Choosing a file fills in the title.
        if (File.Exists(path)) Title = ManualGames.SuggestTitle(path);
    }

    bool CanAdd() => File.Exists(ExePath.Trim().Trim('"')) && Title.Trim().Length > 0 && Duplicate is null;

    [RelayCommand]
    void Browse()
    {
        var d = new OpenFileDialog { Title = "Choose the file that starts the game", Filter = "Programs and shortcuts (*.exe;*.lnk)|*.exe;*.lnk", DereferenceLinks = false };
        if (d.ShowDialog(Application.Current.MainWindow) == true) ExePath = d.FileName;
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    async Task AddAsync()
    {
        var exe = ExePath.Trim().Trim('"');
        var id = await shell.Db.AddManualGameAsync(Title.Trim(), exe, string.IsNullOrWhiteSpace(Arguments) ? null : Arguments.Trim(), null, RunAsAdmin);
        shell.Dialog = null;
        await shell.RefreshAsync();
        shell.Toast.Show($"{Title.Trim()} added");
        if (shell.Tile(id) is { } t) shell.OpenDetails(t);
    }

    [RelayCommand]
    void OpenDuplicate()
    {
        if (Duplicate is not { } d) return;
        shell.Dialog = null;
        shell.OpenDetails(d);
    }

    // ---- a folder ----

    [ObservableProperty] public partial bool FolderMode { get; set; }
    [ObservableProperty] public partial string Folder { get; set; } = "";
    [ObservableProperty] public partial bool KeepWatching { get; set; } = true;
    [ObservableProperty] public partial bool Scanning { get; set; }
    [ObservableProperty] public partial string? ScanMessage { get; set; }
    public ObservableCollection<FoundGame> Found { get; } = [];

    [RelayCommand]
    void ToggleMode() => FolderMode = !FolderMode;

    [RelayCommand]
    async Task BrowseFolderAsync()
    {
        var d = new OpenFolderDialog { Title = "Choose a folder with games" };
        if (d.ShowDialog(Application.Current.MainWindow) != true) return;
        Folder = d.FolderName;
        await ScanAsync();
    }

    [RelayCommand]
    async Task ScanAsync()
    {
        var folder = Folder.Trim();
        Found.Clear();
        if (!Directory.Exists(folder)) { ScanMessage = "That folder was not found."; return; }
        Scanning = true;
        ScanMessage = "Looking for games…";
        try
        {
            var known = shell.Listed.Select(t => t.Game.ExePath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var exe in await Task.Run(() => ManualGames.ScanFolder(folder, default)))
                if (!known.Contains(exe)) Found.Add(new FoundGame(exe));
            ScanMessage = Found.Count == 0 ? "No new games were found in that folder." : null;
        }
        catch (Exception e)
        {
            Serilog.Log.Warning(e, "Folder scan failed");
            ScanMessage = "That folder could not be read.";
        }
        finally { Scanning = false; }
    }

    /// <summary>Adds the ticked games. "Keep watching" also adds games that appear in the folder later.</summary>
    [RelayCommand]
    async Task AddFoundAsync()
    {
        var folder = Folder.Trim();
        if (!Directory.Exists(folder)) { ScanMessage = "Choose a folder first."; return; }
        var picked = Found.Where(f => f.Add && f.Title.Trim().Length > 0).ToList();
        foreach (var f in picked) await shell.Db.AddManualGameAsync(f.Title.Trim(), f.Exe);
        shell.Dialog = null;
        if (KeepWatching) await shell.WatchFolderAsync(folder);
        else await shell.RefreshAsync();
        shell.Toast.Show(picked.Count > 0 ? $"{picked.Count} {(picked.Count == 1 ? "game" : "games")} added" : KeepWatching ? "The folder is watched for new games" : "Nothing was added");
    }

    [RelayCommand]
    void Cancel() => shell.Dialog = null;
}
