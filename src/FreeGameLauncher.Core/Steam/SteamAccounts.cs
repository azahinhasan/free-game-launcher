namespace FreeGameLauncher.Core.Steam;

public sealed record SteamAccount(string SteamId64, string AccountName, string PersonaName, long Timestamp, bool AutoLogin)
{
    public uint AccountId => SteamInstall.ToAccountId(SteamId64);
}

/// <summary>Reads the accounts Steam has saved on this PC (config\loginusers.vdf).</summary>
public static class SteamAccounts
{
    public static IReadOnlyList<SteamAccount> Read(string loginUsersFile)
    {
        if (!File.Exists(loginUsersFile)) return [];
        var doc = Vdf.Load(loginUsersFile);
        return doc.Root.Children()
            .Select(u => new SteamAccount(
                u.Key,
                u.Value.Str("AccountName") ?? "",
                u.Value.Str("PersonaName") ?? "",
                u.Value.Long("Timestamp"),
                u.Value.Str("AutoLogin") == "1" || u.Value.Str("AllowAutoLogin") == "1" || u.Value.Str("mostrecent") == "1"))
            .ToList();
    }

    /// <summary>
    /// What each saved account played, from userdata\&lt;accountId&gt;\config\localconfig.vdf:
    /// SteamID64 → app id → (Playtime in minutes, LastPlayed as Unix seconds).
    /// </summary>
    public static IReadOnlyDictionary<string, Dictionary<string, (long Minutes, long LastPlayed)>> PlayStats(string steamPath, IEnumerable<SteamAccount> accounts)
    {
        var result = new Dictionary<string, Dictionary<string, (long, long)>>();
        foreach (var a in accounts)
        {
            var file = Path.Combine(steamPath, "userdata", a.AccountId.ToString(), "config", "localconfig.vdf");
            var played = new Dictionary<string, (long, long)>();
            try
            {
                if (File.Exists(file))
                {
                    var apps = Vdf.Load(file).Root.Path("Software", "Valve", "Steam", "apps");
                    foreach (var (appId, data) in apps?.Children() ?? [])
                        if (data.Long("LastPlayed") is var last && data.Long("Playtime") is var minutes && (last > 0 || minutes > 0))
                            played[appId] = (minutes, last);
                }
            }
            catch (Exception) { /* a broken localconfig only loses this hint (rule 3) */ }
            result[a.SteamId64] = played;
        }
        return result;
    }

    /// <summary>App ids each saved account has played.</summary>
    public static IReadOnlyDictionary<string, HashSet<string>> PlayedApps(string steamPath, IEnumerable<SteamAccount> accounts) =>
        PlayStats(steamPath, accounts).ToDictionary(p => p.Key, p => p.Value.Keys.ToHashSet());

    /// <summary>One game's time over all saved accounts, and its latest play; nulls when none played it.</summary>
    public static (TimeSpan? Playtime, DateTime? LastPlayed) Totals(string appId, IReadOnlyDictionary<string, Dictionary<string, (long Minutes, long LastPlayed)>> stats)
    {
        var rows = stats.Values.Where(s => s.ContainsKey(appId)).Select(s => s[appId]).ToList();
        if (rows.Count == 0) return (null, null);
        var minutes = rows.Sum(r => r.Minutes);
        var last = rows.Max(r => r.LastPlayed);
        return (minutes > 0 ? TimeSpan.FromMinutes(minutes) : null, last > 0 ? DateTimeOffset.FromUnixTimeSeconds(last).UtcDateTime : null);
    }

    /// <summary>
    /// Plan section 5 rules 2 and 3: LastOwner if it is a saved account, else the single saved account that played it.
    /// Rule 1 (user choice) is applied by the caller.
    /// </summary>
    public static string? ResolveOwner(string appId, string? lastOwner, IReadOnlyCollection<SteamAccount> saved,
        IReadOnlyDictionary<string, HashSet<string>> played)
    {
        if (lastOwner is not null && saved.Any(a => a.SteamId64 == lastOwner)) return lastOwner;
        var players = played.Where(p => p.Value.Contains(appId)).Select(p => p.Key).ToList();
        return players.Count == 1 ? players[0] : null;
    }
}
