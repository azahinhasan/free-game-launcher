using FreeGameLauncher.Core.Data;
using FreeGameLauncher.Core.Settings;
using FreeGameLauncher.Tests.Fakes;

namespace FreeGameLauncher.Tests;

public sealed class SettingsAndWeekTests : IDisposable
{
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    [Fact]
    public void Settings_SaveUsesReferenceKeysAndShortCodes()
    {
        var store = new SettingsStore(dir.Combine("settings.json"));
        store.Save(new AppSettings { OnGameStart = GameStartAction.Tray });
        var text = File.ReadAllText(store.FilePath);
        Assert.Contains("\"onGameStart\": \"tray\"", text);
        Assert.Contains("\"startWithWindows\": false", text);
    }

    [Fact]
    public void Settings_WrongValueUsesDefault_RestIsKept_UnknownKeysSurvive()
    {
        var file = dir.Write("settings.json", """{ "theme": "purple", "syncEvery": 30, "futureThing": { "a": 1 } }""");
        var store = new SettingsStore(file);
        var s = store.Load();
        Assert.Equal(ThemeChoice.Dark, s.Theme);
        Assert.Equal(30, s.SyncEvery);
        store.Save(s);
        Assert.Contains("futureThing", File.ReadAllText(file));
        Assert.False(File.Exists(file + ".broken"));
    }

    [Fact]
    public void Settings_OldKeysAreRead()
    {
        var file = dir.Write("settings.json", """{ "ManualScanFolders": ["D:\\Games"], "WhenGameStarts": "Tray", "SignInWaitSeconds": 180, "ReturnToPreviousAccount": true, "DefaultReturnAccount": null }""");
        var store = new SettingsStore(file);
        var s = store.Load();
        Assert.Equal(["D:\\Games"], s.ScanFolders);
        Assert.Equal(GameStartAction.Tray, s.OnGameStart);
        Assert.Equal(180, s.SignInWait);
        Assert.Equal(AppSettings.ReturnToPrevious, s.ReturnToAccount);
        store.Save(s); // an unknown key holding null must still save
        Assert.Contains("\"DefaultReturnAccount\": null", File.ReadAllText(file));
    }

    [Fact]
    public void Week_CountsSessionsPerDay_MondayFirst()
    {
        var now = new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Local); // a Wednesday
        Session S(DateTime start, double hours) => new(0, 1, null, start.ToUniversalTime(), start.AddHours(hours).ToUniversalTime(), "ok");
        var h = WeekPlaytime.Hours([S(new(2026, 12, 21, 10, 0, 0), 1.5), S(new(2026, 12, 23, 9, 0, 0), 2), S(new(2026, 12, 20, 9, 0, 0), 5)], now);
        Assert.Equal([1.5, 0, 2, 0, 0, 0, 0], h);
    }
}
