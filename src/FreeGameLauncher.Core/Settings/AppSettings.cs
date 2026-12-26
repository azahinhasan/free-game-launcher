using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FreeGameLauncher.Core.Settings;

// Choices are saved as short camelCase codes (e.g. "minimise"), never as the text on screen.
public enum CloseButtonAction { Exit, Tray }
public enum GameStartAction { StayOpen, Minimise, Tray }
public enum AskOrBlock { Ask, Block }
public enum AskOrNever { Ask, Never }
public enum CoverSize { Small, Medium, Large }
public enum ThemeChoice { Dark, Light, System }
/// <summary>The icon next to the clock. Auto: white on a dark taskbar, dark on a light one. App: the app's own coloured icon.</summary>
public enum TrayIconChoice { Auto, App, White, Dark, Mint, Amber, Blue }
public enum StartPage { Home, Library }
public enum HomeHero { LastPlayed, RandomFavourite }
public enum MotionChoice { System, On, Off }
public enum BackupEvery { Off, Day, Week }
public enum SortBy { Title, LastPlayed, Playtime, DateAdded, Size }
public enum DealsStoreChoice { All, Installed, Chosen }

public sealed class SourceSettings
{
    /// <summary>Null means "on if detected".</summary>
    public bool? Enabled { get; set; }
    /// <summary>Null or empty means automatic.</summary>
    public string? Path { get; set; }
    public string? LastSyncResult { get; set; }
    public DateTime? LastSyncAt { get; set; }
}

public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximised { get; set; }
}

/// <summary>Every setting in SETTINGS_REFERENCE.md, saved under the key shown there.</summary>
public sealed class AppSettings
{
    public const string NoReturn = "none", ReturnToPrevious = "previous";
    public const int BackupsToKeep = 5;

    // General
    public bool StartWithWindows { get; set; }
    public bool StartMinimised { get; set; }
    /// <summary>The cross keeps the app running in the tray (the default), or exits it.</summary>
    public CloseButtonAction CloseButton { get; set; } = CloseButtonAction.Tray;
    /// <summary>The minimise button hides the window in the tray instead of the taskbar. Off by default: minimise minimises.</summary>
    public bool MinimiseToTray { get; set; }
    public GameStartAction OnGameStart { get; set; } = GameStartAction.Minimise;
    public bool RestoreAfterGame { get; set; } = true;
    public TrayIconChoice TrayIcon { get; set; } = TrayIconChoice.Auto;
    /// <summary>E.g. "Ctrl+Alt+G". Null is off.</summary>
    public string? GlobalShortcut { get; set; }

    // Library and sync
    public bool SyncOnStart { get; set; } = true;
    public bool WatchInstalls { get; set; } = true;
    /// <summary>Minutes: 0 (off), 15, 30 or 60.</summary>
    public int SyncEvery { get; set; }
    public bool ShowNotInstalled { get; set; }
    public List<string> ScanFolders { get; set; } = [];
    /// <summary>Duplicate groups the user marked "Not the same" (Duplicates.GroupKey).</summary>
    public List<string> NotDuplicates { get; set; } = [];

    // Launchers
    public Dictionary<string, SourceSettings> Sources { get; set; } = [];
    public SourceSettings Source(string id) => Sources.TryGetValue(id, out var s) ? s : Sources[id] = new SourceSettings();
    public string? SourcePath(string id) => Sources.TryGetValue(id, out var s) && !string.IsNullOrWhiteSpace(s.Path) ? s.Path : null;

    // Accounts and launching
    public bool AskBeforeSwitch { get; set; }
    public AskOrBlock GameAlreadyRunning { get; set; } = AskOrBlock.Ask;
    public AskOrNever ForceCloseSteam { get; set; } = AskOrNever.Ask;
    public bool SteamMinimised { get; set; } = true;
    /// <summary>Seconds: 60, 90 or 180.</summary>
    public int SignInWait { get; set; } = 90;
    /// <summary>"none", "previous", or a Steam account's SteamID64.</summary>
    public string ReturnToAccount { get; set; } = NoReturn;
    /// <summary>Shows "Account 1", "Account 2" instead of account names, for streaming and screenshots.</summary>
    public bool HideAccountNames { get; set; }

    // Deals
    /// <summary>Off: no Deals tab, and no request to any deals site.</summary>
    public bool DealsEnabled { get; set; } = true;
    /// <summary>Two-letter country for Steam prices; null is Windows' country.</summary>
    public string? DealsCountry { get; set; }
    public DealsStoreChoice DealsStores { get; set; } = DealsStoreChoice.All;
    /// <summary>The stores ticked under "Choose…".</summary>
    public List<string> DealsChosenStores { get; set; } = [SourceIds.Steam, SourceIds.Epic, SourceIds.Gog, SourceIds.Ubisoft, SourceIds.BattleNet, SourceIds.Ea];
    /// <summary>Percent: 25, 50, 60 or 75.</summary>
    public int DealsMinPercent { get; set; } = 50;
    public bool DealsShowAddOns { get; set; }
    public bool DealsNotifyFree { get; set; }
    public bool DealsNotifySales { get; set; }

