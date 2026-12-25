using FreeGameLauncher.Core.Platform;
using Microsoft.Win32;

namespace FreeGameLauncher.Core.Steam;

public enum SwitchStage { Checking, ClosingSteam, EditingLogin, StartingSteam, WaitingForSignIn, FinishSignIn, Done }

/// <summary>A switch failure the user can act on: Message says what failed, Advice what to do next.</summary>
public sealed class SwitchException(string message, string advice, SwitchProblem problem = SwitchProblem.Other) : Exception(message)
{
    public string Advice { get; } = advice;
    public SwitchProblem Problem { get; } = problem;
}

public enum SwitchProblem { Other, NoSavedLogin, WrongAccount, SteamWontClose }

public sealed record SwitchOptions
{
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan SignInTimeout { get; init; } = TimeSpan.FromSeconds(90);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    public bool StartMinimised { get; init; } = true;
    /// <summary>Asked when Steam will not exit by itself. Null means never force it.</summary>
    public Func<Task<bool>>? ConfirmForceClose { get; init; }
}

/// <summary>
/// Switches the signed-in Steam account by editing loginusers.vdf while Steam is closed (plan section 7).
/// Everything Valve might change is kept in this one class.
/// </summary>
public sealed class SteamAccountSwitcher(SteamInstall steam, IProcesses processes, string backupDir)
{
    const int BackupsToKeep = 5;

