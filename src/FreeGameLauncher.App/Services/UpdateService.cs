using System.Diagnostics;
using System.IO;
using System.Net.Http;
using FreeGameLauncher.Core;

namespace FreeGameLauncher.App.Services;

/// <summary>Checks GitHub for a newer release, downloads its setup and runs it when the app has closed.</summary>
public static class UpdateService
{
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        // GitHub's API refuses requests without a User-Agent.
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FreeGameLauncher/{Current.ToString(3)} (https://github.com/{Updates.Repo})");
        return http;
    }

    public static Version Current => typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>Installed by setup (the uninstaller sits next to the exe); else portable or a developer build.</summary>
    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    static readonly HttpClient NoRedirect = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>The newest release, or null when there is none yet. Throws when GitHub cannot be reached.</summary>
    public static async Task<Release?> LatestAsync()
    {
        using var response = await NoRedirect.GetAsync(Updates.LatestPage, HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if ((int)response.StatusCode is < 300 or >= 400) response.EnsureSuccessStatusCode();
        return Updates.FromLatestRedirect(response.Headers.Location is { } l ? new Uri(new Uri(Updates.LatestPage), l) : null);
    }

    /// <summary>Downloads the setup to the temp folder and returns its path.</summary>
    public static async Task<string> DownloadAsync(string url)
    {
        var dir = Path.Combine(Path.GetTempPath(), "FreeGameLauncher-Update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Path.GetFileName(new Uri(url).LocalPath));
        var bytes = await Http.GetByteArrayAsync(url);
        // A real setup is tens of MB; anything tiny is an error page.
        if (bytes.Length < 1_000_000) throw new InvalidDataException("The download is not a setup file.");
        await File.WriteAllBytesAsync(file, bytes);
        return file;
    }

    /// <summary>
    /// Runs the setup quietly: it shows only its progress, keeps the install folder and choices, and opens the app again.
    /// Called after the app's single-instance lock is released, so setup does not wait for this copy.
    /// </summary>
    public static void RunSetup(string file) =>
        Process.Start(new ProcessStartInfo(file, "/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true });
}
