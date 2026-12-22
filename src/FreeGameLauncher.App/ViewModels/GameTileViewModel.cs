using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Launching;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>What a tile needs to know about the rest of the library to describe its game.</summary>
public sealed record TileContext(string? AccountName, bool WillSwitch, LaunchState? Launch);

/// <summary>One game as shown on a cover, on Home's large game and in the details panel.</summary>
public sealed partial class GameTileViewModel(Game game, CoverService covers, int decodeWidth) : ObservableObject
{
    ImageSource? cover, hero;
    bool coverRequested, heroRequested;
    TileContext ctx = new(null, false, null);

    [ObservableProperty] public partial bool IsSelected { get; set; }
    /// <summary>Shown as the large game on Home: its cover gets the accent ring.</summary>
    [ObservableProperty] public partial bool IsHero { get; set; }

    public Game Game { get; private set; } = game;
    public long Id => Game.Id;
    public string Title => Game.Title;
    public string SourceName => SourceIds.DisplayName(Game.Source);
    public bool IsSteam => Game.Source == SourceIds.Steam;
    public bool IsFavourite => Game.Favourite;
    public string? AccountName => ctx.AccountName;
    public bool WillSwitch => ctx.WillSwitch && Game.Installed;
    public bool IsLaunching => ctx.Launch is not null;
    public bool CanPlay => ctx.Launch is null;

    /// <summary>Grey and faded: the game cannot start from here as it is.</summary>
    public bool IsFaded => !Game.Installed;
    public string? StatusBadge => Game.FileMissing ? "File missing" : !Game.Installed ? "Not installed" : null;

    /// <summary>Second line on a cover: whose account, or which launcher. " · switches" in amber says an account change is coming.</summary>
    public string SubLine => Game.Source switch
    {
        SourceIds.Steam => (AccountName ?? "Steam") + (WillSwitch ? " · switches" : ""),
        SourceIds.Manual => "Added .exe",
        _ => SourceName,
    };

    /// <summary>Line above the large title on Home.</summary>
    public string MetaLine => string.Join(" · ", new[] { SourceName, IsSteam ? AccountName : null, PlaytimeShort }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Line under the large title on Home.</summary>
    public string StatusLine => ctx.Launch switch
    {
        LaunchState.Running => "Running",
        not null => "Starting…",
        _ when Game.FileMissing => "The game's file was moved or deleted",
        _ when !Game.Installed => $"Not installed. Install it in {SourceName}",
        _ when WillSwitch => $"Switches Steam to {AccountName} first",
        _ => "Ready to play",
    };

    public string PlayLabel => ctx.Launch switch
    {
        LaunchState.Running => "Running",
        not null => "Starting…",
        _ when Game.FileMissing => "Find file",
        _ when !Game.Installed => $"Install in {SourceName}",
        _ when WillSwitch => "Switch and play",
        _ => "Play",
    };

    public string PlaytimeShort => Game.Playtime == TimeSpan.Zero ? "Never played" : $"{Hours(Game.Playtime)} played";
    public string LastPlayedText => Game.LastPlayed is { } t ? $"Last: {Ago(t)}" : "";
    public string SizeText => Game.SizeBytes is > 0 and var s ? $"{s / 1_073_741_824.0:0.#} GB" : "";

    /// <summary>What a screen reader says for the cover.</summary>
    public string AutomationName => string.Join(", ", new[] { Title, SourceName, IsSteam ? AccountName : null, WillSwitch ? "switches account" : null, StatusBadge }.Where(s => s is not null));

    /// <summary>Loaded on first use, so only covers on screen load pictures.</summary>
    public ImageSource? Cover
    {
        get
        {
            if (!coverRequested) { coverRequested = true; _ = LoadCoverAsync(); }
            return cover;
        }
    }

    public bool HasCover => cover is not null;

    /// <summary>The wide picture for Home; falls back to the cover, cropped to the centre by the view.</summary>
    public ImageSource? Hero
    {
        get
        {
            if (!heroRequested) { heroRequested = true; _ = LoadHeroAsync(); }
            return hero ?? Cover;
        }
    }

    async Task LoadCoverAsync()
    {
        cover = await covers.LoadAsync(Game, decodeWidth);
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasCover));
        if (hero is null) OnPropertyChanged(nameof(Hero));
    }

    async Task LoadHeroAsync()
    {
        hero = await covers.LoadAsync(Game, CoverService.Kind.Hero, 1280);
        OnPropertyChanged(nameof(Hero));
    }

    /// <summary>Takes fresh data for the same game; reloads the pictures only if they may have changed.</summary>
    public void Update(Game g, TileContext context)
    {
        var coverChanged = g.CustomCover != Game.CustomCover;
        Game = g;
        ctx = context;
        if (coverChanged) { coverRequested = false; cover = null; }
        OnPropertyChanged(string.Empty);
    }

    public void SetLaunch(LaunchState? state)
    {
        if (ctx.Launch == state) return;
        ctx = ctx with { Launch = state };
        OnPropertyChanged(string.Empty);
    }

    public static string Hours(TimeSpan t) => t.TotalHours >= 1 ? $"{t.TotalHours:0.#} h" : $"{Math.Max(1, (int)t.TotalMinutes)} min";

    public static string Ago(DateTime utc)
    {
        var days = (DateTime.Now.Date - utc.ToLocalTime().Date).Days;
        return days switch { <= 0 => "today", 1 => "yesterday", < 30 => $"{days} days ago", _ => utc.ToLocalTime().ToString("d MMM yyyy") };
    }
}

/// <summary>One row of covers in the Library's virtualised wall.</summary>
public sealed class GameRow(IReadOnlyList<GameTileViewModel> items)
{
    public IReadOnlyList<GameTileViewModel> Items { get; } = items;
}

/// <summary>A choice in a drop-down: the saved code and the words on screen.</summary>
public sealed record Choice(object? Value, string Label)
{
    public override string ToString() => Label;
}
