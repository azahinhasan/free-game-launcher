using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Tests.Fakes;
using Microsoft.Win32;

namespace FreeGameLauncher.Tests;

public class SteamAccountSwitcherTests : IDisposable
{
    readonly SteamFixture f = new();
    readonly FakeProcesses procs = new();
    readonly SteamAccountSwitcher switcher;
    static readonly SwitchOptions Fast = new()
    {
        PollInterval = TimeSpan.FromMilliseconds(5),
        ShutdownTimeout = TimeSpan.FromMilliseconds(200),
        SignInTimeout = TimeSpan.FromMilliseconds(200),
    };

    public SteamAccountSwitcherTests()
    {
        switcher = new SteamAccountSwitcher(f.Steam, procs, f.Dir.Combine("backups"));
        procs.OnStart = (target, args) =>
        {
            if (args == "-shutdown") { procs.RemoveAll("steam"); SetActive(null); }
            else if (target.EndsWith("steam.exe")) StartFakeSteam();
        };
    }

    public void Dispose() => f.Dispose();

    void SetActive(string? steamId64) =>
        f.Registry.Set(Hive.CurrentUser, SteamInstall.ActiveProcessKey, "ActiveUser", steamId64 is null ? 0 : (int)SteamInstall.ToAccountId(steamId64));

    /// <summary>Like real Steam: signs in whichever account loginusers.vdf marks for auto-login.</summary>
    void StartFakeSteam()
    {
        procs.Add("steam", f.Steam.Exe);
        SetActive(SteamAccounts.Read(f.Steam.LoginUsersFile).FirstOrDefault(a => a.AutoLogin)?.SteamId64);
    }

    [Fact]
    public async Task Switch_AtoBtoA_FiveTimes()
    {
        StartFakeSteam();
        for (var i = 0; i < 5; i++)
        {
            await switcher.SwitchAsync(SteamFixture.IdB, Fast, null, default);
            Assert.Equal(SteamInstall.ToAccountId(SteamFixture.IdB), f.Steam.ActiveAccountId);
            Assert.Equal("bob", f.Steam.AutoLoginUser);
            await switcher.SwitchAsync(SteamFixture.IdA, Fast, null, default);
            Assert.Equal(SteamInstall.ToAccountId(SteamFixture.IdA), f.Steam.ActiveAccountId);
        }
        Assert.Equal(5, Directory.GetFiles(f.Dir.Combine("backups")).Length); // only the last 5 kept
    }

    [Fact]
    public async Task Switch_ToActiveAccount_DoesNothing()
    {
        StartFakeSteam();
        await switcher.SwitchAsync(SteamFixture.IdA, Fast, null, default);
        Assert.Empty(procs.Started);
    }

    [Fact]
    public async Task Switch_WhileGameRunning_Refuses()
    {
        StartFakeSteam();
        f.Registry.Set(Hive.CurrentUser, SteamInstall.RegKey, "RunningAppID", 730);
        var e = await Assert.ThrowsAsync<SwitchException>(() => switcher.SwitchAsync(SteamFixture.IdB, Fast, null, default));
        Assert.Contains("game is running", e.Message);
        Assert.Empty(procs.Started);
    }

    [Fact]
    public async Task Switch_UnknownAccount_ExplainsHowToAdd()
    {
        StartFakeSteam();
        var e = await Assert.ThrowsAsync<SwitchException>(() => switcher.SwitchAsync("76561198000000099", Fast, null, default));
        Assert.Contains("Change Account", e.Advice);
    }

    [Fact]
    public async Task Switch_SteamWontClose_AsksBeforeForcing()
    {
        StartFakeSteam();
        procs.OnStart = (target, args) => { if (args != "-shutdown") StartFakeSteam(); }; // ignores -shutdown
        // "Wait" keeps waiting and asks again; it never kills Steam.
        using var cts = new CancellationTokenSource();
        var waits = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => switcher.SwitchAsync(SteamFixture.IdB,
            Fast with { ConfirmForceClose = () => { if (++waits == 2) cts.Cancel(); return Task.FromResult(false); } }, null, cts.Token));
        Assert.Equal(2, waits);
        Assert.Single(procs.List("steam")); // not killed

