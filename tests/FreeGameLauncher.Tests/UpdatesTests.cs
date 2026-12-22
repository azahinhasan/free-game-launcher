using FreeGameLauncher.Core;

namespace FreeGameLauncher.Tests;

public class UpdatesTests
{
    const string Json = """
        {"tag_name":"v1.2.0","html_url":"https://github.com/azahinhasan/free-game-launcher/releases/tag/v1.2.0","assets":[
          {"name":"FreeGameLauncher-1.2.0.exe","browser_download_url":"https://github.com/azahinhasan/free-game-launcher/releases/download/v1.2.0/FreeGameLauncher-1.2.0.exe"},
          {"name":"FreeGameLauncher-Setup-1.2.0.exe","browser_download_url":"https://github.com/azahinhasan/free-game-launcher/releases/download/v1.2.0/FreeGameLauncher-Setup-1.2.0.exe"}]}
        """;

    [Fact]
    public void PicksTheSetup()
    {
        var r = Updates.Parse(Json)!;
        Assert.Equal(new Version(1, 2, 0), r.Version);
        Assert.EndsWith("/FreeGameLauncher-Setup-1.2.0.exe", r.SetupUrl);
        Assert.Contains("/tag/v1.2.0", r.PageUrl);
    }

    [Fact]
    public void IgnoresFilesFromElsewhere() => Assert.Null(Updates.Parse(
        """{"tag_name":"1.3.0","assets":[{"name":"FreeGameLauncher-Setup-1.3.0.exe","browser_download_url":"https://evil.example/FreeGameLauncher-Setup-1.3.0.exe"}]}""")!.SetupUrl);

    [Fact] public void TagThatIsNotAVersion() => Assert.Null(Updates.Parse("""{"tag_name":"latest"}"""));

    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    public void Newer(string latest, string current, bool expected) => Assert.Equal(expected, Updates.IsNewer(Version.Parse(latest), Version.Parse(current)));
}
