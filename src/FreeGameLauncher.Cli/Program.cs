using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Steam;

var registry = new WindowsRegistry();
var steam = new SteamInstall(registry);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

try
{
    return args switch
    {
        ["doctor"] => Doctor(),
        ["scan", "steam"] => await ScanSteam(),
        ["accounts"] => Accounts(),
        _ => Usage(args.Length == 0),
    };
}
catch (Exception e)
{
    Console.Error.WriteLine($"Error: {e.Message}");
    return 1;
}

int Usage(bool ok)
{
    Console.WriteLine("""
        Usage: fgl <command>
          doctor        check Steam and the registry
          scan steam    list installed Steam games
          accounts      list saved Steam accounts
        """);
    return ok ? 0 : 1;
}

int Doctor()
{
    Console.WriteLine($"Data folder:     {AppPaths.DataDir}");
    Console.WriteLine($"Steam installed: {steam.IsInstalled}  ({steam.Path ?? "not found"})");
    if (!steam.IsInstalled) return 1;
    Console.WriteLine($"Active account:  {(steam.ActiveAccountId == 0 ? "none" : SteamInstall.ToSteamId64(steam.ActiveAccountId))}");
    Console.WriteLine($"Running app:     {(steam.RunningAppId == 0 ? "none" : steam.RunningAppId.ToString())}");
    Console.WriteLine($"Auto-login user: {steam.AutoLoginUser ?? "none"}");
    Console.WriteLine("Libraries:");
    foreach (var lib in new SteamSource(steam).LibraryFolders())
        Console.WriteLine($"  {(Directory.Exists(lib) ? "ok     " : "MISSING")} {lib}");
    return 0;
}

int Accounts()
{
    var active = steam.ActiveAccountId;
    foreach (var a in SteamAccounts.Read(steam.LoginUsersFile).OrderByDescending(a => a.Timestamp))
        Console.WriteLine($"{(a.AccountId == active ? "*" : " ")} {a.SteamId64}  {a.AccountName,-24} {a.PersonaName,-24} autologin={(a.AutoLogin ? 1 : 0)}");
    return 0;
}

async Task<int> ScanSteam()
{
    var r = await new SteamSource(steam).ScanAsync(cts.Token);
    var names = SteamAccounts.Read(steam.LoginUsersFile).ToDictionary(a => a.SteamId64, a => a.AccountName);
    foreach (var g in r.Games.OrderBy(g => g.Title))
        Console.WriteLine($"{g.SourceId,-9} {g.Title,-45} {g.SizeBytes / 1_073_741_824.0,7:0.0} GB  {(g.DetectedAccount is { } id ? names.GetValueOrDefault(id, id) : "account unknown")}");
    foreach (var w in r.Warnings) Console.WriteLine($"warning: {w}");
    Console.WriteLine($"{r.Games.Count} games, completed={r.Completed}");
    return r.Completed ? 0 : 2;
}
