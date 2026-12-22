using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FreeGameLauncher.Core;

namespace FreeGameLauncher.App.ViewModels;

/// <summary>The few converters the views need, as static instances.</summary>
public static class Converters
{
    sealed class Fn(Func<object?, object?> f) : IValueConverter
    {
        public object? Convert(object? value, Type t, object? p, CultureInfo c) => f(value);
        public object? ConvertBack(object? value, Type t, object? p, CultureInfo c) => value is bool b ? !b : Binding.DoNothing;
    }

    static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;

    public static readonly IValueConverter NotNull = new Fn(v => V(v is not null && v is not "" ));
    public static readonly IValueConverter Not = new Fn(v => v is not true);
    public static readonly IValueConverter NotVis = new Fn(v => V(v is not true));
    public static readonly IValueConverter IsZero = new Fn(v => V(v is 0));
    public static readonly IValueConverter IsSteam = new Fn(v => V(v as string == SourceIds.Steam));
}
