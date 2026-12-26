using System.IO;
using System.Windows;
using System.Windows.Threading;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.App.Shell;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Core.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace FreeGameLauncher.App;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    public static readonly LoggingLevelSwitch LogLevel = new(LogEventLevel.Information);

    SingleInstance? single;
    IHost? host;
    TrayIcon? tray;
    HotkeyService? hotkey;
    InstallWatcher? watcher;
    DispatcherTimer? timer;
    MainWindow? window;
    bool exiting;
    /// <summary>The app minimised or hid itself for this game, so it may show itself again when the game ends.</summary>
    long? hiddenForGame;
    WindowState restoreTo = WindowState.Normal; // maximised or normal, for coming back from the tray
    string? registeredShortcut;

    SettingsService Settings => Services.GetRequiredService<SettingsService>();
    MainViewModel Vm => Services.GetRequiredService<MainViewModel>();

    protected override async void OnStartup(StartupEventArgs e)
    {
        single = SingleInstance.TryStart(e.Args);
        if (single is null) { Shutdown(); return; }

        Directory.CreateDirectory(AppPaths.Logs);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LogLevel)
            .WriteTo.File(Path.Combine(AppPaths.Logs, "fgl-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .CreateLogger();
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error(ex.Exception, "Unhandled error");
            Vm.Toast.Show("Something went wrong. Details are in the log (Settings, Advanced, Open logs).");
            ex.Handled = true;
        };

        try { host = BuildHost(); }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            MessageBox.Show($"Free Game Launcher could not start: {ex.Message}\n\nThe library file may be damaged. Its folder is {AppPaths.DataDir}.", "Free Game Launcher");
            Shutdown();
            return;
        }
        Services = host.Services;
        var s = Settings.Current;
        // Detailed logs turn off by themselves after 7 days.
        if (s.DetailedLogs && s.DetailedLogsSince is { } since && DateTime.UtcNow - since > TimeSpan.FromDays(7))
        {
            s.DetailedLogs = false;
            s.DetailedLogsSince = null;
            Settings.SaveQuietly();
        }
        ThemeService.Apply(s.Theme);
        ThemeService.WindowsThemeChanged += () => ThemeService.Apply(Settings.Current.Theme);
        LogLevel.MinimumLevel = s.DetailedLogs ? LogEventLevel.Debug : LogEventLevel.Information;
        Log.Information("Started {Version}", typeof(App).Assembly.GetName().Version);

        var db = Services.GetRequiredService<LibraryDb>();
        if (await db.CloseOpenSessionsAsync() is > 0 and var n) Log.Information("Closed {Count} sessions left open by a crash", n);

        window = new MainWindow(Vm);
        MainWindow = window;
        window.Closing += Window_Closing;
        window.StateChanged += Window_StateChanged;
        // Back from a launcher (a new Epic sign-in, a Battle.net login): show its accounts without waiting for a sync.
        window.Activated += (_, _) => _ = Vm.RefreshLauncherAccountsAsync();
        window.SourceInitialized += (_, _) =>
        {
            hotkey = new HotkeyService(ShowQuickLaunch);
            hotkey.Attach(new System.Windows.Interop.WindowInteropHelper(window).Handle);
            ApplyHotkey();
        };
        tray = new TrayIcon(ShowWindow, TrayItems, () => _ = Vm.SyncNowAsync(), ExitApp, () => Settings.Current.TrayIcon);
        // A question while the window is in the tray or minimised (a game started from quick launch, the tray or a desktop
        // shortcut asks which account to use) would wait unseen: show the window.
        Vm.PropertyChanged += (_, a) =>
        {
            if (a.PropertyName == nameof(MainViewModel.HasOverlay) && Vm.HasOverlay && (!window.IsVisible || window.WindowState == WindowState.Minimized)) ShowWindow();
        };
        Vm.Deals.Notify += text => tray?.Notify(text, () => { ShowWindow(); Vm.Navigate(Tab.Deals); });
        watcher = new InstallWatcher(source => Dispatcher.InvokeAsync(() => Vm.SyncAsync(source)));
        Services.GetRequiredService<GameLauncher>().StatusChanged += OnLaunchStatus;
        Settings.Changed += ApplySettings;
        single.Listen(args => Dispatcher.InvokeAsync(() => HandleArgs(args, fromSecondCopy: true)));

        // Show the saved library first; sync runs in the background after.
        await Vm.RefreshAsync();
        var firstRun = !s.FirstRunDone;
        if (firstRun) Vm.StartSetup();
        else Vm.Navigate(s.OpenOn == StartPage.Library ? Tab.Library : Tab.Home);

        // "Start minimised" only applies when Windows started the app (it passes --tray).
        var startHidden = !firstRun && s.StartWithWindows && s.StartMinimised && e.Args.Contains(WindowsIntegration.StartupArg);
        if (!startHidden) window.Show();
        ApplySettings();

        if (!firstRun && s.SyncOnStart) _ = Vm.SyncAsync(null);
        await BackupIfDueAsync();
        HandleArgs(e.Args, fromSecondCopy: false);
    }

    IHost BuildHost()
    {
        var b = Host.CreateApplicationBuilder();
        b.Services.AddSerilog();
        b.Services.AddSingleton<IRegistry, WindowsRegistry>();
        b.Services.AddSingleton<IProcesses, WindowsProcesses>();
        b.Services.AddSingleton(new SettingsService(new SettingsStore(AppPaths.Settings)));
        b.Services.AddSingleton(_ => LibraryDb.Open(AppPaths.Database));
        b.Services.AddSingleton(sp => FreeGameLauncher.Core.Accounts.LauncherAccountSet.ForThisPc(sp.GetRequiredService<IProcesses>(), sp.GetRequiredService<IRegistry>(), AppPaths.Logins));
        b.Services.AddSingleton(sp => new SyncEngine(sp.GetRequiredService<LibraryDb>(), sp.GetRequiredService<IRegistry>(), () => sp.GetRequiredService<SettingsService>().Current,
            sp.GetRequiredService<FreeGameLauncher.Core.Accounts.LauncherAccountSet>()));
        b.Services.AddSingleton(sp => new CoverService(() => sp.GetRequiredService<SyncEngine>().Steam, () => sp.GetRequiredService<SettingsService>().Current.DownloadCovers));
        b.Services.AddSingleton(sp => new GameLauncher(
            sp.GetRequiredService<LibraryDb>(), sp.GetRequiredService<IProcesses>(), sp.GetRequiredService<IRegistry>(),
            () => sp.GetRequiredService<SettingsService>().Current, () => sp.GetRequiredService<SyncEngine>().Steam,
            new DialogPrompts(() => sp.GetRequiredService<MainViewModel>()), AppPaths.Backups,
            launcherAccounts: sp.GetRequiredService<FreeGameLauncher.Core.Accounts.LauncherAccountSet>()));
        b.Services.AddSingleton<MainViewModel>();
        var h = b.Build();
        h.Services.GetRequiredService<LibraryDb>(); // open and migrate now, so a broken database fails startup clearly
        return h;
    }

    /// <summary>Applies every setting that affects running services. Called at startup and after each change.</summary>
    void ApplySettings()
    {
        var s = Settings.Current;
        ThemeService.Apply(s.Theme);
        LogLevel.MinimumLevel = s.DetailedLogs ? LogEventLevel.Debug : LogEventLevel.Information;
        try
        {
            if (WindowsIntegration.StartsWithWindows() != s.StartWithWindows) WindowsIntegration.SetStartWithWindows(s.StartWithWindows);
        }
        catch (Exception e) { Log.Warning(e, "Could not update start with Windows"); }
        ApplyHotkey();
        tray?.UpdateIcon();

        if (s.WatchInstalls) watcher?.Start(Services.GetRequiredService<SyncEngine>().Steam, s.SourcePath(SourceIds.Epic), s.ScanFolders);
        else watcher?.Stop();

        timer?.Stop();
        timer = null;
        if (s.SyncEvery > 0)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(s.SyncEvery) };
            timer.Tick += async (_, _) =>
            {
                // Skip while a game is running or an account is switching.
                if (Services.GetRequiredService<GameLauncher>().Current?.IsActive == true) return;
                await Vm.SyncAsync(null);
            };
            timer.Start();
        }
    }

    /// <summary>If another app has those keys, say so and stay off.</summary>
    void ApplyHotkey()
    {
        if (hotkey is null) return;
        var keys = Settings.Current.GlobalShortcut;
        if (keys == registeredShortcut) return;
        if (hotkey.Set(keys)) { registeredShortcut = keys; return; }
        registeredShortcut = null;
        hotkey.Set(null);
        Settings.Current.GlobalShortcut = null;
        Settings.Save();
        Vm.Toast.Show($"{keys} is already used by another app, so the shortcut stays off. Choose other keys in Settings.");
    }

    async Task BackupIfDueAsync()
    {
        var s = Settings.Current;
        var every = s.AutoBackup switch { BackupEvery.Day => TimeSpan.FromDays(1), BackupEvery.Week => TimeSpan.FromDays(7), _ => (TimeSpan?)null };
        if (every is null || s.LastBackupAt is { } last && DateTime.UtcNow - last < every) return;
        try
        {
            await Task.Run(() => LibraryTransfer.BackupNow(Services.GetRequiredService<LibraryDb>(), AppPaths.Backups, AppSettings.BackupsToKeep));
            s.LastBackupAt = DateTime.UtcNow;
            Settings.SaveQuietly();
        }
        catch (Exception e) { Log.Warning(e, "Automatic backup failed"); }
    }

    void HandleArgs(string[] args, bool fromSecondCopy)
    {
        var i = Array.IndexOf(args, "--play");
        if (i >= 0 && i + 1 < args.Length && long.TryParse(args[i + 1], out var id))
        {
            _ = Vm.PlayByIdAsync(id);
            return;
        }
        var j = Array.IndexOf(args, "--switch");
        if (j >= 0 && j + 2 < args.Length)
        {
            _ = Vm.SwitchByIdAsync(args[j + 1], args[j + 2]);
            if (fromSecondCopy) ShowWindow();
            return;
        }
        if (fromSecondCopy) ShowWindow();
    }

    /// <summary>Acts when the game's process is seen, not when Play is clicked.</summary>
    void OnLaunchStatus(LaunchStatus s)
    {
        if (window is null) return;
        Dispatcher.Invoke(() =>
        {
            var visible = window.IsVisible && window.WindowState != WindowState.Minimized;
            if (s.State == LaunchState.Running && visible)
            {
                switch (Settings.Current.OnGameStart)
                {
                    case GameStartAction.Minimise: hiddenForGame = s.Game.Id; window.WindowState = WindowState.Minimized; break;
                    case GameStartAction.Tray: window.Hide(); hiddenForGame = s.Game.Id; break;
                }
            }
            else if (s.State is LaunchState.Finished or LaunchState.Failed or LaunchState.Cancelled && hiddenForGame == s.Game.Id)
            {
                hiddenForGame = null;
                if (Settings.Current.RestoreAfterGame || s.State == LaunchState.Failed) ShowWindow();
            }
            else if (s.State == LaunchState.Failed && !visible)
                tray?.Notify($"{s.Message} {s.Advice}");
        });
    }

    TrayItems TrayItems()
    {
        var vm = Vm;
        var recent = vm.Listed.Where(t => t.Game.LastPlayed is not null && !t.Game.Hidden && t.Game.Installed)
            .OrderByDescending(t => t.Game.LastPlayed).Take(5)
            .Select(t => (t.Title, (Action)(() => Dispatcher.InvokeAsync(() => vm.PlayAsync(t))))).ToList();
        var active = vm.ActiveSteamAccount;
        var accounts = vm.SteamAccounts
            .Select(a => (a.Name, SteamInstall.ToAccountId(a.SourceAccountId) == active, (Action)(() => Dispatcher.InvokeAsync(() => vm.SwitchSteamAccountAsync(a))))).ToList();
        return new TrayItems(recent, accounts);
    }

    void ShowWindow()
    {
        if (window is null) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = restoreTo;
        window.Activate();
        Vm.Deals.ShowAgain(); // its lists are not kept up to date while nobody can see them
    }

    QuickLaunchWindow? quick;

    /// <summary>The global shortcut: a small search box over whatever is on screen. Enter plays the game.</summary>
    void ShowQuickLaunch()
    {
        // First-run setup is still open: there is nothing to launch yet.
        if (window is null || Vm.Page is SetupViewModel) { ShowWindow(); return; }
        (quick ??= new QuickLaunchWindow(Vm, ShowWindow)).Open();
    }

    void Window_StateChanged(object? sender, EventArgs e)
    {
        if (window!.WindowState != WindowState.Minimized) { restoreTo = window.WindowState; Vm.Deals.ShowAgain(); return; }
        // A game minimising the window on purpose keeps it on the taskbar.
        if (Settings.Current.MinimiseToTray && hiddenForGame is null) HideToTray();
    }

    void HideToTray()
    {
        window!.Hide();
        // The first time the window goes to the tray, explain it once.
        if (!Settings.Current.TrayNoticeShown)
        {
            tray?.Notify("Free Game Launcher is still running here. Right-click the icon to exit.");
            Settings.Current.TrayNoticeShown = true;
            Settings.SaveQuietly();
        }
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (exiting) return;
        if (Settings.Current.CloseButton == CloseButtonAction.Tray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        // The window is already closing; Close() here would throw, so let it close and shut down after.
        exiting = true;
        Dispatcher.BeginInvoke(() => Shutdown());
    }

    string? setupToRun;

    /// <summary>Closes the app, then runs the update setup (after the single-instance lock is released).</summary>
    public void ExitForUpdate(string setup)
    {
        setupToRun = setup;
        ExitApp();
    }

    void ExitApp()
    {
        exiting = true;
        window?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (window is not null)
        {
            Vm.FinishForgetting(); // forgotten logins whose Undo time had not ended
            // A game still being tracked: keep the time played so far. Left open, the next start would count it as nothing.
            try { Services.GetRequiredService<LibraryDb>().EndOpenSessions(DateTime.UtcNow, TimeSpan.FromMinutes(Settings.Current.IgnoreShort)); }
            catch (Exception ex) { Log.Warning(ex, "Could not save the playtime of the running game"); }
        }
        watcher?.Dispose();
        hotkey?.Dispose();
        tray?.Dispose();
        host?.Dispose();
        single?.Dispose();
        if (setupToRun is not null)
            try { FreeGameLauncher.App.Services.UpdateService.RunSetup(setupToRun); }
            catch (Exception ex) { Log.Error(ex, "Could not start the update setup"); }
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
