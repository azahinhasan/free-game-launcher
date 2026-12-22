namespace FreeGameLauncher.Core;

public static class SourceIds
{
    public const string Steam = "steam", Epic = "epic", Ubisoft = "ubisoft", Gog = "gog", BattleNet = "battlenet", Ea = "ea", Riot = "riot", Xbox = "xbox",
        Folder = "folder", Manual = "manual";
    public static readonly string[] All = [Steam, Epic, Ubisoft, Gog, BattleNet, Ea, Riot, Xbox, Folder, Manual];

    /// <summary>Started by running an exe directly (not a launcher link).</summary>
    public static bool StartsExe(string source) => source is Gog or Ea or Folder or Manual;

    public static string DisplayName(string source) => source switch
    {
        Steam => "Steam", Epic => "Epic Games", Ubisoft => "Ubisoft Connect", Gog => "GOG", BattleNet => "Battle.net", Ea => "EA app",
        Riot => "Riot Client", Xbox => "Xbox", Folder => "Game folders", Manual => "Manual", _ => source,
    };
}

/// <summary>One place games come from: Steam, Epic, Ubisoft, GOG or Manual.</summary>
public interface IGameSource
{
    string Id { get; }
    Task<SourceStatus> DetectAsync(CancellationToken ct);
    Task<ScanResult> ScanAsync(CancellationToken ct);
}

public sealed record SourceStatus(bool Installed, string? InstallPath, string? Message = null);

/// <summary>
/// A game as found by a scan, identified by Source + SourceId.
/// LaunchTarget is a URI (steam://...) or an exe path; DetectedAccount is a source account id (SteamID64) or null.
/// Playtime and LastPlayed are what the launcher itself recorded, when it keeps them where we can read them.
/// </summary>
public sealed record ScannedGame(
    string Source, string SourceId, string Title, string? InstallPath, string? ExePath, string LaunchTarget,
    long? SizeBytes, string? DetectedAccount = null, TimeSpan? Playtime = null, DateTime? LastPlayed = null);

/// <summary>Completed is false when the scan could not finish (e.g. drive missing); sync must then change nothing.</summary>
public sealed record ScanResult(IReadOnlyList<ScannedGame> Games, IReadOnlyList<string> Warnings, bool Completed)
{
    public static ScanResult Failed(string warning) => new([], [warning], false);
}
