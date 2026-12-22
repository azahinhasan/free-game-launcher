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
/// Cover order (plan section 11): the user's image, Steam's local cache, a download, else a plain tile.
/// Never blocks the library: everything runs off the UI thread.
/// </summary>
public sealed class CoverService(Func<SteamInstall> steam, Func<bool> downloadAllowed)
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly ConcurrentDictionary<string, bool> failed = new();
    readonly SemaphoreSlim downloads = new(4);

    public async Task<ImageSource?> LoadAsync(Game g, int decodeWidth)
    {
        try
        {
            var path = await FindAsync(g);
            return path is null ? null : await Task.Run(() => Decode(path, decodeWidth));
        }
        catch (Exception e)
        {
            Serilog.Log.Debug(e, "Cover failed for game {Id}", g.Id);
            return null;
        }
    }

    async Task<string?> FindAsync(Game g)
    {
        if (g.CustomCover is { } custom && File.Exists(custom)) return custom;
        var isSteam = g.Source == SourceIds.Steam;
        if (isSteam && steam().CoverPath(g.SourceId) is { } cached) return cached;
        // Source ids can be paths (game folders), so hash them for the file name.
        var key = isSteam ? $"steam_{g.SourceId}" : $"{g.Source}_{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(g.SourceId)))[..16]}";
        var file = Path.Combine(AppPaths.Covers, key + ".jpg");
        if (File.Exists(file)) return file;
        if (!downloadAllowed() || failed.ContainsKey(key)) return null;

        await downloads.WaitAsync();
        try
        {
            // Other launchers: find the same game on the Steam store by title (no API key) and use its cover.
            var appId = isSteam ? g.SourceId : CoverSearch.PickMatch(g.Title, await Http.GetStringAsync(CoverSearch.SearchUrl(g.Title)));
            if (appId is null) { failed[key] = true; return null; }
            var bytes = await TryGetBytesAsync(CoverSearch.LegacyCoverUrl(appId));
            // Newer apps: the cover lives under a hashed path that the store API names.
            if (bytes is null && CoverSearch.CoverUrlFromAssets(appId, await Http.GetStringAsync(CoverSearch.AssetsUrl(appId))) is { } url)
                bytes = await TryGetBytesAsync(url);
            if (bytes is null) { failed[key] = true; return null; }
            Directory.CreateDirectory(AppPaths.Covers);
            var temp = file + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, file, overwrite: true);
            return file;
        }
        catch (Exception e) { Serilog.Log.Debug(e, "Cover download failed for {Title}", g.Title); failed[key] = true; return null; }
        finally { downloads.Release(); }
    }

    static async Task<byte[]?> TryGetBytesAsync(string url)
    {
        using var resp = await Http.GetAsync(url);
        return resp.IsSuccessStatusCode ? await resp.Content.ReadAsByteArrayAsync() : null;
    }

    static BitmapImage Decode(string path, int width)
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

    public void ClearCache()
    {
        failed.Clear();
        if (Directory.Exists(AppPaths.Covers))
            foreach (var f in Directory.GetFiles(AppPaths.Covers)) File.Delete(f);
    }
}