        var e = await Assert.ThrowsAsync<SwitchException>(() => switcher.SwitchAsync(SteamFixture.IdB, Fast with { ConfirmForceClose = null }, null, default));
        Assert.Equal(SwitchProblem.SteamWontClose, e.Problem);

        var asked = false;
        await switcher.SwitchAsync(SteamFixture.IdB, Fast with { ConfirmForceClose = () => Task.FromResult(asked = true) }, null, default);
        Assert.True(asked);
        Assert.Equal(SteamInstall.ToAccountId(SteamFixture.IdB), f.Steam.ActiveAccountId);
    }

    [Fact]
    public async Task Switch_FailedEdit_RestoresBackup_AndRestartsSteam()
    {
        StartFakeSteam();
        var before = File.ReadAllText(f.Steam.LoginUsersFile);
        var throwing = new ThrowingRegistry(f.Registry);
        var s = new SteamAccountSwitcher(new SteamInstall(throwing), procs, f.Dir.Combine("backups"));

        var e = await Assert.ThrowsAsync<SwitchException>(() => s.SwitchAsync(SteamFixture.IdB, Fast, null, default));

        Assert.Contains("restored", e.Advice);
        Assert.Equal(before, File.ReadAllText(f.Steam.LoginUsersFile));
        Assert.Single(procs.List("steam"));
    }

    [Fact]
    public async Task Switch_DifferentAccountSignsIn_Fails()
    {
        StartFakeSteam();
        procs.OnStart = (target, args) =>
        {
            if (args == "-shutdown") { procs.RemoveAll("steam"); SetActive(null); }
            else { procs.Add("steam", f.Steam.Exe); SetActive(SteamFixture.IdA); } // ignores the file
        };
        var e = await Assert.ThrowsAsync<SwitchException>(() => switcher.SwitchAsync(SteamFixture.IdB, Fast, null, default));
        Assert.Contains("different account", e.Message);
    }

    [Fact]
    public async Task Switch_WaitingForSignIn_ReportsFinishSignIn_AndCanBeCancelled()
    {
        StartFakeSteam();
        procs.OnStart = (target, args) =>
        {
            if (args == "-shutdown") { procs.RemoveAll("steam"); SetActive(null); }
            else procs.Add("steam", f.Steam.Exe); // stuck on the password screen
        };
        using var cts = new CancellationTokenSource();
        var stages = new List<SwitchStage>();
        var progress = new SyncProgress<SwitchStage>(s => { stages.Add(s); if (s == SwitchStage.FinishSignIn) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => switcher.SwitchAsync(SteamFixture.IdB, Fast, progress, cts.Token));
        Assert.Contains(SwitchStage.FinishSignIn, stages);
    }

    [Fact]
    public void EditLoginUsers_KeepsOtherKeys_AndHandlesOldMostRecentLayout()
    {
        var file = f.Dir.Write("old.vdf", """
            "users"
            {
                "1" { "AccountName" "a" "mostrecent" "1" "RememberPassword" "1" "AllowAutoLogin" "1" "Custom" "x" }
                "2" { "AccountName" "b" "mostrecent" "0" "RememberPassword" "0" "AllowAutoLogin" "0" }
            }
            """);
        SteamAccountSwitcher.EditLoginUsers(file, "2");
        var root = Vdf.Load(file).Root;
        Assert.Equal("0", root.Child("1").Str("mostrecent"));
        Assert.Equal("x", root.Child("1").Str("Custom"));
        Assert.Equal("1", root.Child("2").Str("mostrecent"));
        Assert.Equal("1", root.Child("2").Str("RememberPassword"));
        Assert.Equal("1", root.Child("2").Str("AllowAutoLogin"));
    }

    sealed class ThrowingRegistry(IRegistry inner) : IRegistry
    {
        public object? GetValue(Hive h, string p, string n, RegistryView v = RegistryView.Default) => inner.GetValue(h, p, n, v);
        public IReadOnlyList<string> GetSubKeyNames(Hive h, string p, RegistryView v = RegistryView.Default) => inner.GetSubKeyNames(h, p, v);
        public void SetValue(Hive h, string p, string n, object value, RegistryValueKind k) => throw new UnauthorizedAccessException("denied");
    }

    /// <summary>Progress that reports synchronously (Progress&lt;T&gt; posts to the thread pool).</summary>
    sealed class SyncProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
