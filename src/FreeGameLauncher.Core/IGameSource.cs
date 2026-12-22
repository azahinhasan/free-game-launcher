namespace FreeGameLauncher.Core;

/// <summary>One place games come from: Steam, Epic, Ubisoft, GOG or Manual.</summary>
public interface IGameSource
{
    string Id { get; }
    Task<SourceStatus> DetectAsync(CancellationToken ct);
    Task<ScanResult> ScanAsync(CancellationToken ct);
}

public sealed record SourceStatus(bool Installed, string? InstallPath);

/// <summary>A game as found by a scan. Identified by source + SourceId.</summary>
public sealed record ScannedGame(string Source, string SourceId, string Title, string? InstallPath, long? SizeBytes);

/// <summary>Completed is false when the scan could not finish (e.g. drive missing); sync must then change nothing.</summary>
public sealed record ScanResult(IReadOnlyList<ScannedGame> Games, IReadOnlyList<string> Warnings, bool Completed);
