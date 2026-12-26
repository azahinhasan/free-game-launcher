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
    public void BigAndUnplayed_ListsOldBigInstalledGames_BiggestFirst()
    {
        var now = new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);
        static Game G(string title, long? size, DateTime? lastPlayed, DateTime firstSeen, bool installed = true) =>
            new() { ScannedTitle = title, SizeBytes = size, LastPlayed = lastPlayed, FirstSeen = firstSeen, Installed = installed };
        var old = now.AddMonths(-7);
        var list = LibraryCleanup.BigAndUnplayed(
        [
            G("Small old", 5_000_000_000, old, old),
            G("Big old", 90_000_000_000, old, old),
            G("Never played, here for a year", 40_000_000_000, null, now.AddYears(-1)),
            G("Never played, installed last week", 99_000_000_000, null, now.AddDays(-7)),
            G("Played yesterday", 99_000_000_000, now.AddDays(-1), old),
            G("Size not known", null, old, old),
            G("Not installed", 99_000_000_000, old, old, installed: false),
        ], now);

        Assert.Equal(["Big old", "Never played, here for a year", "Small old"], list.Select(g => g.Title));
        Assert.Equal(("83.8 GB", "640 MB"), (LibraryCleanup.Size(90_000_000_000), LibraryCleanup.Size(671_088_640)));
    }

    [Fact]
    public void StorageReport_AddsUpByLauncherDriveAndFolder()
    {
        const long gb = 1_073_741_824;
        static Game G(string source, string? folder, long? size, bool installed = true, string? exe = null) =>
            new() { Source = source, InstallPath = folder, ExePath = exe, SizeBytes = size, Installed = installed };
        Game[] games =
        [
            G(SourceIds.Steam, @"G:\SteamLibrary\steamapps\common\One", 50 * gb),
            G(SourceIds.Steam, @"G:\SteamLibrary\steamapps\common\Two", 30 * gb),
            G(SourceIds.BattleNet, @"G:\BattleNet\Three\", 100 * gb),
            G(SourceIds.Manual, null, 20 * gb, exe: @"h:\Other\Four\four.exe"),
            G(SourceIds.Steam, @"G:\SteamLibrary\steamapps\common\Gone", 99 * gb, installed: false),
            G(SourceIds.Ubisoft, @"C:\Ubi\NoSizeYet", null),
        ];

        Assert.Equal([new(SourceIds.BattleNet, 1, 100 * gb), new(SourceIds.Steam, 2, 80 * gb), new(SourceIds.Manual, 1, 20 * gb)], StorageReport.ByLauncher(games));
        Assert.Equal([new(@"G:\", 3, 180 * gb), new(@"H:\", 1, 20 * gb)], StorageReport.ByDrive(games));
        Assert.Equal([new(@"G:\BattleNet", 1, 100 * gb), new(@"G:\SteamLibrary\steamapps\common", 2, 80 * gb)], StorageReport.ByFolder(games, @"G:\"));
        Assert.Equal("1.25 TB", LibraryCleanup.Size(1280 * gb));
    }

    [Fact]
    public async Task ForgetNotInstalled_KeepsInstalledManualAndRemovedGames()
    {
        var db = LibraryDb.Open(dir.Combine("lib.db"));
        ScannedGame S(string id) => new(SourceIds.Steam, id, "Game " + id, null, null, $"steam://rungameid/{id}", 1);
        await db.ApplyScansAsync([(SourceIds.Steam, new ScanResult([S("1"), S("2"), S("3")], [], true))], DateTime.UtcNow);
        var manual = await db.AddManualGameAsync("Manual", dir.Combine("gone.exe")); // its file is missing: "not installed" too
        var removed = (await db.GetGamesAsync()).Single(g => g.SourceId == "3").Id;
        await db.RemoveAsync([removed]);
        // Games 2 and 3 were uninstalled.
        await db.ApplyScansAsync([(SourceIds.Steam, new ScanResult([S("1")], [], true))], DateTime.UtcNow);

        Assert.Equal(1, await db.ForgetNotInstalledAsync());

        Assert.Equal(["1", "3"], (await db.GetGamesAsync()).Where(g => g.Source == SourceIds.Steam).Select(g => g.SourceId).Order());
        Assert.Contains(await db.GetGamesAsync(), g => g.Id == manual);
        Assert.Single(await db.GetRemovedAsync()); // still there to restore
    }

    [Fact]
    public async Task GamesIn_CountsABackup_AndSaysNothingForABadFile()
    {
        var db = LibraryDb.Open(dir.Combine("lib.db"));
        await db.AddManualGameAsync("One", dir.Write("x.exe", ""));
        var backup = LibraryTransfer.BackupNow(db, dir.Combine("backups"), 2);

        Assert.Equal(1, LibraryDb.GamesIn(backup));
        Assert.Null(LibraryDb.GamesIn(dir.Write("library-bad.db", "this is not a database")));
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