    public async Task SwitchAsync(string targetSteamId64, SwitchOptions opt, IProgress<SwitchStage>? progress, CancellationToken ct)
    {
        progress?.Report(SwitchStage.Checking);
        if (!steam.IsInstalled) throw new SwitchException("Steam is not installed.", "Install Steam, or set its folder in Settings.");
        var targetId = SteamInstall.ToAccountId(targetSteamId64);
        var steamRunning = SteamProcesses().Count > 0;

        // 1. Already signed in as the target.
        if (steamRunning && steam.ActiveAccountId == targetId) { progress?.Report(SwitchStage.Done); return; }

        // 2. Never close a game without permission.
        if (steamRunning && steam.RunningAppId != 0)
            throw new SwitchException("A Steam game is running.", "Close the game, then try again.");

        // 3. Target must be saved on this PC.
        var target = SteamAccounts.Read(steam.LoginUsersFile).FirstOrDefault(a => a.SteamId64 == targetSteamId64)
            ?? throw new SwitchException("This Steam account is not saved on this PC.",
                "In Steam use Change Account (not Sign out), sign in with \"Remember password\" on, then try again.", SwitchProblem.NoSavedLogin);

        if (SteamProcesses().Any(p => p.ExePath is null || p.Protected))
            throw new SwitchException("Steam is running as administrator, so Free Game Launcher cannot control it.",
                "Exit Steam and start it normally (not as administrator), then try again.");

        // 4-5. Close Steam.
        if (steamRunning) await CloseSteamAsync(opt, progress, ct);

        // 6-7. Back up and edit loginusers.vdf, only now that Steam has exited.
        progress?.Report(SwitchStage.EditingLogin);
        var backup = Backup();
        try
        {
            EditLoginUsers(steam.LoginUsersFile, targetSteamId64);
            // 8. Registry auto-login.
            steam.Registry.SetValue(Hive.CurrentUser, SteamInstall.RegKey, "AutoLoginUser", target.AccountName, RegistryValueKind.String);
            steam.Registry.SetValue(Hive.CurrentUser, SteamInstall.RegKey, "RememberPassword", 1, RegistryValueKind.DWord);
        }
        catch (Exception e) when (e is not SwitchException)
        {
            if (backup is not null) File.Copy(backup, steam.LoginUsersFile, overwrite: true);
            StartSteam(opt);
            throw new SwitchException($"Could not change the Steam login file: {e.Message}", "Steam was restored and started as before. Try again, or switch inside Steam.");
        }

        progress?.Report(SwitchStage.StartingSteam);
        StartSteam(opt);

        // 9. Wait for the target account. After the timeout keep waiting: the user may be typing a Steam Guard code.
        progress?.Report(SwitchStage.WaitingForSignIn);
        var deadline = DateTime.UtcNow + opt.SignInTimeout;
        var askedToFinish = false;
        while (steam.ActiveAccountId != targetId)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
            {
                var active = steam.ActiveAccountId;
                if (active != 0)
                    throw new SwitchException($"Steam signed in to a different account ({SteamInstall.ToSteamId64(active)}).",
                        "Make sure \"Ask which account to use on startup\" is off in Steam, then try again.", SwitchProblem.WrongAccount);
                if (!askedToFinish) { progress?.Report(SwitchStage.FinishSignIn); askedToFinish = true; }
            }
            await Task.Delay(opt.PollInterval, ct);
        }
        progress?.Report(SwitchStage.Done);
    }

    IReadOnlyList<ProcessInfo> SteamProcesses() => processes.List("steam");

    async Task CloseSteamAsync(SwitchOptions opt, IProgress<SwitchStage>? progress, CancellationToken ct)
    {
        progress?.Report(SwitchStage.ClosingSteam);
        processes.Start(steam.Exe!, "-shutdown");
        while (true)
        {
            var deadline = DateTime.UtcNow + opt.ShutdownTimeout;
            while (SteamProcesses().Count > 0 && DateTime.UtcNow < deadline)
                await Task.Delay(opt.PollInterval, ct);
            if (SteamProcesses().Count == 0) return;

            // It may still be finishing a cloud save; only force it with permission. "No" means wait longer.
            if (opt.ConfirmForceClose is null)
                throw new SwitchException("Steam did not close.", "Close Steam yourself, then try again.", SwitchProblem.SteamWontClose);
            if (await opt.ConfirmForceClose()) break;
        }
        foreach (var p in SteamProcesses()) processes.Kill(p.Id);
        await Task.Delay(opt.PollInterval, ct);
        if (SteamProcesses().Count > 0) throw new SwitchException("Steam could not be closed.", "Close Steam from the tray icon, then try again.");
    }

    void StartSteam(SwitchOptions opt) => processes.Start(steam.Exe!, opt.StartMinimised ? "-silent" : null);

    string? Backup()
    {
        if (!File.Exists(steam.LoginUsersFile)) return null;
        Directory.CreateDirectory(backupDir);
        var path = Path.Combine(backupDir, $"loginusers-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.vdf");
        File.Copy(steam.LoginUsersFile, path);
        foreach (var old in Directory.GetFiles(backupDir, "loginusers-*.vdf").Order().Reverse().Skip(BackupsToKeep))
            File.Delete(old);
        return path;
    }

    /// <summary>Marks the target as the auto-login account. Keeps every other key. Writes a temp file, checks it, then replaces.</summary>
    public static void EditLoginUsers(string file, string targetSteamId64)
    {
        var doc = Vdf.Load(file);
        var users = doc.Root.Children().ToList();
        if (users.All(u => u.Key != targetSteamId64)) throw new InvalidOperationException("Target account is not in loginusers.vdf.");
        bool anyHas(string key) => users.Any(u => u.Value.Has(key));
        var hasMostRecent = anyHas("mostrecent");
        var hasAllowAuto = anyHas("AllowAutoLogin");
        var hasAutoLogin = anyHas("AutoLogin");

        foreach (var (id, u) in users)
        {
            var isTarget = id == targetSteamId64;
            // Older Steam reads mostrecent; write it if it exists anywhere, and always for the target on old layouts.
            if (hasMostRecent || (!hasAutoLogin && isTarget)) u.Set("mostrecent", isTarget ? "1" : "0");
            if (hasAutoLogin) u.Set("AutoLogin", isTarget ? "1" : "0");
            if (isTarget)
            {
                u.Set("RememberPassword", "1");
                if (hasAllowAuto) u.Set("AllowAutoLogin", "1");
            }
        }

        var temp = file + ".fgl-tmp";
        File.WriteAllText(temp, Vdf.Serialize(doc));
        var check = Vdf.Load(temp).Root.Child(targetSteamId64);
        if (check is null || check.Str("RememberPassword") != "1" || (hasAutoLogin && check.Str("AutoLogin") != "1"))
        {
            File.Delete(temp);
            throw new InvalidOperationException("The edited login file did not read back correctly.");
        }
        File.Move(temp, file, overwrite: true);
    }
}
