using System.Diagnostics;
using System.IO;
using FreeGameLauncher.Core.Data;
using Microsoft.Win32;

namespace FreeGameLauncher.App.Services;

/// <summary>Start with Windows, desktop shortcuts, and opening folders and links.</summary>
public static class WindowsIntegration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "FreeGameLauncher";
    /// <summary>Passed only by the Windows startup entry; with "Start minimised" on, the window stays hidden.</summary>
    public const string StartupArg = "--tray";

    /// <summary>The real value: Windows (Task Manager) can turn the entry off too.</summary>
    public static bool StartsWithWindows() => Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue(RunName) is string;

    public static void SetStartWithWindows(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(RunName, $"\"{Environment.ProcessPath}\" {StartupArg}");
        else key.DeleteValue(RunName, throwOnMissingValue: false);
    }

    public static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();

    public static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder)) Open(folder);
    }

    /// <summary>A desktop shortcut that starts the game through Free Game Launcher, including the account switch.</summary>
    public static string CreateDesktopShortcut(Game game) =>
        MakeShortcut(game.Title, $"--play {game.Id}", $"Play {game.Title} with Free Game Launcher", game.ExePath is { } exe && File.Exists(exe) ? exe + ",0" : null);

    /// <summary>A desktop shortcut that switches the launcher to this account.</summary>
    public static string CreateAccountShortcut(string source, string accountId, string name) =>
        MakeShortcut(name, $"--switch {source} {accountId}", $"Switch to {name} with Free Game Launcher", null);

    static string MakeShortcut(string title, string args, string description, string? icon)
    {
        var name = string.Concat(title.Split(Path.GetInvalidFileNameChars())).Trim();
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{name}.lnk");
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is not available.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            // A shortcut with this name that is not ours (the launcher's own "Fortnite") must stay: ours gets another name.
            if (File.Exists(path) && !string.Equals((string)shell.CreateShortcut(path).TargetPath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(Path.GetDirectoryName(path)!, $"{name} (Free Game Launcher).lnk");
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = Environment.ProcessPath;
            link.Arguments = args;
            link.WorkingDirectory = AppContext.BaseDirectory;
            link.Description = description;
            if (icon is not null) link.IconLocation = icon;
            link.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        return path;
    }
}
