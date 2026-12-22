using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Core.Sources;

/// <summary>Ubisoft Connect: one registry subkey per installed game.</summary>
public sealed class UbisoftSource(IRegistry registry, string? launcherDir = null) : IGameSource
{
    public const string LauncherKey = @"SOFTWARE\WOW6432Node\Ubisoft\Launcher";
    const string InstallsKey = LauncherKey + @"\Installs";

    public string Id => SourceIds.Ubisoft;

    string? LauncherDir => launcherDir ?? registry.GetValueAnyView(Hive.LocalMachine, LauncherKey, "InstallDir") as string;

    public Task<SourceStatus> DetectAsync(CancellationToken ct) =>
        Task.FromResult(new SourceStatus(LauncherDir is { } d && Directory.Exists(d), LauncherDir));

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        if (LauncherDir is not { } launcher || !Directory.Exists(launcher)) return ScanResult.Failed("Ubisoft Connect is not installed.");
        var games = new List<ScannedGame>();
        var warnings = new List<string>();
        var completed = true;
        foreach (var id in registry.GetSubKeyNamesAnyView(Hive.LocalMachine, InstallsKey))
        {
            if (registry.GetValueAnyView(Hive.LocalMachine, $@"{InstallsKey}\{id}", "InstallDir") is not string raw || raw.Length == 0) continue;
            var dir = Path.GetFullPath(raw.Replace('/', '\\')).TrimEnd('\\');
            if (!Directory.Exists(dir))
            {
                if (!Directory.Exists(Path.GetPathRoot(dir))) { completed = false; warnings.Add($"Drive not available: {dir}"); }
                continue;
            }
            games.Add(new ScannedGame(Id, id, Path.GetFileName(dir), dir, null, $"uplay://launch/{id}/0", null));
        }
        // The registry can be empty even with games installed.
        if (games.Count == 0) warnings.Add("Ubisoft Connect is installed but no games were found in the registry. Add them manually.");
        return new ScanResult(games, warnings, completed);
    }, ct);
}
