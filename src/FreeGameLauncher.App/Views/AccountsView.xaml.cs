using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Views;

public partial class AccountsView : UserControl
{
    public AccountsView() => InitializeComponent();

    void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is AccountsViewModel vm) vm.SetWidth(Page.ActualWidth, Window.GetWindow(this)?.ActualWidth ?? Page.ActualWidth);
    }

    /// <summary>"⋯" opens its menu below it; the arrow keys move in it and Esc closes it.</summary>
    void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } b) return;
        menu.PlacementTarget = b;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ---- rename in place: Enter or clicking away saves, Esc cancels ----

    void NameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } box)
            Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); });
    }

    void NameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: AccountRowViewModel row }) return;
        if (e.Key == Key.Enter) { row.SaveNameCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape) { row.CancelRenameCommand.Execute(null); e.Handled = true; }
    }

    void NameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: AccountRowViewModel { IsEditing: true } row }) row.SaveNameCommand.Execute(null);
    }
}
