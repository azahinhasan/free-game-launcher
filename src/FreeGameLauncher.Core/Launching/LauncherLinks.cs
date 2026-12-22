using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Core.Launching;

/// <summary>Links into each launcher. Epic, Ubisoft and GOG links are not verified on a real PC (see FINDINGS).</summary>
public static class LauncherLinks
{
    public static string? OpenInLauncher(Game g) => g.Source switch
    {
        SourceIds.Steam => $"steam://nav/games/details/{g.SourceId}",
        SourceIds.Epic => "com.epicgames.launcher://store/library",
        SourceIds.Ubisoft => "uplay://",
        SourceIds.Gog => $"goggalaxy://openGameView/{g.SourceId}",
        SourceIds.BattleNet => "battlenet://",
        _ => null,
    };

    /// <summary>
    /// What to start to uninstall through the game's own launcher, or null when that launcher has no direct link:
    /// then the app opens the launcher and tells the user to uninstall there.
    /// </summary>
    public static (string Target, string? Args)? Uninstall(Game g, IRegistry registry)
    {
        switch (g.Source)
        {
            case SourceIds.Steam:
                return ($"steam://uninstall/{g.SourceId}", null);
            case SourceIds.Gog:
                const string key = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";
                if (registry.GetValueAnyView(Hive.LocalMachine, key + g.SourceId + "_is1", "UninstallString") is string cmd)
                {
                    // "C:\...\unins000.exe" /args
                    var exe = cmd.StartsWith('"') ? cmd[1..cmd.IndexOf('"', 1)] : cmd.Split(' ')[0];
                    return (exe, cmd[Math.Min(cmd.Length, exe.Length + (cmd.StartsWith('"') ? 2 : 0))..].Trim());
                }
                return null;
            default:
                return null;
        }
    }
}
