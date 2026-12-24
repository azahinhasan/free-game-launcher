using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Core.Sources;

/// <summary>
/// Launchers whose game lists are private or encrypted (Battle.net protobuf, EA app encrypted files, Riot) but which
/// register every installed game in Windows' Uninstall keys. Each one reads its own entries from there.
/// </summary>
public abstract class UninstallKeySource(IRegistry registry, string? launcherDir) : IGameSource
{
    public abstract string Id { get; }
    /// <summary>The launcher folder the user chose in Settings, or null to find it automatically.</summary>
    protected string? LauncherDir => launcherDir;
    protected abstract bool IsLauncher(UninstallEntry e);
    /// <summary>The game for an entry, or null when the entry is not a game of this launcher.</summary>
    protected abstract ScannedGame? ToGame(UninstallEntry e);

    public Task<SourceStatus> DetectAsync(CancellationToken ct)
    {
        // A folder the user chose wins over the registry, e.g. for a launcher that was moved.
        if (launcherDir is { } d) return Task.FromResult(new SourceStatus(Directory.Exists(d), d));
        var launcher = UninstallEntries.Read(registry).FirstOrDefault(IsLauncher);
        return Task.FromResult(new SourceStatus(launcher is not null, launcher?.Dir));
    }

    public Task<ScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        var games = new List<ScannedGame>();
        var warnings = new List<string>();
        var completed = true;
        foreach (var e in UninstallEntries.Read(registry))
            if (!IsLauncher(e) && ToGame(e) is { } g)
                UninstallEntries.AddIfPresent(games, warnings, ref completed, g.InstallPath, g.Title, () => g);
        return new ScanResult(games, warnings, completed);
    }, ct);
}

/// <summary>
/// Battle.net: each game's uninstall command names it with --uid=; games start with Battle.net.exe --exec="launch code".
/// Its Battle.net.config keeps when each game was last played (no playtime).
/// </summary>
public sealed class BattleNetSource(IRegistry registry, string? launcherDir = null, string? configFile = null) : UninstallKeySource(registry, launcherDir)
{
    public static string DefaultConfig => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Battle.net", "Battle.net.config");
    Dictionary<string, DateTime>? lastPlayed;

    /// <summary>uid → last played, from Games.&lt;uid&gt;.LastPlayed (Unix seconds as text). Missing or odd file gives nothing.</summary>
    public static Dictionary<string, DateTime> ReadLastPlayed(string? file)
    {
        var result = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (file is null || !File.Exists(file) || System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))?["Games"] is not System.Text.Json.Nodes.JsonObject games) return result;
            foreach (var (uid, g) in games)
                if (g?["LastPlayed"]?.GetValue<string>() is { } s && long.TryParse(s, out var t) && t > 0)
                    result[uid] = DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException or UnauthorizedAccessException) { }
        return result;
    }

    // Battle.net's product code: most newer games use their uid in capitals (auks AUKS, odin ODIN, nina NINA); these differ.
    static readonly Dictionary<string, string> LaunchCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["prometheus"] = "Pro", ["wow"] = "WoW", ["wow_classic"] = "WoWC", ["hs_beta"] = "WTCG", ["heroes"] = "Hero",
        ["s1"] = "S1", ["s2"] = "S2", ["diablo3"] = "D3", ["fenris"] = "Fen", ["osi"] = "OSI", ["w3"] = "W3",
        ["pinta"] = "PNTA", ["viper"] = "VIPR", ["lazarus"] = "LAZR",
    };

    public override string Id => SourceIds.BattleNet;
    protected override bool IsLauncher(UninstallEntry e) => IsBlizzard(e) && e.Arg("uid") is "battle.net";
    static bool IsBlizzard(UninstallEntry e) => e.Uninstall.Contains("Blizzard Uninstaller", StringComparison.OrdinalIgnoreCase);

    public static string LaunchCode(string uid) => LaunchCodes.GetValueOrDefault(uid, uid.ToUpperInvariant());

    /// <summary>Battle.net.exe from its own uninstall entry, or null. battlenet:// links only open the game's page; this exe can start it.</summary>
    public static string? ClientExe(IRegistry registry) =>
        UninstallEntries.Read(registry).FirstOrDefault(e => IsBlizzard(e) && e.Arg("uid") is "battle.net")?.Dir is { } d
        && Path.Combine(d, "Battle.net.exe") is var exe && File.Exists(exe) ? exe : null;

    /// <summary>Arguments that make Battle.net start the game instead of only showing it.</summary>
    public static string LaunchArgs(string uid) => $"--exec=\"launch {LaunchCode(uid)}\"";

    protected override ScannedGame? ToGame(UninstallEntry e) =>
        IsBlizzard(e) && e.Arg("uid") is { } uid
            ? new ScannedGame(Id, uid, e.Name, e.Dir, e.IconExe, $"battlenet://{LaunchCode(uid)}", null,
                LastPlayed: (lastPlayed ??= ReadLastPlayed(configFile)).TryGetValue(uid, out var at) ? at : (DateTime?)null)
            : null;
}

/// <summary>EA app: games installed by EA's installer register a Cleanup.exe uninstaller; they start from their own exe.</summary>
public sealed class EaSource(IRegistry registry, string? launcherDir = null) : UninstallKeySource(registry, launcherDir)
{
    public override string Id => SourceIds.Ea;
    protected override bool IsLauncher(UninstallEntry e) => e.Name.Equals("EA app", StringComparison.OrdinalIgnoreCase);

    protected override ScannedGame? ToGame(UninstallEntry e) =>
        e.Uninstall.Contains(@"\EAInstaller\", StringComparison.OrdinalIgnoreCase) && e.IconExe is { } exe
            ? new ScannedGame(Id, e.Key, e.Name, e.Dir, exe, exe, null)
            : null;
}

/// <summary>Riot Client: games start with RiotClientServices.exe --launch-product=x --launch-patchline=y.</summary>
public sealed class RiotSource(IRegistry registry, string? launcherDir = null) : UninstallKeySource(registry, launcherDir)
{
    public override string Id => SourceIds.Riot;
    protected override bool IsLauncher(UninstallEntry e) => IsRiot(e) && e.Arg("uninstall-product") is "Riot_Client";
    static bool IsRiot(UninstallEntry e) => e.Uninstall.Contains("RiotClientServices.exe", StringComparison.OrdinalIgnoreCase);

    protected override ScannedGame? ToGame(UninstallEntry e)
    {
        if (!IsRiot(e) || e.Arg("uninstall-product") is not { } product) return null;
        var client = e.Uninstall.StartsWith('"') ? e.Uninstall[1..e.Uninstall.IndexOf('"', 1)] : e.Uninstall.Split(' ')[0];
        if (LauncherDir is { } d && Path.Combine(d, "RiotClientServices.exe") is var chosen && File.Exists(chosen)) client = chosen;
        // SourceId "product.patchline" carries both launch arguments.
        return new ScannedGame(Id, $"{product}.{e.Arg("uninstall-patchline") ?? "live"}", e.Name, e.Dir, null, client, null);
    }

    public static string LaunchArgs(string sourceId) =>
        sourceId.Split('.', 2) is [var product, var line] ? $"--launch-product={product} --launch-patchline={line}" : $"--launch-product={sourceId}";
}
