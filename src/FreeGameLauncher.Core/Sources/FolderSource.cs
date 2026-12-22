namespace FreeGameLauncher.Core.Sources;

/// <summary>
/// The user's game folders: every subfolder with a likely game exe is one game, added on sync.
/// Identified by its folder, so sync rules (removed stays removed, edits kept) apply as for launchers.
/// </summary>
public sealed class FolderSource(IReadOnlyList<string> folders, IReadOnlySet<string> manualExes) : IGameSource
{
    public string Id => SourceIds.Folder;

    // Always "found": with no folders left, the scan finds nothing and the removed folders' games leave the library.
    public Task<SourceStatus> DetectAsync(CancellationToken ct) =>
        Task.FromResult(new SourceStatus(true, folders.Count > 0 ? string.Join("; ", folders) : null));

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        var games = new List<ScannedGame>();
        var warnings = new List<string>();
        var completed = true;
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder))
            {
                // Drive disconnected: keep its games as they are.
                warnings.Add($"Folder not available: {folder}");
                completed = false;
                continue;
            }
            try
            {
                foreach (var exe in ManualGames.ScanFolder(folder, ct))
                {
                    var game = ManualGames.GameFolder(folder, exe);
                    // Already added by hand, from any file in this game's folder.
                    if (manualExes.Contains(exe) || (game is not null && manualExes.Any(m => m.StartsWith(game + '\\', StringComparison.OrdinalIgnoreCase)))) continue;
                    // Identified by its folder, so a better start file found later updates the game instead of adding another.
                    games.Add(new ScannedGame(Id, (game ?? exe).ToLowerInvariant(), ManualGames.TitleFor(folder, exe), game ?? Path.GetDirectoryName(exe)!, exe, exe, null));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                warnings.Add($"Could not scan {folder}: {e.Message}");
                completed = false;
            }
        }
        return new ScanResult(games, warnings, completed);
    }, ct);
}
