using System.Windows;
using FreeGameLauncher.Core.Settings;
using Microsoft.Win32;

namespace FreeGameLauncher.App.Services;

/// <summary>Light or dark colours, Windows' own light/dark choices, and whether to animate.</summary>
public static class ThemeService
{
    const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>Raised when Windows changes light/dark for apps or for the taskbar.</summary>
    public static event Action? WindowsThemeChanged;

    static ThemeService() =>
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                Application.Current?.Dispatcher.InvokeAsync(() => WindowsThemeChanged?.Invoke());
        };

    static bool ReadLight(string value) =>
        Registry.CurrentUser.OpenSubKey(Personalize)?.GetValue(value) is int i && i == 1;

    /// <summary>Windows apps use the light theme.</summary>
    public static bool AppsUseLight => ReadLight("AppsUseLightTheme");

    /// <summary>The taskbar is light, so the tray icon must be the dark-ink one.</summary>
    public static bool TaskbarIsLight => ReadLight("SystemUsesLightTheme");

    /// <summary>Replaces the first merged dictionary (the colours). DynamicResource users update at once.</summary>
    public static void Apply(ThemeChoice choice)
    {
        var light = choice == ThemeChoice.Light || choice == ThemeChoice.System && AppsUseLight;
        var dicts = Application.Current.Resources.MergedDictionaries;
        var uri = new Uri($"Themes/Colors.{(light ? "Light" : "Dark")}.xaml", UriKind.Relative);
        if (dicts.Count > 0 && dicts[0].Source == uri) return;
        dicts[0] = new ResourceDictionary { Source = uri };
    }

    /// <summary>False when the user or Windows asked for less motion.</summary>
    public static bool Animate(MotionChoice reduce) => reduce switch
    {
        MotionChoice.On => false,
        MotionChoice.Off => true,
        _ => SystemParameters.ClientAreaAnimation,
    };
}
