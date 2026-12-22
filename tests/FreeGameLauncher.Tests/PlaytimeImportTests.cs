using FreeGameLauncher.Core;
using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Sources;
using FreeGameLauncher.Core.Steam;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

/// <summary>Playtime and last played as the launchers recorded them.</summary>
public class PlaytimeImportTests
{
    static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Steam_AddsMinutesOverAccounts_AndTakesTheLatestPlay()
    {
        using var f = new SteamFixture();
        void Config(string id, string apps) => f.Dir.Write($"Steam/userdata/{SteamInstall.ToAccountId(id)}/config/localconfig.vdf",
            $$"""
            "UserLocalConfigStore" { "Software" { "Valve" { "Steam" { "apps" { {{apps}} } } } } }
            """);
        Config(SteamFixture.IdA, "\"10\" { \"Playtime\" \"90\" \"LastPlayed\" \"1700000000\" }");
        Config(SteamFixture.IdB, "\"10\" { \"Playtime\" \"30\" \"LastPlayed\" \"1800000000\" } \"20\" { \"LastPlayed\" \"1\" }");
        var accounts = new[] { SteamFixture.IdA, SteamFixture.IdB }.Select(id => new SteamAccount(id, id, id, 0, false));

        var stats = SteamAccounts.PlayStats(f.SteamPath, accounts);

        Assert.Equal((TimeSpan.FromMinutes(120), DateTimeOffset.FromUnixTimeSeconds(1800000000).UtcDateTime), SteamAccounts.Totals("10", stats));
        Assert.Null(SteamAccounts.Totals("20", stats).Playtime);
        Assert.Equal((null, null), SteamAccounts.Totals("30", stats));
    }

    [Fact]
    public void Vdf_ReadsSteamEscapes()
    {
        // Real localconfig.vdf files hold \" inside values; before, the whole file failed and its playtime was lost.
        var doc = Vdf.Parse("""
            "Root" { "name" "say \"hi\"" "path" "C:\\Games\\Steam" }
            """);
        Assert.Equal(("say \"hi\"", @"C:\Games\Steam"), (doc.Root.Str("name"), doc.Root.Str("path")));
    }

    [Fact]
    public void Epic_ReadsPlaytimeCacheOfEveryAccount_AndLastPlayed()
    {
        using var d = new TempDir();
        d.Write("cache/prod/account/a/playtime-cache.json", """{"items":[{"accountId":"a","artifactId":"Fortnite","totalTime":3600},{"artifactId":"Other","totalTime":60}]}""");
        d.Write("cache/prod/account/b/playtime-cache.json", """{"items":[{"accountId":"b","artifactId":"Fortnite","totalTime":1800}]}""");
        d.Write("last-played.json", """{"b":{"fn:item:Fortnite":"2026-12-21T19:01:57.714021200+00:00"}}""");

        var s = EpicSource.PlayStats(d.Path);

        Assert.Equal(TimeSpan.FromSeconds(5400), s["Fortnite"].Playtime);
        Assert.Equal(new DateTime(2026, 12, 21, 19, 1, 57, DateTimeKind.Utc), s["Fortnite"].LastPlayed!.Value.AddTicks(-(s["Fortnite"].LastPlayed!.Value.Ticks % TimeSpan.TicksPerSecond)));
        Assert.Null(s["Other"].LastPlayed);
        Assert.Empty(EpicSource.PlayStats(d.Combine("missing")));
    }

    [Fact]
    public void BattleNet_ReadsLastPlayed_IgnoresBrokenFile()
    {
        using var d = new TempDir();
        d.Write("bnet.config", """{"Games":{"pinta":{"LastPlayed":"1792913960"},"odin":{"LastActioned":"1"}}}""");
        d.Write("broken.config", "{ nope");

        var r = BattleNetSource.ReadLastPlayed(d.Combine("bnet.config"));

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792913960).UtcDateTime, Assert.Single(r).Value);
        Assert.Empty(BattleNetSource.ReadLastPlayed(d.Combine("broken.config")));
    }

    [Fact]
    public async Task Library_ShowsTheLargerPlaytime_AndTheLaterLastPlayed_WithoutCountingAnUpdate()
    {
        using var d = new TempDir();
        var db = LibraryDb.Open(d.Combine("library.db"));
        try
        {
            ScannedGame G(double hours, DateTime last) => new(SourceIds.Steam, "1", "Game", @"C:\G", null, "steam://rungameid/1", 1,
                Playtime: TimeSpan.FromHours(hours), LastPlayed: last);
            await db.ApplyScansAsync([(SourceIds.Steam, new ScanResult([G(5, T0)], [], true))], T0);
            var id = (await db.GetGamesAsync()).Single().Id;
            await db.AddSessionAsync(id, null, T0.AddDays(1), T0.AddDays(1).AddHours(1), "ok");

            var g = (await db.GetGamesAsync()).Single();
            Assert.Equal(TimeSpan.FromHours(5), g.Playtime);       // launcher total already includes our hour
            Assert.Equal(T0.AddDays(1), g.LastPlayed);              // our session is later

            var s = await db.ApplyScansAsync([(SourceIds.Steam, new ScanResult([G(8, T0.AddDays(2))], [], true))], T0);
            Assert.Equal(0, s.Updated);
            g = (await db.GetGamesAsync()).Single();
            Assert.Equal((TimeSpan.FromHours(8), T0.AddDays(2)), (g.Playtime, g.LastPlayed));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); }
    }
}
