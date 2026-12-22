using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using FreeGameLauncher.Core.Data;

namespace FreeGameLauncher.App.ViewModels;

public sealed partial class SidebarItem(string label, object? value) : ObservableObject
{
    public string Label { get; } = label;
    public object? Value { get; } = value;
    [ObservableProperty] public partial int Count { get; set; }
}

public sealed partial class AccountItem(Account? account, string label) : ObservableObject
{
    public Account? Account { get; } = account;
    public string Label { get; } = label;
    public string? Id => Account?.SourceAccountId;
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial int Count { get; set; }
    public Brush? Brush => Colours.Brush(Account?.Colour);
    public string Detail => Account is null ? "" : $"{Account.LoginName}" + (Account.LastUsed is { } t ? $" · used {t.ToLocalTime():d}" : "");
}

public static class Colours
{
    public static readonly string[] Names = ["None", "Red", "Orange", "Yellow", "Green", "Teal", "Blue", "Purple", "Pink", "Grey"];

    public static Brush? Brush(string? name)
    {
        if (string.IsNullOrEmpty(name) || name == "None") return null;
        try { var b = (Brush)new BrushConverter().ConvertFromInvariantString(name)!; b.Freeze(); return b; }
        catch (FormatException) { return null; }
    }
}
