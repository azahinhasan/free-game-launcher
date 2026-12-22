using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.App.Services;

/// <summary>The live settings plus a Changed event so every part of the app can react to a save.</summary>
public sealed class SettingsService(SettingsStore store)
{
    public AppSettings Current { get; private set; } = store.Load();
    public event Action? Changed;

    /// <summary>Saves at once and tells the app; each change in Settings applies immediately.</summary>
    public void Save()
    {
        store.Save(Current);
        Changed?.Invoke();
    }

    /// <summary>Saves without telling the app, for remembered state such as the window position.</summary>
    public void SaveQuietly() => store.Save(Current);

    public void Replace(AppSettings settings)
    {
        Current = settings;
        Save();
    }
}
