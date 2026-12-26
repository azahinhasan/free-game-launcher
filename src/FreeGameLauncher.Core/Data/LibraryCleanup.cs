namespace FreeGameLauncher.Core.Data;

/// <summary>What Settings offers to tidy: big games nobody plays any more.</summary>
public static class LibraryCleanup
{
    public const int UnplayedMonths = 6;

    /// <summary>
    /// Installed games of a known size that were not played for <see cref="UnplayedMonths"/> months, biggest first.
    /// A game never played counts from the day the app first saw it, so one installed last week is not offered.
    /// </summary>
    public static List<Game> BigAndUnplayed(IEnumerable<Game> games, DateTime now, int max = 8)
    {
        var before = now.AddMonths(-UnplayedMonths);
        return games.Where(g => g.Installed && !g.Removed && g.SizeBytes is > 0 && (g.LastPlayed ?? g.FirstSeen) < before)
            .OrderByDescending(g => g.SizeBytes).Take(max).ToList();
    }

    /// <summary>"1.25 TB", "12.3 GB", or "640 MB" under one GB.</summary>
    public static string Size(long bytes) =>
        bytes >= 1_099_511_627_776 ? $"{bytes / 1_099_511_627_776.0:0.##} TB"
        : bytes >= 1_073_741_824 ? $"{bytes / 1_073_741_824.0:0.#} GB" : $"{Math.Max(1, bytes / 1_048_576)} MB";
}
