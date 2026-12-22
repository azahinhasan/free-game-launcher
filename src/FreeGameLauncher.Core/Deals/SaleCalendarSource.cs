using System.Globalization;
using System.Text.Json;

namespace FreeGameLauncher.Core.Deals;

/// <summary>Sale names and dates from the project's own sales.json: downloaded from the public repository, with a copy built in.</summary>
public static class SaleCalendarSource
{
    public const string Id = "sales";
    public const string RawUrl = $"https://raw.githubusercontent.com/{Updates.Repo}/main/sales.json";
    static readonly string[] Stores = [SourceIds.Steam, SourceIds.Epic, SourceIds.Gog, SourceIds.Ubisoft, SourceIds.BattleNet, SourceIds.Ea];

    public sealed record Calendar(DateOnly Updated, IReadOnlyList<SaleEvent> Sales)
    {
        /// <summary>True when nobody has checked the dates for over 30 days: the page then says when they were last checked.</summary>
        public bool IsOld(DateTimeOffset now) => Updated.AddDays(30) < DateOnly.FromDateTime(now.UtcDateTime);
    }

    /// <summary>The calendar built into the app.</summary>
    public static Calendar BuiltIn()
    {
        using var stream = typeof(SaleCalendarSource).Assembly.GetManifestResourceStream("sales.json")!;
        return Parse(new StreamReader(stream).ReadToEnd());
    }

    /// <summary>
    /// Throws (JsonException, FormatException, InvalidDataException) on a broken file, so a bad download is never saved.
    /// A single bad entry is skipped; an entry with no date at all is not shown (dates are never guessed).
    /// </summary>
    public static Calendar Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (Json.Int(root, "version") != 1) throw new InvalidDataException("Unknown sales.json version.");
        var updated = DateOnly.ParseExact(Json.Str(root, "updated") ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture);

        var sales = new List<SaleEvent>();
        foreach (var s in Json.Items(root, "sales"))
        {
            var (id, name, store) = (Json.Str(s, "id"), Json.Str(s, "name")?.Trim(), Json.Str(s, "store"));
            if (id is null || string.IsNullOrEmpty(name) || !Stores.Contains(store) || DealLinks.Safe(Json.Str(s, "url")) is not { } url) continue;
            var (start, end, startUtc, endUtc) = (Date(Json.Str(s, "start")), Date(Json.Str(s, "end")), Time(Json.Str(s, "startUtc")), Time(Json.Str(s, "endUtc")));
            if (start is null && startUtc is null && end is null && endUtc is null) continue;
            sales.Add(new SaleEvent(id, store!, name, start, end, startUtc, endUtc,
                Json.Str(s, "status") == "confirmed" ? "confirmed" : "reported", url, Json.Str(s, "kind") == "event" ? "event" : "sale", DealLinks.Safe(Json.Str(s, "image"))));
        }
        return new Calendar(updated, sales);
    }

    static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUniversalTime() : null;
}
