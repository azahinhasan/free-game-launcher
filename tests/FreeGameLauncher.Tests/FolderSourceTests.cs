using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class FolderSourceTests
{
    [Fact]
    public async Task Scan_FindsOneGamePerSubfolder_SkipsHandAddedAndReportsMissingFolder()
    {
        using var d = new TempDir();
        d.Write("Games/Alpha/alpha.exe", "x");
        d.Write("Games/Alpha/unins000.exe", "");
        var beta = d.Write("Games/Beta/bin/beta.exe", "x");
        var handAdded = d.Write("Games/Gamma/gamma.exe", "x");

        var r = await new FolderSource([d.Combine("Games"), d.Combine("Gone")], new HashSet<string>([handAdded], StringComparer.OrdinalIgnoreCase)).ScanAsync(default);

        Assert.Equal(["alpha.exe", "beta.exe"], r.Games.Select(g => Path.GetFileName(g.ExePath)).Order());
        var b = r.Games.Single(g => g.ExePath == beta);
        Assert.Equal(d.Combine("Games", "Beta"), b.InstallPath);
        Assert.Equal((d.Combine("Games", "Beta").ToLowerInvariant(), "Beta"), (b.SourceId, b.Title)); // the folder, not the exe
        Assert.False(r.Completed); // "Gone" is missing, so nothing gets marked not installed
    }
}
