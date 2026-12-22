using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace FreeGameLauncher.Core.Deals;

/// <summary>The one HTTP client for every deals source, and the address of each source (all public, no key).</summary>
public static class DealsHttp
{
    // CheapShark asks for a User-Agent naming the app and a contact; the repository is the contact.
    public static readonly string UserAgent = $"FreeGameLauncher/{typeof(DealsHttp).Assembly.GetName().Version?.ToString(3)} (+https://github.com/{Updates.Repo})";

    public static readonly HttpClient Client = CreateClient(follow: true);
    /// <summary>Does not follow redirects: <see cref="RedirectTargetAsync"/> reads where one points.</summary>
    public static readonly HttpClient NoRedirectClient = CreateClient(follow: false);

    static HttpClient CreateClient(bool follow)
    {
        var http = new HttpClient(new SocketsHttpHandler { ConnectCallback = ConnectAnyAddressAsync, AllowAutoRedirect = follow }) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }

    /// <summary>
    /// Where a GamerPower giveaway link leads (it answers with a plain redirect to the store page), so the page can open in its launcher.
    /// Null when it does not redirect to a known store, or on any network problem.
    /// </summary>
    public static async Task<Uri?> RedirectTargetAsync(HttpClient http, Uri link, CancellationToken ct)
    {
        try
        {
            using var reply = await http.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, ct);
            var to = (int)reply.StatusCode is >= 300 and < 400 ? reply.Headers.Location : null;
            return to is null ? null : DealLinks.Safe(new Uri(link, to).AbsoluteUri);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException) { return null; }
    }

    /// <summary>
    /// Tries each address of the host for 3 seconds. .NET otherwise waits on the first one until the whole request times out,
    /// and one of GamerPower's addresses was unreachable on a real PC while the other worked.
    /// </summary>
    static async ValueTask<Stream> ConnectAnyAddressAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var ip in await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct))
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var one = CancellationTokenSource.CreateLinkedTokenSource(ct);
            one.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await socket.ConnectAsync(ip, context.DnsEndPoint.Port, one.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception e)
            {
                socket.Dispose();
                ct.ThrowIfCancellationRequested();
                last = e;
            }
        }
        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    public const string EpicFree = "https://store-site-backend-static.ak.epicgames.com/freeGamesPromotions?locale=en-US&country=US&allowCountries=US";
    public const string GamerPowerGames = "https://www.gamerpower.com/api/giveaways?platform=pc&type=game";
    public const string CheapSharkStores = "https://www.cheapshark.com/api/1.0/stores";
    // Steam 1, GOG 7, Ubisoft (Uplay) 13, Epic 25: the CheapShark store numbers of our launchers (no Battle.net).
    public const string CheapSharkDeals = "https://www.cheapshark.com/api/1.0/deals?storeID=1,7,13,25&onSale=1&lowerPrice=0.01&sortBy=Savings&pageSize=60";
    public static string SteamSpecials(string country) => $"https://store.steampowered.com/api/featuredcategories/?cc={country}&l=english";

    /// <summary>Windows' country, for Steam prices.</summary>
    public static string WindowsCountry => RegionInfo.CurrentRegion.TwoLetterISORegionName;

    /// <summary>Each source, the file name its reply is saved under by "deals check", and how many items a reply holds.</summary>
    public static IReadOnlyList<(string Name, string Url, string File, Func<JsonElement, int> Count)> Checks(string country) =>
    [
        ("Epic free games", EpicFree, "epic-free-games.json", r => r.GetProperty("data").GetProperty("Catalog").GetProperty("searchStore").GetProperty("elements").GetArrayLength()),
        ("GamerPower", GamerPowerGames, "gamerpower-pc-games.json", ArrayLength),
        ("CheapShark stores", CheapSharkStores, "cheapshark-stores.json", ArrayLength),
        ("CheapShark deals", CheapSharkDeals, "cheapshark-deals.json", ArrayLength),
        ($"Steam specials ({country})", SteamSpecials(country), "steam-featuredcategories.json", r => r.GetProperty("specials").GetProperty("items").GetArrayLength()),
    ];

    // GamerPower answers "nothing found" with an object, not an empty list.
    static int ArrayLength(JsonElement r) => r.ValueKind == JsonValueKind.Array ? r.GetArrayLength() : 0;
}
