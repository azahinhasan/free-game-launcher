using System.Text.Json;
using System.Text.Json.Serialization;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.Core.Deals;

/// <summary>
/// What one source last gave: its offers, when it last answered, the last error (null when the last try worked),
/// and, after a "too many requests" reply, the time before which it must not be asked again.
/// AutoRetryAt: after any other failure, the time before which the app does not ask again by itself (Refresh still asks).
/// </summary>
public sealed record SourceState(List<GameOffer> Offers, DateTimeOffset? UpdatedAt, string? Error, DateTimeOffset? RetryAfter = null, DateTimeOffset? AutoRetryAt = null);

/// <summary>
/// Fetches the deals sources, keeps the last good results in deals.json, and joins them. The page talks only to this.
/// A source that fails keeps its saved results and only its own error is set.
/// </summary>
public sealed class DealsService(string folder, HttpClient http, Func<DateTimeOffset>? clock = null)
{
    static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    readonly string savedFile = Path.Combine(folder, "deals.json");
    readonly string salesFile = Path.Combine(folder, "sales.json");
    readonly SemaphoreSlim gate = new(1, 1); // one refresh at a time: each reads and writes deals.json
    DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    public static readonly TimeSpan FreeGamesEvery = TimeSpan.FromHours(6), DiscountsEvery = TimeSpan.FromHours(3), SalesEvery = TimeSpan.FromDays(1);
    /// <summary>A source that failed is not asked again by itself for this long: a source that stays broken was asked every few minutes for ever.</summary>
    public static readonly TimeSpan FailedRetry = TimeSpan.FromMinutes(30);

    /// <summary>
    /// True when a source should be asked again: never asked, or asked longer ago than <paramref name="every"/>.
    /// For Epic also when a known start or end time has passed since (2 minutes later, so Epic has changed its feed).
    /// </summary>
    public static bool IsDue(IReadOnlyDictionary<string, SourceState> saved, string id, TimeSpan every, DateTimeOffset now)
    {
        if (saved.GetValueOrDefault(id) is not { } s) return true;
        if (s.RetryAfter > now || s.AutoRetryAt > now) return false;
        if (s.UpdatedAt is not { } t || now - t >= every) return true;
        return s.Offers.SelectMany(o => new[] { o.StartsAt, o.EndsAt }).Any(b => b?.AddMinutes(2) is { } due && due > t && due <= now);
    }

