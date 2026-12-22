using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Core.Steam;

/// <summary>Where Steam lives and what its registry says right now. Read-only.</summary>
public sealed class SteamInstall(IRegistry registry, string? customPath = null)
{
    public const string RegKey = @"Software\Valve\Steam";
    public const string ActiveProcessKey = RegKey + @"\ActiveProcess";
    const ulong SteamId64Base = 76561197960265728;

    public IRegistry Registry => registry;

    public string? Path
    {
        get
        {
            var p = customPath ?? registry.GetValue(Hive.CurrentUser, RegKey, "SteamPath") as string;
            return string.IsNullOrWhiteSpace(p) ? null : System.IO.Path.GetFullPath(p.Replace('/', '\\'));
        }
    }

    public string? Exe => Path is { } p ? System.IO.Path.Combine(p, "steam.exe") : null;
    public bool IsInstalled => Exe is { } e && File.Exists(e);
    public string LoginUsersFile => System.IO.Path.Combine(Path ?? "", "config", "loginusers.vdf");

    /// <summary>32-bit account id of the signed-in account, or 0 (FINDINGS: ActiveProcess\ActiveUser).</summary>
    public uint ActiveAccountId => ToUInt(registry.GetValue(Hive.CurrentUser, ActiveProcessKey, "ActiveUser"));

    /// <summary>The running game, or 0 (FINDINGS: a value on the Steam key itself, not a subkey).</summary>
    public uint RunningAppId => ToUInt(registry.GetValue(Hive.CurrentUser, RegKey, "RunningAppID"));

    public string? AutoLoginUser => registry.GetValue(Hive.CurrentUser, RegKey, "AutoLoginUser") as string;

    public static uint ToAccountId(string steamId64) =>
        ulong.TryParse(steamId64, out var id) && id > SteamId64Base ? (uint)(id - SteamId64Base) : 0;

    public static string ToSteamId64(uint accountId) => (SteamId64Base + accountId).ToString();

    /// <summary>Local cover from Steam's cache. Newer Steam: librarycache\&lt;appid&gt;\...\library_600x900.jpg.</summary>
    public string? CoverPath(string appId) => CachedImage(appId, "library_600x900.jpg");

    /// <summary>The wide picture Steam shows at the top of a game's page (verified on a real PC: librarycache\&lt;appid&gt;\library_hero.jpg).</summary>
    public string? HeroPath(string appId) => CachedImage(appId, "library_hero.jpg");

    string? CachedImage(string appId, string file)
    {
        if (Path is null) return null;
        var cache = System.IO.Path.Combine(Path, "appcache", "librarycache");
        var old = System.IO.Path.Combine(cache, $"{appId}_{file}");
        if (File.Exists(old)) return old;
        var dir = System.IO.Path.Combine(cache, appId);
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, file, SearchOption.AllDirectories).FirstOrDefault();
    }

    static uint ToUInt(object? v) => v switch { int i => unchecked((uint)i), long l => (uint)l, _ => 0 };
}
