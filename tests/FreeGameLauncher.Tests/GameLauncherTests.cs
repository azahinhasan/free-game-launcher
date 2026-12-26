using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class GameLauncherTests : IDisposable
{
    readonly SteamFixture f = new();
    readonly FakeProcesses procs = new();
    readonly LibraryDb db;
    readonly AppSettings settings = new() { IgnoreShort = 0 };
    readonly FakePrompts prompts = new();
    readonly GameLauncher launcher;
    static readonly LaunchTimings Fast = new()
    {
        Poll = TimeSpan.FromMilliseconds(5),
        DetectTimeout = TimeSpan.FromMilliseconds(150),
        GoneFor = TimeSpan.FromMilliseconds(30),
        Switch = new SwitchOptions { PollInterval = TimeSpan.FromMilliseconds(5), ShutdownTimeout = TimeSpan.FromMilliseconds(200) },
        ReturnDelay = TimeSpan.Zero,
    };

    public GameLauncherTests()
    {
        db = LibraryDb.Open(f.Dir.Combine("library.db"));
        launcher = new GameLauncher(db, procs, f.Registry, () => settings, () => f.Steam, prompts, f.Dir.Combine("backups"), Fast);
        settings.SignInWait = 10;
        procs.OnStart = (target, args) =>
        {
            if (args == "-shutdown") { procs.RemoveAll("steam"); SetActive(0); }
            else if (target.EndsWith("steam.exe") && args is null or "-silent") StartFakeSteam();
        };
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); f.Dispose(); }

    void SetActive(uint id) => f.Registry.Set(Hive.CurrentUser, SteamInstall.ActiveProcessKey, "ActiveUser", (int)id);

    void StartFakeSteam()
    {
        procs.Add("steam", f.Steam.Exe);
        SetActive(SteamAccounts.Read(f.Steam.LoginUsersFile).FirstOrDefault(a => a.AutoLogin)?.AccountId ?? 0);
    }

    async Task<Game> AddSteamGame(string appId, string? owner)
    {
        var dir = f.Dir.Combine("Steam", "steamapps", "common", appId);
        Directory.CreateDirectory(dir);
        await db.ApplyScansAsync([(SourceIds.Steam, new ScanResult([new ScannedGame(SourceIds.Steam, appId, "Game " + appId, dir, null, $"steam://rungameid/{appId}", 1, owner)], [], true))], DateTime.UtcNow);
        await new FreeGameLauncher.Core.Sync.SyncEngine(db, f.Registry, () => settings).SyncSteamAccountsAsync();
        return (await db.GetGamesAsync()).Single(g => g.SourceId == appId);
    }

    /// <summary>Runs the game for a moment when its steam:// link is opened, then exits.</summary>
    void GameRunsBriefly(Game g, int ms = 60) => procs.OnStart += (target, args) =>
    {
        if (target != g.LaunchTarget) return;
        var p = procs.Add("game", Path.Combine(g.InstallPath!, "game.exe"));
        _ = Task.Delay(ms).ContinueWith(_ => procs.Kill(p.Id));
    };

    [Fact]
    public async Task SteamGame_OfOtherAccount_SwitchesThenStartsAndTracks()
    {
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdB);
        GameRunsBriefly(g);
        var states = new List<LaunchState>();
        launcher.StatusChanged += s => states.Add(s.State);

        var r = await launcher.LaunchAsync(g);

        Assert.Equal(LaunchState.Finished, r.State);
        Assert.Equal(SteamInstall.ToAccountId(SteamFixture.IdB), f.Steam.ActiveAccountId);
        Assert.Contains(LaunchState.SwitchingAccount, states);
        Assert.Contains(LaunchState.Running, states);
        var session = Assert.Single(await db.GetSessionsAsync(g.Id));
        Assert.Equal(SteamFixture.IdB, session.AccountId);
        Assert.False((await db.GetGameAsync(g.Id))!.IsNew);
    }

    [Fact]
    public async Task SteamGame_OfActiveAccount_DoesNotSwitch()
    {
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdA);
        GameRunsBriefly(g);
        await launcher.LaunchAsync(g);
        Assert.DoesNotContain(procs.Started, s => s.Args == "-shutdown");
    }

    [Fact]
    public async Task UnknownAccount_AsksOnce_AndRemembers()
    {
        StartFakeSteam();
        var g = await AddSteamGame("10", null);
        GameRunsBriefly(g);
        prompts.Choose = SteamFixture.IdB;
        await launcher.LaunchAsync(g);
        Assert.Equal(1, prompts.ChooseCalls);
        Assert.Equal(SteamFixture.IdB, (await db.GetGameAsync(g.Id))!.Account);
    }

    [Fact]
    public async Task UnknownAccount_ChooserCancelled_IsCancelled()
    {
        StartFakeSteam();
        var g = await AddSteamGame("10", null);
        prompts.Choose = null;
        Assert.Equal(LaunchState.Cancelled, (await launcher.LaunchAsync(g)).State);
        Assert.Empty(procs.Started);
    }

    [Fact]
    public async Task SecondLaunchDuringFirst_IsRefused()
    {
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdA);
        GameRunsBriefly(g, ms: 200);
        var first = launcher.LaunchAsync(g);
        await Task.Delay(20);
        var second = await launcher.LaunchAsync(g);
        Assert.Contains("Already starting", second.Message);
        await first;
    }

    [Fact]
    public async Task NoProcessSeen_IsNotAFailure()
    {
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdA);
        var r = await launcher.LaunchAsync(g);
        Assert.Equal(LaunchState.Finished, r.State);
        Assert.Equal(LaunchProblem.NotTracked, r.Problem);
        Assert.Empty(await db.GetSessionsAsync(g.Id));
    }

    [Fact]
    public async Task ShortSession_IsIgnored()
    {
        settings.IgnoreShort = 1;
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdA);
        GameRunsBriefly(g);
        await launcher.LaunchAsync(g);
        Assert.Empty(await db.GetSessionsAsync(g.Id));
    }

    [Fact]
    public async Task GameRunning_BlockPolicy_FailsWithoutClosingAnything()
    {
        StartFakeSteam();
        settings.GameAlreadyRunning = AskOrBlock.Block;
        f.Registry.Set(Hive.CurrentUser, SteamInstall.RegKey, "RunningAppID", 730);
        var g = await AddSteamGame("10", SteamFixture.IdB);
        var r = await launcher.LaunchAsync(g);
        Assert.Equal(LaunchState.Failed, r.State);
        Assert.Empty(procs.Started);
    }

    [Fact]
    public async Task ManualGame_MissingExe_FailsAsFileMissing()
    {
        var id = await db.AddManualGameAsync("Gone", f.Dir.Combine("nope", "game.exe"));
        var r = await launcher.LaunchAsync((await db.GetGameAsync(id))!);
        Assert.Equal(LaunchState.Failed, r.State);
        Assert.Equal(LaunchProblem.FileMissing, r.Problem);
    }

    [Fact]
    public async Task ManualGame_StartsExeWithArgumentsAndWorkingFolder()
    {
        var exe = f.Dir.Write("MyGame/game.exe", "");
        var id = await db.AddManualGameAsync("Mine", exe, "-windowed");
        procs.OnStart = (target, args) => { var p = procs.Add("game", target); _ = Task.Delay(40).ContinueWith(_ => procs.Kill(p.Id)); };
        var r = await launcher.LaunchAsync((await db.GetGameAsync(id))!);
        Assert.Equal(LaunchState.Finished, r.State);
        Assert.Equal((exe, "-windowed"), procs.Started.Single());
        Assert.Single(await db.GetSessionsAsync(id));
    }

    [Fact]
    public async Task WhileAGameRuns_OnlyItsOwnProcessIsWatched()
    {
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdA);
        GameRunsBriefly(g, ms: 300); // about 60 looks at 5 ms each

        var r = await launcher.LaunchAsync(g);

        Assert.Equal(LaunchState.Finished, r.State);
        Assert.Single(await db.GetSessionsAsync(g.Id));
        // Every process is listed to find the game and again once it has ended, not on every look.
        Assert.InRange(procs.FullLists, 1, 20);
    }

    [Fact]
    public async Task ReturnToPreviousAccount_SwitchesBackAfterPlaying()
    {
        settings.ReturnToAccount = AppSettings.ReturnToPrevious;
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdB);
        GameRunsBriefly(g);
        await launcher.LaunchAsync(g);
        Assert.Equal(SteamInstall.ToAccountId(SteamFixture.IdA), f.Steam.ActiveAccountId);
    }

    [Fact]
    public async Task ReturnToPreviousAccount_WithTrackingOff_WaitsUntilSteamSaysTheGameEnded()
    {
        settings.ReturnToAccount = AppSettings.ReturnToPrevious;
        settings.TrackPlaytime = false;
        StartFakeSteam();
        var g = await AddSteamGame("10", SteamFixture.IdB);
        void Running(int appId) => f.Registry.Set(Hive.CurrentUser, SteamInstall.RegKey, "RunningAppID", appId);
        // Steam says the game runs a moment after its link is opened, and for 150 ms.
        procs.OnStart += async (target, args) =>
        {
            if (target != g.LaunchTarget) return;
            await Task.Delay(30);
            Running(10);
            await Task.Delay(150);
            Running(0);
        };
        var switchedBackWhileRunning = false;
        launcher.StatusChanged += s => { if (s.Message.StartsWith("Returning") && f.Steam.RunningAppId != 0) switchedBackWhileRunning = true; };
        var started = DateTime.UtcNow;

        await launcher.LaunchAsync(g);

        Assert.False(switchedBackWhileRunning);
        Assert.True(DateTime.UtcNow - started > TimeSpan.FromMilliseconds(150)); // it waited for the game, not only for the start
        Assert.Equal(SteamInstall.ToAccountId(SteamFixture.IdA), f.Steam.ActiveAccountId);
    }

    sealed class FakePrompts : ILaunchPrompts
    {
        public string? Choose { get; set; }
        public int ChooseCalls { get; private set; }
        public Task<string?> ChooseAccountAsync(Game game, IReadOnlyList<Account> accounts) { ChooseCalls++; return Task.FromResult(Choose); }
        public Task<bool> ConfirmSwitchAsync(Game game, Account target) => Task.FromResult(true);
        public Task<bool> ConfirmForceCloseSteamAsync() => Task.FromResult(false);
        public Task<bool> AskCloseRunningGameAsync() => Task.FromResult(false);
    }
}
