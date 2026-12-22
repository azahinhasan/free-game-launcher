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
        if (g.Source != SourceIds.Steam) return null; // no free cover source for other launchers without an API key
        if (steam().CoverPath(g.SourceId) is { } cached) return cached;
        var file = Path.Combine(AppPaths.Covers, $"steam_{g.SourceId}.jpg");
        if (File.Exists(file)) return file;
        if (!downloadAllowed() || failed.ContainsKey(g.SourceId)) return null;

        await downloads.WaitAsync();
        try
        {
            var url = $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{g.SourceId}/library_600x900.jpg";
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) { failed[g.SourceId] = true; return null; }
            Directory.CreateDirectory(AppPaths.Covers);
            var temp = file + ".tmp";
            await File.WriteAllBytesAsync(temp, await resp.Content.ReadAsByteArrayAsync());
            File.Move(temp, file, overwrite: true);
            return file;
        }
        catch (Exception) { failed[g.SourceId] = true; return null; }
        finally { downloads.Release(); }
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
