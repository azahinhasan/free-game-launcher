using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.Core.Data;

public enum LibraryView { All, Favourites, New, NeverPlayed, Hidden, Removed }
public enum InstalledFilter { Installed, NotInstalled, Any }

/// <summary>Search, filter and sort for the library (plan section 9).</summary>
public sealed record LibraryQuery
{
    public string Search { get; init; } = "";
    public LibraryView View { get; init; } = LibraryView.All;
    public string? Source { get; init; }
    public string? Account { get; init; }
    public string? Tag { get; init; }
    public InstalledFilter Installed { get; init; } = InstalledFilter.Installed;
    public SortBy Sort { get; init; } = SortBy.Title;
    public bool FavouritesFirst { get; init; } = true;

    public List<Game> Apply(IEnumerable<Game> games)
    {
        var q = games.Where(g => View switch
        {
            LibraryView.Removed => g.Removed,
            LibraryView.Hidden => g.Hidden && !g.Removed,
            _ => !g.Removed && !g.Hidden,
        });
        q = View switch
        {
            LibraryView.Favourites => q.Where(g => g.Favourite),
            LibraryView.New => q.Where(g => g.IsNew),
            LibraryView.NeverPlayed => q.Where(g => g.LastPlayed is null),
            _ => q,
        };
        // Removed games are listed whatever their install state, so they can be restored.
        if (View != LibraryView.Removed)
            q = Installed switch
            {
                // A manual game with a missing file stays visible so the user can Locate it.
                InstalledFilter.Installed => q.Where(g => g.Installed || g.FileMissing),
                InstalledFilter.NotInstalled => q.Where(g => !g.Installed),
                _ => q,
            };
        if (Source is not null) q = q.Where(g => g.Source == Source);
        if (Account is not null) q = q.Where(g => g.Account == Account);
        if (Tag is not null) q = q.Where(g => g.Tags.Contains(Tag, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var s = Search.Trim();
            q = q.Where(g => g.Title.Contains(s, StringComparison.OrdinalIgnoreCase) || g.Tags.Any(t => t.Contains(s, StringComparison.OrdinalIgnoreCase)));
        }

        var ordered = FavouritesFirst ? q.OrderByDescending(g => g.Favourite) : q.OrderBy(_ => 0);
        ordered = Sort switch
        {
            SortBy.LastPlayed => ordered.ThenByDescending(g => g.LastPlayed ?? DateTime.MinValue),
            SortBy.Playtime => ordered.ThenByDescending(g => g.Playtime),
            SortBy.DateAdded => ordered.ThenByDescending(g => g.FirstSeen),
            SortBy.Size => ordered.ThenByDescending(g => g.SizeBytes ?? 0),
            _ => ordered,
        };
        return ordered.ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
