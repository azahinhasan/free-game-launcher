using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public class SourceTests
{
    [Fact]
    public async Task Epic_ReadsGames_SkipsDlcEngineAndIncomplete()
    {
        using var d = new TempDir();
        var game = d.Combine("Games", "Fortnite");
        Directory.CreateDirectory(game);
        string Item(string app, string name, string extra = "") => $$"""
            { "AppName": "{{app}}", "DisplayName": "{{name}}", "InstallLocation": "{{game.Replace("\\", "\\\\")}}",
              "LaunchExecutable": "bin/game.exe", "CatalogNamespace": "ns", "CatalogItemId": "item", "AppCategories": ["public","games"] {{extra}} }
            """;
        d.Write("m/a.item", Item("Fortnite", "Fortnite"));
        d.Write("m/b.item", Item("Dlc1", "Some DLC", """, "AppCategories": ["addons"]"""));
        d.Write("m/c.item", Item("UE_5.4", "Unreal Engine"));
        d.Write("m/d.item", Item("Half", "Half installed", """, "bIsIncompleteInstall": true"""));
        d.Write("m/e.item", "{ broken");

        var r = await new EpicSource(new FakeRegistry(), d.Combine("m"), d.Combine("none.jsonl")).ScanAsync(default);

        var g = Assert.Single(r.Games);
        Assert.Equal("com.epicgames.launcher://apps/ns%3Aitem%3AFortnite?action=launch&silent=true", g.LaunchTarget);
        Assert.Single(r.Warnings);
        Assert.True(r.Completed);
    }

    [Fact]
    public async Task Ubisoft_UsesFolderNameAsTitle_AndWarnsWhenEmpty()
    {
        using var d = new TempDir();
        var reg = new FakeRegistry().Set(Hive.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher", "InstallDir", d.Path);
        var r = await new UbisoftSource(reg).ScanAsync(default);
        Assert.Empty(r.Games);
        Assert.Contains("Add them manually", r.Warnings.Single());

        var game = d.Combine("Skull and Bones");
        Directory.CreateDirectory(game);
        reg.Set(Hive.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\1713", "InstallDir", game.Replace('\\', '/') + "/");
        r = await new UbisoftSource(reg).ScanAsync(default);
        var g = Assert.Single(r.Games);
        Assert.Equal(("1713", "Skull and Bones", "uplay://launch/1713/0"), (g.SourceId, g.Title, g.LaunchTarget));
    }

    [Fact]
    public async Task Gog_ReadsRegistryEntries()
    {
        using var d = new TempDir();
        var exe = d.Write("Witcher/witcher3.exe", "");
        var key = @"Software\WOW6432Node\GOG.com\Games\1207664663";
        var reg = new FakeRegistry()
            .Set(Hive.LocalMachine, key, "gameName", "The Witcher 3")
            .Set(Hive.LocalMachine, key, "path", d.Combine("Witcher"))
            .Set(Hive.LocalMachine, key, "exe", exe);
        var g = Assert.Single((await new GogSource(reg).ScanAsync(default)).Games);
        Assert.Equal(("The Witcher 3", exe), (g.Title, g.LaunchTarget));
    }

    [Theory]
    [InlineData("unins000.exe", false)]
    [InlineData("Setup.exe", false)]
    [InlineData("vc_redist.x64.exe", false)]
    [InlineData("CrashReporter.exe", false)]
    [InlineData("DXSETUP.exe", false)]
    [InlineData("Game.exe", true)]
    public void Manual_FiltersNonGames(string file, bool expected) => Assert.Equal(expected, ManualGames.IsLikelyGame(file));

    [Fact]
    public async Task Epic_NewLauncherJournal_ReplaysRecords_SkipsAddOnsDeletedAndUnfinished()
    {
        using var d = new TempDir();
        var rdr = d.Combine("RDR2").Replace("\\", "\\\\");
        var gta = d.Combine("GTA").Replace("\\", "\\\\");
        Directory.CreateDirectory(d.Combine("RDR2"));
        Directory.CreateDirectory(d.Combine("GTA"));
        var journal = d.Write("installations.jsonl", $$"""
            {"version":1,"entries":5}
            {"installationId":"A","complete":true,"dir":"{{rdr}}","platform":"Windows","namespace":"ns","itemId":"it","artifactId":"Heather","version":"1","launchExecutable":"PlayRDR2.exe"}
            {"installationId":"A","complete":false,"dir":"{{rdr}}","namespace":"ns","itemId":"it","artifactId":"Heather","pendingVersion":"2","launchExecutable":""}
            {"installationId":"B","complete":true,"dir":"{{rdr}}","namespace":"ns","itemId":"dlc","artifactId":"Dlc","version":"1","parentInstallationId":"A"}
            {"installationId":"C","complete":true,"dir":"{{gta}}","namespace":"ns","itemId":"g","artifactId":"Gta","version":"1"}
            {"installationId":"C","deleted":true}
            {"installationId":"D","complete":false,"dir":"{{gta}}","namespace":"ns","itemId":"n","artifactId":"New","pendingVersion":"1"}
            {"installationId":"E","dir":
            """);
        var reg = new FakeRegistry().Set(Hive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EpicGames-Heather", "DisplayName", "Red Dead Redemption 2");

        var r = await new EpicSource(reg, d.Combine("no-manifests"), journal).ScanAsync(default);

        var g = Assert.Single(r.Games); // mid-update still counts; add-on, deleted, never-finished and half-written lines do not
        Assert.Equal(("Heather", "Red Dead Redemption 2"), (g.SourceId, g.Title));
        Assert.Equal(Path.Combine(d.Combine("RDR2"), "PlayRDR2.exe"), g.ExePath); // an empty later value keeps the earlier one
        Assert.Equal("com.epicgames.launcher://apps/ns%3Ait%3AHeather?action=launch&silent=true", g.LaunchTarget);
    }

    [Fact]
    public async Task UninstallKeys_FindBattleNetEaAndRiotGames()
    {
        using var d = new TempDir();
        Directory.CreateDirectory(d.Combine("cod"));
        Directory.CreateDirectory(d.Combine("fc"));
        Directory.CreateDirectory(d.Combine("val"));
        const string U = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";
        const string Cu = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
        var reg = new FakeRegistry()
            .Set(Hive.LocalMachine, U + "Battle.net", "DisplayName", "Battle.net")
            .Set(Hive.LocalMachine, U + "Battle.net", "UninstallString", "\"C:\\Blizzard Uninstaller.exe\" --lang=enUS --uid=battle.net")
            .Set(Hive.LocalMachine, U + "MW3", "DisplayName", "Call of Duty")
            .Set(Hive.LocalMachine, U + "MW3", "InstallLocation", d.Combine("cod"))
            .Set(Hive.LocalMachine, U + "MW3", "UninstallString", "\"C:\\Blizzard Uninstaller.exe\" --lang=enUS --uid=pinta --displayname=\"x\"")
            .Set(Hive.LocalMachine, U + "Gone", "DisplayName", "Old game")
            .Set(Hive.LocalMachine, U + "Gone", "InstallLocation", d.Combine("deleted"))
            .Set(Hive.LocalMachine, U + "Gone", "UninstallString", "\"C:\\Blizzard Uninstaller.exe\" --uid=nina")
            .Set(Hive.LocalMachine, U + "{FC}", "DisplayName", "EA SPORTS FC 26")
            .Set(Hive.LocalMachine, U + "{FC}", "InstallLocation", d.Combine("fc") + "\\")
            .Set(Hive.LocalMachine, U + "{FC}", "DisplayIcon", $"\"{d.Combine("fc", "FC26.exe")}\"")
            .Set(Hive.LocalMachine, U + "{FC}", "UninstallString", "\"C:\\Program Files\\Common Files\\EAInstaller\\FC\\Cleanup.exe\" uninstall_game")
            .Set(Hive.LocalMachine, U + "{BF}", "DisplayName", "Battlefield 2042 (Steam copy)")
            .Set(Hive.LocalMachine, U + "{BF}", "DisplayIcon", @"C:\Steam\BF2042.exe")
            .Set(Hive.CurrentUser, Cu + "Riot Game valorant.live", "DisplayName", "VALORANT")
            .Set(Hive.CurrentUser, Cu + "Riot Game valorant.live", "InstallLocation", d.Combine("val").Replace('\\', '/'))
            .Set(Hive.CurrentUser, Cu + "Riot Game valorant.live", "UninstallString", "\"H:\\Riot\\RiotClientServices.exe\" --uninstall-product=valorant --uninstall-patchline=live");

        var bnet = await new BattleNetSource(reg).ScanAsync(default);
        Assert.Equal(("pinta", "battlenet://PNTA"), (bnet.Games.Single().SourceId, bnet.Games.Single().LaunchTarget));
        Assert.Equal("AUKS", BattleNetSource.LaunchCode("auks"));
        Assert.True((await new BattleNetSource(reg).DetectAsync(default)).Installed);
        Assert.Equal("Pro", BattleNetSource.LaunchCode("prometheus"));
        Assert.Equal("--exec=\"launch Pro\"", BattleNetSource.LaunchArgs("prometheus"));

        var ea = Assert.Single((await new EaSource(reg).ScanAsync(default)).Games); // not the Steam copy
        Assert.Equal((d.Combine("fc", "FC26.exe"), d.Combine("fc")), (ea.LaunchTarget, ea.InstallPath));

        var riot = Assert.Single((await new RiotSource(reg).ScanAsync(default)).Games);
        Assert.Equal((@"H:\Riot\RiotClientServices.exe", "valorant.live"), (riot.LaunchTarget, riot.SourceId));
        Assert.Equal("--launch-product=valorant --launch-patchline=live", RiotSource.LaunchArgs(riot.SourceId));

        // A folder the user chose decides detection, and Riot starts games with the client found there.
        var riotDir = d.Combine("riot");
        Directory.CreateDirectory(riotDir);
        File.WriteAllText(Path.Combine(riotDir, "RiotClientServices.exe"), "");
        Assert.Equal(Path.Combine(riotDir, "RiotClientServices.exe"), Assert.Single((await new RiotSource(reg, riotDir).ScanAsync(default)).Games).LaunchTarget);
        Assert.False((await new EaSource(reg, d.Combine("missing")).DetectAsync(default)).Installed);
        Assert.True((await new GogSource(reg, riotDir).DetectAsync(default)).Installed);
    }

    [Fact]
    public void Folder_NamesGamesAfterFolder_AndPicksTheRealStartFile()
    {
        using var d = new TempDir();
        d.Write("Cyberpunk 2077/REDprelauncher.exe", "x");
        d.Write("Cyberpunk 2077/bin/x64/Cyberpunk2077.exe", "x");
        d.Write("Galaxy/citron.exe", "a much bigger emulator file");
        d.Write("Galaxy/citron-cmd.exe", "a much bigger emulator file!");
        d.Write("Galaxy/Launcher.exe", "x");
        d.Write("Pokemon/Ryujinx.bat", "cd emu");
        d.Write("Pokemon/Switch_to_Other_Emu.bat", "");
        d.Write("Pokemon/emu/Ryujinx.exe", "x");
        d.Write("Pokemon/_Redist/QuickSFV.exe", "x");
        d.Write("Unreal/Game/Binaries/Win64/Unreal-Shipping.exe", "x");

        var found = ManualGames.ScanFolder(d.Path, default).Select(f => Path.GetRelativePath(d.Path, f)).Order();

        Assert.Equal([@"Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", @"Galaxy\Launcher.exe", @"Pokemon\Ryujinx.bat", @"Unreal\Game\Binaries\Win64\Unreal-Shipping.exe"], found);
        Assert.Equal("Pokemon", ManualGames.TitleFor(d.Path, d.Combine("Pokemon", "Ryujinx.bat")));
    }

    [Fact]
    public async Task Folder_SkipsGameFoldersAlreadyAddedByHand()
    {
        using var d = new TempDir();
        d.Write("AoE/RelicCardinal.exe", "x");
        var manual = d.Write("Pokemon/emu/Ryujinx.exe", "x");
        d.Write("Pokemon/Ryujinx.bat", "x");
        var r = await new FolderSource([d.Path], new HashSet<string>([manual], StringComparer.OrdinalIgnoreCase)).ScanAsync(default);
        var g = Assert.Single(r.Games);
        Assert.Equal(("AoE", d.Combine("AoE").ToLowerInvariant()), (g.Title, g.SourceId));
    }

    [Fact]
    public void Sync_FolderGamesOwnedByALauncherAreDropped()
    {
        ScannedGame G(string source, string dir) => new(source, dir, dir, dir, null, dir, null);
        var scans = new List<(string, ScanResult)>
        {
            (SourceIds.Epic, new([G(SourceIds.Epic, @"H:\Epic\RDR2")], [], true)),
            (SourceIds.Folder, new([G(SourceIds.Folder, @"H:\Epic\RDR2"), G(SourceIds.Folder, @"H:\Epic\Fortnite"), G(SourceIds.Folder, @"H:\Other\Game")], [], true)),
        };
        FreeGameLauncher.Core.Sync.SyncEngine.WithoutLauncherGames(scans, [@"H:\Epic\Fortnite\"]);
        Assert.Equal([@"H:\Other\Game"], scans[1].Item2.Games.Select(g => g.InstallPath));
    }

    [Fact]
    public void Manual_ScanFolder_PicksOneExePerGameFolder()
    {
        using var d = new TempDir();
        d.Write("A/a.exe", "big file");
        d.Write("A/unins000.exe", "");
        d.Write("A/bin/helper.exe", "");
        d.Write("B/b.exe", "");
        var found = ManualGames.ScanFolder(d.Path, default).Select(Path.GetFileName).Order();
        Assert.Equal(["a.exe", "b.exe"], found);
    }
}
