using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.Core.Sync;

/// <summary>Runs source scans and applies them to the library, one sync at a time.</summary>
public sealed class SyncEngine(LibraryDb db, IRegistry registry, Func<AppSettings> settings, Accounts.LauncherAccountSet? launcherAccounts = null)
{
    readonly SemaphoreSlim gate = new(1, 1);
    IReadOnlySet<string> manualExes = new HashSet<string>();
    public event Action<SyncSummary>? Completed;

    public SteamInstall Steam => new(registry, settings().SourcePath(SourceIds.Steam));

    public IReadOnlyList<IGameSource> AllSources() =>
    [
        new SteamSource(Steam),
        new EpicSource(registry, settings().SourcePath(SourceIds.Epic)),
        new UbisoftSource(registry, settings().SourcePath(SourceIds.Ubisoft)),
        new GogSource(registry, settings().SourcePath(SourceIds.Gog)),
        new BattleNetSource(registry, settings().SourcePath(SourceIds.BattleNet), BattleNetSource.DefaultConfig),
        new EaSource(registry, settings().SourcePath(SourceIds.Ea)),
        new RiotSource(registry, settings().SourcePath(SourceIds.Riot)),
        new XboxSource(settings().SourcePath(SourceIds.Xbox)),
        new FolderSource(settings().ScanFolders, manualExes),
    ];

    /// <summary>Syncs every enabled source, or only <paramref name="only"/>.</summary>
    public async Task<SyncSummary> SyncAsync(string? only = null, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var s = settings();
            var known = await db.GetGamesAsync(ct);
            manualExes = known.Where(g => g.IsManual && !g.Removed && g.ExePath is not null) // a removed one no longer stands in for the folder's copy
                .Select(g => g.ExePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scans = new List<(string, ScanResult)>();
            var tasks = new List<Task<(string, ScanResult)?>>();
            foreach (var source in AllSources())
            {
                if (only is not null && source.Id != only) continue;
                var cfg = s.Source(source.Id);
                if (cfg.Enabled == false && source.Id != SourceIds.Folder) continue; // folders are on while listed
                tasks.Add(ScanOne(source, cfg, ct));
            }
            foreach (var r in await Task.WhenAll(tasks)) if (r is { } x) scans.Add(x);
            WithoutLauncherGames(scans, known.Where(g => g.Installed && g.Source is not (SourceIds.Folder or SourceIds.Manual)).Select(g => g.InstallPath));

            // A launcher's account file can be half written or unreadable: that must not throw away the finished game scans.
            var accountWarnings = new List<string>();
            foreach (var (what, read) in new (string, Func<Task>)[] { ("Steam accounts", SyncSteamAccountsAsync), ("Launcher accounts", SyncLauncherAccountsAsync) })
                try { await read(); }
                catch (Exception e) when (e is not OperationCanceledException) { accountWarnings.Add($"{what} could not be read: {e.Message}"); }
            var summary = await db.ApplyScansAsync(scans, DateTime.UtcNow);
            if (accountWarnings.Count > 0) summary = summary with { Warnings = [.. summary.Warnings, .. accountWarnings] };
            Completed?.Invoke(summary);
            return summary;
        }
        finally { gate.Release(); }
    }

    /// <summary>A game folder can hold launcher games too (e.g. an Epic library folder): those stay with their launcher only.</summary>
    public static void WithoutLauncherGames(List<(string Source, ScanResult Result)> scans, IEnumerable<string?> libraryPaths)
    {
        var owned = scans.Where(s => s.Source != SourceIds.Folder).SelectMany(s => s.Result.Games)
            .Select(g => g.InstallPath).Concat(libraryPaths).OfType<string>().Select(p => p.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < scans.Count; i++)
            if (scans[i] is { Source: SourceIds.Folder, Result: var r })
                scans[i] = (SourceIds.Folder, r with { Games = r.Games.Where(g => g.InstallPath is null || !owned.Contains(g.InstallPath.TrimEnd('\\'))).ToList() });
    }

    static async Task<(string, ScanResult)?> ScanOne(IGameSource source, SourceSettings cfg, CancellationToken ct)
    {
        // Off the caller's thread: some sources read every installed-program entry of the registry just to see if they are there.
        var status = await Task.Run(() => source.DetectAsync(ct), ct);
        // Not detected: say nothing (Enabled null) and change nothing, so a missing launcher never empties the library.
        if (!status.Installed)
        {
            if (cfg.Enabled == true) return (source.Id, ScanResult.Failed($"{SourceIds.DisplayName(source.Id)} was not found."));
            return null;
        }
        ScanResult result;
        try { result = await source.ScanAsync(ct); }
        catch (Exception e) when (e is not OperationCanceledException) { result = ScanResult.Failed(e.Message); }
        cfg.LastSyncAt = DateTime.UtcNow;
        cfg.LastSyncResult = $"{result.Games.Count} games" + (result.Warnings.Count > 0 ? $", {result.Warnings.Count} warnings" : "") + (result.Completed ? "" : ", incomplete");
        return (source.Id, result);
    }

    /// <summary>Accounts of other launchers that the app can switch to (Epic, Battle.net).</summary>
    public async Task SyncLauncherAccountsAsync()
    {
        foreach (var l in launcherAccounts?.All ?? [])
            // Saved() decrypts every saved sign-in and reads launcher files: not on the window's thread (this runs each time the window gets the focus).
            if (l.IsInstalled) await db.UpsertAccountsAsync(l.Source, (await Task.Run(l.Saved)).Select(a => (a.Id, a.Login, a.Display)));
    }

    public async Task SyncSteamAccountsAsync()
    {
        var steam = Steam;
        if (!steam.IsInstalled) return;
        var accounts = await Task.Run(() => SteamAccounts.Read(steam.LoginUsersFile));
        await db.UpsertAccountsAsync(SourceIds.Steam, accounts.Select(a => (a.SteamId64, a.AccountName, string.IsNullOrEmpty(a.PersonaName) ? a.AccountName : a.PersonaName)));
    }
}
