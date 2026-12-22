namespace FreeGameLauncher.Core;

/// <summary>Where Free Game Launcher keeps its data (plan section 11).</summary>
public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FreeGameLauncher");
}
