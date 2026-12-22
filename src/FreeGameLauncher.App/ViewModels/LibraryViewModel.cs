using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>A filter chip with its count. Key: "all", "fav", "hidden", "src:&lt;source&gt;", or "acc:&lt;steamid&gt;" in the account row.</summary>
public sealed partial class Chip(string key, string label, int count) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public int Count { get; } = count;
    public string Text => $"{Label} {Count}";
    [ObservableProperty] public partial bool IsChecked { get; set; }
}

/// <summary>The Library: filter chips, sort, select mode and the virtualised cover wall.</summary>
public sealed partial class LibraryViewModel(MainViewModel shell) : ObservableObject
{
    const double Gap = 16;
    List<GameTileViewModel> visible = [];
    GameTileViewModel? anchor;
    double width = 1200;
    string chipKey = "all";
    string accountKey = ""; // an account under its launcher chip; empty is all accounts
    bool loadingChips;

    public MainViewModel Shell => shell;
    public ObservableCollection<Chip> Chips { get; } = [];
    public ObservableCollection<Chip> AccountChips { get; } = [];
    public bool ShowAccountChips => AccountChips.Count > 0;
    public ObservableCollection<GameRow> Rows { get; } = [];
    public IReadOnlyList<Choice> SortOptions { get; } =
    [
        new(SortBy.LastPlayed, "Last played"), new(SortBy.Title, "Title"), new(SortBy.Playtime, "Most played"),
        new(SortBy.DateAdded, "Recently added"), new(SortBy.Size, "Size"),
    ];

    [ObservableProperty] public partial bool SelectMode { get; set; }
    [ObservableProperty] public partial int SelectedCount { get; set; }
    [ObservableProperty] public partial double TileWidth { get; set; } = 176;
    [ObservableProperty] public partial double TileHeight { get; set; } = 264;
    [ObservableProperty] public partial bool NoMatch { get; set; }

    public bool ShowTitles => shell.Settings.ShowTitles;
    public string SelectedText => $"{SelectedCount} selected";

