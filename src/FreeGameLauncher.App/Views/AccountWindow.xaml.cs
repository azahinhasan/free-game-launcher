using System.Windows;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.App.Views;

public partial class AccountWindow : Window
{
    public AccountWindow() => InitializeComponent();

    public static (string? Nickname, string? Colour)? Ask(Window? owner, Account a)
    {
        var w = new AccountWindow { Owner = owner };
        w.Info.Text = $"{a.DisplayName} ({a.LoginName})";
        w.NickBox.Text = a.Nickname ?? "";
        w.ColourBox.ItemsSource = Colours.Names;
        w.ColourBox.SelectedItem = a.Colour ?? "None";
        if (w.ShowDialog() != true) return null;
        var colour = (string)w.ColourBox.SelectedItem;
        return (w.NickBox.Text, colour == "None" ? null : colour);
    }

    void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
