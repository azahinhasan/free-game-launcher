using System.Text.Json;

namespace FreeGameLauncher.Core.Deals;

public enum OfferKind { FreeToKeep, FreeWeekend, FreeAddOn, Discount }

/// <summary>
/// A game offer from one source. Times are UTC; StartsAt in the future means "free soon".
/// StoreGameId is the store's own id (Steam app id) when the source gives one: "In your library" matches on it, never on the title.
/// </summary>
public sealed record GameOffer(
    string Id, string Source, string Store, string Title, OfferKind Kind,
    decimal? OldPrice, decimal? NewPrice, string? Currency, int? PercentOff,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, Uri OpenUrl, Uri? ImageUrl, string? StoreGameId = null)
{
    public bool IsNow(DateTimeOffset now) => (StartsAt is null || StartsAt <= now) && !HasEnded(now);
    public bool IsSoon(DateTimeOffset now) => StartsAt > now;
    public bool HasEnded(DateTimeOffset now) => EndsAt <= now;
}

/// <summary>
/// A sale or event from sales.json. Start and End are whole days in the user's time zone (End is the last day);
/// StartUtc and EndUtc are set only when the store gave an hour. Status is "confirmed" or "reported". Kind is "sale" or "event".
/// </summary>
public sealed record SaleEvent(
    string Id, string Store, string Name, DateOnly? Start, DateOnly? End,
    DateTimeOffset? StartUtc, DateTimeOffset? EndUtc, string Status, Uri Url, string Kind = "sale", Uri? Image = null)
{
    public bool HasStarted(DateTimeOffset now, TimeZoneInfo zone) =>
        StartUtc is { } s ? s <= now : Start is not { } d || d <= Today(now, zone);

    public bool HasEnded(DateTimeOffset now, TimeZoneInfo zone) =>
        EndUtc is { } e ? e <= now : End is { } d && d < Today(now, zone);

    public bool IsRunning(DateTimeOffset now, TimeZoneInfo zone) => HasStarted(now, zone) && !HasEnded(now, zone);

    static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
}

/// <summary>Links from outside are untrusted: only https to a known store or data source is opened or shown.</summary>
public static class DealLinks
{
    static readonly string[] Hosts =
        ["epicgames.com", "gamerpower.com", "steampowered.com", "steamstatic.com", "gog.com", "gog-statics.com", "ubisoft.com", "battle.net", "blizzard.com", "bnetcmsus-a.akamaihd.net", "ea.com", "cheapshark.com"];

    public static Uri? Safe(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && Hosts.Any(h => u.Host == h || u.Host.EndsWith("." + h, StringComparison.Ordinal)) ? u : null;
}

/// <summary>Reads untrusted JSON without throwing on a missing or wrongly typed field.</summary>
static class Json
{
    public static JsonElement? Get(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static string? Str(JsonElement? e, string name) => Get(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static int? Int(JsonElement? e, string name) => Get(e, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) ? i : null;

    public static IEnumerable<JsonElement> Items(JsonElement? e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];
}
