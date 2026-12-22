using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Deals;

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
public sealed record SaleRow(string Store, string Name, string LeftText, string EndText, IRelayCommand Open);
public sealed record ComingRow(string Month, string Day, string Name, string Range, IRelayCommand Open);
public sealed record DiscountRow(string Title, string Store, string OldPrice, string NewPrice, string Percent, Uri? Image, string SpokenName, IRelayCommand Open);

/// <summary>
/// The Deals page: free games, sales and discounts from <see cref="DealsService"/>. Shows saved results at once and updates in the background.
/// Also owns the dot on the Deals tab, so it lives as long as the app.
/// </summary>
public sealed partial class DealsViewModel : ObservableObject
{
    static readonly (string Id, string Name)[] Stores =
        [(SourceIds.Steam, "Steam"), (SourceIds.Epic, "Epic Games"), (SourceIds.Gog, "GOG"), (SourceIds.Ubisoft, "Ubisoft"), (SourceIds.BattleNet, "Battle.net")];
    static string StoreName(string id) => Stores.FirstOrDefault(s => s.Id == id).Name ?? SourceIds.DisplayName(id);

    readonly MainViewModel shell;
    readonly DealsService deals = new(AppPaths.DataDir, DealsHttp.Client);
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromMinutes(1) };
    Dictionary<string, SourceState> saved;
    SaleCalendarSource.Calendar calendar;
    HashSet<string> seen;
    DateTimeOffset? backgroundAt;
    bool busy;

    public DealsViewModel(MainViewModel shell)
    {
        this.shell = shell;
        (saved, calendar, seen) = (deals.Load(), deals.Sales(), deals.Seen());
        Chips = [new DealChip(null, "All stores") { IsChecked = true }, .. Stores.Select(s => new DealChip(s.Id, s.Name))];
        foreach (var c in Chips)
            c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DealChip.IsChecked) && c.IsChecked) { store = c.Store; Rebuild(); } };
        minute.Tick += (_, _) => Tick();
        minute.Start();
        Rebuild();
    }

    string? store;
    bool IsShown => shell.Page == this;
    bool Match(string s) => store is null || s == store;
    // Background checks wait while a game starts or runs, or an account switches (both show the launch panel).
    bool AppBusy => shell.IsGameActive || shell.Launch.IsVisible;

    public IReadOnlyList<DealChip> Chips { get; }
    public IReadOnlyList<int> MinPercents { get; } = [50, 60, 75];
    [ObservableProperty] public partial int MinPercent { get; set; } = 50;
    partial void OnMinPercentChanged(int value) => Rebuild();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowNoFree))] public partial FreeRow? Hero { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<FreeRow> MoreFree { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<FreeRow> FreeSoon { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SaleRow> SalesNow { get; private set; } = [];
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

    public bool ShowNoFree => Hero is null && !IsFirstLoad;

    public void SetNarrow(bool narrow) => IsNarrow = narrow;

    /// <summary>The page opened: everything shown counts as seen; sources that are due update now.</summary>
    public void OnShown()
    {
        Rebuild();
        _ = RefreshAsync(force: false, withDiscounts: true);
    }

    [RelayCommand]
    public Task Refresh() => RefreshAsync(force: true, withDiscounts: true);

    [RelayCommand]
    void OpenLink(string? url)
    {
        if (DealLinks.Safe(url) is { } u) shell.OpenUrl(u.ToString());
    }

    void Tick()
    {
        Rebuild(); // time texts, and offers that ended go away
        var now = DateTimeOffset.UtcNow;
        if (!BackgroundDue(now)) { backgroundAt = null; return; }
        // Up to 10 minutes later, so all users do not ask at the same second.
        backgroundAt ??= now.AddSeconds(Random.Shared.Next(600));
        if (now >= backgroundAt && !AppBusy && !busy) { backgroundAt = null; _ = RefreshAsync(force: false, withDiscounts: false); }
    }

    bool BackgroundDue(DateTimeOffset now) =>
        DealsService.IsDue(saved, EpicFreeGamesSource.Id, DealsService.FreeGamesEvery, now)
        || DealsService.IsDue(saved, GamerPowerSource.Id, DealsService.FreeGamesEvery, now)
        || DealsService.IsDue(saved, SaleCalendarSource.Id, DealsService.SalesEvery, now);

    async Task RefreshAsync(bool force, bool withDiscounts)
    {
        if (busy) return;
        busy = true;
        var now = DateTimeOffset.UtcNow;
        IsFirstLoad = DealsService.FreeGames(saved, now).Count == 0 && saved.Values.All(s => s.UpdatedAt is null);
        UpdatedText = "Updating…";
        try
        {
            if (force || DealsService.IsDue(saved, EpicFreeGamesSource.Id, DealsService.FreeGamesEvery, now) || DealsService.IsDue(saved, GamerPowerSource.Id, DealsService.FreeGamesEvery, now))
                await deals.RefreshFreeGamesAsync(CancellationToken.None);
            if (force || DealsService.IsDue(saved, SaleCalendarSource.Id, DealsService.SalesEvery, now))
                await deals.RefreshSalesAsync(CancellationToken.None);
            if (withDiscounts && (force || DealsService.IsDue(saved, SteamSpecialsSource.Id, DealsService.DiscountsEvery, now) || DealsService.IsDue(saved, CheapSharkSource.Id, DealsService.DiscountsEvery, now)))
                await deals.RefreshDiscountsAsync(DealsHttp.WindowsCountry, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Serilog.Log.Warning(e, "Could not save deals"); }
        finally
        {
            (saved, calendar) = (deals.Load(), deals.Sales());
            busy = false;
            IsFirstLoad = false;
            Rebuild();
        }
    }

    void Rebuild()
    {
        var (now, zone, culture) = (DateTimeOffset.UtcNow, TimeZoneInfo.Local, CultureInfo.CurrentCulture);
        var owned = shell.Listed.Select(t => (t.Game.Source, t.Game.SourceId)).ToHashSet();
        var storeName = store is null ? null : StoreName(store);

        // Free games
        var allFree = DealsService.FreeGames(saved, now);
        var freeNow = allFree.Where(o => o.IsNow(now)).ToList();
        if (IsShown && freeNow.Any(o => !seen.Contains(o.Id))) { seen = [.. freeNow.Select(o => o.Id)]; Save(() => deals.MarkSeen(seen)); }
        HasNewFree = freeNow.Any(o => !seen.Contains(o.Id));

        FreeRow Row(GameOffer o)
        {
            var mystery = o.Title.StartsWith("Mystery Game", StringComparison.OrdinalIgnoreCase);
            var ends = DealTexts.Ends(o.EndsAt, now, zone, culture);
            return new FreeRow(o.Title, StoreName(o.Store), o.OldPrice is { } p ? DealTexts.Price(p, o.Currency) : null,
                ends, o.EndsAt is { } e ? DealTexts.Left(e, now) : null, $"{StoreName(o.Store)} · {ends}",
                o.StartsAt is { } s ? DealTexts.Starts(s, now, zone, culture) : "", o.ImageUrl, mystery,
                o.StoreGameId is { } id && owned.Contains((o.Store, id)), new RelayCommand(() => OpenLink(o.OpenUrl.ToString())));
        }
        var shown = freeNow.Where(o => Match(o.Store)).OrderBy(o => o.EndsAt ?? DateTimeOffset.MaxValue).Select(Row).ToList();
        Hero = shown.FirstOrDefault();
        MoreFree = shown.Skip(1).ToList();
        var soon = allFree.Where(o => o.IsSoon(now) && Match(o.Store)).ToList();
        FreeSoon = soon.Select(o => Row(o) with { Meta = o.Title.StartsWith("Mystery Game", StringComparison.OrdinalIgnoreCase) ? $"{StoreName(o.Store)} · name hidden" : StoreName(o.Store) }).ToList();
        NoFreeTitle = storeName is null ? "No free games right now" : $"No free games on {storeName}";
        NoFreeText = soon.FirstOrDefault()?.StartsAt is { } next
            ? $"The next one starts {DealTexts.Starts(next, now, zone, culture).Replace("Today", "today at").Replace("Tomorrow", "tomorrow at")}."
            : "New ones show up here by themselves.";
        NoSoonText = "Nothing announced yet";

        // Sales
        var sales = calendar.Sales.Where(s => Match(s.Store)).ToList();
        SalesNow = sales.Where(s => s.Kind == "sale" && s.IsRunning(now, zone))
            .OrderBy(s => DealTexts.SaleEnd(s, zone) ?? DateOnly.MaxValue)
            .Select(s => new SaleRow(StoreName(s.Store), ShortSaleName(s), DealTexts.SaleLeft(s, now, zone),
                (DealTexts.SaleEnd(s, zone) is { } end ? $"Ends {DealTexts.Date(end, culture)}" : "End date not given") + (s.Status == "reported" ? " · reported" : ""),
                new RelayCommand(() => OpenLink(s.Url.ToString()))))
            .ToList();
        var coming = sales.Where(s => !s.HasStarted(now, zone)).OrderBy(s => DealTexts.SaleStart(s, zone) ?? DateOnly.MaxValue).ToList();
        ComingUp = coming.Select(s => DealTexts.SaleStart(s, zone) is { } start
                ? new ComingRow(start.ToString("MMM", culture), start.Day.ToString(culture), s.Name, Range(s, start, zone, culture), new RelayCommand(() => OpenLink(s.Url.ToString())))
                : null)
            .OfType<ComingRow>().ToList();
        NoComingText = storeName is null ? "No sales announced yet." : $"{storeName} has not announced its next sale.";
        CalendarNote = calendar.IsOld(now) ? $"Sale dates last checked on {DealTexts.Date(calendar.Updated, culture)}."
            : coming.Count > 0 && coming.All(s => s.Store == SourceIds.Steam && s.Status == "confirmed")
                ? "Dates confirmed by Steam. Other stores usually announce theirs close to the start." : null;

        // Discounts
        var discounts = store == SourceIds.BattleNet ? [] : DealsService.Discounts(saved, now, MinPercent).Where(o => Match(o.Store)).Take(9).ToList();
        Discounts = discounts.Select(o => new DiscountRow(o.Title, StoreName(o.Store), DealTexts.Price(o.OldPrice ?? 0, o.Currency), DealTexts.Price(o.NewPrice ?? 0, o.Currency),
                $"-{o.PercentOff}%", o.ImageUrl, $"{o.Title}, {o.PercentOff} percent off, {DealTexts.Price(o.NewPrice ?? 0, o.Currency)}, {StoreName(o.Store)}",
                new RelayCommand(() => OpenLink(o.OpenUrl.ToString()))))
            .ToList();
        DiscountsMessage = store == SourceIds.BattleNet ? "Discount prices are not available for Battle.net. Open its shop to see them."
            : Discounts.Count == 0 ? "No discounts match. Try a smaller discount or another store." : null;
        var other = discounts.Select(o => o.Currency).FirstOrDefault(c => c is not null and not "USD");
        PricesNote = other is null ? "Prices in US dollars." : $"Steam prices in {other}, others in US dollars.";

        // "Updated 12 min ago", and the message when the last try failed
        var sources = new[] { EpicFreeGamesSource.Id, GamerPowerSource.Id, SteamSpecialsSource.Id, CheapSharkSource.Id }.Select(saved.GetValueOrDefault).OfType<SourceState>().ToList();
        ShowError = sources.Any(s => s.Error is not null);
        if (!busy) UpdatedText = sources.Select(s => s.UpdatedAt).Max() is { } at ? Updated(at, now, zone, culture) : "Not updated yet";
    }

    /// <summary>"Steam Winter Sale" under "Steam" reads "Winter Sale"; "Epic Holiday Sale" under "Epic Games" reads "Holiday Sale".</summary>
    static string ShortSaleName(SaleEvent s)
    {
        var name = StoreName(s.Store);
        foreach (var prefix in new[] { name, name.Split(' ')[0] })
            if (s.Name.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase)) return s.Name[(prefix.Length + 1)..];
        return s.Name;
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
