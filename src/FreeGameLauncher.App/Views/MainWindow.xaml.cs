using System.IO;
using System.Windows;
using System.Windows.Input;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Views;

public partial class MainWindow : Window
{
    MainViewModel Vm => (MainViewModel)DataContext;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => { SearchBox.Focus(); SearchBox.SelectAll(); }));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, (_, e) => { if (e.OriginalSource is not System.Windows.Controls.TextBox) Vm.SelectAll(); }));
    }

    void Grid_SizeChanged(object sender, SizeChangedEventArgs e) => Vm.SetGridWidth(e.NewSize.Width);

    void Tile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not GameTileViewModel tile) return;
        if (e.ClickCount == 2) { Vm.PlayCommand.Execute(tile); return; }
        Vm.Select(tile, Keyboard.Modifiers.HasFlag(ModifierKeys.Control), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    void Tile_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is GameTileViewModel tile) Vm.SelectForMenu(tile);
    }

    static string? DroppedGame(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files
        && Path.GetExtension(files[0]).ToLowerInvariant() is ".exe" or ".lnk" ? files[0] : null;

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedGame(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    async void Window_Drop(object sender, DragEventArgs e)
    {
        if (DroppedGame(e) is { } file) await Vm.AddGameFromFileAsync(file);
    }
}
