using System.Windows;

namespace FreeGameLauncher.App.Services;

/// <summary>Standard message boxes, always owned by the active window.</summary>
public static class Dialogs
{
    static Window? Owner => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;

    public static bool Confirm(string text, string title = "Free Game Launcher") =>
        MessageBox.Show(Owner!, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public static void Info(string text, string title = "Free Game Launcher") =>
        MessageBox.Show(Owner!, text, title, MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>What failed and what to do next (success criterion 4).</summary>
    public static void Error(string what, string? next = null) =>
        MessageBox.Show(Owner!, next is null ? what : $"{what}\n\n{next}", "Free Game Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);

    public static string? AskText(string prompt, string initial = "") => Views.TextPromptWindow.Ask(Owner, prompt, initial);
}
