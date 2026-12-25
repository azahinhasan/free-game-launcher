using FreeGameLauncher.Core.Platform;
using FreeGameLauncher.Core.Steam;

namespace FreeGameLauncher.Tests.Fakes;

/// <summary>A fake Steam install on disk plus a fake registry pointing at it.</summary>
public sealed class SteamFixture : IDisposable
{
    public const string IdA = "76561198000000001", IdB = "76561198000000002";
    public TempDir Dir { get; } = new();
    public FakeRegistry Registry { get; } = new();
    public SteamInstall Steam => new(Registry);
    public string SteamPath => Dir.Combine("Steam");
    public string Library2 => Dir.Combine("Lib2");

    public SteamFixture()
    {
        Dir.Write("Steam/steam.exe", "");
        Registry.Set(Hive.CurrentUser, SteamInstall.RegKey, "SteamPath", SteamPath.Replace('\\', '/'));
        Dir.Write("Steam/steamapps/libraryfolders.vdf", $$"""
            "libraryfolders"
            {
                "0" { "path" "{{SteamPath.Replace("\\", "\\\\")}}" }
                "1" { "path" "{{Library2.Replace("\\", "\\\\")}}" }
            }
            """);
        Directory.CreateDirectory(Path.Combine(Library2, "steamapps"));
        Dir.Write("Steam/config/loginusers.vdf", $$"""
            "users"
            {
                "{{IdA}}"
                {
                    "AccountName" "alice"
                    "PersonaName" "Alice"
                    "RememberPassword" "1"
                    "AutoLogin" "1"
                    "timestamp" "200"
                }
                "{{IdB}}"
                {
                    "AccountName" "bob"
                    "PersonaName" "Bob"
                    "RememberPassword" "1"
                    "AutoLogin" "0"
                    "timestamp" "100"
                }
            }
            """);
    }

    public void Manifest(string library, string appId, string name, int stateFlags = 4, string? lastOwner = null, long lastUpdated = 0) =>
        Dir.Write(Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf"), $$"""
            "AppState"
            {
                "appid" "{{appId}}"
                "name" "{{name}}"
                "StateFlags" "{{stateFlags}}"
                "installdir" "{{name}}"
                "SizeOnDisk" "1000"
                "LastUpdated" "{{lastUpdated}}"
                {{(lastOwner is null ? "" : $"\"LastOwner\" \"{lastOwner}\"")}}
            }
            """);

    public void Played(string steamId64, params string[] appIds) =>
        Dir.Write($"Steam/userdata/{SteamInstall.ToAccountId(steamId64)}/config/localconfig.vdf", $$"""
            "UserLocalConfigStore"
            {
                "Software" { "Valve" { "Steam" { "Apps" {
                    {{string.Join("\n", appIds.Select(a => $"\"{a}\" {{ \"LastPlayed\" \"123\" }}"))}}
                    "999" { "cloud" { "last_sync_state" "synchronized" } }
                } } } }
            }
            """);

    public void Dispose() => Dir.Dispose();
}
