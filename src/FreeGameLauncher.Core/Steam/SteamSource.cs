namespace FreeGameLauncher.Core.Steam;

/// <summary>Finds installed Steam games from libraryfolders.vdf and appmanifest_*.acf files.</summary>
public sealed class SteamSource(SteamInstall steam) : IGameSource
{
    const int FullyInstalled = 4;
    // Tools Steam installs alongside games.
    static readonly string[] ToolNames = ["Steamworks Common Redistributables", "Proton", "Steam Linux Runtime"];
    static readonly HashSet<string> ToolAppIds = ["228980", "1070560", "1391110", "1628350"];

    public string Id => SourceIds.Steam;

    public Task<SourceStatus> DetectAsync(CancellationToken ct) =>
        Task.FromResult(new SourceStatus(steam.IsInstalled, steam.Path));

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() => Scan(ct), ct);

    public IReadOnlyList<string> LibraryFolders()
    {
        var file = Path.Combine(steam.Path!, "steamapps", "libraryfolders.vdf");
        var list = new List<string> { steam.Path! };
        if (File.Exists(file))
            foreach (var (_, lib) in Vdf.Load(file).Root.Children())
                if (lib.Str("path") is { } p) list.Add(Path.GetFullPath(p));
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    ScanResult Scan(CancellationToken ct)
    {
        if (!steam.IsInstalled) return ScanResult.Failed("Steam is not installed.");
        var warnings = new List<string>();
        var completed = true;
        IReadOnlyList<string> libraries;
        try { libraries = LibraryFolders(); }
        catch (Exception e) { return ScanResult.Failed($"Could not read Steam library list: {e.Message}"); }

        var accounts = SteamAccounts.Read(steam.LoginUsersFile);
        var stats = SteamAccounts.PlayStats(steam.Path!, accounts);
        var played = stats.ToDictionary(p => p.Key, p => p.Value.Keys.ToHashSet());
        var games = new List<ScannedGame>();

        foreach (var lib in libraries)
        {
            ct.ThrowIfCancellationRequested();
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps))
            {
                // Drive disconnected: games there must not be marked "Not installed".
                warnings.Add($"Steam library not available: {lib}");
                completed = false;
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                try
                {
                    var m = Vdf.Load(file).Root;
                    var appId = m.Str("appid");
                    var name = m.Str("name");
                    if (appId is null || name is null) { warnings.Add($"Skipped {Path.GetFileName(file)}: missing appid or name"); continue; }
                    var installDir = m.Str("installdir");
                    // While Steam updates a game its "fully installed" flag is off. A game that was installed before
                    // (LastUpdated is set) and whose folder is there is still installed; a first download is not yet.
                    var updating = m.Long("LastUpdated") > 0 && installDir is not null && Directory.Exists(Path.Combine(apps, "common", installDir));
                    if ((m.Long("StateFlags") & FullyInstalled) == 0 && !updating) continue;
                    if (ToolAppIds.Contains(appId) || ToolNames.Any(t => name.StartsWith(t, StringComparison.OrdinalIgnoreCase))) continue;

                    var (playtime, lastPlayed) = SteamAccounts.Totals(appId, stats);
                    games.Add(new ScannedGame(
                        SourceIds.Steam, appId, name,
                        installDir is null ? null : Path.Combine(apps, "common", installDir),
                        null,
                        $"steam://rungameid/{appId}",
                        m.Long("SizeOnDisk"),
                        SteamAccounts.ResolveOwner(appId, m.Str("LastOwner"), accounts, played),
                        playtime, lastPlayed));
                }
                catch (Exception e) { warnings.Add($"Skipped {Path.GetFileName(file)}: {e.Message}"); }
            }
        }
        return new ScanResult(games, warnings, completed);
    }
}
