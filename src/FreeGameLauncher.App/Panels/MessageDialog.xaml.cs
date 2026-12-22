using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FreeGameLauncher.App.ViewModels;

namespace FreeGameLauncher.App.Panels;

public partial class MessageDialog : UserControl
{
    public MessageDialog()
    {
        InitializeComponent();
        // When a dialog opens, focus moves inside it.
        Loaded += (_, _) =>
        {
            if (DataContext is DialogViewModel { HasInput: true }) { InputBox.Focus(); InputBox.SelectAll(); }
            else MoveFocus(new TraversalRequest(FocusNavigationDirection.Last));
        };
    }

    DialogViewModel? Vm => DataContext as DialogViewModel;

    /// <summary>Enter presses the main button. In "Choose keys" the box records the key combination instead of text.</summary>
    void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (!vm.CapturesKeys)
        {
            if (e.Key == Key.Enter && vm.Buttons.LastOrDefault(b => b.IsPrimary) is { } main) { vm.PressCommand.Execute(main); e.Handled = true; }
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape) return;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (Keyboard.Modifiers == ModifierKeys.None) { vm.Input = ""; return; }
        try { vm.Input = new KeyGesture(key, Keyboard.Modifiers).GetDisplayStringForCulture(CultureInfo.InvariantCulture); }
        catch (NotSupportedException) { vm.Input = ""; }
    }
}
