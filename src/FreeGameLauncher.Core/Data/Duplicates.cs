namespace FreeGameLauncher.Core.Data;

/// <summary>
/// Finds the same game listed more than once: the same title once case, spaces and symbols are ignored
/// ("Assassin's Creed Shadows" and "Assassins Creed Shadows"), or the same install folder.
/// </summary>
public static class Duplicates
{
    public static string TitleKey(string title) => new(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Stays the same after a clear and scan, unlike game ids; used to remember "not the same".</summary>
    public static string GroupKey(IEnumerable<Game> group) =>
        string.Join('|', group.Select(g => $"{g.Source}:{g.SourceId}").Order(StringComparer.Ordinal));

    /// <summary>Groups of two or more, skipping groups the user said are not the same.</summary>
    public static List<List<Game>> Find(IEnumerable<Game> games, ICollection<string> notSame)
    {
        var list = games.ToList();
        var parent = Enumerable.Range(0, list.Count).ToArray();
        int Root(int i) => parent[i] == i ? i : parent[i] = Root(parent[i]);

        Func<Game, string?>[] keys = [g => TitleKey(g.Title), g => g.InstallPath?.TrimEnd('\\').ToLowerInvariant()];
        foreach (var key in keys)
            foreach (var same in list.Select((g, i) => (Key: key(g), i)).Where(x => !string.IsNullOrEmpty(x.Key)).GroupBy(x => x.Key))
                foreach (var x in same.Skip(1)) parent[Root(x.i)] = Root(same.First().i);

        return list.Select((g, i) => (g, i)).GroupBy(x => Root(x.i)).Select(grp => grp.Select(x => x.g).ToList())
            .Where(grp => grp.Count > 1 && !notSame.Contains(GroupKey(grp))).ToList();
    }
}
