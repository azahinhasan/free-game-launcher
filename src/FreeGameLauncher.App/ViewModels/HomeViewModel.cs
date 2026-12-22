using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>A row of the Accounts card: a Steam account with Switch, or another launcher.</summary>
public sealed record AccountRow(string Title, string Detail, bool IsActive, bool CanSwitch, IRelayCommand? Switch, string? SwitchName = null);

/// <summary>One day of "Played this week".</summary>
public sealed record DayBar(string Day, double Hours, double Fraction)
{
    public string Value => Hours <= 0 ? "" : Hours < 10 ? $"{Hours:0.#}" : $"{Hours:0}";
}

/// <summary>Home: one large game, the accounts, a short list of games and weekly playtime.</summary>
public sealed partial class HomeViewModel(MainViewModel shell) : ObservableObject
{
    List<long> order = [];
    long? heroId;
    bool heroChosen;

    public MainViewModel Shell => shell;

    [ObservableProperty] public partial GameTileViewModel? Hero { get; set; }

    partial void OnHeroChanged(GameTileViewModel? oldValue, GameTileViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsHero = false;
        if (newValue is not null) newValue.IsHero = true;
    }
    /// <summary>Three rows: 15 places (12 in a narrow window). Places stay empty only when the library has fewer games.</summary>
    public ObservableCollection<GameTileViewModel?> Covers { get; } = [];
    public ObservableCollection<AccountRow> Accounts { get; } = [];
    public ObservableCollection<DayBar> Week { get; } = [];
    [ObservableProperty] public partial string WeekTotal { get; set; } = "0 h";
    [ObservableProperty] public partial int Columns { get; set; } = 5;
    [ObservableProperty] public partial bool IsNarrow { get; set; }
    public bool ShowWeek => shell.Settings.TrackPlaytime && shell.Settings.HomePlaytime;
    public int GameCount => shell.Shown.Count();
    public string SeeAllLabel => $"See all {GameCount}";

    /// <summary>Called when Home opens: picks the order of the covers, which then stays put while the page is open.</summary>
    public void OnShown()
    {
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
        Columns = IsNarrow ? 4 : 5;
        var count = Columns * 3;
        Covers.Clear();
        foreach (var id in order.Take(count)) Covers.Add(shell.Tile(id));
        while (Covers.Count < count) Covers.Add(null);
        Hero = heroId is { } h ? shell.Tile(h) : null;
        FillAccounts();
        OnPropertyChanged(nameof(ShowWeek));
        OnPropertyChanged(nameof(SeeAllLabel));
    }

    void FillAccounts()
    {
        Accounts.Clear();
        foreach (var a in shell.SteamAccounts)
        {
            var active = SteamInstall.ToAccountId(a.SourceAccountId) == shell.ActiveSteamAccount;
            // The account name only tells accounts apart, so it shows (on the second line) only when there are several.
            var detail = shell.SteamAccounts.Count > 1 ? shell.NameOf(a) : active ? "Signed in now" : "Saved login";
            Accounts.Add(new AccountRow("Steam", detail, active, !active && shell.SteamAccounts.Count > 1,
                new AsyncRelayCommand(() => shell.SwitchSteamAccountAsync(a)), $"Switch Steam to {shell.NameOf(a)}"));
        }
        foreach (var source in SourceIds.All.Where(s => s is not (SourceIds.Steam or SourceIds.Manual)))
        {
            // Epic and Battle.net: every saved account, with Switch, once there are two.
            var accounts = shell.AccountsOf(source);
            if (accounts.Count > 1)
            {
                foreach (var a in accounts)
                {
                    var active = shell.IsSignedIn(a);
                    Accounts.Add(new AccountRow(SourceIds.DisplayName(source), shell.NameOf(a), active, !active,
                        new AsyncRelayCommand(() => shell.SwitchAccountAsync(a)), $"Switch {SourceIds.DisplayName(source)} to {shell.NameOf(a)}"));
                }
                continue;
            }
            // Other launchers: we only know they are there and how many games they have.
            var n = shell.Shown.Count(t => t.Game.Source == source);
            if (n > 0) Accounts.Add(new AccountRow(SourceIds.DisplayName(source), $"{n} {(n == 1 ? "game" : "games")}", false, false, null));
        }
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
    void Manage() => shell.Navigate(Tab.Settings, "accounts");
}