    // Playtime
    public bool TrackPlaytime { get; set; } = true;
    /// <summary>Minutes: 0, 1 or 5.</summary>
    public int IgnoreShort { get; set; } = 1;

    // Appearance
    public ThemeChoice Theme { get; set; } = ThemeChoice.Dark;
    public StartPage OpenOn { get; set; } = StartPage.Home;
    public HomeHero HomeHero { get; set; } = HomeHero.LastPlayed;
    public bool HomePlaytime { get; set; } = true;
    /// <summary>Home: the right column (free games, sales, weekly playtime) folded away with its button.</summary>
    public bool HomeSideHidden { get; set; }
    public CoverSize CoverSize { get; set; } = CoverSize.Medium;
    public bool ShowTitles { get; set; } = true;
    public MotionChoice ReduceMotion { get; set; } = MotionChoice.System;

    // Data and privacy
    public bool DownloadCovers { get; set; } = true;
    public BackupEvery AutoBackup { get; set; } = BackupEvery.Week;
    public DateTime? LastBackupAt { get; set; }

    // Advanced
    public bool DetailedLogs { get; set; }
    /// <summary>When detailed logs were turned on; they turn off by themselves after 7 days.</summary>
    public DateTime? DetailedLogsSince { get; set; }

    // Remembered state, not shown in Settings
    public SortBy SortBy { get; set; } = SortBy.LastPlayed;
    public bool FirstRunDone { get; set; }
    public bool TrayNoticeShown { get; set; }
    public WindowPlacement? Window { get; set; }

    /// <summary>Keys this version does not know. Kept so an older app does not throw away a newer app's settings.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
}

public sealed class SettingsStore(string path)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    static readonly PropertyInfo[] Props = typeof(AppSettings).GetProperties()
        .Where(p => p.CanWrite && p.Name != nameof(AppSettings.Unknown)).ToArray();

    static readonly (string Old, string Now)[] OldKeys =
    [
        ("StartMinimisedToTray", "startMinimised"), ("WhenGameStarts", "onGameStart"),
        ("RestoreWhenGameEnds", "restoreAfterGame"), ("SyncOnStartup", "syncOnStart"),
        ("WatchForInstalls", "watchInstalls"), ("SyncEveryMinutes", "syncEvery"),
        ("ManualScanFolders", "scanFolders"), ("AskBeforeSwitching", "askBeforeSwitch"),
        ("IfGameRunning", "gameAlreadyRunning"), ("StartSteamMinimised", "steamMinimised"),
        ("SignInWaitSeconds", "signInWait"), ("IgnoreSessionsShorterThanMinutes", "ignoreShort"),
        ("ShowTitlesUnderCovers", "showTitles"), ("DetailedLogging", "detailedLogs"),
    ];

    public string FilePath => path;

    /// <summary>A missing or wrong value takes its default; the rest of the file is still used and never thrown away.</summary>
    public AppSettings Load()
    {
        var settings = new AppSettings();
        if (!File.Exists(path)) return settings;
        JsonObject? root;
        try { root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject; }
        catch (JsonException)
        {
            // Not JSON at all: keep a copy for inspection; the next save writes a fresh file.
            File.Copy(path, path + ".broken", overwrite: true);
            return settings;
        }
        if (root is null) return settings;

        // Keys from before the settings reference was adopted; a value that no longer fits keeps the default.
        foreach (var (old, now) in OldKeys)
            if (root.ContainsKey(old) && !root.ContainsKey(now))
            {
                var node = root[old];
                root.Remove(old);
                root[now] = node;
            }
        if (!root.ContainsKey("returnToAccount") && root["ReturnToPreviousAccount"]?.GetValueKind() == JsonValueKind.True)
            root["returnToAccount"] = AppSettings.ReturnToPrevious;

        foreach (var (key, node) in root)
        {
            var prop = Props.FirstOrDefault(p => string.Equals(Json.PropertyNamingPolicy!.ConvertName(p.Name), key, StringComparison.OrdinalIgnoreCase));
            if (prop is null)
            {
                // A JSON null must become a Null element: default(JsonElement) cannot be written back.
                (settings.Unknown ??= [])[key] = JsonSerializer.SerializeToElement(node);
                continue;
            }
            try
            {
                if (node?.Deserialize(prop.PropertyType, Json) is { } value) prop.SetValue(settings, value);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { /* keep the default */ }
        }
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
        File.Move(temp, path, overwrite: true);
    }
}
