using System.Windows;
using System.Windows.Controls;

namespace FreeGameLauncher.App.Controls;

/// <summary>
/// Lays its children side by side, each as wide as its share of the whole: <c>ShareBar.Weight</c> on a child is its part.
/// The bars of the Storage page (launchers; games, other files and free space on a drive).
/// </summary>
public sealed class ShareBar : Panel
{
    public static readonly DependencyProperty WeightProperty = DependencyProperty.RegisterAttached("Weight", typeof(double), typeof(ShareBar),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static double GetWeight(DependencyObject o) => (double)o.GetValue(WeightProperty);
    public static void SetWeight(DependencyObject o, double value) => o.SetValue(WeightProperty, value);

    double Total => InternalChildren.Cast<UIElement>().Sum(c => Math.Max(0, GetWeight(c)));

    protected override Size MeasureOverride(Size available)
    {
        var (width, total, height) = (double.IsInfinity(available.Width) ? 0 : available.Width, Total, 0d);
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(total > 0 ? width * Math.Max(0, GetWeight(c)) / total : 0, available.Height));
            height = Math.Max(height, c.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (total, x) = (Total, 0d);
        foreach (UIElement c in InternalChildren)
        {
            var w = total > 0 ? final.Width * Math.Max(0, GetWeight(c)) / total : 0;
            c.Arrange(new Rect(x, 0, w, final.Height));
            x += w;
        }
        return final;
    }
}
