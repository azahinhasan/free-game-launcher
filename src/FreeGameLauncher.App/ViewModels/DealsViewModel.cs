using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Deals;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>A store button at the top of the Deals page. Store null is "All stores".</summary>
public sealed partial class DealChip(string? store, string label) : ObservableObject
{
    public string? Store { get; } = store;
    public string Label { get; } = label;
    [ObservableProperty] public partial bool IsChecked { get; set; }
}

public sealed record FreeRow(string Title, string Store, string? OldPrice, string EndText, string? LeftText, string Meta, string StartText,
    Uri? Image, bool IsMystery, bool Owned, IRelayCommand Open);
public sealed record SaleRow(string Name, string Store, string LeftText, string EndText, Uri? Image, IRelayCommand Open);
public sealed record ComingRow(string Month, string Day, string Name, string Range, IRelayCommand Open);
public sealed record DiscountRow(string Title, string Store, string OldPrice, string NewPrice, string Percent, Uri? Image, string SpokenName, IRelayCommand Open);

/// <summary>
/// The Deals page: free games, sales and discounts from <see cref="DealsService"/>. Shows saved results at once and updates in the background.
/// Also owns the dot on the Deals tab, so it lives as long as the app.
/// </summary>
public sealed partial class DealsViewModel : ObservableObject
{
    static readonly (string Id, string Name)[] Stores =
        [(SourceIds.Steam, "Steam"), (SourceIds.Epic, "Epic Games"), (SourceIds.Gog, "GOG"), (SourceIds.Ubisoft, "Ubisoft"), (SourceIds.BattleNet, "Battle.net"), (SourceIds.Ea, "EA app")];
    static string StoreName(string id) => Stores.FirstOrDefault(s => s.Id == id).Name ?? SourceIds.DisplayName(id);

