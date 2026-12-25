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
        creds.Write(EpicAccounts.Credential, new StoredCredential("user", Encoding.UTF8.GetBytes("refresh-" + id)));
    }

    string Credential() => Encoding.UTF8.GetString(creds.Read(EpicAccounts.Credential)!.Secret);

    [Fact]
    public async Task AddThenSwitchBackAndForth()
    {
        SignIn("aaa", "Alice");
        procs.Add("EpicGamesLauncher", null);
        Assert.Equal("aaa", epic.ActiveId());

        // Add: Alice is saved, Epic is signed out and opened for the next sign-in.
        await epic.AddAccountAsync();
        Assert.Null(epic.ActiveId());
        Assert.Null(creds.Read(EpicAccounts.Credential));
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
        public void Open() { }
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

public class UbisoftAndRiotAccountsTests : IDisposable
{
    readonly TempDir dir = new();
    readonly FakeProcesses procs = new();
    readonly FakeCredentials creds = new();
    public void Dispose() => dir.Dispose();

    const string UserA = "aaaaaaaa-1111-2222-3333-444444444444", UserB = "bbbbbbbb-1111-2222-3333-444444444444";

    [Fact]
    public void UbisoftLogNamesTheLastUser() =>
        Assert.Equal(UserB, UbisoftAccounts.LastUserInLog($"INFO AccountStartupUser.cpp (235)  User: {UserA}\nINFO AccountStartupLogin.cpp (321)  User: {UserB.ToUpperInvariant()}\n"));

    [Fact]
    public async Task UbisoftAddThenSwitchBack()
    {
        var data = dir.Combine("Ubisoft Game Launcher");
        dir.Write("Ubisoft Game Launcher/ConnectSecureStorage.dat", "secret-A");
        dir.Write("Ubisoft Game Launcher/settings.yaml", "user: A");
        var log = dir.Write("upc/logs/launcher_log.txt", $"User: {UserA}\n");
        File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddMinutes(-5));
        var ubi = new UbisoftAccounts(procs, creds, data, dir.Combine("upc"), dir.Combine("saved"));
        Assert.Equal(UserA, ubi.ActiveId());

        await ubi.AddAccountAsync();
        Assert.Null(ubi.ActiveId());
        Assert.False(File.Exists(Path.Combine(data, "ConnectSecureStorage.dat")));

        // Ubisoft signs B in and logs it.
        dir.Write("Ubisoft Game Launcher/ConnectSecureStorage.dat", "secret-B");
        File.AppendAllText(log, $"User: {UserB}\n");
        File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(UserB, ubi.ActiveId());

        await ubi.SwitchAsync(UserA, openLauncher: false);
        Assert.Equal(UserA, ubi.ActiveId());
        Assert.Equal("secret-A", File.ReadAllText(Path.Combine(data, "ConnectSecureStorage.dat")));
        Assert.Equal(2, ubi.Saved().Count);
    }

    [Fact]
    public async Task UbisoftSignedInAsSomeoneUnknown_IsNotThrownAway()
    {
        var data = dir.Combine("Ubisoft Game Launcher");
        dir.Write("Ubisoft Game Launcher/ConnectSecureStorage.dat", "secret-of-someone");
        dir.Write("upc/logs/launcher_log.txt", "nothing about a user\n"); // the log does not say who is signed in
        var ubi = new UbisoftAccounts(procs, creds, data, dir.Combine("upc"), dir.Combine("saved"));

        await Assert.ThrowsAsync<SwitchException>(() => ubi.SwitchAsync(UserA, openLauncher: false));
        await Assert.ThrowsAsync<SwitchException>(() => ubi.AddAccountAsync());

        Assert.Equal("secret-of-someone", File.ReadAllText(Path.Combine(data, "ConnectSecureStorage.dat")));
    }

    static string Jwt(string sub, string name, string tag)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return B64("""{"alg":"none"}""") + "." + B64($$$"""{"sub":"{{{sub}}}","acct":{"game_name":"{{{name}}}","tag_line":"{{{tag}}}"}}""") + ".sig";
    }

    static string Settings(string sub, string name, string tag) =>
        $"psl:\n    authorization:\n        riot-client:\n            id_token: \"{Jwt(sub, name, tag)}\"\n            refresh_token: \"r-{sub}\"\n";

    [Fact]
    public void RiotIdAndName() => Assert.Equal(("p1", "Zahin#EU1"), RiotAccounts.FromSettings(Settings("p1", "Zahin", "EU1")));

    [Fact]
    public async Task RiotSwitchRestoresFoldersToo()
    {
        var client = dir.Combine("Riot Client");
        dir.Write("Riot Client/Data/RiotGamesPrivateSettings.yaml", Settings("p1", "One", "EU"));
        dir.Write("Riot Client/Data/Sessions/s1/session.json", "session-1");
        var riot = new RiotAccounts(procs, creds, client, null, dir.Combine("saved"));

        await riot.AddAccountAsync();
        Assert.Null(riot.ActiveId());
        Assert.Empty(Directory.GetFiles(Path.Combine(client, "Data", "Sessions"), "*", SearchOption.AllDirectories));

        dir.Write("Riot Client/Data/RiotGamesPrivateSettings.yaml", Settings("p2", "Two", "EU"));
        dir.Write("Riot Client/Data/Sessions/s2/session.json", "session-2");
        Assert.Equal(["One#EU", "Two#EU"], riot.Saved().Select(a => a.Display).Order());

        await riot.SwitchAsync("p1", openLauncher: false);
        Assert.Equal("p1", riot.ActiveId());
        Assert.Equal("session-1", File.ReadAllText(Path.Combine(client, "Data", "Sessions", "s1", "session.json")));
        Assert.False(File.Exists(Path.Combine(client, "Data", "Sessions", "s2", "session.json")));
    }

    [Fact]
    public async Task RiotRefusesWhileAGameRuns()
    {
        dir.Write("Riot Client/Data/RiotGamesPrivateSettings.yaml", Settings("p1", "One", "EU"));
        procs.Add("VALORANT-Win64-Shipping", null);
        var riot = new RiotAccounts(procs, creds, dir.Combine("Riot Client"), null, dir.Combine("saved"));
        await Assert.ThrowsAsync<SwitchException>(() => riot.AddAccountAsync());
        Assert.Single(procs.List("VALORANT-Win64-Shipping"));
        Assert.Equal("p1", riot.ActiveId());
    }
}

