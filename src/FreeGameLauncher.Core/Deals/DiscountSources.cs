using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeGameLauncher.Core.Deals;

/// <summary>
/// Discounts on Steam, GOG, Ubisoft and Epic from CheapShark (no Battle.net). Prices are US dollars.
/// Deals open through CheapShark's own redirect, never straight to the store, and never with our own affiliate links.
/// </summary>
public static class CheapSharkSource
{
    public const string Id = "cheapshark";
    public const string Website = "https://www.cheapshark.com/";

    // CheapShark store numbers (docs/FINDINGS.md): Steam 1, GOG 7, Uplay 13, Epic Games Store 25. EA (Origin, 8) is marked inactive, like Battle.net it has none.
    static readonly Dictionary<string, string> Stores = new()
    {
        ["1"] = SourceIds.Steam, ["7"] = SourceIds.Gog, ["13"] = SourceIds.Ubisoft, ["25"] = SourceIds.Epic,
    };

    /// <summary>One page per store, in CheapShark's own "deal rating" order, so every store gets its best few and not only Steam.</summary>
    public static IEnumerable<string> Urls => Stores.Keys.Select(s => $"https://www.cheapshark.com/api/1.0/deals?storeID={s}&onSale=1&pageSize=30");

    public static List<GameOffer> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("The CheapShark reply is not a list.");

        var offers = new List<GameOffer>();
        foreach (var d in doc.RootElement.EnumerateArray())
        {
            var dealId = Json.Str(d, "dealID") ?? "";
            if (Stores.GetValueOrDefault(Json.Str(d, "storeID") ?? "") is not { } store || !Regex.IsMatch(dealId, "^[A-Za-z0-9%]{1,200}$")) continue;
            if (Json.Str(d, "title")?.Trim() is not { Length: > 0 } title || Money(Json.Str(d, "normalPrice")) is not { } old || old <= 0 || Money(Json.Str(d, "salePrice")) is not { } price) continue;
            if (!double.TryParse(Json.Str(d, "savings"), NumberStyles.Float, CultureInfo.InvariantCulture, out var savings) || savings < 1) continue;

            var appId = Json.Str(d, "steamAppID") is { } a && Regex.IsMatch(a, "^[0-9]{1,10}$") ? a : null;
            offers.Add(new GameOffer($"cheapshark:{dealId}", Id, store, title, OfferKind.Discount, old, price, "USD", (int)Math.Round(savings),
                null, null, new Uri($"https://www.cheapshark.com/redirect?dealID={dealId}"),
                appId is null ? DealLinks.Safe(System.Net.WebUtility.HtmlDecode(Json.Str(d, "thumb"))) : SteamSpecialsSource.Picture(appId), store == SourceIds.Steam ? appId : null));
        }
        return offers;
    }

    static decimal? Money(string? text) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var m) ? m : null;
}

/// <summary>Steam's own specials, in the user's currency (Steam picks it from the country). Unofficial; about 200 requests in 5 minutes.</summary>
public static class SteamSpecialsSource
{
    public const string Id = "steam";

    // CheapShark's Steam pictures are 231 x 87; the store's header picture fits the 3-across cards.
    public static Uri Picture(string appId) => new($"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg");

    public static List<GameOffer> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var items = Json.Get(Json.Get(doc.RootElement, "specials"), "items");
        if (items is not { ValueKind: JsonValueKind.Array } list) throw new JsonException("The Steam reply has no specials.");

        var offers = new List<GameOffer>();
        foreach (var i in list.EnumerateArray())
        {
            if (Json.Int(i, "id") is not { } id || id <= 0 || Json.Str(i, "name")?.Trim() is not { Length: > 0 } title) continue;
            if (Json.Int(i, "discount_percent") is not { } percent || percent <= 0 || Json.Int(i, "original_price") is not { } old || old <= 0 || Json.Int(i, "final_price") is not { } price) continue;
            var ends = Json.Get(i, "discount_expiration") is { ValueKind: JsonValueKind.Number } e && e.TryGetInt64(out var unix) && unix > 0
                ? DateTimeOffset.FromUnixTimeSeconds(unix) : (DateTimeOffset?)null;
            var appId = id.ToString(CultureInfo.InvariantCulture);
            offers.Add(new GameOffer($"steam:{appId}", Id, SourceIds.Steam, title, OfferKind.Discount, old / 100m, price / 100m,
                Json.Str(i, "currency"), percent, null, ends, new Uri($"https://store.steampowered.com/app/{appId}/"),
                DealLinks.Safe(Json.Str(i, "header_image")) ?? Picture(appId), appId));
        }
        return offers;
    }
}
