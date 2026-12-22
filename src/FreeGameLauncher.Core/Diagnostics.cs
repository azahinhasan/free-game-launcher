using System.Text;
using System.Text.RegularExpressions;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.Core;

/// <summary>A report for bug reports. Leaves out login names, SteamIDs and the Windows user name.</summary>
public static partial class Diagnostics
{
    [GeneratedRegex(@"\b7656119\d{10}\b")]
    private static partial Regex SteamId64();

    public static string Redact(string text, IEnumerable<string> secrets)
    {
        text = SteamId64().Replace(text, "<steamid>");
        foreach (var s in secrets.Where(s => s.Length >= 3).Distinct().OrderByDescending(s => s.Length))
            text = Regex.Replace(text, Regex.Escape(s), "<redacted>", RegexOptions.IgnoreCase);
        return text;
    }

    public static async Task<string> BuildReportAsync(LibraryDb db, AppSettings settings, IEnumerable<IGameSource> sources, string logDir)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Free Game Launcher diagnostic report");
        sb.AppendLine($"Version: {typeof(Diagnostics).Assembly.GetName().Version}");
        sb.AppendLine($"Windows: {Environment.OSVersion.VersionString}, .NET {Environment.Version}, {(Environment.Is64BitProcess ? "x64" : "x86")}");
        sb.AppendLine($"Created: {DateTime.UtcNow:u}");
        sb.AppendLine();
        foreach (var s in sources)
        {
            var st = await s.DetectAsync(default);
            var cfg = settings.Source(s.Id);
            sb.AppendLine($"{SourceIds.DisplayName(s.Id)}: detected={st.Installed}, enabled={cfg.Enabled?.ToString() ?? "auto"}, custom path={!string.IsNullOrWhiteSpace(cfg.Path)}, last sync={cfg.LastSyncResult ?? "never"}");
        }
        var games = await db.GetGamesAsync();
        var accounts = await db.GetAccountsAsync(true);
        sb.AppendLine();
        sb.AppendLine($"Games: {games.Count} total, {games.Count(g => g.Installed)} installed, {games.Count(g => g.Removed)} removed, {games.Count(g => g.Hidden)} hidden, {games.Count(g => g.Account is null && g.Source == SourceIds.Steam)} Steam games with unknown account");
        sb.AppendLine($"Accounts: {accounts.Count}");
        sb.AppendLine($"Settings: sync on start={settings.SyncOnStart}, watch={settings.WatchInstalls}, every={settings.SyncEvery} min, ask before switch={settings.AskBeforeSwitch}, sign-in wait={settings.SignInWait}s, switch back={(settings.ReturnToAccount is AppSettings.NoReturn or AppSettings.ReturnToPrevious ? settings.ReturnToAccount : "an account")}, track playtime={settings.TrackPlaytime}");

        var log = Directory.Exists(logDir) ? Directory.GetFiles(logDir, "*.log").Order().LastOrDefault() : null;
        if (log is not null)
        {
            sb.AppendLine();
            sb.AppendLine("Last log lines:");
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            foreach (var line in (await reader.ReadToEndAsync()).Split('\n').TakeLast(60)) sb.AppendLine(line.TrimEnd());
        }

        var secrets = accounts.SelectMany(a => new[] { a.LoginName, a.DisplayName, a.Nickname ?? "" })
            .Append(Environment.UserName).Append(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return Redact(sb.ToString(), secrets);
    }
}
