using System.Text.Json;
using System.Text.Json.Serialization;
using FreeGameLauncher.Core.Settings;

namespace FreeGameLauncher.App.Services;

/// <summary>The live settings plus a Changed event so every part of the app can react to a save.</summary>
public sealed class SettingsService(SettingsStore store)
{
    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public AppSettings Current { get; private set; } = store.Load();
    public event Action? Changed;

    public void Save()
    {
        store.Save(Current);
        Changed?.Invoke();
    }

    public void Replace(AppSettings settings)
    {
        Current = settings;
        Save();
    }

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(Current, Json), Json)!;
}