public class EaAccountsTests : IDisposable
{
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    [Fact]
    public async Task AddThenSwitchBack()
    {
        var data = dir.Combine("EA Desktop");
        dir.Write("EA Desktop/cookie.ini", "cookie-A");
        dir.Write("EA Desktop/user_1111.ini", "user.userid=1111");
        var procs = new FakeProcesses();
        procs.Add("EADesktop", null);
        procs.Add("EABackgroundService", null);
        var ea = new EaAccounts(procs, new FakeCredentials(), data, null, dir.Combine("saved"));
        Assert.Equal("1111", ea.ActiveId());

        await ea.AddAccountAsync();
        Assert.Null(ea.ActiveId());
        Assert.Empty(procs.List("EADesktop"));
        Assert.Single(procs.List("EABackgroundService")); // a Windows service: left alone

        // EA signs the second account in: a new cookie and its own user file, written last.
        dir.Write("EA Desktop/cookie.ini", "cookie-B");
        var b = dir.Write("EA Desktop/user_2222.ini", "user.userid=2222");
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("2222", ea.ActiveId());

        await ea.SwitchAsync("1111", openLauncher: false);
        Assert.Equal("1111", ea.ActiveId()); // user_2222.ini is newer, but the app switched since
        Assert.Equal("cookie-A", File.ReadAllText(Path.Combine(data, "cookie.ini")));
        Assert.Equal(2, ea.Saved().Count);
    }
}
