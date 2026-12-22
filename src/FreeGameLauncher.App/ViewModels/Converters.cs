using System.Globalization;
using System.Windows;
using System.Windows.Data;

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

    public static readonly IValueConverter Vis = new Fn(v => V(v is true));
    public static readonly IValueConverter NotVis = new Fn(v => V(v is not true));
    public static readonly IValueConverter NotNull = new Fn(v => V(v is not null and not ""));
    public static readonly IValueConverter IsNull = new Fn(v => V(v is null or ""));
    public static readonly IValueConverter Not = new Fn(v => v is not true);
    public static readonly IValueConverter IsZero = new Fn(v => V(v is 0));
    public static readonly IValueConverter NotZero = new Fn(v => V(v is not 0));
    /// <summary>Faded covers for games that cannot start as they are.</summary>
    public static readonly IValueConverter FadeOpacity = new Fn(v => v is true ? 0.45 : 1.0);
    public static readonly IValueConverter Star = new Fn(v => v is true ? "\u2605" : "\u2606");
    public static readonly IValueConverter Tick = new Fn(v => v is true ? "\u2611" : "\u2610");
    /// <summary>A bar of the weekly chart: its share of the height, and the rest above it.</summary>
    public static readonly IValueConverter Stars = new Fn(v => new GridLength(Math.Max(v is double d ? d : 0, 0.0001), GridUnitType.Star));
    public static readonly IValueConverter RestStars = new Fn(v => new GridLength(Math.Max(1 - (v is double d ? d : 0), 0.0001), GridUnitType.Star));
    /// <summary>A picture from the web (Deals page), decoded small. It downloads in the background; a failed one stays blank.</summary>
    public static readonly IValueConverter WebImage = new Fn(v =>
    {
        if (v is not Uri u) return null;
        var b = new System.Windows.Media.Imaging.BitmapImage();
        b.BeginInit();
        b.UriSource = u;
        b.DecodePixelWidth = 640;
        b.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
        b.EndInit();
        return b;
    });
}
