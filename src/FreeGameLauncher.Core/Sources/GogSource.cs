using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Core.Sources;

/// <summary>GOG: one registry subkey per game; games are started by their exe.</summary>
public sealed class GogSource(IRegistry registry, string? launcherDir = null) : IGameSource
{
    static readonly string[] Keys = [@"Software\WOW6432Node\GOG.com\Games", @"Software\GOG.com\Games"];

    public string Id => SourceIds.Gog;

    IEnumerable<(string Key, string Id)> Entries() =>
        Keys.SelectMany(k => registry.GetSubKeyNamesAnyView(Hive.LocalMachine, k).Select(id => (k, id)))
            .DistinctBy(e => e.id);

    public Task<SourceStatus> DetectAsync(CancellationToken ct) => Task.FromResult(launcherDir is { } d ? new SourceStatus(Directory.Exists(d), d) : new SourceStatus(Entries().Any(), null));

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        var games = new List<ScannedGame>();
        var warnings = new List<string>();
        var completed = true;
        foreach (var (key, id) in Entries())
        {
            string? V(string name) => registry.GetValueAnyView(Hive.LocalMachine, $@"{key}\{id}", name) as string;
            var dir = V("path");
            var exe = V("exe");
            if (dir is null || exe is null) { warnings.Add($"Skipped GOG game {id}: missing path or exe"); continue; }
            if (!Directory.Exists(dir))
            {
                if (!Directory.Exists(Path.GetPathRoot(dir))) { completed = false; warnings.Add($"Drive not available: {dir}"); }
                continue;
            }
            games.Add(new ScannedGame(Id, id, V("gameName") ?? Path.GetFileName(dir), dir, exe, exe, null));
        }
        return new ScanResult(games, warnings, completed);
    }, ct);
}
