using System.Diagnostics;

namespace FreeGameLauncher.Core.Sources;

/// <summary>Helpers for games the user adds by hand.</summary>
public static class ManualGames
{
    // Helpers that ship next to games, cracks and emulator repacks; none of them starts the game.
    static readonly string[] Excluded = ["unins*", "*setup*", "*redist*", "*crash*", "vcredist*", "dotnet*", "*install*", "*updater*", "*helper*",
        "ue4prereq*", "easyanticheat*", "be_service*", "*uninstall*", "*cleanup*", "*repair*", "bssndrpt*", "bugsplat*", "rapidcrc*",
        "quicksfv*", "language.changer*", "qtwebengine*", "switch_to*", "*-cmd", "*-cli", "*-room"];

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
        ['*', .. var end] => name.EndsWith(end, StringComparison.OrdinalIgnoreCase),
        _ => name.Equals(pattern, StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>The game folder (first level under <paramref name="root"/>) holding <paramref name="path"/>, or null when it sits in the root.</summary>
    public static string? GameFolder(string root, string path) =>
        Path.GetRelativePath(root, path).Split('\\') is { Length: > 1 } parts ? Path.Combine(root, parts[0]) : null;

    /// <summary>A scanned game is named after its folder: exe product names are often a tool or engine ("REDlauncher", "Ryujinx").</summary>
    public static string TitleFor(string root, string path) =>
        GameFolder(root, path) is { } dir ? Path.GetFileName(dir) : SuggestTitle(path);

    static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>"Cyberpunk2077.exe" in "Cyberpunk 2077", "witcher3.exe" in "The Witcher 3 Wild Hunt".</summary>
    static bool NamedLike(string file, string folder)
    {
        var (a, b) = (Letters(Path.GetFileNameWithoutExtension(file)), Letters(folder));
        return a.Length >= 4 && (b.Contains(a) || a.Contains(b));
    }

    /// <summary>
    /// One start file per game folder: an exe named like the folder, else a launcher, else the shallowest then biggest exe.
    /// A .bat in the game folder counts too: emulator repacks start that way.
    /// </summary>
    public static IReadOnlyList<string> ScanFolder(string folder, CancellationToken ct)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
        var exes = Directory.EnumerateFiles(folder, "*.exe", options).TakeWhile(_ => !ct.IsCancellationRequested);
        var flat = new EnumerationOptions { IgnoreInaccessible = true };
        var bats = Directory.EnumerateDirectories(folder, "*", flat).SelectMany(d => Directory.EnumerateFiles(d, "*.bat", flat));
        return exes.Concat(bats)
            .Where(IsLikelyGame)
            .Where(f => !Path.GetRelativePath(folder, f).Contains("redist", StringComparison.OrdinalIgnoreCase)) // e.g. Redistributables\Rockstar-Games-Launcher.exe
            .GroupBy(f => Path.GetRelativePath(folder, f).Split('\\')[0], StringComparer.OrdinalIgnoreCase)
            .Select(g => g
                .OrderByDescending(f => NamedLike(f, g.Key))
                .ThenByDescending(f => Path.GetFileName(f).Contains("launcher", StringComparison.OrdinalIgnoreCase))
                .ThenBy(f => f.Count(c => c == '\\'))
                .ThenByDescending(f => new FileInfo(f).Length)
                .First())
            .ToList();
    }
}
