using FreeGameLauncher.Core;

namespace FreeGameLauncher.Tests;

public class UpdatesTests
{
    static Release? From(string url) => Updates.FromLatestRedirect(new Uri(url));

    [Fact]
    public void ReadsTheTag()
    {
        var r = From("https://github.com/azahinhasan/free-game-launcher/releases/tag/v1.2.0")!;
        Assert.Equal(new Version(1, 2, 0), r.Version);
        Assert.Equal("https://github.com/azahinhasan/free-game-launcher/releases/download/v1.2.0/FreeGameLauncher-Setup-1.2.0.exe", r.SetupUrl);
        Assert.Contains("/tag/v1.2.0", r.PageUrl);
    }

    [Fact] public void TagWithoutV() => Assert.Equal(new Version(1, 3, 0), From("https://github.com/azahinhasan/free-game-launcher/releases/tag/1.3.0")!.Version);

    [Fact] public void IgnoresOtherRepositories() => Assert.Null(From("https://github.com/someone/else/releases/tag/v9.0.0"));

    [Theory]
    [InlineData("https://github.com/azahinhasan/free-game-launcher/releases/tag/latest")]
    [InlineData("https://github.com/azahinhasan/free-game-launcher/releases/tag/v1.0.0-beta")]
    [InlineData("https://github.com/azahinhasan/free-game-launcher/releases")]
    public void TagThatIsNotAVersion(string url) => Assert.Null(From(url));

    [Fact] public void NoRedirect() => Assert.Null(Updates.FromLatestRedirect(null));

    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    public void Newer(string latest, string current, bool expected) => Assert.Equal(expected, Updates.IsNewer(Version.Parse(latest), Version.Parse(current)));
}
