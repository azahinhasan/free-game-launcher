using System.Windows.Controls;

namespace FreeGameLauncher.App.Panels;

public partial class AddGameDialog : UserControl
{
    public AddGameDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => FileBox.Focus(); // focus moves inside the dialog
    }
}
