using System.Text.Json;
using System.Text.Json.Serialization;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.Core.Deals;

/// <summary>What one source last gave: its offers, when it last answered, and the last error (null when the last try worked).</summary>
public sealed record SourceState(List<GameOffer> Offers, DateTimeOffset? UpdatedAt, string? Error);

/// <summary>
/// Fetches the deals sources, keeps the last good results in deals.json, and joins them. The page talks only to this.
/// A source that fails keeps its saved results and only its own error is set.
/// </summary>
public sealed class DealsService(string folder, HttpClient http, Func<DateTimeOffset>? clock = null)
{
    static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    readonly string savedFile = Path.Combine(folder, "deals.json");
    readonly string salesFile = Path.Combine(folder, "sales.json");
    DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    /// <summary>Saved results by source id; empty when nothing is saved or the file is damaged.</summary>
    public Dictionary<string, SourceState> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, SourceState>>(File.ReadAllText(savedFile), JsonOptions) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Asks Epic and GamerPower once each, saves, and returns every source's state.</summary>
    public async Task<Dictionary<string, SourceState>> RefreshFreeGamesAsync(CancellationToken ct)
    {
        var saved = Load();
        await Fetch(saved, EpicFreeGamesSource.Id, DealsHttp.EpicFree, EpicFreeGamesSource.Parse, ct);
        await Fetch(saved, GamerPowerSource.Id, DealsHttp.GamerPowerGames, GamerPowerSource.Parse, ct);
        Save(saved);
        return saved;
    }

    async Task Fetch(Dictionary<string, SourceState> saved, string id, string url, Func<string, List<GameOffer>> parse, CancellationToken ct)
    {
        var old = saved.GetValueOrDefault(id);
        try { saved[id] = new SourceState(parse(await http.GetStringAsync(url, ct)), Now, null); }
        catch (Exception e) when (IsFetchError(e, ct)) { saved[id] = new SourceState(old?.Offers ?? [], old?.UpdatedAt, e.Message); }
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
            saved[SaleCalendarSource.Id] = new SourceState([], old?.UpdatedAt, e.Message);
        }
        Save(saved);
        return Sales();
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
