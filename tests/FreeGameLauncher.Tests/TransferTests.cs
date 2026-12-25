using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class TransferTests : IDisposable
{
    readonly TempDir dir = new();
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); dir.Dispose(); }

    [Fact]
    public void Redact_RemovesSteamIdsLoginNamesAndUserName()
    {
        var text = $"user 76561198000000001 alice signed in at C:\\Users\\{Environment.UserName}\\x";
        var r = Diagnostics.Redact(text, ["alice", Environment.UserName]);
        Assert.DoesNotContain("76561198000000001", r);
        Assert.DoesNotContain("alice", r);
        Assert.DoesNotContain(Environment.UserName, r, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExportImport_RoundTripsUserData()
    {
        var a = LibraryDb.Open(dir.Combine("a.db"));
        await a.ApplyScansAsync([(SourceIds.Steam, new ScanResult([new ScannedGame(SourceIds.Steam, "1", "G", null, null, "steam://rungameid/1", 1)], [], true))], DateTime.UtcNow);
        var id = (await a.GetGamesAsync()).Single().Id;
        await a.SetFavouriteAsync([id], true);
        await a.AddTagAsync([id], "rpg");
        await a.SaveEditsAsync(id, new GameEdits("Mine", null, "n", null, null, null, false, null));
        await a.AddSessionAsync(id, null, DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1), "ok");
        var manualExe = dir.Write("m/game.exe", "");
        await a.AddManualGameAsync("Manual", manualExe);
        var file = dir.Combine("export.json");
        await LibraryTransfer.ExportAsync(a, file);

        var b = LibraryDb.Open(dir.Combine("b.db"));
        await b.ApplyScansAsync([(SourceIds.Steam, new ScanResult([new ScannedGame(SourceIds.Steam, "1", "G", null, null, "steam://rungameid/1", 1)], [], true))], DateTime.UtcNow);
        var (applied, skipped) = await LibraryTransfer.ImportAsync(b, file);
        await LibraryTransfer.ImportAsync(b, file); // twice: no duplicate games or sessions

        var g = (await b.GetGamesAsync()).Single(x => x.Source == SourceIds.Steam);
        Assert.Equal((2, 0), (applied, skipped));
        Assert.Equal(("Mine", true), (g.Title, g.Favourite));
        Assert.Equal(["rpg"], g.Tags);
        Assert.Single(await b.GetSessionsAsync(g.Id));
        Assert.Equal(2, (await b.GetGamesAsync()).Count);
    }

    [Fact]
    public async Task Backup_KeepsNewest_AndRestoreReplacesDatabase()
    {
        var db = LibraryDb.Open(dir.Combine("lib.db"));
        var backups = dir.Combine("backups");
        var first = LibraryTransfer.BackupNow(db, backups, 2);
        await db.AddManualGameAsync("Later", dir.Write("x.exe", ""));
        await Task.Delay(1100);
        LibraryTransfer.BackupNow(db, backups, 2);
        await Task.Delay(1100);
        LibraryTransfer.BackupNow(db, backups, 2);
        Assert.Equal(2, LibraryTransfer.ListBackups(backups).Count);
        Assert.DoesNotContain(first, LibraryTransfer.ListBackups(backups));

        db.RestoreFrom(LibraryTransfer.ListBackups(backups)[0]);
        Assert.Single(await db.GetGamesAsync());
    }

    [Fact]
    public async Task Restore_OfABadFile_KeepsTheLibrary()
    {
        var db = LibraryDb.Open(dir.Combine("lib.db"));
        await db.AddManualGameAsync("Kept", dir.Write("x.exe", ""));

        Assert.Throws<InvalidDataException>(() => db.RestoreFrom(dir.Write("library-bad.db", "this is not a database")));
        Assert.Throws<InvalidDataException>(() => db.RestoreFrom(dir.Write("library-empty.db", "")));

        Assert.Equal("Kept", (await db.GetGamesAsync()).Single().Title);
    }

    [Fact]
    public async Task ClosingTheApp_KeepsThePlaytimeOfARunningGame()
    {
        var db = LibraryDb.Open(dir.Combine("lib.db"));
        var now = DateTime.UtcNow;
        var played = await db.AddManualGameAsync("Played", dir.Write("a.exe", ""));
        var justStarted = await db.AddManualGameAsync("Just started", dir.Write("b.exe", ""));
        await db.StartSessionAsync(played, null, now.AddHours(-3));
        await db.StartSessionAsync(justStarted, null, now.AddSeconds(-20));

        db.EndOpenSessions(now, TimeSpan.FromMinutes(1));

        var s = Assert.Single(await db.GetSessionsAsync(played));
        Assert.Equal(("app closed", 180), (s.Result, (int)Math.Round((s.EndedAt!.Value - s.StartedAt).TotalMinutes)));
        Assert.Empty(await db.GetSessionsAsync(justStarted)); // shorter than the minimum: not counted, as when a game ends
        Assert.Equal(0, await db.CloseOpenSessionsAsync());   // nothing left for the next start to zero
    }
}
