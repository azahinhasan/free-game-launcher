using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Launching;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Sync;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Core.Deals;

var registry = new WindowsRegistry();
var processes = new WindowsProcesses();
var settingsStore = new FreeGameLauncher.Core.Settings.SettingsStore(AppPaths.Settings);
var settings = settingsStore.Load();
var steam = new SteamInstall(registry, settings.SourcePath(SourceIds.Steam));
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

try
{
    return args switch
    {
        ["doctor"] => Doctor(),
        ["scan", "steam"] => await ScanSteam(),
        ["scan", var source] => await Scan(source),
        ["accounts"] => Accounts(),
        ["switch", var account] => await Switch(account),
        ["play", var appId] => await Play(appId, null),
        ["play", var appId, var account] => await Play(appId, account),
        ["sync"] => await Sync(),
        ["list"] => await List(false),
        ["list", "--all"] => await List(true),
        ["deals", "check"] => await DealsCheck(null),
        ["deals", "check", "--save", var folder] => await DealsCheck(folder),
        ["deals", "free"] => await DealsFree(),
        ["deals", "sales"] => await DealsSales(),
        _ => Usage(args.Length == 0),
    };
}
catch (SwitchException e)
{
    Console.Error.WriteLine($"Failed: {e.Message}\nNext: {e.Advice}");
    return 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 1;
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
          doctor                     check Steam and the registry
          scan steam                 list installed Steam games
          scan <launcher>            list what one launcher finds, without changing the library
                                     (epic, ubisoft, gog, battlenet, ea, riot, folder)
          accounts                   list saved Steam accounts
          switch <account>           switch Steam to an account (login name, display name or SteamID64)
          play <appid> [account]     start a Steam game, switching account first if needed
          sync                       scan all launchers and update the library
          list [--all]               list the library (--all includes hidden, removed, not installed)
          deals check [--save <dir>] call each deals source once (--save keeps the replies)
          deals free                 update and list free games, now and soon (Epic Games, GamerPower)
          deals sales                update and list store sales, on now and coming up (sales.json)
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

async Task<int> Scan(string id)
{
    var source = new SyncEngine(LibraryDb.Open(AppPaths.Database), registry, () => settings).AllSources().FirstOrDefault(s => s.Id == id)
        ?? throw new ArgumentException($"Unknown launcher \"{id}\".");
    var status = await source.DetectAsync(cts.Token);
    Console.WriteLine($"{SourceIds.DisplayName(id)}: {(status.Installed ? "found" : "not found")} {status.InstallPath}");
    var r = await source.ScanAsync(cts.Token);
    foreach (var g in r.Games.OrderBy(g => g.Title))
        Console.WriteLine($"{g.Title,-40} {g.LaunchTarget}");
    foreach (var w in r.Warnings) Console.WriteLine($"warning: {w}");
    Console.WriteLine($"{r.Games.Count} games, completed={r.Completed}");
    return r.Completed ? 0 : 2;
}

SteamAccount FindAccount(string text) =>
    SteamAccounts.Read(steam.LoginUsersFile).FirstOrDefault(a =>
        a.SteamId64 == text || a.AccountName.Equals(text, StringComparison.OrdinalIgnoreCase) || a.PersonaName.Equals(text, StringComparison.OrdinalIgnoreCase))
    ?? throw new SwitchException($"No saved Steam account matches \"{text}\".", "Run \"fgl accounts\" to see the saved accounts.");

async Task SwitchTo(SteamAccount account)
{
    var switcher = new SteamAccountSwitcher(steam, processes, AppPaths.Backups);
    var options = new SwitchOptions
    {
        ConfirmForceClose = () =>
        {
            Console.Write("Steam did not close in 30 seconds. Force it to close? [y/N] ");
            return Task.FromResult(Console.ReadLine()?.Trim().ToLowerInvariant() == "y");
        },
    };
    var progress = new Progress<SwitchStage>(s => Console.WriteLine(s switch
    {
        SwitchStage.ClosingSteam => "Closing Steam...",
        SwitchStage.EditingLogin => "Updating Steam login...",
        SwitchStage.StartingSteam => "Starting Steam...",
        SwitchStage.WaitingForSignIn => $"Waiting for {account.AccountName} to sign in...",
        SwitchStage.FinishSignIn => "Finish signing in to Steam (password or Steam Guard). Press Ctrl+C to cancel.",
        SwitchStage.Done => $"Signed in as {account.AccountName}.",
        _ => "Checking...",
    }));
    await switcher.SwitchAsync(account.SteamId64, options, progress, cts.Token);
}

async Task<int> Switch(string text)
{
    await SwitchTo(FindAccount(text));
    return 0;
}

async Task<int> Play(string appId, string? accountText)
{
    var db = LibraryDb.Open(AppPaths.Database);
    var game = (await db.GetGamesAsync(cts.Token)).FirstOrDefault(g => g.Source == SourceIds.Steam && g.SourceId == appId)
        ?? throw new SwitchException($"Steam game {appId} is not in the library.", "Run \"fgl sync\", then try again.");
    var account = accountText is null ? null : FindAccount(accountText).SteamId64;
    var launcher = new GameLauncher(db, processes, registry, () => settings, () => steam, new ConsolePrompts(), AppPaths.Backups);
    launcher.StatusChanged += s => Console.WriteLine(s.Advice is null ? s.Message : $"{s.Message}\n  {s.Advice}");
    var result = await launcher.LaunchAsync(game, account, cts.Token);
    return result.State == LaunchState.Finished ? 0 : 1;
}


async Task<int> Sync()
{
    var db = LibraryDb.Open(AppPaths.Database);
    var summary = await new SyncEngine(db, registry, () => settings).SyncAsync(ct: cts.Token);
    settingsStore.Save(settings); // per-source last sync result
    foreach (var w in summary.Warnings) Console.WriteLine($"warning: {w}");
    Console.WriteLine(summary);
    return 0;
}

async Task<int> DealsCheck(string? saveTo)
{
    var failed = 0;
    Console.WriteLine($"{"Source",-28} {"Status",-6} {"Bytes",8} {"Items",6}");
    foreach (var (name, url, file, count) in DealsHttp.Checks(DealsHttp.WindowsCountry))
    {
        try
        {
            using var reply = await DealsHttp.Client.GetAsync(url, cts.Token);
            var body = await reply.Content.ReadAsStringAsync(cts.Token);
            int? items = null;
            try { using var doc = System.Text.Json.JsonDocument.Parse(body); items = count(doc.RootElement); } catch (Exception) { failed++; }
            Console.WriteLine($"{name,-28} {(int)reply.StatusCode,-6} {body.Length,8} {(items?.ToString() ?? "bad"),6}");
            if (saveTo is not null) { Directory.CreateDirectory(saveTo); await File.WriteAllTextAsync(Path.Combine(saveTo, file), body, cts.Token); }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cts.IsCancellationRequested)
        {
            failed++;
            Console.WriteLine($"{name,-28} failed: {e.Message}");
        }
    }
    return failed == 0 ? 0 : 2;
}

async Task<int> DealsFree()
{
    var saved = await new DealsService(AppPaths.DataDir, DealsHttp.Client).RefreshFreeGamesAsync(cts.Token);
    foreach (var (id, s) in saved.Where(s => s.Key != SaleCalendarSource.Id))
        Console.WriteLine(s.Error is null ? $"{id}: updated" : $"{id}: could not update ({s.Error}), showing results from {Local(s.UpdatedAt)}");
    var now = DateTimeOffset.UtcNow;
    var games = DealsService.FreeGames(saved, now);
    foreach (var (heading, list, when) in new[]
    {
        ("Free to keep now", games.Where(g => g.IsNow(now)), (Func<GameOffer, string>)(g => g.EndsAt is null ? "end date not given" : $"until {Local(g.EndsAt)}")),
        ("Free soon", games.Where(g => g.IsSoon(now)), g => $"from {Local(g.StartsAt)}"),
    })
    {
        Console.WriteLine($"\n{heading}");
        foreach (var g in list)
            Console.WriteLine($"  {SourceIds.DisplayName(g.Store),-16} {g.Title,-40} {(g.OldPrice is { } p ? $"{p:0.00} {g.Currency}" : ""),-10} {when(g),-28} {g.OpenUrl}");
    }
    Console.WriteLine($"\nFree game data from GamerPower: {GamerPowerSource.Website}");
    return saved.Values.Any(s => s.Error is not null) ? 2 : 0;
}

async Task<int> DealsSales()
{
    var deals = new DealsService(AppPaths.DataDir, DealsHttp.Client);
    var calendar = await deals.RefreshSalesAsync(cts.Token);
    if (deals.Load().GetValueOrDefault(SaleCalendarSource.Id)?.Error is { } error) Console.WriteLine($"Could not download sales.json ({error}), using the saved copy.");
    var (now, zone) = (DateTimeOffset.UtcNow, TimeZoneInfo.Local);
    if (calendar.IsOld(now)) Console.WriteLine($"Sale dates last checked on {calendar.Updated:MMM d, yyyy}.");
    string Range(SaleEvent s) => $"{(s.StartUtc is { } a ? Local(a) : s.Start?.ToString("MMM d") ?? "?")} – {(s.EndUtc is { } b ? Local(b) : s.End?.ToString("MMM d") ?? "end not given")}";
    Console.WriteLine("Sales on now");
    foreach (var s in calendar.Sales.Where(s => s.Kind == "sale" && s.IsRunning(now, zone)).OrderBy(s => s.EndUtc?.UtcDateTime.Date ?? s.End?.ToDateTime(TimeOnly.MinValue)))
        Console.WriteLine($"  {SourceIds.DisplayName(s.Store),-16} {s.Name,-34} {Range(s),-34} {s.Status,-10} {s.Url}");
    Console.WriteLine("\nComing up");
    foreach (var s in calendar.Sales.Where(s => !s.HasStarted(now, zone)).OrderBy(s => s.StartUtc?.UtcDateTime.Date ?? s.Start?.ToDateTime(TimeOnly.MinValue)))
        Console.WriteLine($"  {SourceIds.DisplayName(s.Store),-16} {s.Name,-34} {Range(s),-34} {s.Status,-10} {s.Url}");
    return 0;
}

static string Local(DateTimeOffset? t) => t is { } v ? v.ToLocalTime().ToString("ddd MMM d, HH:mm") : "never";

async Task<int> List(bool all)
{
    var db = LibraryDb.Open(AppPaths.Database);
    var accounts = (await db.GetAccountsAsync(true)).ToDictionary(a => a.SourceAccountId, a => a.Name);
    foreach (var g in (await db.GetGamesAsync(cts.Token)).Where(g => all || (g.Installed && !g.Hidden && !g.Removed)).OrderBy(g => g.Title))
    {
        var flags = string.Join(",", new[] { g.Favourite ? "fav" : null, g.Hidden ? "hidden" : null, g.Removed ? "removed" : null,
            g.IsNew ? "new" : null, g.FileMissing ? "file missing" : !g.Installed ? "not installed" : null }.OfType<string>());
        var account = g.Account is { } a ? accounts.GetValueOrDefault(a, a) : g.Source == SourceIds.Steam ? "account unknown" : "";
        Console.WriteLine($"{g.Id,4} {SourceIds.DisplayName(g.Source),-16} {g.Title,-42} {account,-20} {g.Playtime.TotalHours,6:0.0}h {flags}");
    }
    return 0;
}
