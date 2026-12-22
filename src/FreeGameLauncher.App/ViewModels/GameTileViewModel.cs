using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using FreeGameLauncher.App.Services;
using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.App.ViewModels;

public sealed partial class GameTileViewModel(Game game, CoverService covers, int decodeWidth) : ObservableObject
{
    ImageSource? cover;
    bool coverRequested;

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial Brush? AccountBrush { get; set; }
    [ObservableProperty] public partial string? AccountName { get; set; }

    public Game Game { get; private set; } = game;
    public string Title => Game.Title;
    public string SourceName => SourceIds.DisplayName(Game.Source);
    public bool HasCover => Cover is not null;
    public string? Badge => Game.FileMissing ? "File missing" : !Game.Installed ? "Not installed" : Game.IsNew ? "New" : null;
    public string Playtime => Game.Playtime == TimeSpan.Zero ? "Never played" : $"{Core.Launching.GameLauncher.Format(Game.Playtime)} played";
    public string LastPlayed => Game.LastPlayed is { } t ? t.ToLocalTime().ToString("g") : "Never";
    public string Size => Game.SizeBytes is > 0 and var s ? $"{s / 1_073_741_824.0:0.0} GB" : "";

    /// <summary>Loaded on first use, so only visible tiles (virtualised rows) load covers.</summary>
    public ImageSource? Cover
    {
        get
        {
            if (!coverRequested) { coverRequested = true; _ = LoadCoverAsync(); }
            return cover;
        }
    }

    async Task LoadCoverAsync()
    {
        cover = await covers.LoadAsync(Game, decodeWidth);
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasCover));
    }

    /// <summary>Takes fresh data for the same game; reloads the cover only if it may have changed.</summary>
    public void Update(Game g)
    {
        var coverChanged = g.CustomCover != Game.CustomCover;
        Game = g;
        if (coverChanged) { coverRequested = false; cover = null; }
        OnPropertyChanged(string.Empty);
    }
}

public sealed class GameRow(IReadOnlyList<GameTileViewModel> items)
{
    public IReadOnlyList<GameTileViewModel> Items { get; } = items;
}
