using Microsoft.Win32;

namespace FreeGameLauncher.Core.Platform;

public enum Hive { CurrentUser, LocalMachine }

public interface IRegistry
{
    object? GetValue(Hive hive, string path, string name, RegistryView view = RegistryView.Default);
    IReadOnlyList<string> GetSubKeyNames(Hive hive, string path, RegistryView view = RegistryView.Default);
    void SetValue(Hive hive, string path, string name, object value, RegistryValueKind kind);
}

public static class RegistryExtensions
{
    /// <summary>Launcher keys may live in either view; try 64-bit then 32-bit.</summary>
    public static object? GetValueAnyView(this IRegistry reg, Hive hive, string path, string name) =>
        reg.GetValue(hive, path, name, RegistryView.Registry64) ?? reg.GetValue(hive, path, name, RegistryView.Registry32);

    public static IReadOnlyList<string> GetSubKeyNamesAnyView(this IRegistry reg, Hive hive, string path) =>
        reg.GetSubKeyNames(hive, path, RegistryView.Registry64)
            .Union(reg.GetSubKeyNames(hive, path, RegistryView.Registry32), StringComparer.OrdinalIgnoreCase).ToList();
}

public sealed class WindowsRegistry : IRegistry
{
    static RegistryKey Open(Hive hive, RegistryView view) =>
        RegistryKey.OpenBaseKey(hive == Hive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);

    public object? GetValue(Hive hive, string path, string name, RegistryView view = RegistryView.Default)
    {
        using var root = Open(hive, view);
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name);
    }

    public IReadOnlyList<string> GetSubKeyNames(Hive hive, string path, RegistryView view = RegistryView.Default)
    {
        using var root = Open(hive, view);
        using var key = root.OpenSubKey(path);
        return key?.GetSubKeyNames() ?? [];
    }

    public void SetValue(Hive hive, string path, string name, object value, RegistryValueKind kind)
    {
        using var root = Open(hive, RegistryView.Default);
        using var key = root.CreateSubKey(path);
        key.SetValue(name, value, kind);
    }
}
