using System.Windows;
using System.Windows.Controls;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Views;

public partial class LibraryView : UserControl
{
    public LibraryView() => InitializeComponent();

    /// <summary>Columns fill the width; 12 px stay free for the scroll bar.</summary>
    void Wall_SizeChanged(object sender, SizeChangedEventArgs e) => (DataContext as LibraryViewModel)?.SetWidth(Math.Max(100, Wall.ActualWidth - 12));
}
