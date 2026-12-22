using System.Text;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Accounts;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

sealed class FakeCredentials : ICredentialStore
{
    public Dictionary<string, StoredCredential> Saved { get; } = [];
    public StoredCredential? Read(string target) => Saved.GetValueOrDefault(target);
    public void Write(string target, StoredCredential credential) => Saved[target] = credential;
    public void Delete(string target) => Saved.Remove(target);
}

public class BattleNetAccountsTests : IDisposable
{
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    const string Config = """{"Client":{"SavedAccountNames":"first@example.com,second@example.com","Install":{"DefaultInstallPath":"C:\\Games"}},"Games":{"pinta":{"LastPlayed":"1"}}}""";

    [Fact]
    public void MovesTheChosenLoginToTheFrontAndKeepsTheRest()
    {
        var json = BattleNetAccounts.MoveToFront(Config, "second@example.com");
        Assert.Equal(["second@example.com", "first@example.com"], BattleNetAccounts.Addresses(json));
        Assert.Contains("DefaultInstallPath", json);
        Assert.Contains("pinta", json);
    }

    [Fact]
    public void IdHidesTheAddressAndIgnoresCase()
    {
        Assert.Equal(BattleNetAccounts.IdOf("Second@Example.com"), BattleNetAccounts.IdOf("second@example.com"));
        Assert.DoesNotContain("example", BattleNetAccounts.IdOf("second@example.com"));
    }

    [Fact]
    public async Task SwitchClosesBattleNetRewritesConfigAndClearsCookies()
    {
        var config = dir.Write("Battle.net.config", Config);
        var cookies = dir.Write("Network/Cookies", "x");
        var procs = new FakeProcesses();
        procs.Add("Battle.net", null);
        var bnet = new BattleNetAccounts(procs, config, dir.Combine("Network"));
        var second = BattleNetAccounts.IdOf("second@example.com");

        Assert.Equal(BattleNetAccounts.IdOf("first@example.com"), bnet.ActiveId());
        await bnet.SwitchAsync(second, openLauncher: true);

        Assert.Equal(second, bnet.ActiveId());
        Assert.Empty(procs.List("Battle.net"));
        Assert.False(File.Exists(cookies));
        Assert.Equal("battlenet://", procs.Started.Single().Target);
    }

    [Fact]
    public async Task UnknownAccountIsRefused()
    {
        var bnet = new BattleNetAccounts(new FakeProcesses(), dir.Write("Battle.net.config", Config), dir.Combine("Network"));
        var e = await Assert.ThrowsAsync<SwitchException>(() => bnet.SwitchAsync("nope", false));
        Assert.Equal(SwitchProblem.NoSavedLogin, e.Problem);
    }
}

public class EpicAccountsTests : IDisposable
{
    readonly TempDir dir = new();
    readonly FakeProcesses procs = new();
    readonly FakeCredentials creds = new();
    readonly EpicAccounts epic;
    string Auth => dir.Combine("auth");

    public EpicAccountsTests()
    {
        Directory.CreateDirectory(Auth);
        epic = new EpicAccounts(procs, creds, Auth, dir.Combine("saved"));
    }

    public void Dispose() => dir.Dispose();

    /// <summary>What the Epic launcher leaves after a sign-in: its encrypted token, its account info, and the Windows credential.</summary>
    void SignIn(string id, string name)
    {
        foreach (var f in Directory.GetFiles(Auth)) File.Delete(f);
        File.WriteAllBytes(Path.Combine(Auth, "access-token-prod.dpapi"), Dpapi.Protect(Encoding.UTF8.GetBytes($$"""{"access_token":"t-{{id}}","account_id":"{{id}}"}""")));
        File.WriteAllText(Path.Combine(Auth, "auth.json"), "{\"prod\":{\"account_info\":{\"display_name\":\"" + name + "\"}}}");
        creds.Write(EpicAccounts.CredentialTarget, new StoredCredential("user", Encoding.UTF8.GetBytes("refresh-" + id)));
    }

    string Credential() => Encoding.UTF8.GetString(creds.Read(EpicAccounts.CredentialTarget)!.Secret);

