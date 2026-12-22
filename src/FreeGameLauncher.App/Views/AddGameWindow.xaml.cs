using System.IO;
using System.Windows;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Core.Sources;
using Microsoft.Win32;

namespace FreeGameLauncher.App.Views;

public partial class AddGameWindow : Window
{
    LibraryDb db = null!;
    Func<string, Task> watchFolder = null!;
    int added;

    public AddGameWindow() => InitializeComponent();

    public sealed class Candidate(string exe)
    {
        public bool Add { get; set; } = true;
        public string Title { get; set; } = ManualGames.SuggestTitle(exe);
        public string Exe { get; } = exe;
    }

    /// <summary>True when at least one game was added.</summary>
    public static Task<bool> ShowAsync(Window? owner, LibraryDb db, AppSettings settings, string? file, Func<string, Task> watchFolder)
    {
        var w = new AddGameWindow { Owner = owner, db = db, watchFolder = watchFolder };
        w.FolderBox.ItemsSource = settings.ManualScanFolders;
        if (settings.ManualScanFolders.Count > 0) w.FolderBox.SelectedIndex = 0;
        if (file is not null) w.SetExe(file);
        w.ShowDialog();
        return Task.FromResult(w.added > 0);
    }

    void SetExe(string path)
    {
        ExeBox.Text = path;
        if (File.Exists(path) && TitleBox.Text.Length == 0) TitleBox.Text = ManualGames.SuggestTitle(path);
    }

    void ExeBox_LostFocus(object sender, RoutedEventArgs e) => SetExe(ExeBox.Text.Trim());

    void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Programs and shortcuts (*.exe;*.lnk)|*.exe;*.lnk", DereferenceLinks = false };
        if (d.ShowDialog(this) == true) { TitleBox.Text = ""; SetExe(d.FileName); }
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog();
        if (d.ShowDialog(this) == true) FolderBox.Text = d.FolderName;
    }

    async void Scan_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim();
        if (!Directory.Exists(folder)) { Dialogs.Error("That folder does not exist.", "Choose a folder with Browse."); return; }
        var known = (await db.GetGamesAsync()).Select(g => g.ExePath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            var exes = await Task.Run(() => ManualGames.ScanFolder(folder, default));
            Found.ItemsSource = exes.Where(x => !known.Contains(x)).Select(x => new Candidate(x)).ToList();
            if (Found.Items.Count == 0) Dialogs.Info("No new games were found in that folder.");
        }
        catch (Exception ex) { Dialogs.Error($"Could not scan the folder: {ex.Message}"); }
        finally { Cursor = null; }
    }

    async void WatchFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim();
        if (!Directory.Exists(folder)) { Dialogs.Error("That folder does not exist.", "Choose a folder with Browse."); return; }
        await watchFolder(folder);
        added++;
        DialogResult = true;
    }

    async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedIndex == 0)
        {
            var exe = ExeBox.Text.Trim();
            if (!File.Exists(exe)) { Dialogs.Error("The program was not found.", "Choose the game's .exe or a shortcut to it."); return; }
            if (TitleBox.Text.Trim().Length == 0) { Dialogs.Error("Enter a title for the game."); return; }
            if (WorkDirBox.Text.Trim() is { Length: > 0 } wd && !Directory.Exists(wd)) { Dialogs.Error("The working folder does not exist."); return; }
            await db.AddManualGameAsync(TitleBox.Text.Trim(), exe, NullIfEmpty(ArgsBox.Text), NullIfEmpty(WorkDirBox.Text), AdminBox.IsChecked == true);
            added++;
        }
        else
        {
            foreach (var c in (Found.ItemsSource as IEnumerable<Candidate> ?? []).Where(c => c.Add && c.Title.Trim().Length > 0))
            {
                await db.AddManualGameAsync(c.Title.Trim(), c.Exe);
                added++;
            }
            if (added == 0) { Dialogs.Error("No games are ticked."); return; }
        }
        DialogResult = true;
    }

    static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
