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
}

/// <summary>The launchers the app can switch accounts in, by source id.</summary>
public sealed class LauncherAccountSet(IReadOnlyList<ILauncherAccounts> launchers)
{
    public IReadOnlyList<ILauncherAccounts> All { get; } = launchers;
    public ILauncherAccounts? For(string source) => All.FirstOrDefault(l => l.Source == source && l.IsInstalled);

    public static LauncherAccountSet ForThisPc(IProcesses processes, string loginsDir) => new(
    [
        new EpicAccounts(processes, new WindowsCredentialStore(), EpicAccounts.DefaultAuthDir, Path.Combine(loginsDir, "epic")),
        new BattleNetAccounts(processes, Sources.BattleNetSource.DefaultConfig, BattleNetAccounts.DefaultCookiesDir),
    ]);

    /// <summary>Closes processes by name and waits until they are gone.</summary>
    internal static async Task CloseAsync(IProcesses processes, string launcher, IReadOnlyList<string> names, CancellationToken ct)
    {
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
        if (openLauncher) processes.Start("battlenet://");
    }
}

/// <summary>
/// The Epic Games launcher (2026) keeps its sign-in in %LocalAppData%\com.epicgames.eglv2\auth and in one Windows credential.
/// Each account's copy of both is saved by this app, encrypted for this Windows user, and put back to switch.
/// </summary>
public sealed class EpicAccounts(IProcesses processes, ICredentialStore credentials, string authDir, string savedDir) : ILauncherAccounts
{
    public static string DefaultAuthDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2", "auth");
    public const string CredentialTarget = "credentials.com.epicgames.eglv2.prod";
    static readonly string[] Processes = ["EpicGamesLauncher", "EpicWebHelper"];

    public string Source => SourceIds.Epic;
    public bool IsInstalled => Directory.Exists(authDir);

    sealed record Snapshot(string Id, string Display, Dictionary<string, byte[]> Files, StoredCredential? Credential);

    /// <summary>The signed-in account id, from Epic's own encrypted access token; null when signed out.</summary>
    public string? ActiveId()
    {
        var file = Path.Combine(authDir, "access-token-prod.dpapi");
        try
        {
            if (!File.Exists(file) || Dpapi.Unprotect(File.ReadAllBytes(file)) is not { } plain) return null;
            using var doc = JsonDocument.Parse(plain);
            return doc.RootElement.TryGetProperty("account_id", out var id) && id.GetString() is { Length: > 0 } s ? s : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    string ActiveDisplay()
    {
        try
        {
            var file = Path.Combine(authDir, "auth.json");
            return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file))?["prod"]?["account_info"]?["display_name"]?.GetValue<string>() is { Length: > 0 } n ? n : "Epic account";
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { return "Epic account"; }
    }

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
        if (ActiveId() is { } active) list[active] = new LauncherAccount(active, ActiveDisplay(), ActiveDisplay());
        return list.Values.ToList();
    }

    /// <summary>Saves the signed-in account's sign-in. Epic must be closed, or it could change it afterwards.</summary>
    void SaveActive()
    {
        if (ActiveId() is not { } id) return;
        var files = Directory.GetFiles(authDir).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
        var snap = new Snapshot(id, ActiveDisplay(), files, credentials.Read(CredentialTarget));
        Directory.CreateDirectory(savedDir);
        var file = SavedFile(id);
        File.WriteAllBytes(file + ".tmp", Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(snap)));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    void PutInPlace(Snapshot? snap)
    {
        foreach (var f in Directory.GetFiles(authDir)) File.Delete(f);
        if (snap is null) { credentials.Delete(CredentialTarget); return; }
        foreach (var (name, bytes) in snap.Files) File.WriteAllBytes(Path.Combine(authDir, Path.GetFileName(name)), bytes);
        if (snap.Credential is { } c) credentials.Write(CredentialTarget, c);
        else credentials.Delete(CredentialTarget);
    }

    public async Task SwitchAsync(string id, bool openLauncher, CancellationToken ct = default)
    {
        await LauncherAccountSet.CloseAsync(processes, "Epic Games Launcher", Processes, ct);
        var current = ActiveId();
        if (current != id)
        {
            var target = Load(SavedFile(id))
                ?? throw new SwitchException("This account has no saved sign-in yet.", "Use Add Epic account in Settings and sign in to it once.", SwitchProblem.NoSavedLogin);
            SaveActive();
            var back = current is null ? null : Load(SavedFile(current));
            try
            {
                PutInPlace(target);
                if (ActiveId() != id) throw new SwitchException("Epic did not take the saved sign-in.", "Sign in to the account again with Add Epic account in Settings.", SwitchProblem.WrongAccount);
            }
            catch
            {
                // Leave Epic signed in as before rather than half switched.
                PutInPlace(back);
                throw;
            }
        }
        if (openLauncher) processes.Start("com.epicgames.launcher://store");
    }

    /// <summary>Saves the signed-in account, then signs Epic out and opens it, so another account can sign in and be saved.</summary>
    public async Task AddAccountAsync(CancellationToken ct = default)
    {
        await LauncherAccountSet.CloseAsync(processes, "Epic Games Launcher", Processes, ct);
        SaveActive();
        PutInPlace(null);
        processes.Start("com.epicgames.launcher://store");
    }

    /// <summary>Deletes this app's saved sign-in for the account. Epic itself is not changed.</summary>
    public void Forget(string id)
    {
        var f = SavedFile(id);
        if (File.Exists(f)) File.Delete(f);
    }
}
