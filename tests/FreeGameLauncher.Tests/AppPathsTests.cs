using FreeGameLauncher.Core;

namespace FreeGameLauncher.Tests;

public class AppPathsTests
{
    [Fact]
    public void DataDir_IsUnderLocalAppData()
    {
        Assert.EndsWith("FreeGameLauncher", AppPaths.DataDir);
    }
}
