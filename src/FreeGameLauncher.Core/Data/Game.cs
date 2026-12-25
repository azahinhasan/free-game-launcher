namespace FreeGameLauncher.Core.Data;

/// <summary>A game as the library shows it: scanned data, the user's edits, and playtime.</summary>
public sealed class Game
{
    public long Id { get; init; }
    public string Source { get; init; } = "";
    public string SourceId { get; init; } = "";
    public string ScannedTitle { get; init; } = "";
    public string? InstallPath { get; init; }
    public string? ExePath { get; init; }
    public string LaunchTarget { get; init; } = "";
    public long? SizeBytes { get; init; }
    public bool Installed { get; init; }
    public string? DetectedAccount { get; init; }
    public DateTime FirstSeen { get; init; }
    public DateTime LastSeen { get; init; }
    public bool IsNew { get; init; }
    public bool Removed { get; init; }

    // User data: sync never writes these.
    public string? CustomTitle { get; init; }
    public string? CustomCover { get; init; }
    public bool Favourite { get; init; }
    public bool Hidden { get; init; }
    public string? Notes { get; init; }
    public string? AccountId { get; init; }
    public string? Arguments { get; init; }
    public string? WorkingDir { get; init; }
    public bool RunAsAdmin { get; init; }
    public string? ProcessName { get; init; }

    public TimeSpan Playtime { get; init; }
    public DateTime? LastPlayed { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];

    public string Title => string.IsNullOrWhiteSpace(CustomTitle) ? ScannedTitle : CustomTitle;
    /// <summary>The account to play with: the user's choice, else the detected one.</summary>
    public string? Account => AccountId ?? DetectedAccount;
    public bool IsManual => Source == SourceIds.Manual;
    public bool FileMissing => IsManual && !Installed;

    public GameEdits Edits => new(CustomTitle, CustomCover, Notes, AccountId, Arguments, WorkingDir, RunAsAdmin, ProcessName);
}

/// <summary>Fields the user can edit on a game. Null means "use the scanned value".</summary>
public sealed record GameEdits(
    string? CustomTitle, string? CustomCover, string? Notes, string? AccountId,
    string? Arguments, string? WorkingDir, bool RunAsAdmin, string? ProcessName);

public sealed record Account(string Source, string SourceAccountId, string LoginName, string DisplayName,
    string? Nickname, string? Colour, DateTime? LastUsed, bool Forgotten)
{
    string BaseName => string.IsNullOrWhiteSpace(Nickname) ? DisplayName : Nickname;
    /// <summary>Set when another saved login shows the same name; Name then adds the login name to tell them apart.</summary>
    public bool SameNameAsAnother { get; init; }
    public string Name => SameNameAsAnother ? $"{BaseName} ({LoginName})" : BaseName;

    /// <summary>
    /// The letter on each account's colour: its first letter, or, when another account starts the same, the first letter
    /// where the two names differ ("EA main" and "EA shooters" give M and S).
    /// </summary>
    public static IReadOnlyList<string> Initials(IReadOnlyList<string> names) => names.Select((name, i) =>
    {
        if (name.Length == 0) return "?";
        var at = 0;
        for (var j = 0; j < names.Count; j++)
        {
            if (j == i || names[j].Length == 0 || char.ToUpperInvariant(names[j][0]) != char.ToUpperInvariant(name[0])) continue;
            var same = 0;
            while (same < name.Length && same < names[j].Length && char.ToUpperInvariant(name[same]) == char.ToUpperInvariant(names[j][same])) same++;
            at = Math.Max(at, same);
        }
        // Equal names, or the difference is a space or a sign: the first letter is the best there is.
        return (at < name.Length && char.IsLetterOrDigit(name[at]) ? name[at] : name[0]).ToString().ToUpperInvariant();
    }).ToList();

    /// <summary>Marks accounts of one launcher whose names would look the same.</summary>
    public static List<Account> TellApart(IEnumerable<Account> accounts)
    {
        var list = accounts.ToList();
        var twice = list.GroupBy(a => (a.Source, a.BaseName.ToLowerInvariant())).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        return list.Select(a => twice.Contains(a) ? a with { SameNameAsAnother = true } : a).ToList();
    }
}

public sealed record Session(long Id, long GameId, string? AccountId, DateTime StartedAt, DateTime? EndedAt, string? Result);

public sealed record RemovedGame(long GameId, string Source, string SourceId, string Title, DateTime RemovedAt);

public sealed record SyncSummary(int Added, int Updated, int NotInstalled, IReadOnlyList<string> Warnings)
{
    public override string ToString()
    {
        var parts = new List<string> { $"{Added} added" };
        if (NotInstalled > 0) parts.Add($"{NotInstalled} not installed");
        if (Warnings.Count > 0) parts.Add($"{Warnings.Count} warning{(Warnings.Count == 1 ? "" : "s")}");
        return string.Join(", ", parts);
    }
}
