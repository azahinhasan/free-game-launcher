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
    public static string CreateDesktopShortcut(Game game)
    {
        var name = string.Concat(game.Title.Split(Path.GetInvalidFileNameChars())).Trim();
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{name}.lnk");
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is not available.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = Environment.ProcessPath;
            link.Arguments = $"--play {game.Id}";
            link.WorkingDirectory = AppContext.BaseDirectory;
            link.Description = $"Play {game.Title} with Free Game Launcher";
            if (game.ExePath is { } exe && File.Exists(exe)) link.IconLocation = exe + ",0";
            link.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        return path;
    }
}