    [Fact]
    public async Task AddThenSwitchBackAndForth()
    {
        SignIn("aaa", "Alice");
        procs.Add("EpicGamesLauncher", null);
        Assert.Equal("aaa", epic.ActiveId());

        // Add: Alice is saved, Epic is signed out and opened for the next sign-in.
        await epic.AddAccountAsync();
        Assert.Null(epic.ActiveId());
        Assert.Null(creds.Read(EpicAccounts.CredentialTarget));
        Assert.Empty(procs.List("EpicGamesLauncher"));
        Assert.Single(procs.Started);

        SignIn("bbb", "Bob");
        Assert.Equal(["Alice", "Bob"], epic.Saved().Select(a => a.Display).Order());

        await epic.SwitchAsync("aaa", openLauncher: false);
        Assert.Equal("aaa", epic.ActiveId());
        Assert.Equal("refresh-aaa", Credential());

        await epic.SwitchAsync("bbb", openLauncher: true);
        Assert.Equal("bbb", epic.ActiveId());
        Assert.Equal("refresh-bbb", Credential());
        Assert.Contains("Bob", File.ReadAllText(Path.Combine(Auth, "auth.json")));
    }

    [Fact]
    public async Task SavedSignInsAreEncrypted()
    {
        SignIn("aaa", "Alice");
        await epic.AddAccountAsync();
        var file = Directory.GetFiles(dir.Combine("saved")).Single();
        var bytes = File.ReadAllBytes(file);
        Assert.DoesNotContain("Alice", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("refresh-aaa", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("aaa", Path.GetFileName(file));
    }

    [Fact]
    public async Task UnknownAccountLeavesTheSignInAlone()
    {
        SignIn("aaa", "Alice");
        var e = await Assert.ThrowsAsync<SwitchException>(() => epic.SwitchAsync("zzz", false));
        Assert.Equal(SwitchProblem.NoSavedLogin, e.Problem);
        Assert.Equal("aaa", epic.ActiveId());
        Assert.Equal("refresh-aaa", Credential());
    }

    [Fact]
    public async Task ForgetDeletesTheSavedSignIn()
    {
        SignIn("aaa", "Alice");
        await epic.AddAccountAsync();
        epic.Forget("aaa");
        Assert.Empty(epic.Saved());
    }
}

/// <summary>Play switches Epic to the game's account first, like Steam.</summary>
public class LauncherAccountLaunchTests : IDisposable
{
    readonly SteamFixture f = new();
    readonly FakeProcesses procs = new();
    readonly LibraryDb db;
    readonly FakeSwitcher epic = new();

    sealed class FakeSwitcher : ILauncherAccounts
    {
        public string Active = "a";
        public List<string> Switched { get; } = [];
        public string Source => SourceIds.Epic;
        public bool IsInstalled => true;
        public string? ActiveId() => Active;
        public IReadOnlyList<LauncherAccount> Saved() => [new("a", "A", "A"), new("b", "B", "B")];
        public Task SwitchAsync(string id, bool openLauncher, CancellationToken ct = default) { Switched.Add(id); Active = id; return Task.CompletedTask; }
    }

    sealed class Prompts : ILaunchPrompts
    {
        public Task<string?> ChooseAccountAsync(Game game, IReadOnlyList<Account> accounts) => Task.FromResult<string?>("b");
        public Task<bool> ConfirmSwitchAsync(Game game, Account target) => Task.FromResult(true);
        public Task<bool> ConfirmForceCloseSteamAsync() => Task.FromResult(false);
        public Task<bool> AskCloseRunningGameAsync() => Task.FromResult(false);
    }

    public LauncherAccountLaunchTests() => db = LibraryDb.Open(f.Dir.Combine("library.db"));
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); f.Dispose(); }

    [Fact]
    public async Task SwitchesToTheChosenAccountThenStartsTheGame()
    {
        f.Registry.Set(Hive.CurrentUser, @"Software\Classes\com.epicgames.launcher", "URL Protocol", "");
        var set = new LauncherAccountSet([epic]);
        var dir = f.Dir.Combine("Epic", "Game");
        Directory.CreateDirectory(dir);
        await db.ApplyScansAsync([(SourceIds.Epic, new ScanResult([new ScannedGame(SourceIds.Epic, "app", "Game", dir, null, "com.epicgames.launcher://apps/x", 1, null)], [], true))], DateTime.UtcNow);
        await new FreeGameLauncher.Core.Sync.SyncEngine(db, f.Registry, () => new AppSettings(), set).SyncLauncherAccountsAsync();
        var settings = new AppSettings { TrackPlaytime = false };
        var launcher = new GameLauncher(db, procs, f.Registry, () => settings, () => f.Steam, new Prompts(), f.Dir.Combine("backups"), launcherAccounts: set);

        var result = await launcher.LaunchAsync((await db.GetGamesAsync()).Single());

        Assert.Equal(LaunchState.Finished, result.State);
        Assert.Equal(["b"], epic.Switched);
        Assert.Equal("com.epicgames.launcher://apps/x", procs.Started.Single().Target);
        // The choice is remembered: next time no question and no switch.
        Assert.Equal("b", (await db.GetGamesAsync()).Single().AccountId);
    }
}
