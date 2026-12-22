using System.IO;
using System.Windows;
using System.Windows.Threading;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.App.Views;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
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
            Dialogs.Error($"Something went wrong: {ex.Exception.Message}", "Details are in the log (Settings > Advanced > Open logs).");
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
        ApplyTheme();
        LogLevel.MinimumLevel = Settings.Current.DetailedLogging ? LogEventLevel.Debug : LogEventLevel.Information;
        Log.Information("Started {Version}", typeof(App).Assembly.GetName().Version);

        var db = Services.GetRequiredService<LibraryDb>();
        if (await db.CloseOpenSessionsAsync() is > 0 and var n) Log.Information("Closed {Count} sessions left open by a crash", n);

        window = new MainWindow(Vm);
        MainWindow = window;
        window.Closing += Window_Closing;
        window.StateChanged += (_, _) => { if (window.WindowState == WindowState.Minimized && Settings.Current.CloseButton == CloseButtonAction.MinimiseToTray) window.Hide(); };
        window.SourceInitialized += (_, _) =>
        {
            hotkey = new HotkeyService(ShowWindow);
            hotkey.Attach(new System.Windows.Interop.WindowInteropHelper(window).Handle);
            ApplyHotkey();
        };
        tray = new TrayIcon(ShowWindow, () => _ = Vm.SyncNowAsync(), ExitApp);
        watcher = new InstallWatcher(source => Dispatcher.InvokeAsync(() => Vm.SyncAsync(source)));
        Services.GetRequiredService<GameLauncher>().StatusChanged += OnLaunchStatus;
        Settings.Changed += ApplySettings;
        single.Listen(args => Dispatcher.InvokeAsync(() => HandleArgs(args, fromSecondCopy: true)));

        if (!Settings.Current.StartMinimisedToTray) window.Show();
        ApplySettings();

        await Vm.RefreshAsync();
        if (!Settings.Current.FirstRunDone)
        {
            ShowWindow(); // first run always shows the window
            FirstRunWindow.Show(window, Services);
            Settings.Current.FirstRunDone = true;
            Settings.Save();
            await Vm.RefreshAsync();
        }
        else if (Settings.Current.SyncOnStartup) await Vm.SyncNowAsync();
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
        b.Services.AddSingleton(sp => new SyncEngine(sp.GetRequiredService<LibraryDb>(), sp.GetRequiredService<IRegistry>(), () => sp.GetRequiredService<SettingsService>().Current));
        b.Services.AddSingleton(sp => new CoverService(() => sp.GetRequiredService<SyncEngine>().Steam, () => sp.GetRequiredService<SettingsService>().Current.DownloadCovers));
        b.Services.AddSingleton(sp => new GameLauncher(
            sp.GetRequiredService<LibraryDb>(), sp.GetRequiredService<IProcesses>(), sp.GetRequiredService<IRegistry>(),
            () => sp.GetRequiredService<SettingsService>().Current, () => sp.GetRequiredService<SyncEngine>().Steam,
            new DialogPrompts(), AppPaths.Backups));
        b.Services.AddSingleton<MainViewModel>();
        var h = b.Build();
        h.Services.GetRequiredService<LibraryDb>(); // open and migrate now, so a broken database fails startup clearly
        return h;
    }

    /// <summary>Applies every setting that affects running services. Called at startup and after each save.</summary>
    void ApplySettings()
    {
        var s = Settings.Current;
        ApplyTheme();
        LogLevel.MinimumLevel = s.DetailedLogging ? LogEventLevel.Debug : LogEventLevel.Information;
        try { WindowsIntegration.SetStartWithWindows(s.StartWithWindows); }
        catch (Exception e) { Log.Warning(e, "Could not update start with Windows"); }
        ApplyHotkey();

        if (s.WatchForInstalls) watcher?.Start(Services.GetRequiredService<SyncEngine>().Steam, s.Source(SourceIds.Epic).CustomPath, s.ManualScanFolders);
        else watcher?.Stop();

        timer?.Stop();
        if (s.SyncEveryMinutes > 0)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(s.SyncEveryMinutes) };
            timer.Tick += async (_, _) => await Vm.SyncNowAsync();
            timer.Start();
        }
    }

    void ApplyHotkey()
    {
        if (hotkey is null) return;
        var text = Settings.Current.GlobalShortcut;
        if (!hotkey.Set(text) && !string.IsNullOrWhiteSpace(text))
            Vm.Status = $"The shortcut {text} could not be registered. Another app may use it; choose another in Settings.";
    }

#pragma warning disable WPF0001 // ThemeMode is the built-in way to follow the Windows light/dark setting
    void ApplyTheme() => ThemeMode = Settings.Current.Theme switch
    {
        ThemeChoice.Light => ThemeMode.Light,
        ThemeChoice.Dark => ThemeMode.Dark,
        _ => ThemeMode.System,
    };
#pragma warning restore WPF0001

    async Task BackupIfDueAsync()
    {
        var s = Settings.Current;
        if (s.BackupEveryDays <= 0 || s.LastBackupAt is { } last && DateTime.UtcNow - last < TimeSpan.FromDays(s.BackupEveryDays)) return;
        try
        {
            await Task.Run(() => LibraryTransfer.BackupNow(Services.GetRequiredService<LibraryDb>(), AppPaths.Backups, s.BackupsToKeep));
            s.LastBackupAt = DateTime.UtcNow;
            Settings.Save();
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
        if (fromSecondCopy) ShowWindow();
    }

    void OnLaunchStatus(LaunchStatus s)
    {
        if (window is null) return;
        Dispatcher.Invoke(() =>
        {
            if (s.State == LaunchState.Running)
            {
                switch (Settings.Current.WhenGameStarts)
                {
                    case GameStartAction.Minimise: window.WindowState = WindowState.Minimized; break;
                    case GameStartAction.CloseToTray: window.Hide(); break;
                }
            }
            else if (s.State == LaunchState.Finished && Settings.Current.RestoreWhenGameEnds && (!window.IsVisible || window.WindowState == WindowState.Minimized))
                ShowWindow();
            else if (s.State == LaunchState.Failed && (!window.IsVisible || window.WindowState == WindowState.Minimized))
                tray?.Notify($"{s.Message} {s.Advice}");
        });
    }

    void ShowWindow()
    {
        if (window is null) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (exiting) return;
        if (Settings.Current.CloseButton == CloseButtonAction.MinimiseToTray)
        {
            e.Cancel = true;
            window!.Hide();
            return;
        }
        e.Cancel = true;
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
        watcher?.Dispose();
        hotkey?.Dispose();
        tray?.Dispose();
        host?.Dispose();
        single?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
