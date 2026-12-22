using System.Windows;
using System.Windows.Controls;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Views;

public partial class DealsView : UserControl
{
    public DealsView()
    {
        InitializeComponent();
        Loaded += (_, _) => SetNarrow();
        SizeChanged += (_, _) => SetNarrow();
    }

    /// <summary>Under 1100 px wide the columns stay side by side and the large title gets smaller.</summary>
    void SetNarrow() => (DataContext as DealsViewModel)?.SetNarrow(Window.GetWindow(this) is { } w && w.ActualWidth < 1100);
}
