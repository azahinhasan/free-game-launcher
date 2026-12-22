using System.Globalization;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Deals;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class DealNoticesTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 22, 14, 54, 0, TimeSpan.Zero);
    static readonly TimeZoneInfo Dhaka = TimeZoneInfo.FindSystemTimeZoneById("Asia/Dhaka");
    static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    static GameOffer Free(string title, string store = SourceIds.Epic, DateTimeOffset? end = null) =>
        new($"epic:{title}", "epic", store, title, OfferKind.FreeToKeep, 24.99m, 0, "USD", 100, Now.AddDays(-1), end, new Uri("https://store.epicgames.com/"), null);

    [Fact]
    public void OncePerGameAndNotWhatWasSeen()
    {
        var games = new[] { Free("Glass Harvest"), Free("Tin Cavalry"), Free("Seen It") };
        var told = new HashSet<string> { "epic:Tin Cavalry" };
        var seen = new HashSet<string> { "epic:Seen It" };
        Assert.Equal(["Glass Harvest"], DealNotices.NewFreeGames(games, seen, told).Select(g => g.Title));
    }

    [Fact]
    public void FreeGameTexts()
    {
        var glass = Free("Glass Harvest", end: new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero));
        Assert.Equal("Glass Harvest is free on Epic Games until Dec 22, 10:00 PM", DealNotices.FreeText([glass], Dhaka, Us));
        Assert.Equal("Tin Cavalry is free on GOG", DealNotices.FreeText([Free("Tin Cavalry", SourceIds.Gog)], Dhaka, Us));
        Assert.Equal("3 new free games: A, B and C", DealNotices.FreeText([Free("A"), Free("B"), Free("C")], Dhaka, Us));
    }

    [Fact]
    public void OnlySalesThatJustStarted()
    {
        var sales = SaleCalendarSource.BuiltIn().Sales;
        // Steam Winter Sale starts 17 Dec 18:00 UTC: told within its first day, not after, and never twice.
        var start = new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);
        Assert.Contains(DealNotices.StartedSales(sales, new HashSet<string>(), start.AddHours(2), Dhaka), s => s.Id == "steam-winter-2026");
        Assert.DoesNotContain(DealNotices.StartedSales(sales, new HashSet<string>(), start.AddDays(2), Dhaka), s => s.Id == "steam-winter-2026");
        Assert.DoesNotContain(DealNotices.StartedSales(sales, new HashSet<string> { "steam-winter-2026" }, start.AddHours(2), Dhaka), s => s.Id == "steam-winter-2026");
        // Next Fest is an event, not a sale.
        Assert.DoesNotContain(DealNotices.StartedSales(sales, new HashSet<string>(), new DateTimeOffset(2027, 2, 22, 6, 0, 0, TimeSpan.Zero), Dhaka), s => s.Kind == "event");
    }

    [Fact]
    public void SaleText()
    {
        var winter = SaleCalendarSource.BuiltIn().Sales.Single(s => s.Id == "steam-winter-2026");
        Assert.Equal("Steam Winter Sale has started. Ends Jan 5.", DealNotices.SaleText([winter], Dhaka, Us)); // 18:00 UTC Jan 4 is Jan 5 in Dhaka
        Assert.Equal("Steam Winter Sale has started. Ends Jan 4.", DealNotices.SaleText([winter], TimeZoneInfo.Utc, Us));
    }

    [Fact]
    public void DealsSettingsDefaultsAndSave()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Write("settings.json", """{"theme":"light"}"""));
        var s = store.Load();
        Assert.True(s.DealsEnabled);
        Assert.Equal((null, DealsStoreChoice.All, 50, false, false, false), (s.DealsCountry, s.DealsStores, s.DealsMinPercent, s.DealsShowAddOns, s.DealsNotifyFree, s.DealsNotifySales));
        Assert.Equal(5, s.DealsChosenStores.Count);

        (s.DealsEnabled, s.DealsCountry, s.DealsStores, s.DealsChosenStores) = (false, "GB", DealsStoreChoice.Chosen, [SourceIds.Gog]);
        store.Save(s);
        var text = File.ReadAllText(store.FilePath);
        Assert.Contains("\"dealsEnabled\": false", text);
        Assert.Contains("\"dealsStores\": \"chosen\"", text);
        var again = store.Load();
        Assert.Equal((false, "GB", DealsStoreChoice.Chosen), (again.DealsEnabled, again.DealsCountry, again.DealsStores));
        Assert.Equal([SourceIds.Gog], again.DealsChosenStores);
    }
}
