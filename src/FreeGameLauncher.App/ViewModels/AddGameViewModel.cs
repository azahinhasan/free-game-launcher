using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core.Sources;
using Microsoft.Win32;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>"Add a game": one program by its file, or a folder whose games are all added.</summary>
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

    // ---- a folder: it joins Game folders, so every game in it (and any added later) shows up by itself ----

    [RelayCommand]
    async Task AddFolderAsync()
    {
        var d = new OpenFolderDialog { Title = "Choose a folder with games" };
        if (d.ShowDialog(Application.Current.MainWindow) != true) return;
        shell.Dialog = null;
        await shell.WatchFolderAsync(d.FolderName);
    }

    [RelayCommand]
    void Cancel() => shell.Dialog = null;
}
