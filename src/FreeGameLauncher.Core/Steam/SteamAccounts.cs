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

    /// <summary>App ids each saved account has played, from userdata\&lt;accountId&gt;\config\localconfig.vdf.</summary>
    public static IReadOnlyDictionary<string, HashSet<string>> PlayedApps(string steamPath, IEnumerable<SteamAccount> accounts)
    {
        var result = new Dictionary<string, HashSet<string>>();
        foreach (var a in accounts)
        {
            var file = Path.Combine(steamPath, "userdata", a.AccountId.ToString(), "config", "localconfig.vdf");
            var played = new HashSet<string>();
            try
            {
                if (File.Exists(file))
                {
                    var apps = Vdf.Load(file).Root.Path("Software", "Valve", "Steam", "apps");
                    foreach (var (appId, data) in apps?.Children() ?? [])
                        if (data.Long("LastPlayed") > 0 || data.Long("Playtime") > 0) played.Add(appId);
                }
            }
            catch (Exception) { /* a broken localconfig only loses this hint (rule 3) */ }
            result[a.SteamId64] = played;
        }
        return result;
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
