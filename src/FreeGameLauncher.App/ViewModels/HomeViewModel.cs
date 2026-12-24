using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>One day of "Played this week".</summary>
public sealed record DayBar(string Day, double Hours, double Fraction)
{
    public string Value => Hours <= 0 ? "" : Hours < 10 ? $"{Hours:0.#}" : $"{Hours:0}";
}

/// <summary>Home: one large game, free games to keep (or recently added), a short list of games and weekly playtime.</summary>
public sealed partial class HomeViewModel(MainViewModel shell) : ObservableObject
{
    List<long> order = [];
    long? heroId;
    bool heroChosen;
    bool watchingDeals;

    public MainViewModel Shell => shell;

    [ObservableProperty] public partial GameTileViewModel? Hero { get; set; }

    partial void OnHeroChanged(GameTileViewModel? oldValue, GameTileViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsHero = false;
        if (newValue is not null) newValue.IsHero = true;
    }
    /// <summary>Three rows: 15 places (21 when the right column is hidden). Places stay empty only when the library has fewer games.</summary>
    public ObservableCollection<GameTileViewModel?> Covers { get; } = [];
    public ObservableCollection<GameTileViewModel> RecentlyAdded { get; } = [];
    /// <summary>The Deals page is on: the right column shows the games free to keep now.</summary>
    public bool ShowFree => shell.ShowDeals;
    public DealsViewModel Deals => shell.Deals;
    public ObservableCollection<DayBar> Week { get; } = [];
    [ObservableProperty] public partial string WeekTotal { get; set; } = "0 h";
    [ObservableProperty] public partial int Columns { get; set; } = 5;
    /// <summary>Narrower than the default window: no right column, and the covers take its room.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowSide), nameof(CanFoldSide), nameof(FoldName), nameof(FoldGlyph))] public partial bool IsNarrow { get; set; }
    /// <summary>The right column shows when the window is wide enough and it was not folded away.</summary>
    public bool ShowSide => !IsNarrow && !shell.Settings.HomeSideHidden;
    /// <summary>The fold button: only where the column could show.</summary>
    public bool CanFoldSide => !IsNarrow;
    public string FoldName => ShowSide ? "Hide the right column" : "Show the right column";
    public string FoldGlyph => ShowSide ? "\uE89F" : "\uE8A0"; // close pane, open pane

    /// <summary>The fold button. The view slides the column; this only remembers the choice and re-fills the covers.</summary>
    public void ToggleSide()
    {
        shell.Settings.HomeSideHidden = !shell.Settings.HomeSideHidden;
        shell.SettingsStore.SaveQuietly();
        OnPropertyChanged(nameof(ShowSide));
        OnPropertyChanged(nameof(FoldName));
        OnPropertyChanged(nameof(FoldGlyph));
        Fill();
    }
    /// <summary>Sales on now: only with the Deals page on and a sale running.</summary>
    public bool ShowSales => ShowFree && shell.Deals.SalesNowAll.Count > 0;
    public bool ShowWeek => shell.Settings.TrackPlaytime && shell.Settings.HomePlaytime;
    public int GameCount => shell.Shown.Count();
    public string SeeAllLabel => $"See all {GameCount}";

    /// <summary>Called when Home opens: picks the order of the covers, which then stays put while the page is open.</summary>
    public void OnShown()
    {
        if (!watchingDeals) { watchingDeals = true; shell.Deals.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DealsViewModel.SalesNowAll)) OnPropertyChanged(nameof(ShowSales)); }; }
        var visible = Visible().ToList();
        // Recently played first; games never played fill the rest by name.
        order = visible.OrderByDescending(t => t.Game.LastPlayed ?? DateTime.MinValue)
            .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).Select(t => t.Id).ToList();
        if (!heroChosen || heroId is null || shell.Tile(heroId.Value) is null) ChooseHero(visible);
        Fill();
        _ = LoadWeekAsync();
    }

    /// <summary>Last played, or a random favourite chosen once each time the app opens.</summary>
    void ChooseHero(List<GameTileViewModel> visible)
    {
        heroChosen = true;
        var favourites = visible.Where(t => t.Game.Favourite && t.Game.Installed).ToList();
        heroId = (shell.Settings.HomeHero == HomeHero.RandomFavourite && favourites.Count > 0
            ? favourites[Random.Shared.Next(favourites.Count)]
            : visible.Where(t => t.Game.Installed || t.Game.FileMissing).OrderByDescending(t => t.Game.LastPlayed ?? DateTime.MinValue).FirstOrDefault()
              ?? visible.FirstOrDefault())?.Id;
    }

    IEnumerable<GameTileViewModel> Visible() =>
        shell.Shown;

    /// <summary>Library reloaded while Home is open: keep the order, drop games that are gone, add new ones at the end.</summary>
    public void OnLibraryChanged()
    {
        var visible = Visible().Select(t => t.Id).ToHashSet();
        order = order.Where(visible.Contains).Concat(visible.Except(order)).ToList();
        if (heroId is { } h && !visible.Contains(h)) { heroChosen = false; heroId = null; }
        if (heroId is null) ChooseHero(Visible().ToList());
        Fill();
        _ = LoadWeekAsync();
    }

    public void SetNarrow(bool narrow)
    {
        if (narrow == IsNarrow) return;
        IsNarrow = narrow;
        Fill();
    }

    void Fill()
    {
        Columns = ShowSide ? 5 : 7;
        var count = Columns * 3;
        Covers.Clear();
        foreach (var id in order.Take(count)) Covers.Add(shell.Tile(id));
        while (Covers.Count < count) Covers.Add(null);
        Hero = heroId is { } h ? shell.Tile(h) : null;
        FillRecent();
        OnPropertyChanged(nameof(ShowFree));
        OnPropertyChanged(nameof(ShowSales));
        OnPropertyChanged(nameof(ShowWeek));
        OnPropertyChanged(nameof(SeeAllLabel));
    }

    /// <summary>"Recently added", shown in place of "Free to keep" when the Deals page is off: the newest games found.</summary>
    void FillRecent()
    {
        RecentlyAdded.Clear();
        if (ShowFree) return;
        foreach (var t in Visible().OrderByDescending(t => t.Game.FirstSeen).Take(6)) RecentlyAdded.Add(t);
    }

    async Task LoadWeekAsync()
    {
        if (!ShowWeek) return;
        var now = DateTime.Now;
        var sessions = await shell.Db.GetSessionsSinceAsync(WeekPlaytime.StartOfWeek(now).AddDays(-1).ToUniversalTime());
        var hours = WeekPlaytime.Hours(sessions, now);
        var max = Math.Max(hours.Max(), 0.0001);
        string[] days = ["M", "T", "W", "T", "F", "S", "S"];
        Week.Clear();
        for (var i = 0; i < 7; i++) Week.Add(new DayBar(days[i], hours[i], hours[i] / max));
        var total = hours.Sum();
        WeekTotal = total < 10 ? $"{total:0.#} h" : $"{total:0} h";
    }

    [RelayCommand]
    void ShowGame(GameTileViewModel? tile)
    {
        if (tile is null) return;
        heroId = tile.Id;
        Hero = tile;
    }

    [RelayCommand]
    Task PlayHeroAsync() => shell.PlayAsync(Hero);

    [RelayCommand]
    void HeroDetails() => shell.OpenDetails(Hero);

    [RelayCommand]
    void SeeAll() => shell.Navigate(Tab.Library);

    [RelayCommand]
    void SeeDeals() => shell.Navigate(Tab.Deals);

    [RelayCommand]
    void OpenGame(GameTileViewModel? tile) => shell.OpenDetails(tile);
}
