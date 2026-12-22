using FreeGameLauncher.Core;

namespace FreeGameLauncher.Tests;

public class CoverSearchTests
{
    static string Json(params (int Id, string Name)[] items) =>
        "{\"items\":[" + string.Join(",", items.Select(i => $"{{\"type\":\"app\",\"id\":{i.Id},\"name\":\"{i.Name}\"}}")) + "]}";

    [Theory]
    [InlineData("RidersRepublic", "Riders Republic")]
    [InlineData("Game_Name™", "Game Name")]
    [InlineData("Anno 1800", "Anno 1800")]
    public void CleanTitle(string raw, string expected) => Assert.Equal(expected, CoverSearch.CleanTitle(raw));

    [Fact] public void Exact() => Assert.Equal("916440", CoverSearch.PickMatch("Anno 1800", Json((1, "Anno 1800 Soundtrack"), (916440, "Anno 1800"))));
    [Fact] public void ResultHasPrefix() => Assert.Equal("2231380", CoverSearch.PickMatch("Ghost Recon Breakpoint", Json((2231380, "Tom Clancy's Ghost Recon® Breakpoint"))));
    [Fact] public void QueryHasSuffix() => Assert.Equal("5", CoverSearch.PickMatch("Cyberpunk 2077 GOTY", Json((5, "Cyberpunk 2077"))));
    [Fact] public void CamelCaseFolderName() => Assert.Equal("2290180", CoverSearch.PickMatch("RidersRepublic", Json((2290180, "Riders Republic"))));
    [Fact] public void NoLooseMatch() => Assert.Null(CoverSearch.PickMatch("Anno 1800", Json((7, "Anno"), (8, "Anno 2205"))));
    [Fact] public void MissingApostropheS() => Assert.Equal("3751950", CoverSearch.PickMatch("Assassin Creed Black Flag Resynced", Json((4496580, "Assassin's Creed Black Flag Resynced - Sea Serpent Pack"), (3751950, "Assassin's Creed Black Flag Resynced"))));
    [Fact] public void HyphenatedName() => Assert.Equal("2651280", CoverSearch.PickMatch("Marvels SpiderMan 2", Json((2651280, "Marvel's Spider-Man 2"))));
    [Fact] public void EditionWordsDropped() => Assert.Equal(("The Witcher 3 Wild Hunt", (string?)null), (CoverSearch.WithoutEdition("The Witcher 3 Wild Hunt GOTY"), CoverSearch.WithoutEdition("Gold Rush")));
    [Fact] public void Empty() => Assert.Null(CoverSearch.PickMatch("Fortnite", "{\"total\":0,\"items\":[]}"));
}

public class CoverSearchAssetTests
{
    [Fact] public void CurlyApostrophe() => Assert.Equal("1", CoverSearch.PickMatch("Assassins Creed Shadows", "{\"items\":[{\"type\":\"app\",\"id\":1,\"name\":\"Assassin\u2019s Creed Shadows\"}]}"));

    [Fact]
    public void HashedAssetPath()
    {
        var json = """{"response":{"store_items":[{"appid":5,"assets":{"asset_url_format":"steam/apps/5/${FILENAME}","library_capsule_2x":"abc/library_capsule_2x.jpg"}}]}}""";
        Assert.Equal("https://shared.steamstatic.com/store_item_assets/steam/apps/5/abc/library_capsule_2x.jpg", CoverSearch.CoverUrlFromAssets("5", json));
        Assert.Contains("%22appid%22%3A5", CoverSearch.AssetsUrl("5"));
    }
}
