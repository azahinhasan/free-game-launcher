using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.Core.Accounts;

/// <summary>An account a launcher can switch to. Id is stable and safe to store; Login and Display are for showing.</summary>
public sealed record LauncherAccount(string Id, string Login, string Display);

/// <summary>Switching accounts in a launcher other than Steam: close it, put the chosen account's sign-in in place, open it again.</summary>
public interface ILauncherAccounts
{
    string Source { get; }
    bool IsInstalled { get; }
    /// <summary>The account signed in now, or null.</summary>
    string? ActiveId();
    /// <summary>Every account the app can switch to, the signed-in one included.</summary>
    IReadOnlyList<LauncherAccount> Saved();
    /// <summary>Closes the launcher (a game from it must not be running) and signs it in to the account. Opens it again when asked.</summary>
    Task SwitchAsync(string id, bool openLauncher, CancellationToken ct = default);
    /// <summary>Opens the launcher as it is, with whatever account it has.</summary>
    void Open();
}

/// <summary>The launchers the app can switch accounts in, by source id.</summary>
public sealed class LauncherAccountSet(IReadOnlyList<ILauncherAccounts> launchers)
{
    public IReadOnlyList<ILauncherAccounts> All { get; } = launchers;
    public ILauncherAccounts? For(string source) => All.FirstOrDefault(l => l.Source == source && l.IsInstalled);

    public static LauncherAccountSet ForThisPc(IProcesses processes, IRegistry registry, string loginsDir) => new(
    [
        new EpicAccounts(processes, new WindowsCredentialStore(), EpicAccounts.DefaultAuthDir, Path.Combine(loginsDir, "epic")),
        new UbisoftAccounts(processes, new WindowsCredentialStore(), UbisoftAccounts.DefaultDataDir,
            registry.GetValueAnyView(Hive.LocalMachine, Sources.UbisoftSource.LauncherKey, "InstallDir") as string, Path.Combine(loginsDir, "ubisoft")),
        new RiotAccounts(processes, new WindowsCredentialStore(), RiotAccounts.DefaultClientDir, RiotAccounts.DefaultClientExe(), Path.Combine(loginsDir, "riot")),
        new EaAccounts(processes, new WindowsCredentialStore(), EaAccounts.DefaultDataDir, EaAccounts.DefaultExe, Path.Combine(loginsDir, "ea")),
        new BattleNetAccounts(processes, Sources.BattleNetSource.DefaultConfig, BattleNetAccounts.DefaultCookiesDir),
    ]);

    /// <summary>Closes processes by name and waits until they are gone.</summary>
    internal static async Task CloseAsync(IProcesses processes, string launcher, IReadOnlyList<string> names, CancellationToken ct)
    {
        // Ask first and give it 3 seconds: a launcher killed at once may be uploading a cloud save or writing a download.
        foreach (var p in names.SelectMany(n => processes.List(n))) processes.CloseWindow(p.Id);
        for (var i = 0; i < 6 && names.Any(n => processes.List(n).Count > 0); i++) await Task.Delay(500, ct);

        for (var i = 0; i < 30; i++)
        {
            var running = names.SelectMany(n => processes.List(n)).ToList();
            if (running.Count == 0) return;
            foreach (var p in running) try { processes.Kill(p.Id); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            await Task.Delay(500, ct);
        }
        throw new SwitchException($"{launcher} did not close.", $"Close {launcher} yourself, then try again.", SwitchProblem.SteamWontClose);
    }
}

/// <summary>
/// Battle.net signs in to the first address in its list of saved logins, so switching moves the chosen one to the front.
/// No sign-in is stored by this app: Battle.net keeps "Keep me logged in" for each address itself.
/// </summary>
public sealed class BattleNetAccounts(IProcesses processes, string configFile, string cookiesDir) : ILauncherAccounts
{
    public static string DefaultCookiesDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Battle.net", "BrowserCaches", "common", "Network");
    static readonly string[] Processes = ["Battle.net"];

