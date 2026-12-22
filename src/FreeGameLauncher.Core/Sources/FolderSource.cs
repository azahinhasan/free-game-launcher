namespace FreeGameLauncher.Core.Sources;

/// <summary>
/// The user's game folders: every subfolder with a likely game exe is one game, added on sync.
/// Identified by exe path, so sync rules (removed stays removed, edits kept) apply as for launchers.
/// </summary>
public sealed class FolderSource(IReadOnlyList<string> folders, IReadOnlySet<string> manualExes) : IGameSource
{
    public string Id => SourceIds.Folder;

    public Task<SourceStatus> DetectAsync(CancellationToken ct) =>
        Task.FromResult(new SourceStatus(folders.Count > 0, folders.Count > 0 ? string.Join("; ", folders) : null));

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
                    if (manualExes.Contains(exe)) continue; // already added by hand
                    var top = Path.Combine(folder, Path.GetRelativePath(folder, exe).Split('\\')[0]);
                    var dir = Directory.Exists(top) ? top : Path.GetDirectoryName(exe)!;
                    games.Add(new ScannedGame(Id, exe.ToLowerInvariant(), ManualGames.SuggestTitle(exe), dir, exe, exe, null));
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
