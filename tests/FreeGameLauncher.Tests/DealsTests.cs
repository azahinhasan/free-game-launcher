using System.Net;
using System.Text.Json;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Deals;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class DealsTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Deals", name));
    static readonly DateTimeOffset Day = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    // ---- Epic ----

    [Fact]
    public void EpicRealReplyHasTodaysAndTomorrowsGame()
    {
        var offers = EpicFreeGamesSource.Parse(Fixture("epic-free-games.json"));
        var now = offers.Single(o => o.IsNow(Day));
        Assert.Equal("Demonic Mahjong", now.Title);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero), now.EndsAt);
        Assert.Null(now.OldPrice); // Epic gives 0 for these
        Assert.Equal("https://store.epicgames.com/p/demonic-mahjong-b2778d", now.OpenUrl.ToString());
        Assert.Equal("Dungeon Clawler", offers.Single(o => o.IsSoon(Day)).Title);
        Assert.All(offers, o => Assert.Equal(OfferKind.FreeToKeep, o.Kind));
    }

    static string EpicGame(string title, string promotions, string slug = "\"[]\"", int price = 2499, string offerType = "BASE_GAME") => $$$"""
        {"title":"{{{title}}}","id":"{{{title}}}","productSlug":{{{slug}}},"offerType":"{{{offerType}}}","offerMappings":[],
         "price":{"totalPrice":{"originalPrice":{{{price}}},"currencyCode":"USD","currencyInfo":{"decimals":2} } },
         "keyImages":[{"type":"OfferImageWide","url":"https://cdn1.epicgames.com/wide.jpg"},{"type":"Thumbnail","url":"http://evil.example/x.jpg"}],
         "promotions":{{{promotions}}}}
        """;

    static string Promo(int percent, string start = "2026-12-21T16:00:00.000Z", string end = "2026-12-28T16:00:00.000Z") =>
        $$$"""{"promotionalOffers":[{"promotionalOffers":[{"startDate":"{{{start}}}","endDate":"{{{end}}}","discountSetting":{"discountType":"PERCENTAGE","discountPercentage":{{{percent}}}}}]}],"upcomingPromotionalOffers":null}""";

    static string EpicReply(params string[] games) => $$$"""{"data":{"Catalog":{"searchStore":{"elements":[{{{string.Join(',', games)}}}] } } } }""";

    [Fact]
    public void EpicKeepsOnlyFreePromotions()
    {
        var offers = EpicFreeGamesSource.Parse(EpicReply(
            EpicGame("Paid Free", Promo(0), slug: "\"paid-free/home\""),
            EpicGame("Twenty Off", Promo(20)),
            EpicGame("No Promotions", "null"),
            EpicGame("Mystery Game", Promo(0), slug: "null", price: 0),
            EpicGame("Some Add-on", Promo(0), offerType: "ADD_ON")));

        Assert.Equal(["Paid Free", "Mystery Game", "Some Add-on"], offers.Select(o => o.Title));
        var paid = offers[0];
        Assert.Equal(24.99m, paid.OldPrice);
        Assert.Equal("https://store.epicgames.com/p/paid-free", paid.OpenUrl.ToString());
        Assert.Equal("https://cdn1.epicgames.com/wide.jpg", paid.ImageUrl?.ToString());
        Assert.Equal(EpicFreeGamesSource.FreeGamesPage, offers[1].OpenUrl.ToString()); // no usable slug
        Assert.Null(offers[1].OldPrice);
        Assert.Equal(OfferKind.FreeAddOn, offers[2].Kind);
    }

    [Fact] public void EpicReplyThatIsNotJson() => Assert.ThrowsAny<JsonException>(() => EpicFreeGamesSource.Parse("<html>"));

    [Fact] public void EpicReplyWithoutGameList() => Assert.ThrowsAny<JsonException>(() => EpicFreeGamesSource.Parse("""{"errors":[]}"""));

    // ---- GamerPower ----

    [Fact]
    public void GamerPowerKeepsOnlyOurStores()
    {
        var offers = GamerPowerSource.Parse(Fixture("gamerpower-pc-games.json"));
        Assert.All(offers, o => Assert.Contains(o.Store, new[] { SourceIds.Steam, SourceIds.Epic }));
        Assert.DoesNotContain(offers, o => o.Title.Contains("Bebok")); // Xbox
        Assert.DoesNotContain(offers, o => o.Title.Contains("Will Glow")); // itch.io
        var steam = offers.Single(o => o.Store == SourceIds.Steam);
        Assert.Equal("Dwarven Realms", steam.Title);
        Assert.Null(steam.EndsAt); // "N/A"
        Assert.Equal(9.99m, steam.OldPrice);
        Assert.StartsWith("https://www.gamerpower.com/open/", steam.OpenUrl.ToString());
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 23, 59, 0, TimeSpan.Zero), offers.Single(o => o.Title == "Demonic Mahjong").EndsAt);
    }

    [Fact]
    public void GamerPowerEaGiveaway() => Assert.Equal(SourceIds.Ea, Assert.Single(GamerPowerSource.Parse("""
        [{"title":"Some Game (EA App) Giveaway","type":"Game","platforms":"PC, EA","open_giveaway_url":"https://www.gamerpower.com/open/x","end_date":"N/A"}]
        """)).Store);

    [Fact] public void GamerPowerNothingToday() => Assert.Empty(GamerPowerSource.Parse(Fixture("gamerpower-none.json")));

    [Theory]
    [InlineData("Demonic Mahjong (Epic Games) Giveaway", "Demonic Mahjong")]
    [InlineData("Dwarven Realms (Steam) Key Giveaway", "Dwarven Realms")]
    [InlineData("Dual Chroma: Academy Carols (itch.io) Giveaway", "Dual Chroma: Academy Carols")]
    [InlineData("Plain Title", "Plain Title")]
    public void GamerPowerTitles(string raw, string clean) => Assert.Equal(clean, GamerPowerSource.CleanTitle(raw));

    // ---- joining ----

    static GameOffer Offer(string source, string store, string title, DateTimeOffset? start = null, DateTimeOffset? end = null, OfferKind kind = OfferKind.FreeToKeep) =>
        new($"{source}:{title}", source, store, title, kind, null, 0, "USD", 100, start, end, new Uri("https://store.epicgames.com/"), null);

    [Fact]
    public void FreeGamesJoinsSources()
    {
        var saved = new Dictionary<string, SourceState>
        {
            [EpicFreeGamesSource.Id] = new([Offer("epic", SourceIds.Epic, "Glass Harvest", Day.AddDays(-1), Day.AddHours(6)),
                                            Offer("epic", SourceIds.Epic, "Next One", Day.AddHours(6), Day.AddDays(7))], Day, null),
            [GamerPowerSource.Id] = new([Offer("gamerpower", SourceIds.Epic, "Glass Harvest"),
                                         Offer("gamerpower", SourceIds.Epic, "Not Epic's promotion"),
                                         Offer("gamerpower", SourceIds.Gog, "Tin Cavalry", end: Day.AddDays(2)),
                                         Offer("gamerpower", SourceIds.Gog, "TIN-CAVALRY"),
                                         Offer("gamerpower", SourceIds.Steam, "Gone", end: Day.AddMinutes(-1)),
                                         Offer("gamerpower", SourceIds.Steam, "Hat", kind: OfferKind.FreeAddOn)], Day, null),
        };
        var games = DealsService.FreeGames(saved, Day);
        Assert.Equal(["Glass Harvest", "Tin Cavalry", "Next One"], games.Select(g => g.Title));
        Assert.Equal("epic", games[0].Source); // Epic's own feed wins
        Assert.Contains(DealsService.FreeGames(saved, Day, addOns: true), g => g.Title == "Hat");
    }

    [Fact]
    public void OfferThatEndsWhileOpenGoesAway()
    {
        var o = Offer("epic", SourceIds.Epic, "Glass Harvest", Day.AddDays(-1), Day.AddHours(1));
        Assert.True(o.IsNow(Day.AddMinutes(59)));
        Assert.False(o.IsNow(Day.AddHours(1)));
    }

    [Theory]
    [InlineData("https://store.epicgames.com/p/x", true)]
    [InlineData("https://www.gamerpower.com/open/x", true)]
    [InlineData("https://shop.battle.net/", true)]
    [InlineData("https://images.gog-statics.com/x.jpg", true)]
    [InlineData("http://store.epicgames.com/p/x", false)]
    [InlineData("https://epicgames.com.evil.example/", false)]
    [InlineData("https://notepicgames.com/", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData("https://cdn2.unrealengine.com/en-holiday-sale-1920x1080.jpg", true)] // Epic's picture server: its sale art is only there
    [InlineData("https://forums.unrealengine.com/x.jpg", false)]                      // not the rest of that site
    public void OnlySafeLinks(string link, bool ok) => Assert.Equal(ok, DealLinks.Safe(link) is not null);

    /// <summary>A picture on a server the app does not allow is dropped silently, and the sale shows without its banner.</summary>
    [Fact]
    public void NoPictureInTheBuiltInSaleListIsDropped()
    {
        using var stream = typeof(SaleCalendarSource).Assembly.GetManifestResourceStream("sales.json")!;
        var listed = System.Text.RegularExpressions.Regex.Matches(new StreamReader(stream).ReadToEnd(), "\"image\"\\s*:\\s*\"").Count;
        Assert.Equal(listed, SaleCalendarSource.BuiltIn().Sales.Count(s => s.Image is not null));
    }

    [Theory]
    [InlineData("https://store.steampowered.com/app/1174180/", "steam://openurl/https://store.steampowered.com/app/1174180/")]
    [InlineData("https://store.steampowered.com/", "steam://openurl/https://store.steampowered.com/")]
    [InlineData("https://store.epicgames.com/p/dungeon-clawler-e9f16f", "com.epicgames.launcher://store/p/dungeon-clawler-e9f16f")]
    [InlineData("https://store.epicgames.com/en-US/p/glass-harvest?x=1", "com.epicgames.launcher://store/p/glass-harvest")]
    [InlineData("https://store.epicgames.com/free-games", "com.epicgames.launcher://store")]
    [InlineData("https://www.cheapshark.com/redirect?dealID=abc", null)] // CheapShark stays in the browser, through its redirect
    [InlineData("https://www.gog.com/en/game/x", null)]
    [InlineData("https://shop.battle.net/", null)]
    public void StorePagesOpenInTheirLauncher(string page, string? link) => Assert.Equal(link, DealLinks.InLauncher(new Uri(page))?.Link);

    [Fact]
    public async Task GiveawayLinkLeadsToTheStorePage()
    {
        var moved = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
        moved.Headers.Location = new Uri("https://store.epicgames.com/p/dungeon-clawler-e9f16f");
        var to = await DealsHttp.RedirectTargetAsync(new HttpClient(new FakeHttp(_ => moved)), new Uri("https://www.gamerpower.com/open/x"), default);
        Assert.Equal("https://store.epicgames.com/p/dungeon-clawler-e9f16f", to?.ToString());

        var phish = new HttpResponseMessage(HttpStatusCode.Found);
        phish.Headers.Location = new Uri("https://evil.example/");
        Assert.Null(await DealsHttp.RedirectTargetAsync(new HttpClient(new FakeHttp(_ => phish)), new Uri("https://www.gamerpower.com/open/x"), default));
        Assert.Null(await DealsHttp.RedirectTargetAsync(new HttpClient(new FakeHttp(_ => Ok("page"))), new Uri("https://www.gamerpower.com/open/x"), default));
    }

    // ---- service: saving, failures, no requests left over ----

    sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.Host);
            return Task.FromResult(answer(request));
        }
    }

    static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    static HttpResponseMessage Real(HttpRequestMessage r) => Ok(r.RequestUri!.Host switch
    {
        "store-site-backend-static.ak.epicgames.com" => Fixture("epic-free-games.json"),
        "www.gamerpower.com" => Fixture("gamerpower-pc-games.json"),
        var other => throw new InvalidOperationException($"Unexpected request to {other}"),
    });

    public static TheoryData<string> Failures => ["429", "timeout", "bad json", "no internet"];

    [Theory, MemberData(nameof(Failures))]
    public async Task FailureKeepsSavedResults(string failure)
    {
        using var dir = new TempDir();
        await new DealsService(dir.Path, new HttpClient(new FakeHttp(Real)), () => Day).RefreshFreeGamesAsync(default);

        var broken = new FakeHttp(_ => failure switch
        {
            "429" => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            "timeout" => throw new TaskCanceledException("time-out"),
            "bad json" => Ok("<html>oops</html>"),
            _ => throw new HttpRequestException("No such host is known."),
        });
        var saved = await new DealsService(dir.Path, new HttpClient(broken), () => Day.AddHours(6)).RefreshFreeGamesAsync(default);

        var epic = saved[EpicFreeGamesSource.Id];
        Assert.NotNull(epic.Error);
        Assert.Equal(Day, epic.UpdatedAt); // "Updated" still says when it last worked
        Assert.Equal("Demonic Mahjong", DealsService.FreeGames(saved, Day).First().Title);
    }

    [Fact]
    public void DamagedSavedFileIsIgnored()
    {
        using var dir = new TempDir();
        dir.Write("deals.json", "{not json");
        Assert.Empty(new DealsService(dir.Path, new HttpClient(new FakeHttp(Real))).Load());
    }

    // ---- sale calendar ----

    [Fact]
    public void BuiltInCalendarReads()
    {
        var c = SaleCalendarSource.BuiltIn();
        Assert.Equal(new DateOnly(2026, 12, 25), c.Updated);
        Assert.Equal(9, c.Sales.Count);
        var winter = c.Sales.Single(s => s.Id == "steam-winter-2026");
        Assert.Equal(("confirmed", "sale"), (winter.Status, winter.Kind));
        Assert.Equal("shared.fastly.steamstatic.com", winter.Image?.Host); // the sale's own artwork for the banner
        Assert.Equal("event", c.Sales.Single(s => s.Id == "steam-next-fest-2027-02").Kind);
        Assert.Equal("cdn2.unrealengine.com", c.Sales.Single(s => s.Id == "epic-holiday-2026").Image?.Host); // Epic keeps its sale art there
        var checkedOn = new DateTimeOffset(c.Updated.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        Assert.False(c.IsOld(checkedOn));
        Assert.True(c.IsOld(checkedOn.AddDays(31)));
    }

    [Fact]
    public void CalendarSkipsBadEntriesAndNeverGuessesDates()
    {
        var c = SaleCalendarSource.Parse("""
            {"version":1,"updated":"2026-12-22","sales":[
              {"id":"ok","store":"gog","name":"GOG Sale","start":"2027-01-10","end":null,"status":"rumour","url":"https://www.gog.com/","image":"https://images.example/x.jpg"},
              {"id":"no-dates","store":"steam","name":"Someday Sale","start":null,"end":null,"url":"https://store.steampowered.com/"},
              {"id":"bad-link","store":"steam","name":"Phish","start":"2027-01-10","url":"https://steam-sale.example/"},
              {"id":"bad-store","store":"origin","name":"Old","start":"2027-01-10","url":"https://www.gog.com/"},
              {"id":"ea","store":"ea","name":"EA Sale","start":"2027-01-10","url":"https://www.ea.com/"}]}
            """);
        Assert.Equal(["ok", "ea"], c.Sales.Select(s => s.Id));
        Assert.Equal(("reported", (DateOnly?)null, (Uri?)null), (c.Sales[0].Status, c.Sales[0].End, c.Sales[0].Image));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("""{"version":2,"updated":"2026-12-22","sales":[]}""")]
    [InlineData("""{"version":1,"updated":"last week","sales":[]}""")]
    public async Task BrokenDownloadFallsBackToBuiltIn(string body)
    {
        using var dir = new TempDir();
        var deals = new DealsService(dir.Path, new HttpClient(new FakeHttp(_ => Ok(body))), () => Day);
        var c = await deals.RefreshSalesAsync(default);
        Assert.Equal(9, c.Sales.Count);
        Assert.False(File.Exists(dir.Combine("sales.json"))); // a bad download is never saved
        Assert.NotNull(deals.Load()[SaleCalendarSource.Id].Error);
    }

    [Fact]
    public async Task NoInternetUsesBuiltInThenSavedCalendar()
    {
        using var dir = new TempDir();
        var offline = new DealsService(dir.Path, new HttpClient(new FakeHttp(_ => throw new HttpRequestException("offline"))), () => Day);
        Assert.Equal(9, (await offline.RefreshSalesAsync(default)).Sales.Count);

        var newer = """{"version":1,"updated":"2027-01-02","sales":[{"id":"x","store":"steam","name":"New Sale","start":"2027-02-01","url":"https://store.steampowered.com/"}]}""";
        await new DealsService(dir.Path, new HttpClient(new FakeHttp(_ => Ok(newer))), () => Day).RefreshSalesAsync(default);
        Assert.Equal("New Sale", Assert.Single((await offline.RefreshSalesAsync(default)).Sales).Name); // saved copy, still offline
    }

    static SaleEvent Sale(DateOnly? start, DateOnly? end, DateTimeOffset? startUtc = null, DateTimeOffset? endUtc = null) =>
        new("s", SourceIds.Steam, "Sale", start, end, startUtc, endUtc, "confirmed", new Uri("https://store.steampowered.com/"));

    [Fact]
    public void SaleTimesInDhaka()
    {
        var dhaka = TimeZoneInfo.FindSystemTimeZoneById("Asia/Dhaka"); // UTC+6
        var steam = Sale(new(2026, 12, 17), new(2027, 1, 4), new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 4, 18, 0, 0, TimeSpan.Zero));
        Assert.True(steam.IsRunning(new DateTimeOffset(2027, 1, 4, 17, 59, 0, TimeSpan.Zero), dhaka));
        Assert.False(steam.IsRunning(new DateTimeOffset(2027, 1, 4, 18, 0, 0, TimeSpan.Zero), dhaka)); // the hour wins over the date

        var battlenet = Sale(new(2026, 12, 17), new(2027, 1, 5)); // dates only: the last day counts whole, in local time
        Assert.True(battlenet.IsRunning(new DateTimeOffset(2027, 1, 5, 17, 59, 0, TimeSpan.Zero), dhaka)); // 23:59 Jan 5 in Dhaka
        Assert.False(battlenet.IsRunning(new DateTimeOffset(2027, 1, 5, 18, 0, 0, TimeSpan.Zero), dhaka)); // 00:00 Jan 6
        Assert.False(battlenet.HasStarted(new DateTimeOffset(2026, 12, 16, 17, 59, 0, TimeSpan.Zero), dhaka));
        Assert.True(battlenet.HasStarted(new DateTimeOffset(2026, 12, 16, 18, 0, 0, TimeSpan.Zero), dhaka));

        Assert.True(Sale(null, new(2027, 1, 7)).IsRunning(Day, dhaka)); // no start given: already on
    }

    [Fact]
    public void SaleEndAcrossSummerTimeChange()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"); // UTC+1, UTC+2 from 28 March 2027 01:00 UTC
        var sale = Sale(new(2027, 3, 18), new(2027, 3, 28));
        Assert.True(sale.IsRunning(new DateTimeOffset(2027, 3, 28, 21, 59, 0, TimeSpan.Zero), berlin)); // 23:59 summer time
        Assert.False(sale.IsRunning(new DateTimeOffset(2027, 3, 28, 22, 0, 0, TimeSpan.Zero), berlin)); // would still be the 28th in winter time
    }
}
