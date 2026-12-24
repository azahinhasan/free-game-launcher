using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Views;

public partial class HomeView : UserControl
{
    public const double DefaultWidth = 1162;
    const double Gap = 16;
    static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(380);

    HomeViewModel? vm;
    EventHandler? sliding;

    public HomeView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (vm is not null) vm.PropertyChanged -= Vm_PropertyChanged;
            vm = e.NewValue as HomeViewModel;
            if (vm is not null) vm.PropertyChanged += Vm_PropertyChanged;
            SetSide(animate: false);
        };
        Loaded += (_, _) => { SetNarrow(); SetSide(animate: false); };
        SizeChanged += (_, _) => SetNarrow();
        Unloaded += (_, _) => StopSliding();
    }

    bool Animate => vm is not null && ThemeService.Animate(vm.Shell.Settings.ReduceMotion);

    /// <summary>Narrower than the default window (MainWindow's Width): the right column goes and 7 covers fit in a row.</summary>
    void SetNarrow() => vm?.SetNarrow(Window.GetWindow(this) is { } w && w.ActualWidth < DefaultWidth - 0.5);

    void FoldButton_Click(object sender, RoutedEventArgs e)
    {
        if (vm is null) return;
        vm.ToggleSide();
        SetSide(animate: true);
    }

    void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (vm is null) return;
        switch (e.PropertyName)
        {
            // The large picture changes with a 150 ms fade, unless motion is reduced.
            case nameof(HomeViewModel.Hero) when Animate:
                HeroArt.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
                break;
            // More or fewer covers in a row: they fade and settle in.
            case nameof(HomeViewModel.Columns) when Animate:
                CoverList.RenderTransform = new TranslateTransform();
                CoverList.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(320)));
                CoverList.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                break;
            // The window got narrower or wider: no slide, it just changes.
            case nameof(HomeViewModel.IsNarrow):
                SetSide(animate: false);
                break;
        }
    }

    /// <summary>
    /// Shows or hides the right column. Sliding, the column's width goes to 0 (or back) while its content keeps its full width
    /// and stays pinned to the column's left edge, so it moves out to the right and comes back from the right.
    /// </summary>
    void SetSide(bool animate)
    {
        if (vm is null) return;
        StopSliding();
        var show = vm.ShowSide;
        var full = Math.Max(0, (ActualWidth - Gap) / 3); // the column's width when shown: 1 of 3 parts after the gap
        if (!animate || !Animate || full <= 0)
        {
            Done(show);
            return;
        }
        Side.Visibility = Visibility.Visible;
        Side.Width = full;
        Side.HorizontalAlignment = HorizontalAlignment.Left;
        var (from, to) = show ? (0.0, full) : (full, 0.0);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var started = DateTime.UtcNow;
        sliding = (_, _) =>
        {
            var t = Math.Min(1, (DateTime.UtcNow - started) / SlideTime);
            var w = from + (to - from) * ease.Ease(t);
            SideColumn.Width = new GridLength(w);
            GapColumn.Width = new GridLength(Gap * w / full);
            Side.Opacity = 0.3 + 0.7 * (w / full);
            if (t >= 1) Done(show);
        };
        CompositionTarget.Rendering += sliding;
    }

    void Done(bool show)
    {
        StopSliding();
        SideColumn.Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        GapColumn.Width = new GridLength(show ? Gap : 0);
        Side.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Side.Width = double.NaN;
        Side.HorizontalAlignment = HorizontalAlignment.Stretch;
        Side.Opacity = 1;
    }

    void StopSliding()
    {
        if (sliding is null) return;
        CompositionTarget.Rendering -= sliding;
        sliding = null;
    }
}
