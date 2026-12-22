using System.Windows;

namespace FreeGameLauncher.App.Views;

public partial class TextPromptWindow : Window
{
    public TextPromptWindow() => InitializeComponent();

    public static string? Ask(Window? owner, string prompt, string initial = "")
    {
        var w = new TextPromptWindow { Owner = owner };
        w.Prompt.Text = prompt;
        w.Input.Text = initial;
        w.Loaded += (_, _) => { w.Input.Focus(); w.Input.SelectAll(); };
        return w.ShowDialog() == true ? w.Input.Text : null;
    }

    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
