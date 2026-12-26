namespace FreeGameLauncher.Core.Data;

/// <summary>One bar of the Storage page: a launcher, a drive or a folder, with how many games it holds and their size.</summary>
public sealed record StorageGroup(string Key, int Games, long Bytes);

/// <summary>Where the installed games' space goes: by launcher, by drive, and by folder on a drive. Biggest first.</summary>
public static class StorageReport
{
    /// <summary>The game's own folder: where it is installed, or for a game added by hand the folder of its exe.</summary>
    public static string? FolderOf(Game g) => g.InstallPath ?? (g.ExePath is null ? null : Path.GetDirectoryName(g.ExePath));

    /// <summary>"G:\" for a game on drive G, or null when its folder is not known.</summary>
    public static string? DriveOf(Game g) => FolderOf(g) is { } f ? Path.GetPathRoot(f)?.ToUpperInvariant() : null;

    /// <summary>Installed games whose size is known. The rest cannot be counted.</summary>
    public static IEnumerable<Game> Sized(IEnumerable<Game> games) => games.Where(g => g.Installed && !g.Removed && g.SizeBytes is > 0);

    public static List<StorageGroup> ByLauncher(IEnumerable<Game> games) => Group(Sized(games), g => g.Source);

    public static List<StorageGroup> ByDrive(IEnumerable<Game> games) => Group(Sized(games), DriveOf);

    /// <summary>The folders on one drive that hold games: each game counts under the folder its own folder is in (a library folder).</summary>
    public static List<StorageGroup> ByFolder(IEnumerable<Game> games, string drive) =>
        Group(Sized(games).Where(g => DriveOf(g) == drive), g => FolderOf(g) is { } f ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(f)) ?? f : null);

    static List<StorageGroup> Group(IEnumerable<Game> games, Func<Game, string?> key) =>
        games.Select(g => (Key: key(g), Game: g)).Where(x => x.Key is not null)
            .GroupBy(x => x.Key!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new StorageGroup(g.Key, g.Count(), g.Sum(x => x.Game.SizeBytes ?? 0)))
            .OrderByDescending(g => g.Bytes).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
}