    public string Source => SourceIds.BattleNet;
    public bool IsInstalled => File.Exists(configFile);

    /// <summary>The address is personal: the stored id is a hash of it.</summary>
    public static string IdOf(string address) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.Trim().ToLowerInvariant())))[..16].ToLowerInvariant();

    public static IReadOnlyList<string> Addresses(string json) =>
        (JsonNode.Parse(json)?["Client"]?["SavedAccountNames"]?.GetValue<string>() ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The config with <paramref name="address"/> moved to the front of the saved logins; everything else kept.</summary>
    public static string MoveToFront(string json, string address)
    {
        var root = JsonNode.Parse(json) ?? throw new JsonException("Empty Battle.net config.");
        var list = Addresses(json).Where(a => !a.Equals(address, StringComparison.OrdinalIgnoreCase)).Prepend(address);
        root["Client"]!["SavedAccountNames"] = string.Join(',', list);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    IReadOnlyList<string> Read() => IsInstalled ? Addresses(File.ReadAllText(configFile)) : [];

    public string? ActiveId() => Read() is [var first, ..] ? IdOf(first) : null;

    public IReadOnlyList<LauncherAccount> Saved() => Read().Select(a => new LauncherAccount(IdOf(a), a, a.Split('@')[0])).ToList();

    public async Task SwitchAsync(string id, bool openLauncher, CancellationToken ct = default)
    {
        var address = Read().FirstOrDefault(a => IdOf(a) == id)
            ?? throw new SwitchException("This account is no longer saved in Battle.net.", "Sign in to it once in Battle.net with \u201cKeep me logged in\u201d on.", SwitchProblem.NoSavedLogin);
        // Battle.net writes its config when it closes, so close it before changing the file.
        await LauncherAccountSet.CloseAsync(processes, "Battle.net", Processes, ct);
        var temp = configFile + ".tmp";
        await File.WriteAllTextAsync(temp, MoveToFront(await File.ReadAllTextAsync(configFile, ct), address), ct);
        File.Move(temp, configFile, overwrite: true);
        // The web sign-in in these cookies would otherwise keep the previous account.
        foreach (var name in new[] { "Cookies", "Cookies-journal", "Cookies-wal", "Cookies-shm" })
        {
            var f = Path.Combine(cookiesDir, name);
            if (File.Exists(f)) File.Delete(f);
        }
        if (openLauncher) Open();
    }

    public void Open() => processes.Start("battlenet://");
}

/// <summary>
/// Launchers that keep their sign-in in files (and maybe one Windows credential): each account's copy is saved by this app,
/// encrypted for this Windows user, and put back to switch. The launcher must be closed for both.
/// </summary>
public abstract class SavedSignInAccounts(IProcesses processes, ICredentialStore credentials, string savedDir) : ILauncherAccounts
{
    protected IProcesses Processes => processes;
    protected string SavedDir => savedDir;
    public abstract string Source { get; }
    public abstract bool IsInstalled { get; }
    protected string LauncherName => SourceIds.DisplayName(Source);
    /// <summary>The launcher's own processes: closed before a switch.</summary>
    protected abstract IReadOnlyList<string> LauncherProcesses { get; }
    /// <summary>Its games: a switch is refused while one runs, never closed.</summary>
    protected virtual IReadOnlyList<string> GameProcesses => [];
    /// <summary>The files and folders that hold the sign-in.</summary>
    protected abstract IReadOnlyList<string> SignInPaths { get; }
    protected virtual string? CredentialTarget => null;
    /// <summary>The signed-in account, or null when signed out.</summary>
    protected abstract (string Id, string Display)? ReadActive();
    public abstract void Open();
    /// <summary>After the sign-in files are put in place (null: signed out). Ubisoft notes who it is, as its files do not say.</summary>
    protected virtual void SignedInAs(string? id) { }
    /// <summary>
    /// The launcher holds a sign-in, but nothing says whose. Switching would delete it unsaved, so the switch is refused.
    /// Only for launchers whose files do not name the account (Ubisoft Connect).
    /// </summary>
    protected virtual bool SignedInAsUnknown => false;

    void RefuseAnUnknownSignIn()
    {
        if (SignedInAsUnknown)
            throw new SwitchException($"{LauncherName} is signed in, but the app cannot tell to which account.",
                $"Open {LauncherName} once and close it again, so it notes who is signed in. Then try again.");
    }

    sealed record Snapshot(string Id, string Display, Dictionary<string, byte[]> Files, StoredCredential? Credential);

    public string? ActiveId() => ReadActive()?.Id;

    string SavedFile(string id) => Path.Combine(savedDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16] + ".bin");

    Snapshot? Load(string file)
    {
        try { return Dpapi.Unprotect(File.ReadAllBytes(file)) is { } plain ? JsonSerializer.Deserialize<Snapshot>(plain) : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    public IReadOnlyList<LauncherAccount> Saved()
    {
        var list = new Dictionary<string, LauncherAccount>();
        if (Directory.Exists(savedDir))
            foreach (var f in Directory.GetFiles(savedDir, "*.bin"))
                if (Load(f) is { } s) list[s.Id] = new LauncherAccount(s.Id, s.Display, s.Display);
        if (ReadActive() is { } active) list[active.Id] = new LauncherAccount(active.Id, active.Display, active.Display);
        return list.Values.ToList();
    }

    IEnumerable<string> SignInFiles() => SignInPaths.SelectMany(p =>
        Directory.Exists(p) ? Directory.GetFiles(p, "*", SearchOption.AllDirectories) : File.Exists(p) ? [p] : Array.Empty<string>());

    bool InSignInPaths(string file) => SignInPaths.Any(p => file.Equals(p, StringComparison.OrdinalIgnoreCase)
        || file.StartsWith(Path.TrimEndingDirectorySeparator(p) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    void SaveActive()
    {
        if (ReadActive() is not { } active) return;
        var snap = new Snapshot(active.Id, active.Display, SignInFiles().ToDictionary(f => f, File.ReadAllBytes),
            CredentialTarget is { } t ? credentials.Read(t) : null);
        Directory.CreateDirectory(savedDir);
        var file = SavedFile(active.Id);
        File.WriteAllBytes(file + ".tmp", Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(snap)));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    void PutInPlace(Snapshot? snap)
    {
        foreach (var f in SignInFiles().ToList()) File.Delete(f);
        if (snap is not null)
            foreach (var (name, bytes) in snap.Files)
            {
                // Saved before 1.1 by file name only (Epic's auth folder).
                var file = Path.IsPathRooted(name) ? name : Path.Combine(SignInPaths[0], Path.GetFileName(name));
                if (!InSignInPaths(file)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
            }
        if (CredentialTarget is { } t)
        {
            if (snap?.Credential is { } c) credentials.Write(t, c);
            else credentials.Delete(t);
        }
        SignedInAs(snap?.Id);
    }

    async Task CloseAsync(CancellationToken ct)
    {
        if (GameProcesses.SelectMany(n => processes.List(n)).FirstOrDefault() is { } game)
            throw new SwitchException($"{game.Name} is running.", $"Close it first. Switching account closes {LauncherName}.");
        await LauncherAccountSet.CloseAsync(processes, LauncherName, LauncherProcesses, ct);
    }

    public async Task SwitchAsync(string id, bool openLauncher, CancellationToken ct = default)
    {
        RefuseAnUnknownSignIn();
        await CloseAsync(ct);
        var current = ActiveId();
        if (current != id)
        {
            var target = Load(SavedFile(id))
                ?? throw new SwitchException("This account has no saved sign-in yet.", $"Use Add account for {LauncherName} in Settings and sign in to it once.", SwitchProblem.NoSavedLogin);
            SaveActive();
            var back = current is null ? null : Load(SavedFile(current));
            try
            {
                PutInPlace(target);
                if (ActiveId() != id) throw new SwitchException($"{LauncherName} did not take the saved sign-in.", $"Sign in to the account again with Add account for {LauncherName} in Settings.", SwitchProblem.WrongAccount);
            }
            catch
            {
                // Leave the launcher signed in as before rather than half switched.
                PutInPlace(back);
                throw;
            }
        }
        if (openLauncher) Open();
    }

    /// <summary>Saves the signed-in account, then signs the launcher out and opens it, so another account can sign in and be saved.</summary>
    public async Task AddAccountAsync(CancellationToken ct = default)
    {
        RefuseAnUnknownSignIn();
        await CloseAsync(ct);
        SaveActive();
        PutInPlace(null);
        Open();
    }

    /// <summary>Deletes this app's saved sign-in for the account. The launcher itself is not changed.</summary>
    public void Forget(string id)
    {
        var f = SavedFile(id);
        if (File.Exists(f)) File.Delete(f);
    }
}

/// <summary>The Epic Games launcher (2026): %LocalAppData%\com.epicgames.eglv2\auth and one Windows credential.</summary>
public sealed class EpicAccounts(IProcesses processes, ICredentialStore credentials, string authDir, string savedDir)
    : SavedSignInAccounts(processes, credentials, savedDir)
{
    public static string DefaultAuthDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2", "auth");
    public const string Credential = "credentials.com.epicgames.eglv2.prod";

    public override string Source => SourceIds.Epic;
    public override bool IsInstalled => Directory.Exists(authDir);
    protected override IReadOnlyList<string> LauncherProcesses => ["EpicGamesLauncher", "EpicWebHelper"];
    protected override IReadOnlyList<string> SignInPaths => [authDir];
    protected override string? CredentialTarget => Credential;
    public override void Open() => Processes.Start("com.epicgames.launcher://store");

    /// <summary>From Epic's own encrypted access token, and the name in auth.json.</summary>
    protected override (string Id, string Display)? ReadActive()
    {
        try
        {
            var token = Path.Combine(authDir, "access-token-prod.dpapi");
            if (!File.Exists(token) || Dpapi.Unprotect(File.ReadAllBytes(token)) is not { } plain) return null;
            string? id;
            using (var doc = JsonDocument.Parse(plain))
                id = doc.RootElement.TryGetProperty("account_id", out var a) ? a.GetString() : null;
            if (string.IsNullOrEmpty(id)) return null;
            var info = Path.Combine(authDir, "auth.json");
            var name = File.Exists(info) ? JsonNode.Parse(File.ReadAllText(info))?["prod"]?["account_info"]?["display_name"]?.GetValue<string>() : null;
            return (id, string.IsNullOrEmpty(name) ? "Epic account" : name);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// Ubisoft Connect: sign-in files in %LocalAppData%\Ubisoft Game Launcher. Its files do not say who is signed in, so the
/// account is the last "User:" in its launcher log, unless this app switched since (then the account it switched to).
/// </summary>
public sealed class UbisoftAccounts(IProcesses processes, ICredentialStore credentials, string dataDir, string? launcherDir, string savedDir)
    : SavedSignInAccounts(processes, credentials, savedDir)
{
    public static string DefaultDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ubisoft Game Launcher");
    string Marker => Path.Combine(SavedDir, "signed-in.txt");
    string? Log => launcherDir is null ? null : Path.Combine(launcherDir, "logs", "launcher_log.txt");

    public override string Source => SourceIds.Ubisoft;
    public override bool IsInstalled => Directory.Exists(dataDir);
    protected override IReadOnlyList<string> LauncherProcesses => ["upc", "UplayService", "UplayWebCore"];
    protected override IReadOnlyList<string> SignInPaths =>
        [.. new[] { "ConnectSecureStorage.dat", "user.dat", "user.vdat", "settings.yaml" }.Select(f => Path.Combine(dataDir, f))];

    public override void Open()
    {
        if (launcherDir is not null && Path.Combine(launcherDir, "upc.exe") is var exe && File.Exists(exe)) Processes.Start(exe);
        else Processes.Start("uplay://");
    }

    bool HasSignIn => File.Exists(Path.Combine(dataDir, "ConnectSecureStorage.dat")) || File.Exists(Path.Combine(dataDir, "user.dat"));

    /// <summary>The last account id the log names. The log is large, so only its end is read.</summary>
    public static string? LastUserInLog(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text, @"User:\s+([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})") is { Count: > 0 } m
            ? m[^1].Groups[1].Value.ToLowerInvariant() : null;

    /// <summary>The last account id in the log after <paramref name="from"/> (bytes), and the log's length. Only the end of the large log is read.</summary>
    (string? Id, long Length) ReadLog(long from = 0)
    {
        if (Log is not { } log || !File.Exists(log)) return (null, 0);
        using var s = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // A shorter log than noted was started again: read it all.
        if (from > s.Length) from = 0;
        s.Seek(Math.Max(from, s.Length - 512 * 1024), SeekOrigin.Begin);
        return (LastUserInLog(new StreamReader(s).ReadToEnd()), s.Length);
    }

    protected override (string Id, string Display)? ReadActive()
    {
        if (!HasSignIn) return null;
        string? id = null;
        try
        {
            // After a switch the marker says who, until the launcher logs a sign-in written after it.
            if (File.Exists(Marker) && File.ReadAllText(Marker).Split('|') is [var marked, var length] && long.TryParse(length, out var at))
                id = ReadLog(at).Id ?? (marked.Length > 0 ? marked : null);
            else id = ReadLog().Id;
        }
        catch (IOException) { }
        return id is null ? null : (id, "Ubisoft account " + id[..4]);
    }

    protected override bool SignedInAsUnknown => HasSignIn && ReadActive() is null;

    protected override void SignedInAs(string? id)
    {
        Directory.CreateDirectory(SavedDir);
        long length = 0;
        try { length = ReadLog(long.MaxValue).Length; } catch (IOException) { }
        File.WriteAllText(Marker, $"{id}|{length}");
    }
}

/// <summary>Riot Client: sign-in files in %LocalAppData%\Riot Games\Riot Client. Needs "Stay signed in" at sign-in.</summary>
public sealed class RiotAccounts(IProcesses processes, ICredentialStore credentials, string clientDataDir, string? clientExe, string savedDir)
    : SavedSignInAccounts(processes, credentials, savedDir)
{
    public static string DefaultClientDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Riot Games", "Riot Client");

    /// <summary>The Riot Client exe, from the file Riot keeps for other apps.</summary>
    public static string? DefaultClientExe()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games", "RiotClientInstalls.json");
            return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file))?["rc_default"]?.GetValue<string>() is { Length: > 0 } exe ? exe : null;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { return null; }
    }

    string Settings => Path.Combine(clientDataDir, "Data", "RiotGamesPrivateSettings.yaml");

    public override string Source => SourceIds.Riot;
    public override bool IsInstalled => Directory.Exists(Path.Combine(clientDataDir, "Data"));
    protected override IReadOnlyList<string> LauncherProcesses => ["RiotClientServices", "RiotClientUx", "RiotClientUxRender", "RiotClientCrashHandler", "Riot Client"];
    protected override IReadOnlyList<string> GameProcesses => ["VALORANT-Win64-Shipping", "VALORANT", "League of Legends", "LeagueClient", "LeagueClientUx", "LoR"];
    protected override IReadOnlyList<string> SignInPaths =>
    [
        Settings,
        Path.Combine(clientDataDir, "Data", "RiotClientPrivateSettings.yaml"),
        Path.Combine(clientDataDir, "Data", "Cookies"),
        Path.Combine(clientDataDir, "Data", "Sessions"),
        Path.Combine(clientDataDir, "Config", "RiotClientSettings.yaml"),
    ];

    public override void Open()
    {
        if (clientExe is not null && File.Exists(clientExe)) Processes.Start(clientExe);
    }

    /// <summary>The account in the Riot Client's sign-in token: its id ("sub") and Riot ID (name#tag).</summary>
    public static (string Id, string Display)? FromSettings(string yaml)
    {
        var m = System.Text.RegularExpressions.Regex.Match(yaml, @"id_token:\s*""?([A-Za-z0-9_\-]+\.([A-Za-z0-9_\-]+)\.[A-Za-z0-9_\-]*)");
        if (!m.Success) return null;
        try
        {
            var p = m.Groups[2].Value.Replace('-', '+').Replace('_', '/');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=')));
            var root = doc.RootElement;
            if (!root.TryGetProperty("sub", out var sub) || sub.GetString() is not { Length: > 0 } id) return null;
            var name = root.TryGetProperty("acct", out var acct) && acct.TryGetProperty("game_name", out var g) && g.GetString() is { Length: > 0 } gn
                ? gn + (acct.TryGetProperty("tag_line", out var t) && t.GetString() is { Length: > 0 } tag ? "#" + tag : "")
                : "Riot account";
            return (id, name);
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    protected override (string Id, string Display)? ReadActive()
    {
        try { return File.Exists(Settings) ? FromSettings(File.ReadAllText(Settings)) : null; }
        catch (IOException) { return null; }
    }
}

/// <summary>
/// EA app: its "remember me" sign-in is cookie.ini in %LocalAppData%\Electronic Arts\EA Desktop (encrypted by EA).
/// Each account has a user_&lt;id&gt;.ini there; the one written last is the account signed in, unless this app switched since.
/// </summary>
public sealed class EaAccounts(IProcesses processes, ICredentialStore credentials, string dataDir, string? exe, string savedDir)
    : SavedSignInAccounts(processes, credentials, savedDir)
{
    public static string DefaultDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Electronic Arts", "EA Desktop");
    public static string DefaultExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Electronic Arts", "EA Desktop", "EA Desktop", "EADesktop.exe");
    string Cookie => Path.Combine(dataDir, "cookie.ini");
    string Marker => Path.Combine(SavedDir, "signed-in.txt");

    public override string Source => SourceIds.Ea;
    public override bool IsInstalled => Directory.Exists(dataDir);
    // EABackgroundService is a Windows service: it cannot be closed without admin, and does not hold the sign-in.
    protected override IReadOnlyList<string> LauncherProcesses => ["EADesktop", "EACefSubProcess", "EALocalHostSvc"];
    protected override IReadOnlyList<string> SignInPaths => [Cookie];

    public override void Open()
    {
        if (exe is not null && File.Exists(exe)) Processes.Start(exe);
        else Processes.Start("origin2://");
    }

    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    protected override (string Id, string Display)? ReadActive()
    {
        try
        {
            if (!File.Exists(Cookie)) return null;
            string? id = null;
            // After a switch the marker says who, while cookie.ini is still the one this app put there.
            if (File.Exists(Marker) && File.ReadAllText(Marker).Split('|') is [var marked, var hash] && marked.Length > 0 && hash == Hash(File.ReadAllBytes(Cookie)))
                id = marked;
            id ??= new DirectoryInfo(dataDir).GetFiles("user_*.ini").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.Name[5..^4];
            return string.IsNullOrEmpty(id) ? null : (id, "EA account " + id[^4..]);
        }
        catch (IOException) { return null; }
    }

    protected override void SignedInAs(string? id)
    {
        Directory.CreateDirectory(SavedDir);
        File.WriteAllText(Marker, id is not null && File.Exists(Cookie) ? $"{id}|{Hash(File.ReadAllBytes(Cookie))}" : "");
    }
}
