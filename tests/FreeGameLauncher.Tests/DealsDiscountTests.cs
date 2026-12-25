using System.Globalization;
using System.Net;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Deals;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class DealsDiscountTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Deals", name));
    static readonly DateTimeOffset Day = new(2026, 12, 22, 14, 54, 0, TimeSpan.Zero);

    [Fact]
    public void CheapSharkRealReply()
    {
        var offers = CheapSharkSource.Parse(Fixture("cheapshark-deals.json"));
        Assert.Equal(60, offers.Count);
        var first = offers[0];
        Assert.Equal(("The Ritual", SourceIds.Steam, 39.98m, 0.98m, 98, "USD"), (first.Title, first.Store, first.OldPrice, first.NewPrice, first.PercentOff, first.Currency));
        Assert.StartsWith("https://www.cheapshark.com/redirect?dealID=", first.OpenUrl.ToString()); // never straight to the store
        Assert.Equal("3122100", first.StoreGameId);
        Assert.Contains("/apps/3122100/header.jpg", first.ImageUrl?.ToString());
        var epic = offers.First(o => o.Store == SourceIds.Epic);
        Assert.Null(epic.StoreGameId);
        Assert.StartsWith("https://cdn1.epicgames.com/", epic.ImageUrl?.ToString());
        Assert.Contains(offers, o => o.Store == SourceIds.Gog && o.ImageUrl?.Host == "images.gog-statics.com");
    }

    [Fact] // CheapShark sends some picture links HTML-escaped
    public void CheapSharkDecodesPictureLinks() => Assert.Equal("https://store.ubisoft.com/x.jpg?sw=197&sh=261",
        CheapSharkSource.Parse("""[{"dealID":"abc","storeID":"13","title":"T","salePrice":"1.00","normalPrice":"10.00","savings":"90","thumb":"https://store.ubisoft.com/x.jpg?sw=197&amp;sh=261"}]""")[0].ImageUrl?.OriginalString);

    [Fact]
    public void CheapSharkSkipsUnknownStoresAndOddIds() => Assert.Empty(CheapSharkSource.Parse("""
        [{"dealID":"abc","storeID":"2","title":"Other store","salePrice":"1.00","normalPrice":"10.00","savings":"90"},
         {"dealID":"a b\"<","storeID":"1","title":"Odd id","salePrice":"1.00","normalPrice":"10.00","savings":"90"},
         {"dealID":"abc","storeID":"1","title":"Free price","salePrice":"0.00","normalPrice":"0.00","savings":"0"}]
        """));

    [Fact]
    public void SteamRealReply()
    {
        var offers = SteamSpecialsSource.Parse(Fixture("steam-featuredcategories.json"));
        Assert.Equal(10, offers.Count);
        var elden = offers.Single(o => o.Title == "ELDEN RING");
        Assert.Equal((59.99m, 38.99m, 35, "1245620"), (elden.OldPrice, elden.NewPrice, elden.PercentOff, elden.StoreGameId));
        Assert.Equal(new DateTimeOffset(2027, 1, 4, 18, 0, 0, TimeSpan.Zero), elden.EndsAt);
        Assert.Equal("https://store.steampowered.com/app/1245620/", elden.OpenUrl.ToString());
    }

    static GameOffer Deal(string source, string store, string title, int percent, string currency = "USD") =>
        new($"{source}:{title}", source, store, title, OfferKind.Discount, 20, 5, currency, percent, null, null, new Uri("https://www.cheapshark.com/"), null);

    [Fact]
    public void DiscountsFilterJoinAndTakeTurns()
    {
        var saved = new Dictionary<string, SourceState>
        {
            [SteamSpecialsSource.Id] = new([Deal("steam", SourceIds.Steam, "Elden Ring", 60, "GBP")], Day, null),
            [CheapSharkSource.Id] = new([Deal("cheapshark", SourceIds.Steam, "ELDEN RING", 60), Deal("cheapshark", SourceIds.Steam, "Steam Two", 80),
                                         Deal("cheapshark", SourceIds.Gog, "Gog One", 75), Deal("cheapshark", SourceIds.Gog, "Too Small", 40)], Day, null),
        };
        var list = DealsService.Discounts(saved, Day, 50);
        Assert.Equal(["Elden Ring", "Gog One", "Steam Two"], list.Select(o => o.Title));
        Assert.Equal("GBP", list[0].Currency); // Steam's own price wins over CheapShark's
        Assert.Equal(["Steam Two", "Gog One"], DealsService.Discounts(saved, Day, 75).Select(o => o.Title));
    }

    sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Calls++; return Task.FromResult(answer(request)); }
    }

    [Fact]
    public async Task AFailedSourceIsNotAskedAgainByItselfForHalfAnHour()
    {
        using var dir = new TempDir();
        var now = Day;
        var http = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var deals = new DealsService(dir.Path, new HttpClient(http), () => now);

        var saved = await deals.RefreshFreeGamesAsync(default);
        Assert.False(DealsService.IsDue(saved, EpicFreeGamesSource.Id, DealsService.FreeGamesEvery, now.AddMinutes(29)));
        Assert.True(DealsService.IsDue(saved, EpicFreeGamesSource.Id, DealsService.FreeGamesEvery, now.AddMinutes(31)));

        // Refresh pressed by the user still asks at once.
        var calls = http.Calls;
        await deals.RefreshFreeGamesAsync(default);
        Assert.True(http.Calls > calls);
    }

    [Fact]
    public async Task TooManyRequestsWaitsForRetryAfter()
    {
        using var dir = new TempDir();
        var now = Day;
        var http = new FakeHttp(r => r.RequestUri!.Host == "store.steampowered.com"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("steam-featuredcategories.json")) }
            : new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromMinutes(30)) } });
        var deals = new DealsService(dir.Path, new HttpClient(http), () => now);

        var saved = await deals.RefreshDiscountsAsync("BD", default);
        Assert.Equal(now.AddMinutes(30), saved[CheapSharkSource.Id].RetryAfter);
        Assert.NotNull(saved[SteamSpecialsSource.Id].UpdatedAt); // only CheapShark's part failed
        Assert.False(DealsService.IsDue(saved, CheapSharkSource.Id, DealsService.DiscountsEvery, now.AddMinutes(29)));

        var calls = http.Calls;
        now = now.AddMinutes(10);
        await deals.RefreshDiscountsAsync("BD", default);
        Assert.Equal(calls + 1, http.Calls); // Steam asked again, CheapShark not
    }

    [Fact]
    public void DueAfterTimeOrAfterAKnownStartOrEnd()
    {
        var offer = new GameOffer("e", "epic", SourceIds.Epic, "Glass Harvest", OfferKind.FreeToKeep, null, 0, null, 100, Day.AddDays(-1), Day.AddHours(1), new Uri("https://store.epicgames.com/"), null);
        var saved = new Dictionary<string, SourceState> { ["epic"] = new([offer], Day, null) };
        Assert.True(DealsService.IsDue(new Dictionary<string, SourceState>(), "epic", DealsService.FreeGamesEvery, Day));
        Assert.False(DealsService.IsDue(saved, "epic", DealsService.FreeGamesEvery, Day.AddMinutes(30)));
        Assert.False(DealsService.IsDue(saved, "epic", DealsService.FreeGamesEvery, Day.AddMinutes(61))); // Epic may not have changed yet
        Assert.True(DealsService.IsDue(saved, "epic", DealsService.FreeGamesEvery, Day.AddMinutes(62))); // just after the known end
        Assert.True(DealsService.IsDue(saved, "epic", DealsService.FreeGamesEvery, Day.AddHours(6)));
    }

    // ---- time texts ----

    static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    static readonly TimeZoneInfo Dhaka = TimeZoneInfo.FindSystemTimeZoneById("Asia/Dhaka");

    [Theory]
    [InlineData(25, "25 min left")]
    [InlineData(65, "1 h left")]
    [InlineData(5 * 60 + 59, "5 h left")]
    [InlineData(24 * 60, "1 day left")]
    [InlineData(13 * 24 * 60 + 200, "13 days left")]
    public void Left(int minutes, string text) => Assert.Equal(text, DealTexts.Left(Day.AddMinutes(minutes), Day));

    [Fact]
    public void EndsAndStartsInLocalTime()
    {
        // 14:54 UTC is 20:54 in Dhaka; 16:00 UTC is 22:00 there.
        Assert.Equal("Ends today at 10:00 PM", DealTexts.Ends(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero), Day, Dhaka, Us));
        Assert.Equal("Ends tomorrow at 10:00 PM", DealTexts.Ends(new DateTimeOffset(2026, 12, 23, 16, 0, 0, TimeSpan.Zero), Day, Dhaka, Us));
        Assert.Equal("Ends Dec 25", DealTexts.Ends(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero), Day, Dhaka, Us));
        Assert.Equal("End date not given", DealTexts.Ends(null, Day, Dhaka, Us));
        Assert.Equal("Today 10:00 PM", DealTexts.Starts(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero), Day, Dhaka, Us));
        Assert.Equal("Dec 26", DealTexts.Starts(new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.Zero), Day, Dhaka, Us));
        Assert.Equal("26 Dec", DealTexts.Date(new DateOnly(2026, 12, 26), CultureInfo.GetCultureInfo("en-GB"))); // Windows' day and month order
    }

    [Fact]
    public void SaleDaysLeftMatchTheScreenshots()
    {
        var c = SaleCalendarSource.BuiltIn();
        string Left(string id) => DealTexts.SaleLeft(c.Sales.Single(s => s.Id == id), Day, Dhaka);
        Assert.Equal("13 days left", Left("steam-winter-2026"));
        Assert.Equal("16 days left", Left("epic-holiday-2026"));
        Assert.Equal("12 days left", Left("gog-winter-2026"));
        Assert.Equal("14 days left", Left("battlenet-anniversary-2026"));
        Assert.Equal("Last day", DealTexts.DaysLeft(0));
    }

    [Theory]
    [InlineData(10, "USD", "$10.00")]
    [InlineData(8.49, "GBP", "8.49 GBP")]
    public void Prices(decimal price, string currency, string text) => Assert.Equal(text, DealTexts.Price(price, currency));
}
