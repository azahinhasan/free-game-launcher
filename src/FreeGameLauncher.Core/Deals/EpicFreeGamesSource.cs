using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeGameLauncher.Core.Deals;

/// <summary>Epic's own free games, now and next, from its unofficial store feed (findings: docs/FINDINGS.md).</summary>
public static class EpicFreeGamesSource
{
    public const string Id = "epic";
    public const string FreeGamesPage = "https://store.epicgames.com/free-games";
    static readonly string[] PictureTypes = ["OfferImageWide", "DieselStoreFrontWide", "OfferImageTall", "Thumbnail", "VaultClosed"];

    /// <summary>Every free-to-keep promotion in the reply, running or upcoming. Throws JsonException on a reply that is not JSON.</summary>
    public static List<GameOffer> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var elements = Json.Get(Json.Get(Json.Get(Json.Get(doc.RootElement, "data"), "Catalog"), "searchStore"), "elements");
        if (elements is not { ValueKind: JsonValueKind.Array } games) throw new JsonException("The Epic reply has no game list.");

        var offers = new List<GameOffer>();
        foreach (var game in games.EnumerateArray())
        {
            if (Json.Str(game, "title")?.Trim() is not { Length: > 0 } title) continue;
            var promotions = Json.Get(game, "promotions");
            var slots = Json.Items(promotions, "promotionalOffers").Concat(Json.Items(promotions, "upcomingPromotionalOffers"))
                .SelectMany(group => Json.Items(group, "promotionalOffers"));
            foreach (var slot in slots)
            {
                // Free is a 0% price, as a percentage. The feed also has ordinary discounts such as 20.
                var setting = Json.Get(slot, "discountSetting");
                if (Json.Str(setting, "discountType") != "PERCENTAGE" || Json.Int(setting, "discountPercentage") != 0) continue;
                if (Time(Json.Str(slot, "startDate")) is not { } start || Time(Json.Str(slot, "endDate")) is not { } end) continue;

                var (oldPrice, currency) = Price(game);
                var kind = Json.Str(game, "offerType") is "ADD_ON" or "DLC" ? OfferKind.FreeAddOn : OfferKind.FreeToKeep;
                offers.Add(new GameOffer($"epic:{Json.Str(game, "id")}:{start.UtcDateTime:yyyyMMddHH}", Id, SourceIds.Epic, title, kind,
                    oldPrice, 0, currency, 100, start, end, StoreLink(game), Picture(game)));
            }
        }
        return offers;
    }

    static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUniversalTime() : null;

    /// <summary>productSlug, then offerMappings, then catalogNs; any can be missing or "[]". Else Epic's free games page.</summary>
    static Uri StoreLink(JsonElement game)
    {
        var slugs = new[] { Json.Str(game, "productSlug") }
            .Concat(Json.Items(game, "offerMappings").Select(m => Json.Str(m, "pageSlug")))
            .Concat(Json.Items(Json.Get(game, "catalogNs"), "mappings").Select(m => Json.Str(m, "pageSlug")));
        // Old slugs end in "/home"; the store page is the first part.
        var slug = slugs.Select(s => Regex.Match(s ?? "", "^([a-z0-9-]+)(/[a-z0-9-]+)?$")).FirstOrDefault(m => m.Success)?.Groups[1].Value;
        return new Uri(slug is null ? FreeGamesPage : $"https://store.epicgames.com/p/{slug}");
    }

    /// <summary>The price before the promotion. Epic gives 0 even for some paid games: then there is no old price.</summary>
    static (decimal? Price, string? Currency) Price(JsonElement game)
    {
        var total = Json.Get(Json.Get(game, "price"), "totalPrice");
        if (Json.Int(total, "originalPrice") is not { } cents || cents <= 0) return (null, null);
        var decimals = Math.Clamp(Json.Int(Json.Get(total, "currencyInfo"), "decimals") ?? 2, 0, 4);
        return (cents / (decimal)Math.Pow(10, decimals), Json.Str(total, "currencyCode"));
    }

    static Uri? Picture(JsonElement game)
    {
        var pictures = Json.Items(game, "keyImages").Select(i => (Type: Json.Str(i, "type"), Url: DealLinks.Safe(Json.Str(i, "url")))).Where(i => i.Url is not null).ToList();
        return PictureTypes.Select(t => pictures.FirstOrDefault(p => p.Type == t).Url).FirstOrDefault(u => u is not null);
    }
}
