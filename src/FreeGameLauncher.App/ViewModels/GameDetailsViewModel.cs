using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using Microsoft.Win32;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>The side panel for one game. Changes save when a field loses focus; there is no Save button.</summary>
public sealed partial class GameDetailsViewModel : ObservableObject
{
    readonly MainViewModel shell;

    public GameDetailsViewModel(MainViewModel shell, GameTileViewModel tile)
    {
        this.shell = shell;
        Tile = tile;
        var g = tile.Game;
        Title = g.Title;
        Tags = string.Join(", ", g.Tags);
        Arguments = g.Arguments ?? "";
        Notes = g.Notes ?? "";
        ProcessName = g.ProcessName ?? "";
        WorkingDir = g.WorkingDir ?? "";
        RunAsAdmin = g.RunAsAdmin;
        AccountOptions = [new Choice(null, g.Source == SourceIds.Steam ? "Found automatically" : "Ask when I play"), .. shell.AccountsOf(g.Source).Select(a => new Choice(a.SourceAccountId, shell.NameOf(a)))];
        account = AccountOptions.FirstOrDefault(o => (string?)o.Value == g.AccountId) ?? AccountOptions[0];
        loaded = true;
        _ = LoadPlaytimeAsync();
    }

    readonly bool loaded;
    public GameTileViewModel Tile { get; }
    Game G => Tile.Game;

    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] public partial string Tags { get; set; }
    [ObservableProperty] public partial string Arguments { get; set; }
    [ObservableProperty] public partial string Notes { get; set; }
    [ObservableProperty] public partial string ProcessName { get; set; }
    [ObservableProperty] public partial string WorkingDir { get; set; }
    [ObservableProperty] public partial bool RunAsAdmin { get; set; }

    public bool IsSteam => G.Source == SourceIds.Steam;
    public bool IsExe => SourceIds.StartsExe(G.Source);
    public bool HasFolder => G.InstallPath is not null || G.ExePath is not null;
    public string? GameFile => G.ExePath;
    public bool HasCustomCover => G.CustomCover is not null;
    public bool HasAccountChoice => shell.AccountsOf(G.Source).Count > 1;
    public IReadOnlyList<Choice> AccountOptions { get; }

    // ---- this game's playtime ----

    public System.Collections.ObjectModel.ObservableCollection<DayBar> Week { get; } = [];
    [ObservableProperty] public partial string WeekTotal { get; set; } = "0 h";
    [ObservableProperty] public partial string LastSession { get; set; } = "None yet";
    [ObservableProperty] public partial string SessionCount { get; set; } = "0";
    public string TotalPlaytime => G.Playtime == TimeSpan.Zero ? "0 h" : GameTileViewModel.Hours(G.Playtime);
    public bool ShowPlaytime => shell.Settings.TrackPlaytime;

    /// <summary>Total (Steam's own count included), this week by day, the last session and how many sessions this app recorded.</summary>
    async Task LoadPlaytimeAsync()
    {
        var sessions = (await shell.Db.GetSessionsAsync(G.Id)).Where(s => s.EndedAt is not null).ToList();
        var hours = WeekPlaytime.Hours(sessions, DateTime.Now);
        var max = Math.Max(hours.Max(), 0.0001);
        string[] days = ["M", "T", "W", "T", "F", "S", "S"];
        for (var i = 0; i < 7; i++) Week.Add(new DayBar(days[i], hours[i], hours[i] / max));
        var week = hours.Sum();
        WeekTotal = week <= 0 ? "0 h" : GameTileViewModel.Hours(TimeSpan.FromHours(week));
        SessionCount = sessions.Count.ToString();
        if (sessions.MaxBy(s => s.StartedAt) is { } last)
            LastSession = $"{GameTileViewModel.Hours(last.EndedAt!.Value - last.StartedAt)}, {GameTileViewModel.Ago(last.StartedAt)}";
    }

    /// <summary>Playtime, last played, size and launcher, in one line.</summary>
    public IEnumerable<string> Facts => new[] { ShowPlaytime ? "" : Tile.PlaytimeShort, Tile.LastPlayedText, Tile.SizeText, Tile.SourceName }.Where(s => s.Length > 0);

    Choice account;
    public Choice Account
    {
        get => account;
        set
        {
            if (value is null || value == account) return;
            account = value;
            OnPropertyChanged();
            if (loaded) _ = SaveAsync();
        }
    }

    partial void OnRunAsAdminChanged(bool value) { if (loaded) _ = SaveAsync(); }

    static string? Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Saves what differs from the game now. Called when a field loses focus.</summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        var title = Clean(Title);
        var edits = new GameEdits(
            title is null || title == G.ScannedTitle ? null : title,
            G.CustomCover, Clean(Notes), (string?)account.Value, Clean(Arguments),
            IsExe ? Clean(WorkingDir) : G.WorkingDir, IsExe && RunAsAdmin, Clean(ProcessName));
        var changed = edits != G.Edits;
        if (changed) await shell.Db.SaveEditsAsync(G.Id, edits);

        var wanted = Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var t in G.Tags.Where(t => !wanted.Contains(t, StringComparer.OrdinalIgnoreCase))) { await shell.Db.RemoveTagAsync(G.Id, t); changed = true; }
        var add = wanted.Where(t => !G.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var t in add) await shell.Db.AddTagAsync([G.Id], t);
        if (changed || add.Count > 0) await shell.RefreshAsync();
        if (title is null) Title = G.Title; // an empty title goes back to the scanned one
        Refresh();
    }

    void Refresh()
    {
        OnPropertyChanged(nameof(Facts));
        OnPropertyChanged(nameof(HasCustomCover));
        OnPropertyChanged(nameof(GameFile));
    }

    [RelayCommand]
    Task PlayAsync() => shell.PlayAsync(Tile);

    [RelayCommand]
    async Task FavouriteAsync() => await shell.ToggleFavouriteAsync(Tile);

    [RelayCommand]
    void OpenFolder() => shell.OpenFolder(G);

    [RelayCommand]
    async Task ChooseCoverAsync()
    {
        var d = new OpenFileDialog { Title = "Choose a picture", Filter = "Pictures (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp" };
        if (d.ShowDialog(Application.Current.MainWindow) != true) return;
        await shell.Db.SaveEditsAsync(G.Id, G.Edits with { CustomCover = d.FileName });
        await shell.RefreshAsync();
        Refresh();
    }

    [RelayCommand]
    async Task ResetCoverAsync()
    {
        await shell.Db.SaveEditsAsync(G.Id, G.Edits with { CustomCover = null });
        await shell.RefreshAsync();
        Refresh();
    }

    [RelayCommand]
    async Task LocateAsync()
    {
        await shell.LocateAsync(Tile);
        Refresh();
    }

    [RelayCommand]
    async Task BrowseWorkingDirAsync()
    {
        var d = new OpenFolderDialog { Title = "Working folder" };
        if (d.ShowDialog(Application.Current.MainWindow) != true) return;
        WorkingDir = d.FolderName;
        await SaveAsync();
    }

    /// <summary>Back to the scanned values. Favourite, hidden, tags and playtime are kept.</summary>
    [RelayCommand]
    async Task ResetChangesAsync()
    {
        if (!await shell.ConfirmAsync($"Reset {G.Title}?", "The title, picture, notes, account, launch options and process name go back to what the scan found.",
                "Reset", "Favourite, tags and playtime are kept.")) return;
        await shell.Db.ResetEditsAsync(G.Id);
        await shell.RefreshAsync();
        shell.Details = new GameDetailsViewModel(shell, Tile);
    }

    [RelayCommand]
    async Task RemoveAsync() => await shell.RemoveAsync([Tile]);

    [RelayCommand]
    void Close() => shell.Details = null;

    public string WorkingDirHint => G.ExePath is { } exe ? Path.GetDirectoryName(exe) ?? "" : "";
}
