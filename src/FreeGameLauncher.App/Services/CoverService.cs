using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.App.Services;

/// <summary>
/// Pictures for a game. Cover (2:3): the user's picture, Steam's local cache, a download, else none.
/// Hero (wide, for Home): Steam's local cache, a download, else none (the view then uses the cover).
/// Never blocks the UI: lookups, downloads and decoding run off the UI thread.
/// </summary>
public sealed class CoverService(Func<SteamInstall> steam, Func<bool> downloadAllowed)
{
    public enum Kind { Cover, Hero }

    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // Wikipedia refuses clients that do not name themselves.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FreeGameLauncher/1.0 (https://github.com/azahinhasan/free-game-launcher)");
        return http;
    }
    readonly ConcurrentDictionary<string, bool> failed = new();
    readonly ConcurrentDictionary<string, string?> appIds = new();
    readonly SemaphoreSlim downloads = new(4);
    // Steam answers a missing picture on the old path with a ~1.6 KB blank image instead of 404.
    const int MinPictureBytes = 4096;

    public Task<ImageSource?> LoadAsync(Game g, int decodeWidth) => LoadAsync(g, Kind.Cover, decodeWidth);

    public async Task<ImageSource?> LoadAsync(Game g, Kind kind, int decodeWidth)
    {
        try
        {
            // FindAsync looks on the disk and in the registry before it first waits: keep that off the window's thread.
            var path = await Task.Run(() => FindAsync(g, kind));
            return path is null ? null : await Task.Run(() => Decode(path, decodeWidth));
        }
        catch (Exception e)
        {
            Serilog.Log.Debug(e, "{Kind} failed for game {Id}", kind, g.Id);
            return null;
        }
    }

    async Task<string?> FindAsync(Game g, Kind kind)
    {
        var isSteam = g.Source == SourceIds.Steam;
        if (kind == Kind.Cover && g.CustomCover is { } custom && File.Exists(custom)) return custom;
        if (isSteam && (kind == Kind.Cover ? steam().CoverPath(g.SourceId) : steam().HeroPath(g.SourceId)) is { } cached) return cached;

        // Source ids can be paths (game folders), so hash them for the file name.
        var gameKey = isSteam ? $"steam_{g.SourceId}" : $"{g.Source}_{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(g.SourceId)))[..16]}";
        var key = kind == Kind.Cover ? gameKey : gameKey + "_hero";
        var file = Path.Combine(AppPaths.Covers, key + ".jpg");
        if (File.Exists(file) && new FileInfo(file).Length >= MinPictureBytes) return file;
        if (!downloadAllowed() || failed.ContainsKey(key)) return null;

        await downloads.WaitAsync();
        try
        {
            // Epic games: the Epic launcher's own store pictures. Then the same game on the Steam store, found by title.
            // Last, for covers only: the box art on the game's Wikipedia page (games not sold on Steam).
            var bytes = g.Source == SourceIds.Epic ? await Try(() => EpicPictureAsync(g, kind)) : null;
            bytes ??= await Try(async () => (isSteam ? g.SourceId : await MatchAsync(gameKey, g.Title)) is { } appId ? await SteamPictureAsync(appId, kind) : null);
            if (bytes is null && !isSteam && kind == Kind.Cover)
                bytes = await Try(async () => CoverSearch.WikiPickCover(g.Title, await Http.GetStringAsync(CoverSearch.WikiSearchUrl(g.Title))) is { } url ? await TryGetBytesAsync(url) : null);
            if (bytes is null) { failed[key] = true; return null; }
            Directory.CreateDirectory(AppPaths.Covers);
            var temp = file + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, file, overwrite: true);
            return file;
        }
        catch (Exception e) { Serilog.Log.Debug(e, "Picture download failed for {Title}", g.Title); failed[key] = true; return null; }
        finally { downloads.Release(); }
    }

    async Task<string?> MatchAsync(string gameKey, string title)
    {
        if (appIds.TryGetValue(gameKey, out var known)) return known;
        var id = CoverSearch.PickMatch(title, await Http.GetStringAsync(CoverSearch.SearchUrl(title)));
        if (id is null && CoverSearch.WithoutEdition(title) is { } plain)
            id = CoverSearch.PickMatch(plain, await Http.GetStringAsync(CoverSearch.SearchUrl(plain)));
        return appIds[gameKey] = id;
    }

    static async Task<byte[]?> SteamPictureAsync(string appId, Kind kind)
    {
        var (legacy, asset) = kind == Kind.Cover ? ("library_600x900.jpg", "library_capsule_2x") : ("library_hero.jpg", "library_hero");
        var bytes = await TryGetBytesAsync(CoverSearch.LegacyCoverUrl(appId, legacy));
        // Newer apps: the picture lives under a hashed path that the store API names.
        if (bytes is null && CoverSearch.CoverUrlFromAssets(appId, await Http.GetStringAsync(CoverSearch.AssetsUrl(appId)), asset) is { } url)
            bytes = await TryGetBytesAsync(url);
        return bytes;
    }

    async Task<byte[]?> EpicPictureAsync(Game g, Kind kind)
    {
        if (CoverSearch.EpicItemId(g.LaunchTarget) is not { } itemId || await epicCatalog.Value is not { } catalog) return null;
        var url = kind == Kind.Cover
            ? CoverSearch.EpicImageUrl(catalog, itemId, "DieselGameBoxTall", "OfferImageTall")
            : CoverSearch.EpicImageUrl(catalog, itemId, "DieselGameBox", "OfferImageWide");
        // Epic's picture server resizes on request; the originals are up to 2560 px and ~1 MB.
        return url is null ? null : await TryGetBytesAsync(url + (url.Contains('?') ? "" : kind == Kind.Cover ? "?w=600&resize=1" : "?w=1920&resize=1"));
    }

    readonly Lazy<Task<string?>> epicCatalog = new(() => Task.Run(() => File.Exists(CoverSearch.EpicCatalogCache) ? File.ReadAllText(CoverSearch.EpicCatalogCache) : null));

    /// <summary>One picture source failing (offline, a changed format) must not stop the next one.</summary>
    static async Task<byte[]?> Try(Func<Task<byte[]?>> get)
    {
        try { return await get(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException or KeyNotFoundException or InvalidOperationException)
        {
            Serilog.Log.Debug(e, "A picture source failed");
            return null;
        }
    }

    static async Task<byte[]?> TryGetBytesAsync(string url)
    {
        using var resp = await Http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return null;
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        return bytes.Length >= MinPictureBytes ? bytes : null;
    }

    public static BitmapImage Decode(string path, int width)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad; // do not keep the file locked
        img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        img.DecodePixelWidth = width; // decode at display size
        img.UriSource = new Uri(path);
        img.EndInit();
        img.Freeze();
        return img;
    }

    /// <summary>Deletes downloaded pictures. Pictures the user chose live elsewhere and are kept.</summary>
    public void ClearCache()
    {
        failed.Clear();
        appIds.Clear();
        if (Directory.Exists(AppPaths.Covers))
            foreach (var f in Directory.GetFiles(AppPaths.Covers)) File.Delete(f);
    }
}
