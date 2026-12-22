namespace FreeGameLauncher.Core;

/// <summary>Where Free Game Launcher keeps its data (plan section 11).</summary>
public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FreeGameLauncher");

    public static string Database => Path.Combine(DataDir, "library.db");
    public static string Settings => Path.Combine(DataDir, "settings.json");
    public static string Covers => Path.Combine(DataDir, "covers");
    public static string Backups => Path.Combine(DataDir, "backups");
    public static string Logs => Path.Combine(DataDir, "logs");
    /// <summary>Saved launcher sign-ins (Epic), encrypted for this Windows user. Never in backups, exports or reports.</summary>
    public static string Logins => Path.Combine(DataDir, "logins");
}
