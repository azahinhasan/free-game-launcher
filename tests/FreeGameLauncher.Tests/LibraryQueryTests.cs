using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.Tests;

public class LibraryQueryTests
{
    static Game G(string title, bool fav = false, bool hidden = false, bool removed = false, bool installed = true,
        string source = SourceIds.Steam, string[]? tags = null, int hours = 0, long size = 0) => new()
    {
        ScannedTitle = title, Favourite = fav, Hidden = hidden, Removed = removed, Installed = installed, Source = source,
        Tags = tags ?? [], Playtime = TimeSpan.FromHours(hours), SizeBytes = size, LastPlayed = hours > 0 ? DateTime.UtcNow : null,
    };

    static readonly Game[] Games =
    [
        G("Bravo", fav: true, hours: 1), G("Alpha", tags: ["co-op"], hours: 5, size: 10), G("Charlie", hidden: true),
        G("Delta", removed: true), G("Echo", installed: false), G("Foxtrot", source: SourceIds.Epic, size: 99),
    ];

    static List<string> Run(LibraryQuery q) => q.Apply(Games).Select(g => g.Title).ToList();

    [Fact] public void Default_ShowsInstalledVisible_FavouritesFirst() => Assert.Equal(["Bravo", "Alpha", "Foxtrot"], Run(new()));
    [Fact] public void Search_MatchesPartialTitleAndTag() => Assert.Equal(["Alpha"], Run(new() { Search = "co-o" }));
    [Fact] public void Hidden_OnlyUnderHiddenView() => Assert.Equal(["Charlie"], Run(new() { View = LibraryView.Hidden }));
    [Fact] public void Removed_View() => Assert.Equal(["Delta"], Run(new() { View = LibraryView.Removed }));
    [Fact] public void NeverPlayed() => Assert.Equal(["Foxtrot"], Run(new() { View = LibraryView.NeverPlayed }));
    [Fact] public void NotInstalled() => Assert.Equal(["Echo"], Run(new() { Installed = InstalledFilter.NotInstalled }));
    [Fact] public void BySource() => Assert.Equal(["Foxtrot"], Run(new() { Source = SourceIds.Epic }));
    [Fact] public void SortPlaytime_NoFavouritesFirst() => Assert.Equal(["Alpha", "Bravo", "Foxtrot"], Run(new() { Sort = SortBy.Playtime, FavouritesFirst = false }));
    [Fact] public void SortSize() => Assert.Equal(["Foxtrot", "Alpha", "Bravo"], Run(new() { Sort = SortBy.Size, FavouritesFirst = false }));
}
