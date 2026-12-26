using System.Windows;
using System.Windows.Input;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.App.Shell;

/// <summary>
/// The quick launch box: the global shortcut opens it from anywhere in Windows. Type a game's name and press Enter.
/// With nothing typed it lists the games played last. It only finds and starts; everything else is the main window's.
/// </summary>
public partial class QuickLaunchWindow : Window
{
    const int Rows = 6;
    readonly MainViewModel vm;
    readonly Action showApp;

    public QuickLaunchWindow(MainViewModel vm, Action showApp)
    {
        (this.vm, this.showApp) = (vm, showApp);
        InitializeComponent();
        Box.TextChanged += (_, _) => Fill();
        Deactivated += (_, _) => Hide(); // another window was clicked
        PreviewKeyDown += OnKey;
        List.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is GameTileViewModel t) Play(t);
        };
    }

    /// <summary>Shows the box in the upper middle of the screen, empty, with the text box ready.</summary>
    public void Open()
    {
        Box.Text = "";
        Fill();
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + area.Height * 0.22;
        Show();
        Activate();
        Box.Focus();
    }

    /// <summary>Installed games whose name or tag has the text, last played first: the Library's own search.</summary>
    void Fill()
    {
        var found = new LibraryQuery { Search = Box.Text, Sort = SortBy.LastPlayed, FavouritesFirst = false }
            .Apply(vm.Listed.Select(t => t.Game)).Take(Rows).Select(g => vm.Tile(g.Id)).OfType<GameTileViewModel>().ToList();
        List.ItemsSource = found;
        List.SelectedIndex = found.Count > 0 ? 0 : -1;
        List.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Hide(); break;
            case Key.Down when List.Items.Count > 0: List.SelectedIndex = (List.SelectedIndex + 1) % List.Items.Count; break;
            case Key.Up when List.Items.Count > 0: List.SelectedIndex = (List.SelectedIndex - 1 + List.Items.Count) % List.Items.Count; break;
            case Key.Enter when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): Hide(); showApp(); break;
            case Key.Enter when List.SelectedItem is GameTileViewModel t: Play(t); break;
            default: return;
        }
        e.Handled = true;
    }

    void Play(GameTileViewModel t)
    {
        Hide();
        _ = vm.PlayAsync(t);
    }
}
