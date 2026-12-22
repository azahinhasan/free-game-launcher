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
        // The sale carousel waits while the mouse is on the banner or a ‹ › button has keyboard focus.
        Banner.MouseEnter += (_, _) => Pause();
        Banner.MouseLeave += (_, _) => Pause();
        Banner.IsKeyboardFocusWithinChanged += (_, _) => Pause();
    }

    void Pause()
    {
        if (DataContext is DealsViewModel vm) vm.CarouselPaused = Banner.IsMouseOver || Banner.IsKeyboardFocusWithin;
    }

    /// <summary>Under 1100 px wide the columns stay side by side and the large title gets smaller.</summary>
    void SetNarrow() => (DataContext as DealsViewModel)?.SetNarrow(Window.GetWindow(this) is { } w && w.ActualWidth < 1100);
}
