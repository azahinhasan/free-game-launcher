using System.Diagnostics;

namespace FreeGameLauncher.Core.Sources;

/// <summary>Helpers for games the user adds by hand.</summary>
public static class ManualGames
{
    static readonly string[] Excluded = ["unins*", "setup*", "*redist*", "*crash*", "dxsetup*", "vc_redist*", "vcredist*", "dotnet*", "*installer*", "*updater*", "*launcherhelper*", "ue4prereq*", "easyanticheat*", "be_service*"];

    /// <summary>Title from the file's product name, else its folder name.</summary>
    public static string SuggestTitle(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            if (!string.IsNullOrWhiteSpace(info.ProductName) && !info.ProductName.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                return info.ProductName.Trim();
        }
        catch (Exception) { /* fall back to folder name */ }
        return new DirectoryInfo(Path.GetDirectoryName(exePath)!).Name;
    }

    public static bool IsLikelyGame(string exePath)
    {
        var name = Path.GetFileNameWithoutExtension(exePath);
        return !Excluded.Any(p => Matches(name, p));
    }

    static bool Matches(string name, string pattern) => pattern switch
    {
        ['*', .. var mid, '*'] => name.Contains(mid, StringComparison.OrdinalIgnoreCase),
        [.. var start, '*'] => name.StartsWith(start, StringComparison.OrdinalIgnoreCase),
        _ => name.Equals(pattern, StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>Likely game exes in a folder, for the user to tick. Never added silently.</summary>
    public static IReadOnlyList<string> ScanFolder(string folder, CancellationToken ct)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(folder, "*.exe", options)
            .TakeWhile(_ => !ct.IsCancellationRequested)
            .Where(IsLikelyGame)
            // One exe per game folder: prefer the shallowest, then the biggest.
            .GroupBy(f => Path.GetRelativePath(folder, f).Split('\\')[0], StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(f => f.Count(c => c == '\\')).ThenByDescending(f => new FileInfo(f).Length).First())
            .ToList();
    }
}
