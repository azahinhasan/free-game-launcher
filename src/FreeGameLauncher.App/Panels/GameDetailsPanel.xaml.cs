using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Panels;

public partial class GameDetailsPanel : UserControl
{
    public GameDetailsPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => CloseButton.Focus(); // focus moves inside the panel
    }

    /// <summary>No Save button: a field saves when it loses focus.</summary>
    void Field_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb) BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateSource();
        if (DataContext is GameDetailsViewModel vm) _ = vm.SaveAsync();
    }
}
