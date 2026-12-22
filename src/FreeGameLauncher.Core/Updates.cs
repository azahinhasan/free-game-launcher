using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeGameLauncher.Core;

/// <summary>A release on GitHub: its version, the setup file to download (null if it has none) and its web page.</summary>
public sealed record Release(Version Version, string? SetupUrl, string PageUrl);

/// <summary>Finds the latest release of the app on GitHub (public API, no key).</summary>
public static class Updates
{
    public const string Repo = "azahinhasan/free-game-launcher";
    public const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string LatestPage = $"https://github.com/{Repo}/releases/latest";
    const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";

    /// <summary>The release from a releases/latest response, or null when its tag is not a version ("v1.2.0" and "1.2.0" are).</summary>
    public static Release? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("tag_name", out var tag) || !Version.TryParse((tag.GetString() ?? "").TrimStart('v', 'V'), out var version)) return null;
        var page = root.TryGetProperty("html_url", out var h) && h.GetString() is { } p && p.StartsWith($"https://github.com/{Repo}/") ? p : LatestPage;
        string? setup = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
                // Only our own setup file, from our own repository: the app runs what it downloads.
                if (a.TryGetProperty("name", out var n) && Regex.IsMatch(n.GetString() ?? "", @"^FreeGameLauncher-Setup-[0-9.]+\.exe$", RegexOptions.IgnoreCase)
                    && a.TryGetProperty("browser_download_url", out var u) && u.GetString() is { } url && url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                { setup = url; break; }
        return new Release(version, setup, page);
    }

    /// <summary>True when the release is newer than the running app. "1.0" and "1.0.0" are the same version.</summary>
    public static bool IsNewer(Version latest, Version current) => Normal(latest) > Normal(current);

    static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
