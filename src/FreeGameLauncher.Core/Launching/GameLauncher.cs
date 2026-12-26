using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.Core.Launching;

public enum LaunchState { Checking, SwitchingAccount, WaitingForSignIn, Starting, Running, Finished, Failed, Cancelled }

public enum LaunchProblem { None, Other, FileMissing, NotInstalled, NotTracked, GameRunning, NoSavedLogin, WrongAccount, SteamWontClose }

/// <summary>One step of a launch. Problem says which message the app shows; Stage and Account describe a Steam switch.</summary>
public sealed record LaunchStatus(Game Game, LaunchState State, string Message, string? Advice = null)
{
    public LaunchProblem Problem { get; init; }
    public SwitchStage? Stage { get; init; }
    public string? Account { get; init; }
    public bool IsActive => State is not (LaunchState.Finished or LaunchState.Failed or LaunchState.Cancelled);
}

/// <summary>Questions the launcher may need to ask the user. The app shows dialogs; the CLI asks on the console.</summary>
public interface ILaunchPrompts
{
    /// <summary>Account unknown: which account to use? Null cancels.</summary>
    Task<string?> ChooseAccountAsync(Game game, IReadOnlyList<Account> accounts);
    Task<bool> ConfirmSwitchAsync(Game game, Account target);
    Task<bool> ConfirmForceCloseSteamAsync();
    /// <summary>A Steam game is already running. True means "I closed it, try again".</summary>
    Task<bool> AskCloseRunningGameAsync();
}