    readonly MainViewModel shell;
    readonly DealsService deals = new(AppPaths.DataDir, DealsHttp.Client);
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromMinutes(1) };
    /// <summary>The banner moves to the next sale every 3 seconds on "All stores".</summary>
    readonly DispatcherTimer carousel = new() { Interval = TimeSpan.FromSeconds(3) };
    Dictionary<string, SourceState> saved;
    SaleCalendarSource.Calendar calendar;
    HashSet<string> seen, told;
    HashSet<string> allowed = [];
    string country;
    int minSetting;
    DateTimeOffset? backgroundAt;
    bool busy;

    public DealsViewModel(MainViewModel shell)
    {
        this.shell = shell;
        (saved, calendar) = (deals.Load(), deals.Sales());
        (seen, told) = (deals.Ids(DealsService.SeenList), deals.Ids(DealsService.ToldList));
        country = Country;
        minSetting = MinPercent = S.DealsMinPercent;
        MinPercents = PercentChoices();
        BuildChips();
        shell.SettingsChanged += OnSettingsChanged;
        minute.Tick += (_, _) => Tick();
        minute.Start();
        carousel.Tick += (_, _) => { if (store is null && IsShown && !CarouselPaused && System.Windows.SystemParameters.ClientAreaAnimation) { salePage++; ShowSale(); } };
        carousel.Start();
        Rebuild();
    }

    string? store;
    AppSettings S => shell.Settings;
    /// <summary>Settings, "Show the Deals page". Off: no tab, no requests, no dot, no notifications.</summary>
    bool Enabled => S.DealsEnabled;
    string Country => S.DealsCountry ?? DealsHttp.WindowsCountry;
    bool IsShown => shell.Page == this;
    bool Match(string s) => allowed.Contains(s) && (store is null || s == store);
    // Background checks and notifications wait while a game starts or runs, or an account switches (both show the launch panel).
    bool AppBusy => shell.IsGameActive || shell.Launch.IsVisible;

    /// <summary>Raised with the text of a notification; the app shows it from the tray icon.</summary>
    public event Action<string>? Notify;

    [ObservableProperty] public partial IReadOnlyList<DealChip> Chips { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<int> MinPercents { get; private set; } = [];
    [ObservableProperty] public partial int MinPercent { get; set; }
    partial void OnMinPercentChanged(int value) => Rebuild();

    // 25 is on the page only when Settings chose it as the smallest discount.
    IReadOnlyList<int> PercentChoices() => S.DealsMinPercent == 25 ? [25, 50, 60, 75] : [50, 60, 75];

    /// <summary>Settings, "Stores to show": every store page part, chip and notification is limited to these.</summary>
    HashSet<string> Allowed() => [.. S.DealsStores switch
    {
        DealsStoreChoice.Chosen => Stores.Select(s => s.Id).Where(S.DealsChosenStores.Contains),
        // A launcher found on this PC has been synced at least once and is not turned off.
        DealsStoreChoice.Installed => Stores.Select(s => s.Id).Where(id => S.Sources.GetValueOrDefault(id) is { LastSyncAt: not null, Enabled: not false }),
        _ => Stores.Select(s => s.Id),
    }];

    void BuildChips()
    {
        allowed = Allowed();
        if (store is not null && !allowed.Contains(store)) store = null;
        List<DealChip> chips = [new DealChip(null, "All stores") { IsChecked = store is null }, .. Stores.Where(s => allowed.Contains(s.Id)).Select(s => new DealChip(s.Id, s.Name) { IsChecked = s.Id == store })];
        foreach (var c in chips)
            c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DealChip.IsChecked) && c.IsChecked) { (store, salePage, freePage) = (c.Store, 0, 0); Rebuild(); } };
        Chips = chips;
    }

    void OnSettingsChanged()
    {
        if (S.DealsMinPercent != minSetting) (minSetting, MinPercents, MinPercent) = (S.DealsMinPercent, PercentChoices(), S.DealsMinPercent);
        if (!Allowed().SetEquals(allowed)) BuildChips();
        Rebuild();
        // Steam prices follow the country: fetch them again in the new currency.
        if (Country != country) { country = Country; if (Enabled) _ = RefreshAsync(force: false, withDiscounts: true, discountsNow: true); }
    }

    /// <summary>The banner: one running sale, on its own artwork. ‹ › step through the others.</summary>
    [ObservableProperty] public partial SaleRow? HeroSale { get; private set; }
    [ObservableProperty] public partial bool HasManySales { get; private set; }
    [ObservableProperty] public partial string SalePosition { get; private set; } = "";
    /// <summary>Free games to keep, <see cref="FreePerPage"/> at a time.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowNoFree))] public partial IReadOnlyList<FreeRow> FreeGames { get; private set; } = [];
    [ObservableProperty] public partial bool HasFreePages { get; private set; }
    [ObservableProperty] public partial bool CanPrevFree { get; private set; }
    [ObservableProperty] public partial bool CanNextFree { get; private set; }
    [ObservableProperty] public partial string FreePageText { get; private set; } = "";
    const int FreePerPage = 6;
    List<FreeRow> freeRows = [];
    int salePage, freePage;
    [ObservableProperty] public partial IReadOnlyList<FreeRow> FreeSoon { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SaleRow> SalesNow { get; private set; } = [];
    /// <summary>Home, "Sales on now": every running sale in the chosen stores, whatever store button is on here.</summary>
    [ObservableProperty] public partial IReadOnlyList<SaleRow> SalesNowAll { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ComingRow> ComingUp { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DiscountRow> Discounts { get; private set; } = [];

    [ObservableProperty] public partial string UpdatedText { get; private set; } = "";
    [ObservableProperty] public partial bool ShowError { get; private set; }
    /// <summary>Nothing saved yet and the first update is running: grey boxes in place of the cards.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowNoFree))] public partial bool IsFirstLoad { get; private set; }
    [ObservableProperty] public partial string NoFreeTitle { get; private set; } = "";
    [ObservableProperty] public partial string NoFreeText { get; private set; } = "";
    [ObservableProperty] public partial string NoSoonText { get; private set; } = "";
    [ObservableProperty] public partial string NoComingText { get; private set; } = "";
    [ObservableProperty] public partial string? CalendarNote { get; private set; }
    [ObservableProperty] public partial string? DiscountsMessage { get; private set; }
    [ObservableProperty] public partial string PricesNote { get; private set; } = "";
    [ObservableProperty] public partial bool IsNarrow { get; private set; }

    /// <summary>A free game the user has not seen yet: the dot on the Deals tab.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DotStatus))] public partial bool HasNewFree { get; private set; }
    public string DotStatus => HasNewFree ? "New free game" : "";

    public bool ShowNoFree => FreeGames.Count == 0 && !IsFirstLoad;
    /// <summary>Home, "Free to keep": every free game now in the chosen stores, whatever store chip is on here. Ends soonest first.</summary>
    [ObservableProperty] public partial IReadOnlyList<FreeRow> FreeNowAll { get; private set; } = [];

    /// <summary>Mouse over the banner or keyboard focus in it: the carousel waits (set by the view).</summary>
    public bool CarouselPaused { get; set; }

    [RelayCommand] void NextSale() { salePage++; ShowSale(); RestartCarousel(); }
    [RelayCommand] void PrevSale() { salePage--; ShowSale(); RestartCarousel(); }
    // A click gets a full 3 seconds before the banner moves on.
    void RestartCarousel() { carousel.Stop(); carousel.Start(); }
    [RelayCommand] void NextFreePage() { freePage++; ShowFreePage(); }
    [RelayCommand] void PrevFreePage() { freePage--; ShowFreePage(); }

    void ShowSale()
    {
        var n = SalesNow.Count;
        salePage = n == 0 ? 0 : (salePage % n + n) % n; // ‹ › wrap around
        HeroSale = n == 0 ? null : SalesNow[salePage];
        (HasManySales, SalePosition) = (n > 1, $"{salePage + 1} of {n}");
    }

    void ShowFreePage()
    {
        var pages = Math.Max(1, (freeRows.Count + FreePerPage - 1) / FreePerPage);
        freePage = Math.Clamp(freePage, 0, pages - 1);
        FreeGames = freeRows.Skip(freePage * FreePerPage).Take(FreePerPage).ToList();
        (HasFreePages, CanPrevFree, CanNextFree, FreePageText) = (pages > 1, freePage > 0, freePage < pages - 1, $"Page {freePage + 1} of {pages}");
    }

    public void SetNarrow(bool narrow) => IsNarrow = narrow;

    /// <summary>The page opened: everything shown counts as seen; sources that are due update now.</summary>
    public void OnShown()
    {
        Rebuild();
        _ = RefreshAsync(force: false, withDiscounts: true);
    }

    [RelayCommand]
    public Task Refresh() => RefreshAsync(force: true, withDiscounts: true);

    /// <summary>
    /// Opens a deal: in Steam or the Epic launcher when it is installed, else in the browser.
    /// GamerPower links are followed first to find the store page. CheapShark links always stay in the browser, through its own redirect.
    /// </summary>
    [RelayCommand]
    async Task OpenLink(string? url)
    {
        if (DealLinks.Safe(url) is not { } page) return;
        if (page.Host == "www.gamerpower.com" && page.AbsolutePath.StartsWith("/open/", StringComparison.Ordinal))
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            page = await DealsHttp.RedirectTargetAsync(DealsHttp.NoRedirectClient, page, wait.Token) ?? page;
        }
        shell.OpenUrl(DealLinks.InLauncher(page) is { } inApp && IsRegistered(inApp.Scheme) ? inApp.Link : page.ToString());
    }

    /// <summary>A launcher is installed when Windows knows its link type (steam://, com.epicgames.launcher://).</summary>
    static bool IsRegistered(string scheme)
    {
        var registry = new WindowsRegistry();
        return registry.GetValue(Hive.CurrentUser, $@"Software\Classes\{scheme}", "URL Protocol") is not null
            || registry.GetValueAnyView(Hive.LocalMachine, $@"Software\Classes\{scheme}", "URL Protocol") is not null;
    }

    void Tick()
    {
        if (!Enabled) return;
        // Time texts, and offers that ended go away. Not while the window is in the tray or minimised: nobody sees the
        // lists, so they are built when it comes back (ShowAgain). Notices and the fetching below still run.
        if (WindowIsSeen) Rebuild();
        Notices();
        var now = DateTimeOffset.UtcNow;
        if (!BackgroundDue(now)) { backgroundAt = null; return; }
        // Up to 10 minutes later, so all users do not ask at the same second.
        backgroundAt ??= now.AddSeconds(Random.Shared.Next(600));
        if (now >= backgroundAt && !AppBusy && !busy) { backgroundAt = null; _ = RefreshAsync(force: false, withDiscounts: false); }
    }

    static bool WindowIsSeen => System.Windows.Application.Current?.MainWindow is { IsVisible: true, WindowState: not System.Windows.WindowState.Minimized };

    /// <summary>The window is back from the tray or the taskbar: bring the lists up to date at once.</summary>
    public void ShowAgain() { if (Enabled) Rebuild(); }

    bool BackgroundDue(DateTimeOffset now) =>
        DealsService.IsDue(saved, EpicFreeGamesSource.Id, DealsService.FreeGamesEvery, now)
        || DealsService.IsDue(saved, GamerPowerSource.Id, DealsService.FreeGamesEvery, now)
        || DealsService.IsDue(saved, SaleCalendarSource.Id, DealsService.SalesEvery, now);

    async Task RefreshAsync(bool force, bool withDiscounts, bool discountsNow = false)
    {
        if (busy || !Enabled) return;
        busy = true;
        var now = DateTimeOffset.UtcNow;
        IsFirstLoad = DealsService.FreeGames(saved, now).Count == 0 && saved.Values.All(s => s.UpdatedAt is null);
        UpdatedText = "Updating…";
        if (IsFirstLoad) _ = FirstLoadLimitAsync();
        try
        {
            if (force || DealsService.IsDue(saved, EpicFreeGamesSource.Id, DealsService.FreeGamesEvery, now) || DealsService.IsDue(saved, GamerPowerSource.Id, DealsService.FreeGamesEvery, now))
                await deals.RefreshFreeGamesAsync(CancellationToken.None);
            if (force || DealsService.IsDue(saved, SaleCalendarSource.Id, DealsService.SalesEvery, now))
                await deals.RefreshSalesAsync(CancellationToken.None);
            if (withDiscounts && (force || discountsNow || DealsService.IsDue(saved, SteamSpecialsSource.Id, DealsService.DiscountsEvery, now) || DealsService.IsDue(saved, CheapSharkSource.Id, DealsService.DiscountsEvery, now)))
                await deals.RefreshDiscountsAsync(Country, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Serilog.Log.Warning(e, "Could not save deals"); }
        finally
        {
            (saved, calendar) = (deals.Load(), deals.Sales());
            busy = false;
            IsFirstLoad = false;
            Rebuild();
            Notices();
        }
    }

    /// <summary>Spec: grey boxes for 10 seconds at most on a first load, then the no internet message.</summary>
    async Task FirstLoadLimitAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(10));
        if (busy && IsFirstLoad) (IsFirstLoad, ShowError) = (false, true);
    }

    /// <summary>True when none of these sources has ever answered: the page cannot say "none" yet.</summary>
    bool Never(params string[] ids) => ids.All(id => saved.GetValueOrDefault(id)?.UpdatedAt is null);

    /// <summary>Settings, "Tell me about…": one notification per free game and per sale, never while a game runs.</summary>
    void Notices()
    {
        if (!Enabled || AppBusy || Notify is null || !(S.DealsNotifyFree || S.DealsNotifySales)) return;
        var (now, zone, culture) = (DateTimeOffset.UtcNow, TimeZoneInfo.Local, CultureInfo.CurrentCulture);
        var free = DealsService.FreeGames(saved, now, S.DealsShowAddOns).Where(o => allowed.Contains(o.Store)).ToList();
        var games = S.DealsNotifyFree ? DealNotices.NewFreeGames(free.Where(o => o.IsNow(now)), seen, told) : [];
        var sales = S.DealsNotifySales && games.Count == 0 ? DealNotices.StartedSales(calendar.Sales.Where(s => allowed.Contains(s.Store)), told, now, zone) : [];
        if (games.Count == 0 && sales.Count == 0) return;
        // One message a minute at most: sales wait for the next one when there are new games.
        Notify(games.Count > 0 ? DealNotices.FreeText(games, zone, culture) : DealNotices.SaleText(sales, zone, culture));
        var current = free.Select(o => o.Id).Concat(calendar.Sales.Select(s => s.Id)).ToHashSet();
        told = [.. told.Where(current.Contains), .. games.Select(o => o.Id), .. sales.Select(s => s.Id)];
        Save(() => deals.SaveIds(DealsService.ToldList, told));
    }

    void Rebuild()
    {
        var (now, zone, culture) = (DateTimeOffset.UtcNow, TimeZoneInfo.Local, CultureInfo.CurrentCulture);
        var owned = shell.Listed.Select(t => (t.Game.Source, t.Game.SourceId)).ToHashSet();
        var storeName = store is null ? null : StoreName(store);

        // Free games
        var allFree = DealsService.FreeGames(saved, now, S.DealsShowAddOns);
        var freeNow = allFree.Where(o => o.IsNow(now)).ToList();
        if (IsShown && freeNow.Any(o => !seen.Contains(o.Id))) { seen = [.. freeNow.Select(o => o.Id)]; Save(() => deals.SaveIds(DealsService.SeenList, seen)); }
        HasNewFree = Enabled && freeNow.Any(o => allowed.Contains(o.Store) && !seen.Contains(o.Id));
        FreeNowAll = Enabled ? freeNow.Where(o => allowed.Contains(o.Store)).OrderBy(o => o.EndsAt ?? DateTimeOffset.MaxValue).Select(Row).ToList() : [];

        FreeRow Row(GameOffer o)
        {
            var mystery = o.Title.StartsWith("Mystery Game", StringComparison.OrdinalIgnoreCase);
            var ends = DealTexts.Ends(o.EndsAt, now, zone, culture);
            return new FreeRow(o.Title, StoreName(o.Store), o.OldPrice is { } p ? DealTexts.Price(p, o.Currency) : null,
                ends, o.EndsAt is { } e ? DealTexts.Left(e, now) : null, $"{StoreName(o.Store)} · {ends}",
                o.StartsAt is { } s ? KeepTime(DealTexts.Starts(s, now, zone, culture)) : "", o.ImageUrl, mystery,
                o.StoreGameId is { } id && owned.Contains((o.Store, id)), new RelayCommand(() => _ = OpenLink(o.OpenUrl.ToString())));
        }
        // "10:00 PM" stays whole when the Free soon time breaks onto two lines.
        string KeepTime(string t) => new[] { culture.DateTimeFormat.AMDesignator, culture.DateTimeFormat.PMDesignator }
            .Where(d => d.Length > 0).Aggregate(t, (x, d) => x.Replace(" " + d, "\u00A0" + d));
        var shown = freeNow.Where(o => Match(o.Store)).OrderBy(o => o.EndsAt ?? DateTimeOffset.MaxValue).Select(Row).ToList();
        freeRows = shown;
        ShowFreePage();
        var soon = allFree.Where(o => o.IsSoon(now) && Match(o.Store)).ToList();
        FreeSoon = soon.Select(o => Row(o) with { Meta = o.Title.StartsWith("Mystery Game", StringComparison.OrdinalIgnoreCase) ? $"{StoreName(o.Store)} · name hidden" : StoreName(o.Store) }).ToList();
        NoFreeTitle = storeName is null ? "No free games right now" : $"No free games on {storeName}";
        NoFreeText = soon.FirstOrDefault()?.StartsAt is { } next
            ? $"The next one starts {DealTexts.Starts(next, now, zone, culture).Replace("Today", "today at").Replace("Tomorrow", "tomorrow at")}."
            : "New ones show up here by themselves.";
        if (Never(EpicFreeGamesSource.Id, GamerPowerSource.Id)) (NoFreeTitle, NoFreeText) = ("Could not load free games", "Check your internet connection, then choose Refresh.");
        NoSoonText = "Nothing announced yet";

        // Sales
        var sales = calendar.Sales.Where(s => Match(s.Store)).ToList();
        List<SaleRow> Running(IEnumerable<SaleEvent> list) => list.Where(s => s.Kind == "sale" && s.IsRunning(now, zone))
            .OrderBy(s => DealTexts.SaleEnd(s, zone) ?? DateOnly.MaxValue)
            .Select(s => new SaleRow(s.Name, StoreName(s.Store), DealTexts.SaleLeft(s, now, zone),
                (DealTexts.SaleEnd(s, zone) is { } end ? $"Ends {DealTexts.Date(end, culture)}" : "End date not given") + (s.Status == "reported" ? " · reported" : ""),
                s.Image, new RelayCommand(() => _ = OpenLink(s.Url.ToString()))))
            .ToList();
        SalesNow = Running(sales);
        SalesNowAll = Enabled ? Running(calendar.Sales.Where(s => allowed.Contains(s.Store))) : [];
        ShowSale();
        var coming = sales.Where(s => !s.HasStarted(now, zone)).OrderBy(s => DealTexts.SaleStart(s, zone) ?? DateOnly.MaxValue).ToList();
        ComingUp = coming.Select(s => DealTexts.SaleStart(s, zone) is { } start
                ? new ComingRow(start.ToString("MMM", culture), start.Day.ToString(culture), s.Name, Range(s, start, zone, culture), new RelayCommand(() => _ = OpenLink(s.Url.ToString())))
                : null)
            .OfType<ComingRow>().ToList();
        NoComingText = storeName is null ? "No sales announced yet." : $"{storeName} has not announced its next sale.";
        CalendarNote = calendar.IsOld(now) ? $"Sale dates last checked on {DealTexts.Date(calendar.Updated, culture)}."
            : coming.Count > 0 && coming.All(s => s.Store == SourceIds.Steam && s.Status == "confirmed")
                ? "Dates confirmed by Steam. Other stores usually announce theirs close to the start." : null;

        // Discounts
        var discounts = store is SourceIds.BattleNet or SourceIds.Ea ? [] : DealsService.Discounts(saved, now, MinPercent).Where(o => Match(o.Store)).Take(9).ToList();
        Discounts = discounts.Select(o => new DiscountRow(o.Title, StoreName(o.Store), DealTexts.Price(o.OldPrice ?? 0, o.Currency), DealTexts.Price(o.NewPrice ?? 0, o.Currency),
                $"-{o.PercentOff}%", o.ImageUrl, $"{o.Title}, {o.PercentOff} percent off, {DealTexts.Price(o.NewPrice ?? 0, o.Currency)}, {StoreName(o.Store)}",
                new RelayCommand(() => _ = OpenLink(o.OpenUrl.ToString()))))
            .ToList();
        DiscountsMessage = store is SourceIds.BattleNet or SourceIds.Ea ? $"Discount prices are not available for {storeName}. Open its shop to see them."
            : Discounts.Count > 0 ? null
            : Never(SteamSpecialsSource.Id, CheapSharkSource.Id) ? "Could not load discounts. Check your internet connection, then choose Refresh."
            : "No discounts match. Try a smaller discount or another store.";
        var other = discounts.Select(o => o.Currency).FirstOrDefault(c => c is not null and not "USD");
        PricesNote = other is null ? "Prices in US dollars." : $"Steam prices in {other}, others in US dollars.";

        // "Updated 12 min ago", and the message when the last try failed
        var sources = new[] { EpicFreeGamesSource.Id, GamerPowerSource.Id, SteamSpecialsSource.Id, CheapSharkSource.Id }.Select(saved.GetValueOrDefault).OfType<SourceState>().ToList();
        ShowError = sources.Any(s => s.Error is not null);
        if (!busy) UpdatedText = sources.Select(s => s.UpdatedAt).Max() is { } at ? Updated(at, now, zone, culture) : "Not updated yet";
    }
    static string Range(SaleEvent s, DateOnly start, TimeZoneInfo zone, CultureInfo culture)
    {
        var text = DealTexts.SaleEnd(s, zone) is not { } end ? $"From {DealTexts.Date(start, culture)}"
            : end.Month == start.Month ? $"{DealTexts.Date(start, culture)} – {end.Day}" : $"{DealTexts.Date(start, culture)} – {DealTexts.Date(end, culture)}";
        return s.Status == "reported" ? $"{text} · reported" : text;
    }

    static string Updated(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture)
    {
        var ago = now - at;
        var days = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime).DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime).DayNumber;
        return ago.TotalMinutes < 1 ? "Updated just now"
            : ago.TotalHours < 1 ? $"Updated {(int)ago.TotalMinutes} min ago"
            : days == 0 ? $"Updated {(int)ago.TotalHours} h ago"
            : days == 1 ? "Updated yesterday"
            : $"Updated {DealTexts.Date(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime), culture)}";
    }

    static void Save(Action write)
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Serilog.Log.Warning(e, "Could not save seen deals"); }
    }
}
