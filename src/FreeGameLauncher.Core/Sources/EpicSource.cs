using System.Text.Json;

namespace FreeGameLauncher.Core.Sources;

/// <summary>Epic Games Launcher: one *.item JSON manifest per install.</summary>
public sealed class EpicSource(string? manifestDir = null) : IGameSource
{
    public static string DefaultManifestDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");

    readonly string dir = manifestDir ?? DefaultManifestDir;

    public string Id => SourceIds.Epic;

    public Task<SourceStatus> DetectAsync(CancellationToken ct) => Task.FromResult(new SourceStatus(Directory.Exists(dir), dir));

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        if (!Directory.Exists(dir)) return ScanResult.Failed("Epic Games Launcher is not installed.");
        var games = new List<ScannedGame>();
        var warnings = new List<string>();
        var completed = true;
        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var m = doc.RootElement;
                string? S(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                bool B(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

                var appName = S("AppName");
                var name = S("DisplayName");
                var location = S("InstallLocation");
                if (appName is null || name is null || location is null) { warnings.Add($"Skipped {Path.GetFileName(file)}: missing fields"); continue; }
                if (B("bIsIncompleteInstall") || appName.StartsWith("UE_", StringComparison.OrdinalIgnoreCase)) continue;
                var categories = m.TryGetProperty("AppCategories", out var c) && c.ValueKind == JsonValueKind.Array
                    ? c.EnumerateArray().Select(x => x.GetString()).ToList() : [];
                if (categories.Contains("addons") || (m.TryGetProperty("bIsApplication", out var app) && app.ValueKind == JsonValueKind.False)) continue;

                if (!Directory.Exists(location))
                {
                    // Drive gone: do not let sync mark everything not installed.
                    if (!Directory.Exists(Path.GetPathRoot(location))) { completed = false; warnings.Add($"Drive not available for {name}"); }
                    continue;
                }
                var exe = S("LaunchExecutable") is { Length: > 0 } le ? Path.Combine(location, le) : null;
                var uri = $"com.epicgames.launcher://apps/{S("CatalogNamespace")}%3A{S("CatalogItemId")}%3A{appName}?action=launch&silent=true";
                games.Add(new ScannedGame(Id, appName, name, location, exe, uri, m.TryGetProperty("InstallSize", out var size) && size.TryGetInt64(out var sz) ? sz : null));
            }
            catch (Exception e) { warnings.Add($"Skipped {Path.GetFileName(file)}: {e.Message}"); }
        }
        return new ScanResult(games, warnings, completed);
    }, ct);
}
