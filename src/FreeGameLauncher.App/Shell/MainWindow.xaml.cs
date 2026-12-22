using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.App.ViewModels;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.App.Shell;

/// <summary>Only what belongs to the window: title bar buttons, size and position, focus, keys, dragging files in, and motion.</summary>
public partial class MainWindow : Window
{
    readonly MainViewModel vm;
    IInputElement? focusBeforeOverlay;

    public MainWindow(MainViewModel vm)
    {
        this.vm = vm;
        InitializeComponent();
        DataContext = vm;
        vm.PropertyChanged += Vm_PropertyChanged;
        vm.Launch.PropertyChanged += Launch_PropertyChanged;
        StateChanged += (_, _) => FitMaximised();
        SourceInitialized += (_, _) => RestorePlacement();
        Closing += (_, _) => SavePlacement();
    }

    // ---- window buttons ----

    void Minimise_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximise_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>A maximised window with a custom frame would go past the screen edges by the resize border.</summary>
    void FitMaximised()
    {
        var b = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(b.Left + 4, b.Top + 4, b.Right + 4, b.Bottom + 4) : new Thickness(0);
        MaxGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    // ---- size and position ----

    void RestorePlacement()
    {
        if (vm.Settings.Window is not { Width: >= 1000, Height: >= 680 } p)
        {
            // First start: the default size (1162 x 992), smaller only when the screen is.
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            return;
        }
        // If that screen is no longer connected, open on the main one.
        var onScreen = System.Windows.Forms.Screen.AllScreens.Any(s =>
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            var r = new System.Drawing.Rectangle((int)(p.Left * dpi.DpiScaleX), (int)(p.Top * dpi.DpiScaleY), (int)(p.Width * dpi.DpiScaleX), 40);
            return s.WorkingArea.IntersectsWith(r);
        });
        Width = p.Width;
        Height = p.Height;
        if (onScreen) { WindowStartupLocation = WindowStartupLocation.Manual; Left = p.Left; Top = p.Top; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (p.Maximised) WindowState = WindowState.Maximized;
    }

    void SavePlacement()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty) return;
        vm.Settings.Window = new WindowPlacement { Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height, Maximised = WindowState == WindowState.Maximized };
        vm.SettingsStore.SaveQuietly();
    }

    // ---- keys ----

    /// <summary>Ctrl+K searches from every page; Esc closes the top-most thing, else clears the search.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && vm.ShowTabs)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            var hadSearchFocus = SearchBox.IsKeyboardFocusWithin;
            vm.EscapeCommand.Execute(null);
            if (hadSearchFocus && vm.Search.Length == 0) Keyboard.ClearFocus();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    void Shade_MouseDown(object sender, MouseButtonEventArgs e) => vm.CloseOverlayCommand.Execute(null);

    // ---- dragging a game file onto the window ----

    static string? DroppedProgram(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
        && Path.GetExtension(files[0]).ToLowerInvariant() is ".exe" or ".lnk" ? files[0] : null;

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedProgram(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (DroppedProgram(e) is not { } file) return;
        if (vm.Dialog is AddGameViewModel add) add.ExePath = file;
        else if (vm.Dialog is null) vm.AddGameFromFile(file);
    }

    // ---- focus and motion for the layer above the page ----

    bool Animate => ThemeService.Animate(vm.Settings.ReduceMotion);

    void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.Dialog) or nameof(MainViewModel.Details))
        {
            // When a dialog or panel opens, focus moves inside it; when it closes, focus goes back.
            if (vm.HasOverlay && focusBeforeOverlay is null) focusBeforeOverlay = Keyboard.FocusedElement;
            else if (!vm.HasOverlay && focusBeforeOverlay is not null)
            {
                var back = focusBeforeOverlay;
                focusBeforeOverlay = null;
                Dispatcher.InvokeAsync(() => back.Focus());
            }
        }
        if (e.PropertyName == nameof(MainViewModel.Details) && vm.Details is not null && Animate)
            DetailsShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
                new DoubleAnimation(460, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    void Launch_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LaunchPanelViewModel.IsVisible) && vm.Launch.IsVisible && Animate)
            LaunchShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    void Toast_Hold(object sender, MouseEventArgs e) => vm.Toast.SetHeld(ToastBox.IsMouseOver || ToastBox.IsKeyboardFocusWithin);
    void Toast_FocusChanged(object sender, DependencyPropertyChangedEventArgs e) => vm.Toast.SetHeld(ToastBox.IsMouseOver || ToastBox.IsKeyboardFocusWithin);
}
