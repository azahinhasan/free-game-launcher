using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeGameLauncher.Core.Deals;

/// <summary>Free games on other stores, from GamerPower.com (its link must be shown on the page).</summary>
public static class GamerPowerSource
{
    public const string Id = "gamerpower";
    public const string Website = "https://www.gamerpower.com/";

    // GamerPower's platform names for our stores. Its PC list also holds Xbox, itch.io, IndieGala and others: those are left out.
    static readonly (string Platform, string Store)[] Stores =
        [("Steam", SourceIds.Steam), ("Epic Games Store", SourceIds.Epic), ("GOG", SourceIds.Gog), ("Ubisoft", SourceIds.Ubisoft), ("Battle.net", SourceIds.BattleNet), ("EA", SourceIds.Ea), ("Origin", SourceIds.Ea)];

    /// <summary>Free games and add-ons on our stores. "No giveaways" comes as an object, not a list: that is an empty result.</summary>
    public static List<GameOffer> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var offers = new List<GameOffer>();
        foreach (var g in doc.RootElement.EnumerateArray())
        {
            var platforms = (Json.Str(g, "platforms") ?? "").Split(',', StringSplitOptions.TrimEntries);
            var store = Stores.FirstOrDefault(s => platforms.Any(p => p.StartsWith(s.Platform, StringComparison.OrdinalIgnoreCase))).Store;
            OfferKind? kind = Json.Str(g, "type") switch { "Game" => OfferKind.FreeToKeep, "DLC" => OfferKind.FreeAddOn, _ => null };
            var title = CleanTitle(Json.Str(g, "title"));
            if (store is null || kind is null || title.Length == 0 || DealLinks.Safe(Json.Str(g, "open_giveaway_url")) is not { } link) continue;

            offers.Add(new GameOffer($"gamerpower:{Json.Get(g, "id")}", Id, store, title, kind.Value,
                Worth(Json.Str(g, "worth")), 0, "USD", 100, null, EndDate(Json.Str(g, "end_date")), link, DealLinks.Safe(Json.Str(g, "image"))));
        }
        return offers;
    }

    /// <summary>"Demonic Mahjong (Epic Games) Giveaway" → "Demonic Mahjong".</summary>
    public static string CleanTitle(string? title) =>
        Regex.Replace((title ?? "").Trim(), @"\s*(\([^()]*\))?\s*(Key\s+)?Giveaway$", "", RegexOptions.IgnoreCase).Trim();

    static decimal? Worth(string? text) =>
        decimal.TryParse(text?.TrimStart('$'), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : null;

    // shortcut: GamerPower gives no time zone, so the end is read as UTC; it was hours off for Epic, whose own feed wins there.
    static DateTimeOffset? EndDate(string? text) =>
        DateTimeOffset.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
}
