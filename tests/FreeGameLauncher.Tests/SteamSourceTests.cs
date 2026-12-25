using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class SteamSourceTests
{
    [Fact]
    public async Task Scan_FindsInstalledGamesInAllLibraries_AndSkipsToolsAndPartialInstalls()
    {
        using var f = new SteamFixture();
        f.Manifest(f.SteamPath, "10", "Game One");
        f.Manifest(f.Library2, "20", "Game Two", stateFlags: 6); // installed + update required
        f.Manifest(f.Library2, "30", "Downloading", stateFlags: 1026);
        // Being updated: installed before, and its folder is there. It stays in the library.
        f.Manifest(f.Library2, "60", "Updating", stateFlags: 1026, lastUpdated: 1700000000);
        Directory.CreateDirectory(Path.Combine(f.Library2, "steamapps", "common", "Updating"));
        f.Manifest(f.SteamPath, "228980", "Steamworks Common Redistributables");
        f.Manifest(f.SteamPath, "40", "Proton 9.0");
        f.Dir.Write("Steam/steamapps/appmanifest_50.acf", "this is { not valid");

        var r = await new SteamSource(f.Steam).ScanAsync(default);

        Assert.True(r.Completed);
        Assert.Equal(["10", "20", "60"], r.Games.Select(g => g.SourceId).Order());
        Assert.Single(r.Warnings);
        Assert.Equal("steam://rungameid/10", r.Games.Single(g => g.SourceId == "10").LaunchTarget);
    }

    [Fact]
    public async Task Scan_MissingLibraryDrive_IsNotCompleted()
    {
        using var f = new SteamFixture();
        Directory.Delete(Path.Combine(f.Library2, "steamapps"));
        var r = await new SteamSource(f.Steam).ScanAsync(default);
        Assert.False(r.Completed);
    }

    [Fact]
    public async Task Owner_UsesLastOwnerWhenSaved_ElseSinglePlayer_ElseUnknown()
    {
        using var f = new SteamFixture();
        f.Manifest(f.SteamPath, "1", "Owned by B", lastOwner: SteamFixture.IdB);
        f.Manifest(f.SteamPath, "2", "Family member owns it", lastOwner: "76561198999999999");
        f.Manifest(f.SteamPath, "3", "Played by both", lastOwner: "76561198999999999");
        f.Manifest(f.SteamPath, "4", "Never played");
        f.Played(SteamFixture.IdA, "2", "3");
        f.Played(SteamFixture.IdB, "3");

        var owners = (await new SteamSource(f.Steam).ScanAsync(default)).Games.ToDictionary(g => g.SourceId, g => g.DetectedAccount);

        Assert.Equal(SteamFixture.IdB, owners["1"]);
        Assert.Equal(SteamFixture.IdA, owners["2"]);
        Assert.Null(owners["3"]);
        Assert.Null(owners["4"]);
    }

    [Fact]
    public void Accounts_AreRead_AndIdsConvert()
    {
        using var f = new SteamFixture();
        var accounts = SteamAccounts.Read(f.Steam.LoginUsersFile);
        Assert.Equal(["alice", "bob"], accounts.Select(a => a.AccountName));
        Assert.True(accounts[0].AutoLogin);
        Assert.Equal(SteamFixture.IdA, SteamInstall.ToSteamId64(accounts[0].AccountId));
    }
}
