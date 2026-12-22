using FreeGameLauncher.Core.Platform;

namespace FreeGameLauncher.Core.Sources;

/// <summary>One program in Windows' installed-apps list (the Uninstall registry keys).</summary>
public sealed record UninstallEntry(string Key, string Name, string? Location, string? Icon, string Uninstall)
{
    /// <summary>The exe in DisplayIcon ("C:\x\game.exe",0), or null.</summary>
    public string? IconExe => Icon is { Length: > 0 } i
        && i.Split(',')[0].Trim().Trim('"') is var p && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p : null;

    public string? Dir => Location is { Length: > 0 } l ? Path.GetFullPath(l.Replace('/', '\\')).TrimEnd('\\') : null;

    /// <summary>Value of a --name=value argument in the uninstall command, or null.</summary>
    public string? Arg(string name)
    {
        var i = Uninstall.IndexOf($"--{name}=", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var v = Uninstall[(i + name.Length + 3)..].Split(' ')[0].Trim('"');
        return v.Length > 0 ? v : null;
    }
}

/// <summary>Reads the Uninstall keys: launchers that keep no readable game list still register every game here.</summary>
public static class UninstallEntries
{
    const string Root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    const string Root32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static IReadOnlyList<UninstallEntry> Read(IRegistry reg)
    {
        var list = new List<UninstallEntry>();
        foreach (var (hive, root) in new[] { (Hive.LocalMachine, Root), (Hive.LocalMachine, Root32), (Hive.CurrentUser, Root) })
            foreach (var key in reg.GetSubKeyNamesAnyView(hive, root))
            {
                var path = $@"{root}\{key}";
                if (reg.GetValueAnyView(hive, path, "DisplayName") is not string name || name.Length == 0) continue;
                list.Add(new UninstallEntry(key, name.Trim(),
                    reg.GetValueAnyView(hive, path, "InstallLocation") as string,
                    reg.GetValueAnyView(hive, path, "DisplayIcon") as string,
                    reg.GetValueAnyView(hive, path, "UninstallString") as string ?? ""));
            }
        return list.DistinctBy(e => e.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Adds a game whose folder exists; a folder on a missing drive makes the scan incomplete instead.</summary>
    internal static void AddIfPresent(List<ScannedGame> games, List<string> warnings, ref bool completed, string? dir, string title, Func<ScannedGame> make)
    {
        if (dir is null) { warnings.Add($"{title} has no install folder"); return; }
        if (Directory.Exists(dir)) { games.Add(make()); return; }
        if (!Directory.Exists(Path.GetPathRoot(dir))) { completed = false; warnings.Add($"Drive not available for {title}"); }
    }
}