    public Choice Sort
    {
        get => SortOptions.FirstOrDefault(o => (SortBy)o.Value! == shell.Settings.SortBy) ?? SortOptions[0];
        set
        {
            if (value?.Value is not SortBy s || s == shell.Settings.SortBy) return;
            shell.Settings.SortBy = s;
            shell.SettingsStore.SaveQuietly();
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    double MinWidth => shell.Settings.CoverSize switch { CoverSize.Small => 140, CoverSize.Large => 236, _ => 176 };

    public void ApplyFilter()
    {
        BuildChips();
        var s = shell.Settings;
        var query = new LibraryQuery
        {
            Search = shell.Search,
            View = chipKey switch { "fav" => LibraryView.Favourites, "hidden" => LibraryView.Hidden, _ => LibraryView.All },
            Account = accountKey.Length > 0 ? accountKey : null,
            Source = chipKey.StartsWith("src:") ? chipKey[4..] : null,
            Installed = s.ShowNotInstalled ? InstalledFilter.Any : InstalledFilter.Installed,
            Sort = s.SortBy,
            FavouritesFirst = false,
        };
        visible = query.Apply(shell.Listed.Select(t => t.Game)).Select(g => shell.Tile(g.Id)!).ToList();
        foreach (var t in shell.Listed.Except(visible)) t.IsSelected = false;
        NoMatch = visible.Count == 0;
        UpdateSelected();
        OnPropertyChanged(nameof(ShowTitles));
        Layout(force: true);
    }

    /// <summary>Only chips for launchers that have games; Hidden is always last. Steam's accounts get their own row under it.</summary>
    void BuildChips()
    {
        var shown = shell.Shown.ToList();
        var chips = new List<Chip> { new("all", "All", shown.Count), new("fav", "Favourites", shown.Count(t => t.Game.Favourite)) };
        foreach (var src in SourceIds.All)
            if (shown.Count(t => t.Game.Source == src) is > 0 and var n) chips.Add(new($"src:{src}", src == SourceIds.Manual ? "Added" : SourceIds.DisplayName(src), n));
        chips.Add(new("hidden", "Hidden", shell.Listed.Count(t => t.Game.Hidden)));
        if (chips.All(c => c.Key != chipKey)) chipKey = "all";

        var accounts = new List<Chip>();
        if (chipKey.StartsWith("src:"))
        {
            var src = chipKey[4..];
            var mine = shown.Where(t => t.Game.Source == src).ToList();
            foreach (var a in shell.AccountsOf(src))
                if (mine.Count(t => t.Game.Account == a.SourceAccountId) is var n && (n > 0 || a.SourceAccountId == accountKey))
                    accounts.Add(new($"acc:{a.SourceAccountId}", shell.NameOf(a), n));
            // Worth a row only when the games are spread over more than one account, or one was chosen (Show its games).
            if (accounts.Count > 1 || accountKey.Length > 0 && accounts.Count == 1) accounts.Insert(0, new("acc:", "All accounts", mine.Count));
            else accounts.Clear();
        }
        if (accounts.All(c => c.Key != $"acc:{accountKey}")) accountKey = "";

        loadingChips = true;
        Fill(Chips, chips, () => chipKey, k => { chipKey = k; accountKey = ""; });
        Fill(AccountChips, accounts, () => $"acc:{accountKey}", k => accountKey = k[4..]);
        loadingChips = false;
        OnPropertyChanged(nameof(ShowAccountChips));
    }

    /// <summary>Accounts page, "Show its games": the launcher's chip, then the account's.</summary>
    public void ShowAccount(string source, string accountId)
    {
        chipKey = $"src:{source}";
        accountKey = accountId;
    }

    void Fill(ObservableCollection<Chip> target, List<Chip> chips, Func<string> current, Action<string> choose)
    {
        target.Clear();
        foreach (var c in chips)
        {
            c.IsChecked = c.Key == current();
            c.PropertyChanged += (_, e) => { if (!loadingChips && e.PropertyName == nameof(Chip.IsChecked) && c.IsChecked) { choose(c.Key); ApplyFilter(); } };
            target.Add(c);
        }
    }

    /// <summary>Columns fill the width; each cover is at least the size chosen in Settings, in a 2:3 shape.</summary>
    public void SetWidth(double w)
    {
        width = w;
        Layout(force: false);
    }

    int columns;

    void Layout(bool force)
    {
        var cols = Math.Max(1, (int)((width + Gap) / (MinWidth + Gap)));
        var tileW = Math.Floor((width - Gap * (cols - 1)) / cols);
        if (!force && cols == columns && Math.Abs(tileW - TileWidth) < 0.5) return;
        columns = cols;
        TileWidth = tileW;
        TileHeight = Math.Round(tileW * 1.5);
        Rows.Clear();
        foreach (var chunk in visible.Chunk(cols)) Rows.Add(new GameRow(chunk));
    }

    // ---- clicking covers ----

    /// <summary>Click opens details; in select mode it ticks the cover, and Shift selects a range.</summary>
    public void Click(GameTileViewModel tile, bool shift)
    {
        if (!SelectMode) { shell.OpenDetails(tile); return; }
        if (shift && anchor is not null && visible.Contains(anchor))
        {
            var (a, b) = (visible.IndexOf(anchor), visible.IndexOf(tile));
            for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) visible[i].IsSelected = true;
        }
        else
        {
            tile.IsSelected = !tile.IsSelected;
            anchor = tile;
        }
        UpdateSelected();
    }

    /// <summary>Right-click on a ticked cover acts on the whole selection.</summary>
    public IReadOnlyList<GameTileViewModel>? SelectionFor(GameTileViewModel tile) =>
        SelectMode && tile.IsSelected ? Selected : null;

    List<GameTileViewModel> Selected => visible.Where(t => t.IsSelected).ToList();

    void UpdateSelected()
    {
        SelectedCount = visible.Count(t => t.IsSelected);
        OnPropertyChanged(nameof(SelectedText));
    }

    [RelayCommand]
    void ToggleSelect()
    {
        SelectMode = !SelectMode;
        foreach (var t in shell.Listed) t.IsSelected = false;
        anchor = null;
        UpdateSelected();
    }

    /// <summary>Picks from the games shown now and opens its details. It does not start the game.</summary>
    [RelayCommand]
    void SurpriseMe()
    {
        var pool = visible.Where(t => t.Game.Installed).ToList();
        if (pool.Count == 0) pool = visible;
        if (pool.Count > 0) shell.OpenDetails(pool[Random.Shared.Next(pool.Count)]);
    }

    [RelayCommand]
    async Task FavouriteSelectedAsync() { if (Selected is { Count: > 0 } s) await shell.SetFavouriteAsync(s); }

    [RelayCommand]
    async Task TagSelectedAsync() => await shell.AddTagAsync(Selected);

    [RelayCommand]
    async Task HideSelectedAsync()
    {
        if (Selected is not { Count: > 0 } s) return;
        await shell.SetHiddenAsync(s, chipKey != "hidden");
    }

    [RelayCommand]
    async Task RemoveSelectedAsync() => await shell.RemoveAsync(Selected);

    [RelayCommand]
    void ClearSearch()
    {
        shell.Search = "";
        chipKey = "all";
        ApplyFilter();
    }

    public bool HiddenChipActive => chipKey == "hidden";
}
