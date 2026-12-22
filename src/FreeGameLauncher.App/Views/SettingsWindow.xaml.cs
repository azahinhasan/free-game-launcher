using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Core.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace FreeGameLauncher.App.Views;

/// <summary>Edits a copy of the settings; Save applies it. Buttons for actions run at once.</summary>
public partial class SettingsWindow : Window
{
    sealed record Choice<T>(T Value, string Text);

    public sealed class SourceRow
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required string DetectedText { get; init; }
        public required bool Detected { get; init; }
        public bool Enabled { get; set; }
        public string? CustomPath { get; set; }
        public string? LastResult { get; set; }
        public bool SupportsCustomPath => Id is SourceIds.Steam or SourceIds.Epic;
        public Visibility CustomPathVisibility => SupportsCustomPath ? Visibility.Visible : Visibility.Collapsed;
        public string PathLabel => Id == SourceIds.Steam ? "Steam folder (empty for automatic)" : "Epic manifests folder (empty for automatic)";
    }

    readonly IServiceProvider sp;
    SettingsService Settings => sp.GetRequiredService<SettingsService>();
    LibraryDb Db => sp.GetRequiredService<LibraryDb>();
    MainViewModel Main => sp.GetRequiredService<MainViewModel>();

    public AppSettings S { get; }
    public IReadOnlyList<CloseButtonAction> CloseOptions { get; } = Enum.GetValues<CloseButtonAction>();
    public IReadOnlyList<GameStartAction> GameStartOptions { get; } = Enum.GetValues<GameStartAction>();
    public IReadOnlyList<AskOrBlock> RunningOptions { get; } = Enum.GetValues<AskOrBlock>();
    public IReadOnlyList<AskOrNever> ForceOptions { get; } = Enum.GetValues<AskOrNever>();
    public IReadOnlyList<CoverSize> CoverOptions { get; } = Enum.GetValues<CoverSize>();
    public IReadOnlyList<ThemeChoice> ThemeOptions { get; } = Enum.GetValues<ThemeChoice>();
    public IReadOnlyList<object> IntervalOptions { get; } = [new Choice<int>(0, "Off"), new Choice<int>(15, "15 minutes"), new Choice<int>(30, "30 minutes"), new Choice<int>(60, "60 minutes")];
    public IReadOnlyList<object> BackupOptions { get; } = [new Choice<int>(0, "Off"), new Choice<int>(1, "Daily"), new Choice<int>(7, "Weekly"), new Choice<int>(30, "Monthly")];
    public ObservableCollection<object> ReturnOptions { get; } = [];
    public ObservableCollection<string> Folders { get; }
    public ObservableCollection<RemovedGame> Removed { get; } = [];
    public ObservableCollection<Account> Forgotten { get; } = [];
    public ObservableCollection<SourceRow> SourceRows { get; } = [];

    SettingsWindow(IServiceProvider sp)
    {
        this.sp = sp;
        S = Settings.Clone();
        Folders = new(S.ManualScanFolders);
        InitializeComponent();
        DataContext = this;
        Loaded += async (_, _) => await LoadAsync();
    }

    public static void Show(Window? owner, IServiceProvider sp) => new SettingsWindow(sp) { Owner = owner }.ShowDialog();

    async Task LoadAsync()
    {
        foreach (var source in sp.GetRequiredService<SyncEngine>().AllSources())
        {
            var st = await source.DetectAsync(default);
            var cfg = S.Source(source.Id);
            SourceRows.Add(new SourceRow
            {
                Id = source.Id, Name = SourceIds.DisplayName(source.Id),
                Detected = st.Installed,
                DetectedText = st.Installed ? $"Detected{(st.InstallPath is { } p ? $": {p}" : "")}" : "Not detected on this PC",
                Enabled = cfg.Enabled ?? st.Installed, CustomPath = cfg.CustomPath,
                LastResult = cfg.LastSyncAt is { } at ? $"Last sync {at.ToLocalTime():g}: {cfg.LastSyncResult}" : "Not synced yet",
            });
        }
        await ReloadListsAsync();
    }

    async Task ReloadListsAsync()
    {
        Removed.Clear();
        foreach (var r in await Db.GetRemovedAsync()) Removed.Add(r);
        var accounts = (await Db.GetAccountsAsync(true)).Where(a => a.Source == SourceIds.Steam).ToList();
        Forgotten.Clear();
        foreach (var a in accounts.Where(a => a.Forgotten)) Forgotten.Add(a);
        var selected = S.DefaultReturnAccount;
        ReturnOptions.Clear();
        ReturnOptions.Add(new Choice<string?>(null, "The account in use before the game"));
        foreach (var a in accounts.Where(a => !a.Forgotten)) ReturnOptions.Add(new Choice<string?>(a.SourceAccountId, $"{a.Name} ({a.LoginName})"));
        S.DefaultReturnAccount = selected;
    }

    // ---- save ----

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (S.SignInWaitSeconds is < 10 or > 600) { Dialogs.Error("Sign-in wait time must be between 10 and 600 seconds."); return; }
        if (S.IgnoreSessionsShorterThanMinutes is < 0 or > 120) { Dialogs.Error("Ignore sessions shorter than must be between 0 and 120 minutes."); return; }
        if (S.BackupsToKeep is < 1 or > 100) { Dialogs.Error("Backups to keep must be between 1 and 100."); return; }
        foreach (var row in SourceRows)
        {
            var path = string.IsNullOrWhiteSpace(row.CustomPath) ? null : row.CustomPath.Trim();
            if (path is not null && !Directory.Exists(path)) { Dialogs.Error($"The {row.Name} folder does not exist: {path}", "Choose a folder, or leave it empty for automatic."); return; }
            var cfg = S.Source(row.Id);
            // Ticked: on. Unticked: off only if detected, else stay automatic so a later install is picked up.
            cfg.Enabled = row.Enabled ? (row.Detected ? null : true) : (row.Detected ? false : null);
            cfg.CustomPath = row.SupportsCustomPath ? path : null;
        }
        var foldersChanged = !Folders.SequenceEqual(Settings.Current.ManualScanFolders);
        S.ManualScanFolders = Folders.ToList();
        var showNotInstalledChanged = S.ShowNotInstalled != Settings.Current.ShowNotInstalled;
        Settings.Replace(S);
        if (showNotInstalledChanged) Main.Installed = S.ShowNotInstalled ? InstalledFilter.Any : InstalledFilter.Installed;
        if (foldersChanged) _ = Main.SyncAsync(SourceIds.Folder); // new folders show their games at once
        DialogResult = true;
    }

    // ---- general ----

    void ShortcutBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.Tab) return;
        if (Keyboard.Modifiers == ModifierKeys.None) { ShortcutBox.Text = "Add Ctrl, Alt, Shift or Win"; return; }
        try { ShortcutBox.Text = S.GlobalShortcut = new KeyGesture(key, Keyboard.Modifiers).GetDisplayStringForCulture(System.Globalization.CultureInfo.InvariantCulture); }
        catch (NotSupportedException) { ShortcutBox.Text = "That key cannot be used"; }
    }

    void ClearShortcut_Click(object sender, RoutedEventArgs e) => ShortcutBox.Text = S.GlobalShortcut = null;

    // ---- library ----

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog();
        if (d.ShowDialog(this) == true && !Folders.Contains(d.FolderName)) Folders.Add(d.FolderName);
    }

    void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FoldersList.SelectedItem is string f) Folders.Remove(f);
    }

    async void RestoreGame_Click(object sender, RoutedEventArgs e)
    {
        if (RemovedList.SelectedItem is not RemovedGame r) return;
        await Db.RestoreAsync(r.GameId);
        await ReloadListsAsync();
        await Main.RefreshAsync();
    }

    // ---- sources ----

    void BrowseSourcePath_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SourceRow row) return;
        var d = new OpenFolderDialog();
        if (d.ShowDialog(this) != true) return;
        row.CustomPath = d.FolderName;
        Refresh();
    }

    async void SyncSource_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SourceRow row) return;
        if (Settings.Current.Source(row.Id).Enabled == false) { Dialogs.Info($"{row.Name} is disabled. Enable it and Save first."); return; }
        await Main.SyncAsync(row.Id);
        var cfg = Settings.Current.Source(row.Id);
        row.LastResult = cfg.LastSyncAt is { } at ? $"Last sync {at.ToLocalTime():g}: {cfg.LastSyncResult}" : "Not synced: not detected";
        S.Source(row.Id).LastSyncAt = cfg.LastSyncAt;
        S.Source(row.Id).LastSyncResult = cfg.LastSyncResult;
        Refresh();
    }

    // shortcut: rows have no change notification, so rebind; upgrade to ObservableObject rows if this grows.
    void Refresh()
    {
        DataContext = null;
        DataContext = this;
    }

    // ---- accounts ----

    async void Unforget_Click(object sender, RoutedEventArgs e)
    {
        if (ForgottenList.SelectedItem is not Account a) return;
        await Db.SetAccountForgottenAsync(a.Source, a.SourceAccountId, false);
        await ReloadListsAsync();
        await Main.RefreshAsync();
    }

    /// <summary>Switches to another account and back, reporting each step (plan section 7: "Test account switching").</summary>
    async void TestSwitch_Click(object sender, RoutedEventArgs e)
    {
        var sync = sp.GetRequiredService<SyncEngine>();
        var steam = sync.Steam;
        if (!steam.IsInstalled) { Dialogs.Error("Steam is not installed.", "Install Steam, or set its folder under Sources."); return; }
        var accounts = (await Db.GetAccountsAsync()).Where(a => a.Source == SourceIds.Steam).ToList();
        var active = accounts.FirstOrDefault(a => SteamInstall.ToAccountId(a.SourceAccountId) == steam.ActiveAccountId);
        var target = ChooseAccountWindow.Ask(this, "Switch Steam to which account? Free Game Launcher then switches back to the current account.",
            accounts.Where(a => a != active).ToList());
        if (target is null) return;
        if (!Dialogs.Confirm("Steam will close and start again twice. Continue?")) return;

        var s = Settings.Current;
        var options = new SwitchOptions
        {
            SignInTimeout = TimeSpan.FromSeconds(s.SignInWaitSeconds), StartMinimised = s.StartSteamMinimised,
            ConfirmForceClose = s.ForceCloseSteam == AskOrNever.Never ? null : new DialogPrompts().ConfirmForceCloseSteamAsync,
        };
        var switcher = new SteamAccountSwitcher(steam, sp.GetRequiredService<IProcesses>(), AppPaths.Backups);
        var progress = new Progress<SwitchStage>(st => TestResult.Text = st == SwitchStage.FinishSignIn ? "Finish signing in to Steam..." : $"{st}...");
        IsEnabled = false;
        try
        {
            await switcher.SwitchAsync(target, options, progress, default);
            if (active is not null) await switcher.SwitchAsync(active.SourceAccountId, options, progress, default);
            TestResult.Text = active is null ? "Switch worked." : "Switch and switch back both worked.";
        }
        catch (SwitchException ex) { TestResult.Text = $"Failed: {ex.Message} {ex.Advice}"; }
        finally { IsEnabled = true; }
    }

    // ---- playtime ----

    async void ClearPlaytime_Click(object sender, RoutedEventArgs e)
    {
        if (!Dialogs.Confirm("Clear all playtime history? This cannot be undone (except by restoring a backup).")) return;
        await Db.ClearPlaytimeAsync();
        await Main.RefreshAsync();
        Dialogs.Info("Playtime history cleared.");
    }

    // ---- data ----

    async void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await Task.Run(() => LibraryTransfer.BackupNow(Db, AppPaths.Backups, Math.Max(1, S.BackupsToKeep)));
            S.LastBackupAt = Settings.Current.LastBackupAt = DateTime.UtcNow;
            Settings.Save();
            Dialogs.Info($"Backup saved: {Path.GetFileName(file)}");
        }
        catch (Exception ex) { Dialogs.Error($"Backup failed: {ex.Message}"); }
    }

    async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { InitialDirectory = AppPaths.Backups, Filter = "Library backups (library-*.db)|library-*.db" };
        if (d.ShowDialog(this) != true) return;
        if (!Dialogs.Confirm($"Replace the library with the backup {Path.GetFileName(d.FileName)}?\n\nA backup of the current library is made first.")) return;
        try
        {
            LibraryTransfer.BackupNow(Db, AppPaths.Backups, Math.Max(2, S.BackupsToKeep));
            Db.RestoreFrom(d.FileName);
            await Main.RefreshAsync();
            await ReloadListsAsync();
            Dialogs.Info("Library restored.");
        }
        catch (Exception ex) { Dialogs.Error($"Restore failed: {ex.Message}", "The library was not changed."); }
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { FileName = $"free-game-launcher-{DateTime.Now:yyyy-MM-dd}.json", Filter = "JSON (*.json)|*.json" };
        if (d.ShowDialog(this) != true) return;
        try { await LibraryTransfer.ExportAsync(Db, d.FileName); Dialogs.Info("Library exported."); }
        catch (Exception ex) { Dialogs.Error($"Export failed: {ex.Message}"); }
    }

    async void Import_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var (applied, skipped) = await LibraryTransfer.ImportAsync(Db, d.FileName);
            await Main.RefreshAsync();
            Dialogs.Info($"Imported {applied} games." + (skipped > 0 ? $" {skipped} games are not installed on this PC and were skipped; sync after installing them, then import again." : ""));
        }
        catch (Exception ex) { Dialogs.Error($"Import failed: {ex.Message}", "Choose a file made with Export."); }
    }

    void OpenData_Click(object sender, RoutedEventArgs e) => WindowsIntegration.OpenFolder(AppPaths.DataDir);

    void ClearCovers_Click(object sender, RoutedEventArgs e)
    {
        try { sp.GetRequiredService<CoverService>().ClearCache(); Dialogs.Info("Image cache cleared."); }
        catch (Exception ex) { Dialogs.Error($"Could not clear the cache: {ex.Message}"); }
    }

    // ---- advanced ----

    void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.Logs);
        WindowsIntegration.OpenFolder(AppPaths.Logs);
    }

    async void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        var report = await Diagnostics.BuildReportAsync(Db, Settings.Current, sp.GetRequiredService<SyncEngine>().AllSources(), AppPaths.Logs);
        Clipboard.SetText(report);
        Dialogs.Info("The diagnostic report is on the clipboard.");
    }

    void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!Dialogs.Confirm("Reset every setting to its default? The library is kept.")) return;
        Settings.Replace(new AppSettings { FirstRunDone = true });
        DialogResult = true;
    }
}
