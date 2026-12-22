using FreeGameLauncher.Core.Platform;
using Microsoft.Win32;

namespace FreeGameLauncher.Tests.Fakes;

/// <summary>In-memory registry. Views are ignored.</summary>
public sealed class FakeRegistry : IRegistry
{
    public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    static string K(Hive h, string path, string name) => $"{h}\\{path}\\\\{name}";

    public FakeRegistry Set(Hive h, string path, string name, object value) { Values[K(h, path, name)] = value; return this; }

    public object? GetValue(Hive hive, string path, string name, RegistryView view = RegistryView.Default) =>
        Values.GetValueOrDefault(K(hive, path, name));

    public IReadOnlyList<string> GetSubKeyNames(Hive hive, string path, RegistryView view = RegistryView.Default)
    {
        var prefix = $"{hive}\\{path}\\";
        return Values.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[prefix.Length..].Split('\\')[0]).Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SetValue(Hive hive, string path, string name, object value, RegistryValueKind kind) => Set(hive, path, name, value);
}
