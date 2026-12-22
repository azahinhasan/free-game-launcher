using System.Text.Json;
using System.Text.Json.Nodes;
using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Core.Sources;

/// <summary>
/// Epic Games Launcher. The old launcher keeps one *.item manifest per install in ProgramData; the new per-user
/// launcher (2026) keeps an append-only journal, %LOCALAPPDATA%\com.epicgames.eglv2\installations.jsonl. Both are read.
/// </summary>
public sealed class EpicSource(IRegistry registry, string? manifestDir = null, string? journalFile = null) : IGameSource
{
    public static string DefaultManifestDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");

    public static string DefaultJournal => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2", "installations.jsonl");

    readonly string dir = manifestDir ?? DefaultManifestDir;
    readonly string journal = journalFile ?? DefaultJournal;

    public string Id => SourceIds.Epic;

    public Task<SourceStatus> DetectAsync(CancellationToken ct) =>
        Task.FromResult(new SourceStatus(Directory.Exists(dir) || File.Exists(journal), File.Exists(journal) ? Path.GetDirectoryName(journal) : dir));

    public static string LaunchUri(string? ns, string? item, string app) =>
        $"com.epicgames.launcher://apps/{ns}%3A{item}%3A{app}?action=launch&silent=true";

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        if (!Directory.Exists(dir) && !File.Exists(journal)) return ScanResult.Failed("Epic Games Launcher is not installed.");
        var games = new List<ScannedGame>();
        var warnings = new List<string>();
        var completed = true;
        if (File.Exists(journal)) ReadJournal(games, warnings, ref completed, ct);
        if (Directory.Exists(dir)) ReadManifests(games, warnings, ref completed, ct);
        return new ScanResult(games.DistinctBy(g => g.SourceId).ToList(), warnings, completed);
    }, ct);

    void ReadJournal(List<ScannedGame> games, List<string> warnings, ref bool completed, CancellationToken ct)
    {
        // Replay: each line is a full or partial record for one installationId; later lines win, "deleted" removes.
        var installs = new Dictionary<string, JsonObject>();
        using (var reader = new StreamReader(new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            while (reader.ReadLine() is { } line)
            {
                ct.ThrowIfCancellationRequested();
                if (line.Length == 0) continue;
                JsonObject? rec;
                try { rec = JsonNode.Parse(line) as JsonObject; }
                catch (JsonException) { continue; } // a half-written last line while the launcher is writing
                if (rec?["installationId"]?.GetValue<string>() is not { } id) continue; // the header line
                if (rec["deleted"]?.GetValue<bool>() == true) { installs.Remove(id); continue; }
                var merged = installs.TryGetValue(id, out var m) ? m : installs[id] = [];
                foreach (var (k, v) in rec)
                    if (v is not JsonValue s || s.GetValueKind() != JsonValueKind.String || s.GetValue<string>().Length > 0 || !merged.ContainsKey(k))
                        merged[k] = v?.DeepClone();
            }

        var titles = UninstallEntries.Read(registry).Where(e => e.Key.StartsWith("EpicGames-", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(e => e.Key["EpicGames-".Length..], e => e.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var r in installs.Values)
        {
            string? S(string k) => r[k] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
            // Add-on content has a parent; a first install that never finished has no version yet.
            if (r.ContainsKey("parentInstallationId") || S("version") is null || S("artifactId") is not { } app || S("dir") is not { } location) continue;
            if (S("platform") is { } p && p != "Windows") continue;
            var title = titles.GetValueOrDefault(app) ?? Path.GetFileName(location.TrimEnd('\\'));
            var exe = S("launchExecutable") is { Length: > 0 } le ? Path.Combine(location, le) : null;
            UninstallEntries.AddIfPresent(games, warnings, ref completed, location, title,
                () => new ScannedGame(Id, app, title, location, exe, LaunchUri(S("namespace"), S("itemId"), app), null));
        }
    }

    void ReadManifests(List<ScannedGame> games, List<string> warnings, ref bool completed, CancellationToken ct)
    {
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

                var exe = S("LaunchExecutable") is { Length: > 0 } le ? Path.Combine(location, le) : null;
                var size = m.TryGetProperty("InstallSize", out var sz) && sz.TryGetInt64(out var n) ? n : (long?)null;
                UninstallEntries.AddIfPresent(games, warnings, ref completed, location, name,
                    () => new ScannedGame(Id, appName, name, location, exe, LaunchUri(S("CatalogNamespace"), S("CatalogItemId"), appName), size));
            }
            catch (Exception e) when (e is not OperationCanceledException) { warnings.Add($"Skipped {Path.GetFileName(file)}: {e.Message}"); }
        }
    }
}
