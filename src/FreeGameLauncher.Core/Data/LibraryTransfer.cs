using System.Text.Json;

namespace FreeGameLauncher.Core.Data;

/// <summary>Library backups (database copies) and JSON export/import of everything the user set.</summary>
public static class LibraryTransfer
{
    // ---- backups ----

    public static string BackupNow(LibraryDb db, string backupDir, int keep)
    {
        Directory.CreateDirectory(backupDir);
        var file = Path.Combine(backupDir, $"library-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
        db.BackupTo(file);
        foreach (var old in ListBackups(backupDir).Skip(Math.Max(1, keep))) File.Delete(old);
        return file;
    }

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<string> ListBackups(string backupDir) =>
        Directory.Exists(backupDir) ? Directory.GetFiles(backupDir, "library-2*.db").Order().Reverse().ToList() : [];

    // ---- export / import ----

    public sealed record ExportedSession(string? Account, DateTime StartedAt, DateTime? EndedAt, string? Result);
    public sealed record ExportedGame(
        string Source, string SourceId, string Title, string? ExePath, GameEdits Edits,
        bool Favourite, bool Hidden, bool Removed, List<string> Tags, List<ExportedSession> Sessions);
    public sealed record ExportFile(int Version, DateTime ExportedAt, List<ExportedGame> Games);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task ExportAsync(LibraryDb db, string file)
    {
        var games = new List<ExportedGame>();
        foreach (var g in await db.GetGamesAsync())
        {
            var sessions = (await db.GetSessionsAsync(g.Id)).Select(s => new ExportedSession(s.AccountId, s.StartedAt, s.EndedAt, s.Result)).ToList();
            games.Add(new ExportedGame(g.Source, g.SourceId, g.ScannedTitle, g.IsManual ? g.ExePath : null, g.Edits,
                g.Favourite, g.Hidden, g.Removed, g.Tags.ToList(), sessions));
        }
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new ExportFile(1, DateTime.UtcNow, games), Json));
    }

    /// <summary>
    /// Merges an export into the library. Games are matched by source + source ID; manual games are added
    /// if missing. Games not installed yet are skipped and reported, since only a sync can add them.
    /// </summary>
    public static async Task<(int Applied, int Skipped)> ImportAsync(LibraryDb db, string file)
    {
        var data = JsonSerializer.Deserialize<ExportFile>(await File.ReadAllTextAsync(file), Json)
            ?? throw new InvalidDataException("The file is not a Free Game Launcher export.");
        var existing = (await db.GetGamesAsync()).ToDictionary(g => (g.Source, g.SourceId));
        int applied = 0, skipped = 0;
        foreach (var e in data.Games)
        {
            long id;
            if (existing.TryGetValue((e.Source, e.SourceId), out var g)) id = g.Id;
            else if (e.Source == SourceIds.Manual && e.ExePath is not null) id = await db.AddManualGameAsync(e.Title, e.ExePath, sourceId: e.SourceId);
            else { skipped++; continue; }

            await db.SaveEditsAsync(id, e.Edits);
            await db.SetFavouriteAsync([id], e.Favourite);
            await db.SetHiddenAsync([id], e.Hidden);
            if (e.Removed) await db.RemoveAsync([id]);
            foreach (var t in e.Tags) await db.AddTagAsync([id], t);
            var have = (await db.GetSessionsAsync(id)).Select(s => s.StartedAt).ToHashSet();
            foreach (var s in e.Sessions.Where(s => !have.Contains(s.StartedAt) && s.EndedAt is not null))
                await db.AddSessionAsync(id, s.Account, s.StartedAt, s.EndedAt!.Value, s.Result ?? "imported");
            applied++;
        }
        await db.ApplyScansAsync([], DateTime.UtcNow); // refresh File missing for imported manual games
        return (applied, skipped);
    }
}