    /// <summary>Saved results by source id; empty when nothing is saved or the file is damaged.</summary>
    public Dictionary<string, SourceState> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, SourceState>>(File.ReadAllText(savedFile), JsonOptions) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Asks Epic and GamerPower once each, saves, and returns every source's state.</summary>
    public async Task<Dictionary<string, SourceState>> RefreshFreeGamesAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var saved = Load();
            await Fetch(saved, EpicFreeGamesSource.Id, [DealsHttp.EpicFree], EpicFreeGamesSource.Parse, ct);
            await Fetch(saved, GamerPowerSource.Id, [DealsHttp.GamerPowerGames], GamerPowerSource.Parse, ct);
            Save(saved);
            return saved;
        }
        finally { gate.Release(); }
    }

    /// <summary>Asks Steam (prices for <paramref name="country"/>) and CheapShark, saves, and returns every source's state.</summary>
    public async Task<Dictionary<string, SourceState>> RefreshDiscountsAsync(string country, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var saved = Load();
            await Fetch(saved, SteamSpecialsSource.Id, [DealsHttp.SteamSpecials(Uri.EscapeDataString(country))], SteamSpecialsSource.Parse, ct);
            await Fetch(saved, CheapSharkSource.Id, CheapSharkSource.Urls, CheapSharkSource.Parse, ct);
            Save(saved);
            return saved;
        }
        finally { gate.Release(); }
    }

    /// <summary>All pages of one source, or none: a failure keeps the saved offers. A source that asked us to wait is not asked.</summary>
    async Task Fetch(Dictionary<string, SourceState> saved, string id, IEnumerable<string> urls, Func<string, List<GameOffer>> parse, CancellationToken ct)
    {
        var old = saved.GetValueOrDefault(id);
        if (old?.RetryAfter > Now) return;
        DateTimeOffset? retryAfter = null;
        try
        {
            var offers = new List<GameOffer>();
            foreach (var url in urls)
            {
                using var reply = await http.GetAsync(url, ct);
                if (reply.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                    // CheapShark: wait as long as Retry-After says, or the app can be blocked for good. No header: an hour.
                    retryAfter = Now + (reply.Headers.RetryAfter?.Delta ?? (reply.Headers.RetryAfter?.Date - Now) ?? TimeSpan.FromHours(1));
                reply.EnsureSuccessStatusCode();
                offers.AddRange(parse(await reply.Content.ReadAsStringAsync(ct)));
            }
            saved[id] = new SourceState(offers, Now, null);
        }
        catch (Exception e) when (IsFetchError(e, ct)) { saved[id] = new SourceState(old?.Offers ?? [], old?.UpdatedAt, e.Message, retryAfter, Now + FailedRetry); }
    }

    /// <summary>
    /// The free games to show: Epic's own feed first, then GamerPower without its Epic games (Epic's feed wins, and GamerPower also
    /// lists Epic games that are not Epic's free games promotion). Same store and title once. Ended offers are dropped.
    /// </summary>
    public static List<GameOffer> FreeGames(IReadOnlyDictionary<string, SourceState> saved, DateTimeOffset now, bool addOns = false) =>
        [.. new[] { EpicFreeGamesSource.Id, GamerPowerSource.Id }
            .SelectMany(id => saved.GetValueOrDefault(id)?.Offers ?? [])
            .Where(o => !(o.Source == GamerPowerSource.Id && o.Store == SourceIds.Epic))
            .Where(o => (addOns || o.Kind != OfferKind.FreeAddOn) && !o.HasEnded(now))
            .DistinctBy(o => (o.Store, Duplicates.TitleKey(o.Title)))
            .OrderBy(o => o.IsSoon(now))
            .ThenBy(o => o.IsSoon(now) ? o.StartsAt : o.EndsAt ?? DateTimeOffset.MaxValue)];

    /// <summary>
    /// The discounts to show, at least <paramref name="minPercent"/> off: Steam's own first (the user's currency), then CheapShark.
    /// Same store and title once. Stores take turns, so "All stores" is not only Steam; each keeps its source's order.
    /// </summary>
    public static List<GameOffer> Discounts(IReadOnlyDictionary<string, SourceState> saved, DateTimeOffset now, int minPercent) =>
        [.. new[] { SteamSpecialsSource.Id, CheapSharkSource.Id }
            .SelectMany(id => saved.GetValueOrDefault(id)?.Offers ?? [])
            .Where(o => o.Kind == OfferKind.Discount && o.PercentOff >= minPercent && !o.HasEnded(now))
            .DistinctBy(o => (o.Store, Duplicates.TitleKey(o.Title)))
            .GroupBy(o => o.Store)
            .SelectMany(store => store.Select((o, rank) => (o, rank)))
            .OrderBy(x => x.rank)
            .Select(x => x.o)];

    // ---- offers and sales the user has seen on the page (the dot on the Deals tab) or been told about ----

    public const string SeenList = "seen", ToldList = "notified";

    public HashSet<string> Ids(string list)
    {
        try { return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(IdsFile(list))) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Saves the list. Callers keep only ids still on offer, so the file stays small.</summary>
    public void SaveIds(string list, IEnumerable<string> ids)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(IdsFile(list), JsonSerializer.Serialize(ids.Distinct().ToList()));
    }

    string IdsFile(string list) => Path.Combine(folder, $"deals-{list}.json");

    // ---- sale calendar ----

    /// <summary>The downloaded calendar if it is good and not older than the built-in one; else the built-in one.</summary>
    public SaleCalendarSource.Calendar Sales()
    {
        var builtIn = SaleCalendarSource.BuiltIn();
        try
        {
            var downloaded = SaleCalendarSource.Parse(File.ReadAllText(salesFile));
            return downloaded.Updated >= builtIn.Updated ? downloaded : builtIn;
        }
        catch (Exception e) when (e is IOException or JsonException or FormatException or InvalidDataException or UnauthorizedAccessException) { return builtIn; }
    }

    /// <summary>Downloads sales.json and keeps it only when it reads correctly. Returns the calendar to show.</summary>
    public async Task<SaleCalendarSource.Calendar> RefreshSalesAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var saved = Load();
            var old = saved.GetValueOrDefault(SaleCalendarSource.Id);
            try
            {
                var text = await http.GetStringAsync(SaleCalendarSource.RawUrl, ct);
                SaleCalendarSource.Parse(text);
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(salesFile, text, ct);
                saved[SaleCalendarSource.Id] = new SourceState([], Now, null);
            }
            catch (Exception e) when (IsFetchError(e, ct) || e is FormatException or InvalidDataException)
            {
                saved[SaleCalendarSource.Id] = new SourceState([], old?.UpdatedAt, e.Message, AutoRetryAt: Now + FailedRetry);
            }
            Save(saved);
            return Sales();
        }
        finally { gate.Release(); }
    }

    void Save(Dictionary<string, SourceState> saved)
    {
        Directory.CreateDirectory(folder);
        var temp = savedFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(saved, JsonOptions));
        File.Move(temp, savedFile, overwrite: true);
    }

    // No internet, an error status (429 included), a time-out or a reply that is not what we expect. A cancel by the user is not.
    static bool IsFetchError(Exception e, CancellationToken ct) =>
        e is HttpRequestException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested;
}
