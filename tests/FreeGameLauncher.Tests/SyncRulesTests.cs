using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

/// <summary>Plan section 6, one test per rule.</summary>
public class SyncRulesTests : IDisposable
{
    readonly TempDir dir = new();
    readonly LibraryDb db;
    static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public SyncRulesTests() => db = LibraryDb.Open(dir.Combine("library.db"));
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); dir.Dispose(); }

    static ScannedGame G(string id, string title = "Game", long size = 1) =>
        new(SourceIds.Steam, id, title, $@"C:\Games\{id}", null, $"steam://rungameid/{id}", size);

    static ScanResult Done(params ScannedGame[] games) => new(games, [], true);

    Task<SyncSummary> Sync(ScanResult r) => db.ApplyScansAsync([(SourceIds.Steam, r)], T0);
    async Task<Game> One(string id) => (await db.GetGamesAsync()).Single(g => g.SourceId == id);

    [Fact]
    public async Task ClearAndScanAgain_ForgetsFoundGamesAndRemovals_KeepsHandAdded()
    {
        await Sync(Done(G("1"), G("2")));
        await db.RemoveAsync([(await One("2")).Id]);
        var manual = await db.AddManualGameAsync("Mine", @"C:\Games\mine.exe");

        await db.ClearScannedGamesAsync();

        Assert.Equal([manual], (await db.GetGamesAsync()).Select(g => g.Id));
        Assert.Empty(await db.GetRemovedAsync());
        await Sync(Done(G("1"), G("2")));
        Assert.Equal(3, (await db.GetGamesAsync()).Count); // the removed game comes back too
    }

    [Fact]
    public async Task NewGame_IsAdded_AndMarkedNew()
    {
        var s = await Sync(Done(G("1")));
        Assert.Equal(1, s.Added);
        Assert.True((await One("1")).IsNew);
    }

    [Fact]
    public async Task KnownGame_UpdatesScannedFields()
    {
        await Sync(Done(G("1", size: 1)));
        var s = await Sync(Done(G("1", "Renamed by Steam", size: 99)));
        var g = await One("1");
        Assert.Equal((0, 1), (s.Added, s.Updated));
        Assert.Equal(99, g.SizeBytes);
        Assert.Equal("Renamed by Steam", g.ScannedTitle);
    }

    [Fact]
    public async Task Missing_AfterCompletedScan_IsNotInstalled_AndKeepsUserData()
    {
        await Sync(Done(G("1")));
        var id = (await One("1")).Id;
        await db.SetFavouriteAsync([id], true);
        await db.SaveEditsAsync(id, new GameEdits("Mine", null, "note", null, "-x", null, false, null));
        await db.StartSessionAsync(id, null, T0).ContinueWith(t => db.EndSessionAsync(t.Result, T0.AddHours(1), "ok")).Unwrap();

        var s = await Sync(Done());

        var g = await One("1");
        Assert.Equal(1, s.NotInstalled);
        Assert.False(g.Installed);
        Assert.True(g.Favourite);
        Assert.Equal("Mine", g.Title);
        Assert.Equal("-x", g.Arguments);
        Assert.Equal(TimeSpan.FromHours(1), g.Playtime);
    }

    [Fact]
    public async Task Missing_AfterFailedScan_ChangesNothing()
    {
        await Sync(Done(G("1")));
        var s = await Sync(new ScanResult([], ["drive gone"], false));
        Assert.True((await One("1")).Installed);
        Assert.Single(s.Warnings);
    }

    [Fact]
    public async Task RemovedGame_IsNotAddedBack_UntilRestored()
    {
        await Sync(Done(G("1")));
        var id = (await One("1")).Id;
        await db.RemoveAsync([id]);
        var s = await Sync(Done(G("1", size: 5)));
        Assert.Equal((0, 0), (s.Added, s.Updated));
        Assert.True((await One("1")).Removed);
        Assert.Single(await db.GetRemovedAsync());

        await db.RestoreAsync(id);
        Assert.False((await One("1")).Removed);
        Assert.Empty(await db.GetRemovedAsync());
    }

    [Fact]
    public async Task HiddenGame_StaysHidden()
    {
        await Sync(Done(G("1")));
        await db.SetHiddenAsync([(await One("1")).Id], true);
        await Sync(Done(G("1", size: 2)));
        Assert.True((await One("1")).Hidden);
    }

    [Fact]
    public async Task UserEdits_SurviveSync_AndResetRestoresScanned()
    {
        await Sync(Done(G("1", "Scanned")));
        var id = (await One("1")).Id;
        await db.SaveEditsAsync(id, new GameEdits("Custom", @"C:\c.png", null, "765", "-dx12", @"C:\w", true, "game.exe"));
        await Sync(Done(G("1", "Scanned v2")));
        var g = await One("1");
        Assert.Equal(("Custom", @"C:\c.png", "765", "-dx12", "game.exe"), (g.Title, g.CustomCover, g.Account, g.Arguments, g.ProcessName));

        await db.ResetEditsAsync(id);
        Assert.Equal("Scanned v2", (await One("1")).Title);
    }

    [Fact]
    public async Task SyncTwice_SecondTimeChangesNothing()
    {
        var games = Done(G("1"), G("2"), G("3"));
        await Sync(games);
        var before = await db.GetGamesAsync();
        var s = await db.ApplyScansAsync([(SourceIds.Steam, games)], T0.AddDays(1));
        var after = await db.GetGamesAsync();
        Assert.Equal((0, 0, 0), (s.Added, s.Updated, s.NotInstalled));
        Assert.Equal(before.Select(g => g.LastSeen), after.Select(g => g.LastSeen));
    }

    [Fact]
    public async Task ManualGame_MissingExe_IsFileMissing_NotRemoved()
    {
        var exe = dir.Write("game/game.exe", "");
        var id = await db.AddManualGameAsync("My Game", exe);
        File.Delete(exe);
        await db.ApplyScansAsync([], T0);
        var g = (await db.GetGamesAsync()).Single(x => x.Id == id);
        Assert.True(g.FileMissing);

        var moved = dir.Write("moved/game.exe", "");
        await db.SetManualExeAsync(id, moved);
        Assert.False((await db.GetGameAsync(id))!.FileMissing);
    }

    [Fact]
    public async Task SameGameFromTwoSources_StaysTwoEntries()
    {
        await db.ApplyScansAsync([(SourceIds.Steam, Done(G("1", "Same"))), (SourceIds.Epic, Done(G("1", "Same") with { Source = SourceIds.Epic }))], T0);
        Assert.Equal(2, (await db.GetGamesAsync()).Count);
    }

    [Fact]
    public async Task Tags_AddAndRemove()
    {
        await Sync(Done(G("1"), G("2")));
        var ids = (await db.GetGamesAsync()).Select(g => g.Id).ToList();
        await db.AddTagAsync(ids, "co-op");
        Assert.All(await db.GetGamesAsync(), g => Assert.Equal(["co-op"], g.Tags));
        await db.RemoveTagAsync(ids[0], "co-op");
        await db.RemoveTagAsync(ids[1], "co-op");
        Assert.Empty(await db.GetTagsAsync());
    }

    [Fact]
    public async Task OpenSessions_AreClosedOnStartup()
    {
        await Sync(Done(G("1")));
        await db.StartSessionAsync((await One("1")).Id, null, T0);
        Assert.Equal(1, await db.CloseOpenSessionsAsync());
        Assert.Equal("interrupted", (await db.GetSessionsAsync((await One("1")).Id)).Single().Result);
    }

    [Fact]
    public async Task Reopen_DoesNotRerunMigrations()
    {
        await Sync(Done(G("1")));
        var again = LibraryDb.Open(db.FilePath);
        Assert.Single(await again.GetGamesAsync());
    }

    [Fact]
    public async Task ASizeTheLauncherDoesNotTell_IsMeasuredFromTheGamesFolder_AndKept()
    {
        dir.Write("games/A/data/big.bin", new string('x', 5000));
        dir.Write("games/A/a.exe", "12345");
        dir.Write("shared/one.exe", "1");
        dir.Write("shared/two.exe", "22");
        ScannedGame U(string id, params string[] folder) => new(SourceIds.Ubisoft, id, "Game " + id, dir.Combine(folder), null, $"uplay://launch/{id}/0", null);
        var scan = Done(U("1", "games", "A"), U("2", "shared"), U("3", "shared"));
        await db.ApplyScansAsync([(SourceIds.Ubisoft, scan)], T0);
        var engine = new FreeGameLauncher.Core.Sync.SyncEngine(db, new FakeRegistry(), () => new FreeGameLauncher.Core.Settings.AppSettings());

        Assert.Equal(1, await engine.MeasureSizesAsync(all: false));
        Assert.Equal(5005, (await One("1")).SizeBytes);
        Assert.Null((await One("2")).SizeBytes); // two games in one folder: it is not the size of either

        // The next sync again tells no size: the measured one stays, and nothing counts as changed.
        Assert.Equal(0, (await db.ApplyScansAsync([(SourceIds.Ubisoft, scan)], T0.AddDays(1))).Updated);
        Assert.Equal(5005, (await One("1")).SizeBytes);

        // A patch made the game bigger: measuring again (once per app start) sees it.
        dir.Write("games/A/patch.bin", new string('y', 100));
        Assert.Equal(0, await engine.MeasureSizesAsync(all: false));
        Assert.Equal(1, await engine.MeasureSizesAsync(all: true));
        Assert.Equal(5105, (await One("1")).SizeBytes);
    }
}
