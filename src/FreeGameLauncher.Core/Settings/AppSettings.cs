using System.Text.Json;
using System.Text.Json.Serialization;

namespace FreeGameLauncher.Core.Settings;

public enum CloseButtonAction { Exit, MinimiseToTray }
public enum GameStartAction { StayOpen, Minimise, CloseToTray }
public enum AskOrBlock { Ask, Block }
public enum AskOrNever { Ask, Never }
public enum CoverSize { Small, Medium, Large }
public enum ThemeChoice { System, Light, Dark }
public enum SortBy { Title, LastPlayed, Playtime, DateAdded, Size }

public sealed class SourceSettings
{
    /// <summary>Null means "on if detected".</summary>
    public bool? Enabled { get; set; }
    /// <summary>Null means automatic.</summary>
    public string? CustomPath { get; set; }
    public string? LastSyncResult { get; set; }
    public DateTime? LastSyncAt { get; set; }
}

/// <summary>Every setting from plan section 10, with its default.</summary>
public sealed class AppSettings
{
    // General
    public bool StartWithWindows { get; set; }
    public bool StartMinimisedToTray { get; set; }
    public CloseButtonAction CloseButton { get; set; } = CloseButtonAction.Exit;
    public GameStartAction WhenGameStarts { get; set; } = GameStartAction.Minimise;
    public bool RestoreWhenGameEnds { get; set; } = true;
    /// <summary>E.g. "Ctrl+Alt+G". Null is off.</summary>
    public string? GlobalShortcut { get; set; }

    // Library and sync
    public bool SyncOnStartup { get; set; } = true;
    public bool WatchForInstalls { get; set; } = true;
    /// <summary>0 (off), 15, 30 or 60.</summary>
    public int SyncEveryMinutes { get; set; }
    public bool ShowNotInstalled { get; set; }
    public List<string> ManualScanFolders { get; set; } = [];

    // Sources
    public Dictionary<string, SourceSettings> Sources { get; set; } = [];
    public SourceSettings Source(string id) => Sources.TryGetValue(id, out var s) ? s : Sources[id] = new SourceSettings();

    // Accounts and launching
    public bool AskBeforeSwitching { get; set; }
    public AskOrBlock IfGameRunning { get; set; } = AskOrBlock.Ask;
    public AskOrNever ForceCloseSteam { get; set; } = AskOrNever.Ask;
    public bool StartSteamMinimised { get; set; } = true;
    public int SignInWaitSeconds { get; set; } = 90;
    public bool ReturnToPreviousAccount { get; set; }
    public string? DefaultReturnAccount { get; set; }

    // Playtime
    public bool TrackPlaytime { get; set; } = true;
    public int IgnoreSessionsShorterThanMinutes { get; set; } = 1;

    // Appearance
    public CoverSize CoverSize { get; set; } = CoverSize.Medium;
    public bool ShowTitlesUnderCovers { get; set; } = true;
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    // Data and privacy
    public bool DownloadCovers { get; set; } = true;
    /// <summary>0 is off; default weekly.</summary>
    public int BackupEveryDays { get; set; } = 7;
    public int BackupsToKeep { get; set; } = 5;
    public DateTime? LastBackupAt { get; set; }

    // Advanced
    public bool DetailedLogging { get; set; }

    // Library view (remembered between runs)
    public SortBy SortBy { get; set; } = SortBy.Title;
    public bool FavouritesFirst { get; set; } = true;
    public bool FirstRunDone { get; set; }
}

public sealed class SettingsStore(string path)
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public string FilePath => path;

    public AppSettings Load()
    {
        if (!File.Exists(path)) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings(); }
        catch (JsonException)
        {
            // Keep the broken file for inspection; start from defaults.
            File.Copy(path, path + ".broken", overwrite: true);
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
        File.Move(temp, path, overwrite: true);
    }
}
