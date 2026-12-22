using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Controls;

/// <summary>
/// A game cover for Home and the Library. Click, double-click, keys and the right-click menu go to the shell;
/// this only decides how the cover looks.
/// </summary>
public partial class CoverTile : UserControl
{
    public static readonly DependencyProperty InLibraryProperty = DependencyProperty.Register(nameof(InLibrary), typeof(bool), typeof(CoverTile), new(false, Changed));
    public static readonly DependencyProperty SelectModeProperty = DependencyProperty.Register(nameof(SelectMode), typeof(bool), typeof(CoverTile), new(false, Changed));
    public static readonly DependencyProperty ShowTitlesProperty = DependencyProperty.Register(nameof(ShowTitles), typeof(bool), typeof(CoverTile), new(true, Changed));

    /// <summary>Library covers have the star; Home covers show the game in the large area on click.</summary>
    public bool InLibrary { get => (bool)GetValue(InLibraryProperty); set => SetValue(InLibraryProperty, value); }
    public bool SelectMode { get => (bool)GetValue(SelectModeProperty); set => SetValue(SelectModeProperty, value); }
    public bool ShowTitles { get => (bool)GetValue(ShowTitlesProperty); set => SetValue(ShowTitlesProperty, value); }

    GameTileViewModel? tile;

    public CoverTile()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (tile is not null) tile.PropertyChanged -= Tile_PropertyChanged;
            tile = e.NewValue as GameTileViewModel;
            if (tile is not null) tile.PropertyChanged += Tile_PropertyChanged;
            Update();
        };
        Unloaded += (_, _) => { if (tile is not null) tile.PropertyChanged -= Tile_PropertyChanged; };
        Loaded += (_, _) => { if (tile is not null) { tile.PropertyChanged -= Tile_PropertyChanged; tile.PropertyChanged += Tile_PropertyChanged; } Update(); };
    }

    static MainViewModel Shell => (MainViewModel)Application.Current.MainWindow.DataContext;

    static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((CoverTile)d).Update();

    void Tile_PropertyChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.InvokeAsync(Update);

    void Update()
    {
        if (tile is null) { Visibility = Visibility.Hidden; return; }
        Visibility = Visibility.Visible;
        var ringed = InLibrary ? SelectMode && tile.IsSelected : tile.IsHero;
        if (ringed) Ring.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        else Ring.BorderBrush = System.Windows.Media.Brushes.Transparent;
        Sub.SetResourceReference(TextBlock.ForegroundProperty, tile.WillSwitch ? "OnArtSwitchBrush" : "OnArtBrush");

        // Titles: always on Home and on covers without a picture; in the Library as set, else on mouse over and focus.
        var showCaption = !InLibrary || ShowTitles || !tile.HasCover || Hit.IsMouseOver || Hit.IsKeyboardFocusWithin;
        Caption.Visibility = Scrim.Visibility = showCaption ? Visibility.Visible : Visibility.Hidden;

        Corner.Visibility = InLibrary ? Visibility.Visible : Visibility.Collapsed;
        Corner.Content = SelectMode ? (tile.IsSelected ? "\u2611" : "\u2610") : (tile.IsFavourite ? "\u2605" : "\u2606");
        AutomationProperties.SetName(Corner, SelectMode ? $"Select {tile.Title}" : tile.IsFavourite ? $"Remove {tile.Title} from favourites" : $"Add {tile.Title} to favourites");
        ToolTip = tile.Title;
    }

    void Hover_Changed(object sender, RoutedEventArgs e) => Update();

    void Hit_Click(object sender, RoutedEventArgs e)
    {
        if (tile is null) return;
        if (!InLibrary) Shell.Home.ShowGameCommand.Execute(tile);
        else Shell.Library.Click(tile, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    void Hit_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Double-click plays from Home; in the Library a click already opened the details.
        if (tile is not null && !InLibrary && e.ChangedButton == MouseButton.Left) _ = Shell.PlayAsync(tile);
    }

    void Corner_Click(object sender, RoutedEventArgs e)
    {
        if (tile is null) return;
        if (SelectMode) Shell.Library.Click(tile, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        else _ = Shell.ToggleFavouriteAsync(tile);
    }

    /// <summary>Ctrl+Enter plays, F favourites. Enter is a click (show on Home, details in the Library).</summary>
    void Hit_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (tile is null) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { _ = Shell.PlayAsync(tile); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None) { _ = Shell.ToggleFavouriteAsync(tile); e.Handled = true; }
    }

    /// <summary>The same menu opens with right-click, the Menu key or Shift+F10.</summary>
    void Hit_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (tile is null || Hit.ContextMenu is not { } menu) { e.Handled = true; return; }
        var shell = Shell;
        menu.Items.Clear();
        foreach (var entry in shell.MenuFor(tile, InLibrary ? shell.Library.SelectionFor(tile) : null))
            menu.Items.Add(entry.Label is null ? new Separator() : new MenuItem { Header = entry.Label, Command = entry.Command });
    }
}
