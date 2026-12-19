using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AgentCode;

public static class Anim
{
    public static bool Enabled { get; set; } = true;
    static IEasingFunction Out => new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>Fade in while sliding up a few pixels.</summary>
    public static void In(UIElement e, double dy = 10, int ms = 240, int delayMs = 0)
    {
        if (!Enabled)
        {
            e.BeginAnimation(UIElement.OpacityProperty, null);
            e.Opacity = 1;
            e.RenderTransform = Transform.Identity;
            return;
        }
        var tt = new TranslateTransform(0, dy);
        e.RenderTransform = tt;
        e.Opacity = 0;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out, BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        fade.Completed += (_, _) => { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = 1; };
        e.BeginAnimation(UIElement.OpacityProperty, fade);
        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(dy, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out, BeginTime = TimeSpan.FromMilliseconds(delayMs) });
    }

    /// <summary>Scale + fade for popups, growing from the bottom edge.</summary>
    public static void PopIn(FrameworkElement e, int ms = 160)
    {
        if (!Enabled)
        {
            e.BeginAnimation(UIElement.OpacityProperty, null);
            e.Opacity = 1;
            e.RenderTransform = Transform.Identity;
            return;
        }
        var st = new ScaleTransform(0.96, 0.94);
        e.RenderTransformOrigin = new Point(0.5, 1);
        e.RenderTransform = st;
        e.Opacity = 0;
        var d = TimeSpan.FromMilliseconds(ms);
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = Out });
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = Out });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, d) { EasingFunction = Out });
    }

    public static void Pulse(UIElement e)
    {
        if (!Enabled) { e.Opacity = 1; return; }
        e.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
    }

    public static void StopPulse(UIElement e)
    {
        e.BeginAnimation(UIElement.OpacityProperty, null);
        e.Opacity = 1;
    }

    /// <summary>Gentle idle bobbing.</summary>
    public static void Bob(UIElement e, double amount = 3, int ms = 900)
    {
        if (!Enabled) { e.RenderTransform = Transform.Identity; return; }
        var tt = new TranslateTransform();
        e.RenderTransform = tt;
        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, -amount, TimeSpan.FromMilliseconds(ms)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
    }

    /// <summary>Hover background for a border using IsMouseOver trigger so highlights never get stuck.</summary>
    public static void Hover(Border b, Color hover, Color normal, bool sticky = false)
    {
        b.ClearValue(Border.BackgroundProperty);
        b.ClearValue(FrameworkElement.StyleProperty);
        if (sticky)
        {
            b.Background = new SolidColorBrush(hover);
            return;
        }
        var restBrush = normal.A == 0 ? Brushes.Transparent : new SolidColorBrush(normal);
        var hoverBrush = new SolidColorBrush(hover);
        var style = new Style(typeof(Border));
        style.Setters.Add(new Setter(Border.BackgroundProperty, restBrush));
        var trig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        trig.Setters.Add(new Setter(Border.BackgroundProperty, hoverBrush));
        style.Triggers.Add(trig);
        b.Style = style;
    }

    public static void AnimateWidth(FrameworkElement e, double to, int ms, Action done = null)
    {
        if (!Enabled)
        {
            e.BeginAnimation(FrameworkElement.WidthProperty, null);
            e.Width = to;
            done?.Invoke();
            return;
        }
        var a = new DoubleAnimation(e.ActualWidth, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        a.Completed += (_, _) => { e.BeginAnimation(FrameworkElement.WidthProperty, null); e.Width = to; done?.Invoke(); };
        e.BeginAnimation(FrameworkElement.WidthProperty, a);
    }
}
