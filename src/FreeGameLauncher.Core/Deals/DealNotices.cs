using System.Globalization;

namespace FreeGameLauncher.Core.Deals;

/// <summary>What to tell the user about, at most once per game and once per sale (Settings, "Tell me about…").</summary>
public static class DealNotices
{
    /// <summary>Free games on offer now that the user has neither seen on the page nor been told about.</summary>
    public static List<GameOffer> NewFreeGames(IEnumerable<GameOffer> freeNow, ISet<string> seen, ISet<string> told) =>
        [.. freeNow.Where(o => !seen.Contains(o.Id) && !told.Contains(o.Id))];

    /// <summary>Sales (not events such as Next Fest) that started in the last day and were not told about.</summary>
    public static List<SaleEvent> StartedSales(IEnumerable<SaleEvent> sales, ISet<string> told, DateTimeOffset now, TimeZoneInfo zone) =>
        [.. sales.Where(s => s.Kind == "sale" && s.IsRunning(now, zone) && !s.HasStarted(now.AddDays(-1), zone) && !told.Contains(s.Id))];

    /// <summary>"Glass Harvest is free on Epic Games until Dec 22, 22:00"; several at once in one message.</summary>
    public static string FreeText(IReadOnlyList<GameOffer> games, TimeZoneInfo zone, CultureInfo culture)
    {
        if (games.Count > 1) return $"{games.Count} new free games: {string.Join(", ", games.Take(games.Count - 1).Select(g => g.Title))} and {games[^1].Title}";
        var g = games[0];
        var until = g.EndsAt is { } e ? $" until {DealTexts.Date(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e, zone).DateTime), culture)}, {TimeZoneInfo.ConvertTime(e, zone).ToString("t", culture)}" : "";
        return $"{g.Title} is free on {SourceIds.DisplayName(g.Store)}{until}";
    }

    /// <summary>"Steam Winter Sale has started. Ends Jan 4."</summary>
    public static string SaleText(IReadOnlyList<SaleEvent> sales, TimeZoneInfo zone, CultureInfo culture)
    {
        if (sales.Count > 1) return $"{string.Join(", ", sales.Take(sales.Count - 1).Select(s => s.Name))} and {sales[^1].Name} have started.";
        var s = sales[0];
        return DealTexts.SaleEnd(s, zone) is { } end ? $"{s.Name} has started. Ends {DealTexts.Date(end, culture)}." : $"{s.Name} has started.";
    }
}
