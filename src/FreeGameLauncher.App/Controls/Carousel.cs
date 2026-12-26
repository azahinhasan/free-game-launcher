using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FreeGameLauncher.App.Controls;

/// <summary>
/// One item at a time, moving to the next every <see cref="Interval"/>. No buttons: it stops while the mouse is over it or it has focus,
/// and the mouse wheel, a drag left or right, or the arrow keys move it by hand. A click still reaches the item.
/// </summary>
public sealed class Carousel : ItemsControl
{
    public static readonly DependencyProperty IntervalProperty =
        DependencyProperty.Register(nameof(Interval), typeof(TimeSpan), typeof(Carousel), new PropertyMetadata(TimeSpan.FromSeconds(3), (d, e) => ((Carousel)d).timer.Interval = (TimeSpan)e.NewValue));

    public TimeSpan Interval { get => (TimeSpan)GetValue(IntervalProperty); set => SetValue(IntervalProperty, value); }

    const double DragStart = 8;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly TranslateTransform shift = new();
    int index;
    Point? pressedAt;
    bool dragging;

    public Carousel()
    {
        Focusable = true;
        ClipToBounds = true;
        // Not while minimised either: nobody sees it move. (Hidden in the tray, the timer is already stopped below.)
        timer.Tick += (_, _) => { if (!IsMouseOver && !IsKeyboardFocusWithin && Moves && Window.GetWindow(this)?.WindowState != WindowState.Minimized) Go(index + 1); };
        IsVisibleChanged += (_, _) => { if (IsVisible) timer.Start(); else timer.Stop(); };
        Unloaded += (_, _) => timer.Stop();
        SizeChanged += (_, _) => Go(index, animate: false);
    }

    /// <summary>Moves by itself only when Windows shows animations (Reduce motion) and there is more than one item.</summary>
    bool Moves => Items.Count > 1 && SystemParameters.ClientAreaAnimation;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Items") is UIElement items) items.RenderTransform = shift;
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        Go(index, animate: false);
    }

    void Go(int i, bool animate = true)
    {
        var n = Items.Count;
        index = n == 0 ? 0 : ((i % n) + n) % n;
        var to = -index * ActualWidth;
        if (animate && SystemParameters.ClientAreaAnimation)
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(450)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = to;
        }
        timer.Stop(); // a full interval on the new item, also after moving it by hand
        if (IsVisible) timer.Start();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Items.Count < 2) return;
        Go(index + (e.Delta < 0 ? 1 : -1));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Right or Key.Left && Items.Count > 1) { Go(index + (e.Key == Key.Right ? 1 : -1)); e.Handled = true; }
        else base.OnKeyDown(e);
    }

    // ---- dragging: a press becomes a drag after 8 px, so a click without moving still reaches the item ----

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        pressedAt = e.GetPosition(this);
        dragging = false;
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed || Items.Count < 2) return;
        var dx = e.GetPosition(this).X - start.X;
        if (!dragging && Math.Abs(dx) < DragStart) return;
        if (!dragging) { dragging = true; CaptureMouse(); }
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = -index * ActualWidth + dx;
        e.Handled = true;
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (dragging && pressedAt is { } start)
        {
            var dx = e.GetPosition(this).X - start.X;
            dragging = false; // before letting go, so OnLostMouseCapture does not snap back
            ReleaseMouseCapture();
            Go(index + (dx < -ActualWidth / 5 ? 1 : dx > ActualWidth / 5 ? -1 : 0));
            e.Handled = true; // a drag is not a click
        }
        pressedAt = null;
        dragging = false;
        base.OnPreviewMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (dragging) { dragging = false; pressedAt = null; Go(index); }
    }
}
