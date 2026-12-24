using System.Text.RegularExpressions;

namespace FreeGameLauncher.Core;

/// <summary>A release on GitHub: its version, the setup file to download (null if it has none) and its web page.</summary>
public sealed record Release(Version Version, string? SetupUrl, string PageUrl);

/// <summary>
/// Finds the latest release of the app on GitHub. The releases/latest page redirects to the newest tag; unlike GitHub's API
/// it has no limit of 60 checks an hour per address, which people behind a shared address ran into.
/// </summary>
public static class Updates
{
    public const string Repo = "azahinhasan/free-game-launcher";
    public const string LatestPage = $"https://github.com/{Repo}/releases/latest";
    const string TagPrefix = $"https://github.com/{Repo}/releases/tag/";
    const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";

    /// <summary>
    /// The release from where releases/latest redirects, or null when that is not a tag of our repository named as a
    /// version ("v1.2.0" and "1.2.0" are). The setup is the file publish.ps1 names FreeGameLauncher-Setup-&lt;version&gt;.exe.
    /// </summary>
    public static Release? FromLatestRedirect(Uri? location)
    {
        var url = location?.AbsoluteUri;
        // Only our own repository: the app runs what it downloads.
        if (url is null || !url.StartsWith(TagPrefix, StringComparison.Ordinal)) return null;
        var tag = Uri.UnescapeDataString(url[TagPrefix.Length..]);
        var number = tag.TrimStart('v', 'V');
        if (!Regex.IsMatch(number, @"^[0-9]+(\.[0-9]+){1,3}$") || !Version.TryParse(number, out var version)) return null;
        return new Release(version, $"{DownloadPrefix}{Uri.EscapeDataString(tag)}/FreeGameLauncher-Setup-{number}.exe", url);
    }

    /// <summary>True when the release is newer than the running app. "1.0" and "1.0.0" are the same version.</summary>
    public static bool IsNewer(Version latest, Version current) => Normal(latest) > Normal(current);

    static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