public sealed record LaunchTimings
{
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan DetectTimeout { get; init; } = TimeSpan.FromMinutes(3);
    /// <summary>Some games start a small launcher that then exits; only finish after this long with no process.</summary>
    public TimeSpan GoneFor { get; init; } = TimeSpan.FromSeconds(10);
    public SwitchOptions Switch { get; init; } = new();
    /// <summary>Wait after the game ends before switching Steam back.</summary>
    public TimeSpan ReturnDelay { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>How often, and how many times, to ask a just-opened Battle.net again to start the game.</summary>
    public TimeSpan BattleNetRetry { get; init; } = TimeSpan.FromSeconds(10);
    public int BattleNetRetries { get; init; } = 6;
}

/// <summary>Reports at once on the caller's thread; Progress&lt;T&gt; would post later and could arrive after the final status.</summary>
sealed class InlineProgress(Action<SwitchStage> report) : IProgress<SwitchStage>
{
    public void Report(SwitchStage value) => report(value);
}

/// <summary>Starts a game, switching Steam account first if needed, then tracks it until it exits (plan section 8).</summary>
public sealed class GameLauncher(
    LibraryDb db, IProcesses processes, IRegistry registry, Func<AppSettings> settings, Func<SteamInstall> steamFactory,
    ILaunchPrompts prompts, string backupDir, LaunchTimings? timings = null, Accounts.LauncherAccountSet? launcherAccounts = null)
{
    readonly LaunchTimings t = timings ?? new LaunchTimings();
    int busy;
    string? switchingTo;

    public event Action<LaunchStatus>? StatusChanged;
    public LaunchStatus? Current { get; private set; }

    void Report(LaunchStatus s) { Current = s; StatusChanged?.Invoke(s); }

    /// <summary>Runs the whole launch. Never throws for expected failures; they end as a Failed status.</summary>
    public async Task<LaunchStatus> LaunchAsync(Game game, string? accountOverride = null, CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            return new LaunchStatus(game, LaunchState.Failed, $"Already starting {Current?.Game.Title}.", "Wait for it to finish or cancel it.");
        try
        {
            var final = await RunAsync(game, accountOverride, ct);
            Report(final);
            return final;
        }
        catch (OperationCanceledException)
        {
            var s = new LaunchStatus(game, LaunchState.Cancelled, "Cancelled.");
            Report(s);
            return s;
        }
        catch (SwitchException e)
        {
            var s = new LaunchStatus(game, LaunchState.Failed, e.Message, e.Advice) { Problem = ToProblem(e.Problem), Account = switchingTo };
            Report(s);
            return s;
        }
        catch (Exception e)
        {
            var s = new LaunchStatus(game, LaunchState.Failed, $"Could not start {game.Title}: {e.Message}", "Check the game's settings, or open it in its launcher.");
            Report(s);
            return s;
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    async Task<LaunchStatus> RunAsync(Game game, string? accountOverride, CancellationToken ct)
    {
        var s = settings();
        Report(new(game, LaunchState.Checking, "Checking..."));
        if (Check(game) is { } problem) return problem;

        string? playAccount = null, returnTo = null;
        if (game.Source == SourceIds.Steam)
        {
            var steam = steamFactory();
            var switcher = new SteamAccountSwitcher(steam, processes, backupDir);
            playAccount = await ChooseAccountAsync(game, accountOverride);
            if (playAccount is null) return new(game, LaunchState.Cancelled, "Cancelled.");
            var active = steam.ActiveAccountId;
            // Steam closed: switch anyway, or it would start with whatever account it auto-logs in.
            var needSwitch = SteamInstall.ToAccountId(playAccount) != active || processes.List("steam").Count == 0;
            if (needSwitch)
            {
                var target = (await db.GetAccountsAsync(true)).FirstOrDefault(a => a.SourceAccountId == playAccount);
                if (s.AskBeforeSwitch && target is not null && !await prompts.ConfirmSwitchAsync(game, target))
                    return new(game, LaunchState.Cancelled, "Cancelled.");
                if (!await WaitForNoRunningGameAsync(steam, s))
                    return new(game, LaunchState.Failed, "A game is already running.", "Close it first. Switching account restarts Steam, and that could lose your progress.") { Problem = LaunchProblem.GameRunning };
                returnTo = s.ReturnToAccount switch
                {
                    AppSettings.NoReturn or "" => null,
                    AppSettings.ReturnToPrevious => active != 0 ? SteamInstall.ToSteamId64(active) : null,
                    var id => id,
                };
                switchingTo = target?.Name ?? playAccount;
                Report(new(game, LaunchState.SwitchingAccount, $"Switching to {switchingTo}") { Stage = SwitchStage.Checking, Account = switchingTo });
                var name = switchingTo;
                await switcher.SwitchAsync(playAccount, SwitchOptionsFrom(s), new InlineProgress(stage =>
                {
                    if (stage == SwitchStage.FinishSignIn)
                        Report(new(game, LaunchState.WaitingForSignIn, "Finish signing in to Steam",
                            "Steam needs your password or Steam Guard code. The game starts by itself after you sign in.") { Stage = stage, Account = name });
                    else if (stage != SwitchStage.Done)
                        Report(new(game, LaunchState.SwitchingAccount, $"Switching to {name}") { Stage = stage, Account = name });
                }), ct);
                switchingTo = null;
            }
            await db.TouchAccountAsync(SourceIds.Steam, playAccount);
        }
        else if (launcherAccounts?.For(game.Source) is { } other
            && (accountOverride is not null || (await db.GetAccountsAsync()).Count(a => a.Source == game.Source) > 1))
        {
            playAccount = await ChooseAccountAsync(game, accountOverride);
            if (playAccount is null) return new(game, LaunchState.Cancelled, "Cancelled.");
            if (playAccount != other.ActiveId())
            {
                var launcherName = SourceIds.DisplayName(game.Source);
                var target = (await db.GetAccountsAsync(true)).FirstOrDefault(a => a.Source == game.Source && a.SourceAccountId == playAccount);
                if (s.AskBeforeSwitch && target is not null && !await prompts.ConfirmSwitchAsync(game, target))
                    return new(game, LaunchState.Cancelled, "Cancelled.");
                if (await RunningGameFromAsync(game.Source) is { } running)
                    return new(game, LaunchState.Failed, $"{running} is running.", $"Close it first. Switching account closes {launcherName}.") { Problem = LaunchProblem.GameRunning };
                switchingTo = target?.Name ?? playAccount;
                Report(new(game, LaunchState.SwitchingAccount, $"Switching {launcherName} to {switchingTo}") { Stage = SwitchStage.ClosingSteam, Account = switchingTo });
                await other.SwitchAsync(playAccount, openLauncher: false, ct);
                switchingTo = null;
            }
            await db.TouchAccountAsync(game.Source, playAccount);
        }

        Report(new(game, LaunchState.Starting, $"Starting {game.Title}..."));
        var before = (await ListAsync()).Select(p => p.Id).ToHashSet();
        var startedAt = DateTime.UtcNow;
        var coldBattleNet = game.Source == SourceIds.BattleNet && processes.List("Battle.net").Count == 0;
        Start(game);
        if (coldBattleNet && BattleNetSource.ClientExe(registry) is { } bnet) await NudgeBattleNetAsync(game, bnet, ct);

        var final = s.TrackPlaytime ? await TrackAsync(game, playAccount, before, startedAt, s, ct) : new(game, LaunchState.Finished, $"Started {game.Title}.");

        if (returnTo is not null && final.State == LaunchState.Finished && returnTo != playAccount)
        {
            // Not tracked (tracking is off, or the game was not seen): "finished" only means "started". Switching back now
            // would close Steam under the game, so wait until Steam itself says the game ran and ended.
            if (!s.TrackPlaytime || final.Problem == LaunchProblem.NotTracked)
            {
                var steam = steamFactory();
                if (!s.TrackPlaytime)
                    for (var until = DateTime.UtcNow + t.DetectTimeout; steam.RunningAppId == 0 && DateTime.UtcNow < until;) await Task.Delay(t.Poll, ct);
                if (steam.RunningAppId != 0) Report(new(game, LaunchState.Running, $"{game.Title} is running."));
                while (steam.RunningAppId != 0) await Task.Delay(t.Poll, ct);
            }
            await Task.Delay(t.ReturnDelay, ct); // let Steam finish saving to the cloud
            Report(new(game, LaunchState.SwitchingAccount, "Returning Steam to the previous account..."));
            try { await new SteamAccountSwitcher(steamFactory(), processes, backupDir).SwitchAsync(returnTo, SwitchOptionsFrom(s), null, ct); }
            catch (SwitchException e) { return new(game, LaunchState.Finished, $"Finished, but could not switch back: {e.Message}", e.Advice); }
        }
        return final;
    }

    LaunchStatus? Check(Game game)
    {
        if (game.Removed) return new(game, LaunchState.Failed, $"{game.Title} was removed from the library.", "Restore it from the removed games list.");
        if (SourceIds.StartsExe(game.Source))
        {
            if (game.ExePath is null || !File.Exists(game.ExePath))
                return new(game, LaunchState.Failed, $"{game.Title} was not found.", "Its file was moved or deleted.") { Problem = LaunchProblem.FileMissing };
            return null;
        }
        if (!game.Installed) return new(game, LaunchState.Failed, $"{game.Title} is not installed.", $"Install it in {SourceIds.DisplayName(game.Source)}, then sync.") { Problem = LaunchProblem.NotInstalled };
        var launcherOk = game.Source switch
        {
            SourceIds.Steam => steamFactory().IsInstalled,
            SourceIds.Epic => ProtocolRegistered("com.epicgames.launcher"),
            SourceIds.Ubisoft => ProtocolRegistered("uplay"),
            SourceIds.BattleNet => ProtocolRegistered("battlenet"),
            SourceIds.Riot => File.Exists(game.LaunchTarget),
            _ => true,
        };
        return launcherOk ? null : new(game, LaunchState.Failed, $"{SourceIds.DisplayName(game.Source)} is not installed.", $"Install {SourceIds.DisplayName(game.Source)}, or check its folder in Settings.");
    }

    bool ProtocolRegistered(string scheme) =>
        registry.GetValue(Hive.CurrentUser, $@"Software\Classes\{scheme}", "URL Protocol") is not null
        || registry.GetValueAnyView(Hive.LocalMachine, $@"SOFTWARE\Classes\{scheme}", "URL Protocol") is not null;

    async Task<string?> ChooseAccountAsync(Game game, string? accountOverride)
    {
        if (accountOverride is not null) return accountOverride;
        var accounts = (await db.GetAccountsAsync()).Where(a => a.Source == game.Source).ToList();
        if (game.Account is { } saved && (game.Source == SourceIds.Steam || accounts.Any(a => a.SourceAccountId == saved))) return saved;
        // Only one account on this PC: nothing to ask.
        if (accounts.Count == 1) return accounts[0].SourceAccountId;
        var chosen = await prompts.ChooseAccountAsync(game, accounts);
        if (chosen is not null) await db.SetAccountAsync(game.Id, chosen);
        return chosen;
    }

    /// <summary>The title of an installed game from this launcher that is running now, or null. Closing its launcher could stop it.</summary>
    public async Task<string?> RunningGameFromAsync(string source)
    {
        var folders = (await db.GetGamesAsync()).Where(g => g.Source == source && g.Installed && g.InstallPath is { Length: > 3 })
            .Select(g => (g.Title, Folder: Path.TrimEndingDirectorySeparator(g.InstallPath!) + Path.DirectorySeparatorChar)).ToList();
        foreach (var p in await ListAsync())
            if (p.ExePath is { } exe && folders.FirstOrDefault(f => exe.StartsWith(f.Folder, StringComparison.OrdinalIgnoreCase)) is { Title: { } title })
                return title;
        return null;
    }

    /// <summary>False when a Steam game is running and the policy is Block. Never closes the game.</summary>
    async Task<bool> WaitForNoRunningGameAsync(SteamInstall steam, AppSettings s)
    {
        while (steam.RunningAppId != 0)
        {
            if (s.GameAlreadyRunning == AskOrBlock.Block) return false;
            if (!await prompts.AskCloseRunningGameAsync()) throw new OperationCanceledException();
        }
        return true;
    }

    static LaunchProblem ToProblem(SwitchProblem p) => p switch
    {
        SwitchProblem.NoSavedLogin => LaunchProblem.NoSavedLogin,
        SwitchProblem.WrongAccount => LaunchProblem.WrongAccount,
        SwitchProblem.SteamWontClose => LaunchProblem.SteamWontClose,
        _ => LaunchProblem.Other,
    };

    SwitchOptions SwitchOptionsFrom(AppSettings s) => t.Switch with
    {
        SignInTimeout = TimeSpan.FromSeconds(Math.Max(10, s.SignInWait)),
        StartMinimised = s.SteamMinimised,
        ConfirmForceClose = s.ForceCloseSteam == AskOrNever.Never ? null : prompts.ConfirmForceCloseSteamAsync,
    };

    void Start(Game game)
    {
        if (game.Source == SourceIds.Steam && !string.IsNullOrWhiteSpace(game.Arguments) && steamFactory().Exe is { } steamExe)
        {
            // steam:// links cannot carry arguments; -applaunch can.
            processes.Start(steamExe, $"-applaunch {game.SourceId} {game.Arguments}");
            return;
        }
        if (game.Source == SourceIds.BattleNet && BattleNetSource.ClientExe(registry) is { } bnet)
        {
            processes.Start(bnet, BattleNetSource.LaunchArgs(game.SourceId));
            return;
        }
        if (game.Source == SourceIds.Riot)
        {
            processes.Start(game.LaunchTarget, $"{RiotSource.LaunchArgs(game.SourceId)} {game.Arguments}".Trim());
            return;
        }
        var isExe = Path.GetExtension(game.LaunchTarget).ToLowerInvariant() is ".exe" or ".lnk" or ".bat" or ".cmd";
        if (isExe)
            processes.Start(game.LaunchTarget, game.Arguments, game.WorkingDir ?? Path.GetDirectoryName(game.LaunchTarget), game.RunAsAdmin);
        else
            processes.Start(game.LaunchTarget);
    }

    /// <summary>A Battle.net that was closed drops --exec while it signs in, so ask again until the game shows up.</summary>
    async Task NudgeBattleNetAsync(Game game, string exe, CancellationToken ct)
    {
        var folder = GameFolder(game);
        for (var i = 0; i < t.BattleNetRetries; i++)
        {
            await Task.Delay(t.BattleNetRetry, ct);
            if ((await ListAsync()).Any(p => Matches(game, p, folder))) return;
            processes.Start(exe, BattleNetSource.LaunchArgs(game.SourceId));
        }
    }

    /// <summary>Every process, read off the caller's thread: while a game runs this is asked every few seconds, and the caller is the window.</summary>
    Task<IReadOnlyList<ProcessInfo>> ListAsync() => Task.Run(() => processes.List());

    static string? GameFolder(Game game)
    {
        var folder = game.InstallPath ?? (game.ExePath is null ? null : Path.GetDirectoryName(game.ExePath));
        return folder is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
    }

    bool Matches(Game game, ProcessInfo p, string? folder)
    {
        if (!string.IsNullOrWhiteSpace(game.ProcessName))
            return p.Name.Equals(Path.GetFileNameWithoutExtension(game.ProcessName.Trim()), StringComparison.OrdinalIgnoreCase);
        if (folder is null || p.ExePath is null) return false;
        return p.ExePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && ManualGames.IsLikelyGame(p.ExePath);
    }

    async Task<LaunchStatus> TrackAsync(Game game, string? account, HashSet<int> before, DateTime startedAt, AppSettings s, CancellationToken ct)
    {
        var folder = GameFolder(game);

        // Launcher links return at once and give no process: look for a new one inside the install folder.
        var detectUntil = DateTime.UtcNow + t.DetectTimeout;
        List<ProcessInfo> found = [];
        while (DateTime.UtcNow < detectUntil)
        {
            found = (await ListAsync()).Where(p => !before.Contains(p.Id) && Matches(game, p, folder)).ToList();
            if (found.Count > 0) break;
            await Task.Delay(t.Poll, ct);
        }
        if (found.Count == 0)
            return new(game, LaunchState.Finished, $"{game.Title} was started.", "We could not see the game running, so playtime was not counted.") { Problem = LaunchProblem.NotTracked };

        var sessionId = await db.StartSessionAsync(game.Id, account, startedAt);
        Report(new(game, LaunchState.Running, $"{game.Title} is running."));
        var lastSeen = DateTime.UtcNow;
        try
        {
            // Watch only the game's own processes. Every process is listed again only when those have ended:
            // the game may have restarted itself, or handed over to another exe in its folder.
            IReadOnlyList<ProcessInfo> watched = found;
            while (DateTime.UtcNow - lastSeen < t.GoneFor)
            {
                await Task.Delay(t.Poll, ct);
                if (!watched.Any(processes.IsRunning)) watched = (await ListAsync()).Where(p => Matches(game, p, folder)).ToList();
                if (watched.Count > 0) lastSeen = DateTime.UtcNow;
            }
        }
        catch (OperationCanceledException)
        {
            // Cancel while running only stops tracking; the game keeps running.
            await EndAsync(sessionId, startedAt, DateTime.UtcNow, "stopped tracking", s);
            throw;
        }
        await EndAsync(sessionId, startedAt, lastSeen, "ok", s);
        return new(game, LaunchState.Finished, $"{game.Title} finished. Played {Format(lastSeen - startedAt)}.");
    }

    async Task EndAsync(long sessionId, DateTime start, DateTime end, string result, AppSettings s)
    {
        if (end - start < TimeSpan.FromMinutes(s.IgnoreShort)) await db.DeleteSessionAsync(sessionId);
        else await db.EndSessionAsync(sessionId, end, result);
    }

    public static string Format(TimeSpan d) => d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{Math.Max(0, d.Minutes)} min";
}
