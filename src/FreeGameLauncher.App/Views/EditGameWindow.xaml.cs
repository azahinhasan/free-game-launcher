using System.IO;
using System.Windows;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using Microsoft.Win32;

namespace FreeGameLauncher.App.Views;

public partial class EditGameWindow : Window
{
    Game game = null!;
    LibraryDb db = null!;

    public EditGameWindow() => InitializeComponent();

    sealed record AccountChoice(string? Id, string Text);

    /// <summary>True when saved.</summary>
    public static Task<bool> ShowAsync(Window? owner, Game game, IReadOnlyList<Account> accounts, LibraryDb db)
    {
        var w = new EditGameWindow { Owner = owner, game = game, db = db, Title = $"Edit {game.Title}" };
        w.Scanned.Text = $"{SourceIds.DisplayName(game.Source)} · scanned title: {game.ScannedTitle}";
        w.TitleBox.Text = game.CustomTitle ?? game.ScannedTitle;
        w.CoverBox.Text = game.CustomCover ?? "";
        w.ArgsBox.Text = game.Arguments ?? "";
        w.WorkDirBox.Text = game.WorkingDir ?? "";
        w.AdminBox.IsChecked = game.RunAsAdmin;
        w.ProcessBox.Text = game.ProcessName ?? "";
        w.NotesBox.Text = game.Notes ?? "";

        var isSteam = game.Source == SourceIds.Steam;
        w.AccountPanel.Visibility = isSteam ? Visibility.Visible : Visibility.Collapsed;
        var detected = accounts.FirstOrDefault(a => a.SourceAccountId == game.DetectedAccount)?.Name;
        var choices = new List<AccountChoice> { new(null, detected is null ? "Automatic (unknown: ask on first play)" : $"Automatic ({detected})") };
        choices.AddRange(accounts.Select(a => new AccountChoice(a.SourceAccountId, $"{a.Name} ({a.LoginName})")));
        w.AccountBox.ItemsSource = choices;
        w.AccountBox.SelectedItem = choices.FirstOrDefault(c => c.Id == game.AccountId) ?? choices[0];

        // Only exe-started games use exe, working folder and administrator; launcher links ignore them.
        var exeStarted = game.IsManual || game.Source == SourceIds.Gog;
        w.ExePanel.Visibility = game.IsManual ? Visibility.Visible : Visibility.Collapsed;
        w.ExeOnlyPanel.Visibility = exeStarted ? Visibility.Visible : Visibility.Collapsed;
        w.ExeBox.Text = game.ExePath ?? "";
        w.ArgsBox.IsEnabled = exeStarted || isSteam;
        if (!w.ArgsBox.IsEnabled) w.ArgsBox.ToolTip = $"{SourceIds.DisplayName(game.Source)} links cannot pass arguments.";
        return Task.FromResult(w.ShowDialog() == true);
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (title.Length == 0) { Dialogs.Error("The title cannot be empty."); return; }
        if (CoverBox.Text.Trim() is { Length: > 0 } cover && !File.Exists(cover)) { Dialogs.Error("The cover image was not found.", "Choose an image file, or leave it empty."); return; }
        if (game.IsManual && !File.Exists(ExeBox.Text.Trim())) { Dialogs.Error("The program was not found.", "Choose the game's .exe file."); return; }
        if (WorkDirBox.Text.Trim() is { Length: > 0 } wd && !Directory.Exists(wd)) { Dialogs.Error("The working folder does not exist."); return; }

        await db.SaveEditsAsync(game.Id, new GameEdits(
            title == game.ScannedTitle ? null : title, CoverBox.Text, NotesBox.Text, ((AccountChoice)AccountBox.SelectedItem).Id,
            ArgsBox.Text, WorkDirBox.Text, AdminBox.IsChecked == true, ProcessBox.Text));
        if (game.IsManual && ExeBox.Text.Trim() != game.ExePath) await db.SetManualExeAsync(game.Id, ExeBox.Text.Trim());
        DialogResult = true;
    }

    void BrowseCover_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp" };
        if (d.ShowDialog(this) == true) CoverBox.Text = d.FileName;
    }

    void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe" };
        if (d.ShowDialog(this) == true) ExeBox.Text = d.FileName;
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog();
        if (d.ShowDialog(this) == true) WorkDirBox.Text = d.FolderName;
    }
}
