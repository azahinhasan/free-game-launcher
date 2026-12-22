using System.Windows;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.App.Views;

public partial class ChooseAccountWindow : Window
{
    public ChooseAccountWindow() => InitializeComponent();

    /// <summary>Returns the chosen account's SteamID64, or null when cancelled.</summary>
    public static string? Ask(Window? owner, string prompt, IReadOnlyList<Account> accounts)
    {
        if (accounts.Count == 0)
        {
            Services.Dialogs.Error("No Steam accounts are saved on this PC.",
                "Sign in to Steam with \"Remember password\" on, then sync.");
            return null;
        }
        var w = new ChooseAccountWindow { Owner = owner };
        w.Prompt.Text = prompt;
        w.List.ItemsSource = accounts.Select(a => new { Text = $"{a.Name}  ({a.LoginName})", a.SourceAccountId }).ToList();
        w.List.SelectedIndex = 0;
        return w.ShowDialog() == true ? (string)((dynamic)w.List.SelectedItem).SourceAccountId : null;
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not null) DialogResult = true;
    }
}
