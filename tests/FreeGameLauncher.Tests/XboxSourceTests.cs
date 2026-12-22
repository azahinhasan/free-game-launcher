using System.Text;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class XboxSourceTests
{
    const string Microsoft = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    [Fact]
    public void PublisherId_MatchesWindows()
    {
        // Every Microsoft package family name ends in this (e.g. Microsoft.WindowsCalculator_8wekyb3d8bbwe).
        Assert.Equal("8wekyb3d8bbwe", XboxSource.PublisherId(Microsoft));
    }

    [Fact]
    public async Task Scan_FindsGamesInTheFolderGamingRootNames()
    {
        using var d = new TempDir();
        var drive = d.Combine("D");
        Directory.CreateDirectory(drive);
        File.WriteAllBytes(Path.Combine(drive, ".GamingRoot"), [.. Encoding.ASCII.GetBytes("RGBX"), 1, 0, 0, 0, .. Encoding.Unicode.GetBytes("XboxGames\0")]);
        d.Write("D/XboxGames/Forza Horizon 5/Content/MicrosoftGame.config", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Game configVersion="1">
              <Identity Name="Microsoft.624F8B84B80" Publisher="{Microsoft}" Version="1.0.0.0" />
              <ExecutableList><Executable Name="ForzaHorizon5.exe" Id="Game" TargetDeviceFamily="PC" /></ExecutableList>
              <ShellVisuals DefaultDisplayName="Forza Horizon 5" PublisherDisplayName="Xbox Game Studios" />
            </Game>
            """);
        d.Write("D/XboxGames/Odd/Content/MicrosoftGame.config", $"""
            <Game><Identity Name="Some.Game" Publisher="{Microsoft}" /><ShellVisuals DefaultDisplayName="ms-resource:Title" /></Game>
            """);
        Directory.CreateDirectory(d.Combine("D", "XboxGames", "GameSave"));

        var source = new XboxSource(driveRoots: [drive]);
        var games = (await source.ScanAsync(default)).Games.OrderBy(g => g.Title).ToList();

        Assert.True((await source.DetectAsync(default)).Installed);
        Assert.Equal(["Forza Horizon 5", "Odd"], games.Select(g => g.Title));
        var forza = games[0];
        Assert.Equal((SourceIds.Xbox, "Microsoft.624F8B84B80"), (forza.Source, forza.SourceId));
        Assert.Equal(@"shell:AppsFolder\Microsoft.624F8B84B80_8wekyb3d8bbwe!Game", forza.LaunchTarget);
        Assert.Equal(d.Combine("D", "XboxGames", "Forza Horizon 5", "Content", "ForzaHorizon5.exe"), forza.ExePath);
        Assert.EndsWith("!Game", games[1].LaunchTarget); // no executable listed: the usual id
    }

    [Fact]
    public async Task NoGamingRoot_IsNotInstalled()
    {
        using var d = new TempDir();
        Assert.False((await new XboxSource(driveRoots: [d.Path]).DetectAsync(default)).Installed);
        Assert.Empty(XboxSource.GamingRoot(d.Combine("missing")));
    }
}
