using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.Tests;

public class DuplicatesTests
{
    static Game G(long id, string source, string title, string? dir = null) =>
        new() { Id = id, Source = source, SourceId = $"s{id}", ScannedTitle = title, InstallPath = dir, LaunchTarget = "x" };

    [Fact]
    public void Find_SameTitleIgnoringSymbols_OrSameFolder()
    {
        var games = new[]
        {
            G(1, SourceIds.Ubisoft, "Assassin's Creed Shadows", @"D:\Ubi\ACS"),
            G(2, SourceIds.Manual, "Assassins Creed Shadows", @"E:\Other\ACS"),
            G(3, SourceIds.Folder, "ACS repack", @"E:\Other\ACS\"),   // same folder as 2, so the same group
            G(4, SourceIds.Steam, "Assassin's Creed Odyssey", @"C:\Steam\ACO"),
            G(5, SourceIds.Steam, "Battlefield™ 2042"), G(6, SourceIds.Ea, "Battlefield 2042"),
        };

        var groups = Duplicates.Find(games, []);

        Assert.Equal([[1, 2, 3], [5, 6]], groups.Select(g => g.Select(x => x.Id).Order().ToArray()).OrderBy(g => g[0]));
    }

    [Fact]
    public void Find_SkipsGroupsMarkedNotTheSame()
    {
        var games = new[] { G(1, SourceIds.Steam, "Doom"), G(2, SourceIds.Manual, "DOOM") };
        var key = Duplicates.GroupKey(games);

        Assert.Single(Duplicates.Find(games, []));
        Assert.Empty(Duplicates.Find(games, [key]));
    }

    [Fact]
    public void Accounts_WithTheSameName_ShowTheirLogin()
    {
        Account A(string id, string login, string name) => new(SourceIds.Steam, id, login, name, null, null, null, false);
        var list = Account.TellApart([A("1", "potato_tl", "Potato"), A("2", "azahin", "Potato"), A("3", "solo", "Solo")]);

        Assert.Equal(["Potato (potato_tl)", "Potato (azahin)", "Solo"], list.Select(a => a.Name));
    }

    [Theory]
    [InlineData("River_Fox,Comet01", "R,C")]                // different first letters: the first letter
    [InlineData("EA main,EA shooters", "M,S")]             // same start: the first letter that differs
    [InlineData("RiverFox,RiverFox,Night Heron", "R,R,N")] // equal names: nothing differs, so the first letter
    [InlineData("Fox,Fox two", "F,F")]                     // one name ends, or a space differs: the first letter
    [InlineData("fox1,Fox2,", "1,2,?")]                    // capitals do not count as a difference; an empty name
    public void Account_Initials_TellNamesApart(string names, string expected) =>
        Assert.Equal(expected.Split(','), Account.Initials(names.Split(',')));
}
