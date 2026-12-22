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

        var r = await new EpicSource(d.Combine("m")).ScanAsync(default);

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
