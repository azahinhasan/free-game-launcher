using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Views;

public partial class HomeView : UserControl
{
    HomeViewModel? vm;

    public HomeView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (vm is not null) vm.PropertyChanged -= Vm_PropertyChanged;
            vm = e.NewValue as HomeViewModel;
            if (vm is not null) vm.PropertyChanged += Vm_PropertyChanged;
        };
        Loaded += (_, _) => SetNarrow();
        SizeChanged += (_, _) => SetNarrow();
    }

    /// <summary>Under 1100 px wide: 4 columns, 8 covers, smaller title.</summary>
    void SetNarrow() => vm?.SetNarrow(Window.GetWindow(this) is { } w && w.ActualWidth < 1100);

    /// <summary>The large picture changes with a 150 ms fade, unless motion is reduced.</summary>
    void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(HomeViewModel.Hero) || vm is null || !ThemeService.Animate(vm.Shell.Settings.ReduceMotion)) return;
        HeroArt.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
    }
}
