using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.Core.Sync;

/// <summary>Runs source scans and applies them to the library, one sync at a time.</summary>
public sealed class SyncEngine(LibraryDb db, IRegistry registry, Func<AppSettings> settings)
{
    readonly SemaphoreSlim gate = new(1, 1);
    IReadOnlySet<string> manualExes = new HashSet<string>();
    public event Action<SyncSummary>? Completed;

    public SteamInstall Steam => new(registry, settings().Source(SourceIds.Steam).CustomPath);

    public IReadOnlyList<IGameSource> AllSources() =>
    [
        new SteamSource(Steam),
        new EpicSource(settings().Source(SourceIds.Epic).CustomPath),
        new UbisoftSource(registry),
        new GogSource(registry),
        new FolderSource(settings().ManualScanFolders, manualExes),
    ];

    /// <summary>Syncs every enabled source, or only <paramref name="only"/>.</summary>
    public async Task<SyncSummary> SyncAsync(string? only = null, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var s = settings();
            manualExes = (await db.GetGamesAsync(ct)).Where(g => g.IsManual && g.ExePath is not null)
                .Select(g => g.ExePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scans = new List<(string, ScanResult)>();
            var tasks = new List<Task<(string, ScanResult)?>>();
            foreach (var source in AllSources())
            {
                if (only is not null && source.Id != only) continue;
                var cfg = s.Source(source.Id);
                if (cfg.Enabled == false) continue;
                tasks.Add(ScanOne(source, cfg, ct));
            }
            foreach (var r in await Task.WhenAll(tasks)) if (r is { } x) scans.Add(x);

            await SyncSteamAccountsAsync();
            var summary = await db.ApplyScansAsync(scans, DateTime.UtcNow);
            Completed?.Invoke(summary);
            return summary;
        }
        finally { gate.Release(); }
    }

    static async Task<(string, ScanResult)?> ScanOne(IGameSource source, SourceSettings cfg, CancellationToken ct)
    {
        var status = await source.DetectAsync(ct);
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

    public async Task SyncSteamAccountsAsync()
    {
        var steam = Steam;
        if (!steam.IsInstalled) return;
        var accounts = SteamAccounts.Read(steam.LoginUsersFile);
        await db.UpsertAccountsAsync(SourceIds.Steam, accounts.Select(a => (a.SteamId64, a.AccountName, string.IsNullOrEmpty(a.PersonaName) ? a.AccountName : a.PersonaName)));
    }
}
