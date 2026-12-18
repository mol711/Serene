#nullable enable
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Serene.Desktop;

// The ring of the pomodoro timer (2026-12-18): a dim full circle and, over it, the part of the phase that is left,
// clockwise from the top. Drawn here (no template), so the timer window and the panel on the 3D share it.
internal sealed class PomodoroRing : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(PomodoroRing),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RingBrushProperty = DependencyProperty.Register(
        nameof(RingBrush), typeof(Brush), typeof(PomodoroRing),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(PomodoroRing),
        new FrameworkPropertyMetadata(Brushes.DimGray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeWidthProperty = DependencyProperty.Register(
        nameof(StrokeWidth), typeof(double), typeof(PomodoroRing),
        new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsRender));

    // 0..1: the part of the phase that is left.
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public Brush RingBrush { get => (Brush)GetValue(RingBrushProperty); set => SetValue(RingBrushProperty, value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public double StrokeWidth { get => (double)GetValue(StrokeWidthProperty); set => SetValue(StrokeWidthProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= StrokeWidth * 2) return;
        double radius = (size - StrokeWidth) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(TrackBrush, StrokeWidth), center, radius, radius);

        double progress = Math.Clamp(Progress, 0, 1);
        var pen = new Pen(RingBrush, StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (progress >= 0.9999)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        if (progress <= 0.0001) return;
        double angle = progress * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (StreamGeometryContext g = geometry.Open())
        {
            g.BeginFigure(start, isFilled: false, isClosed: false);
            g.ArcTo(end, new Size(radius, radius), 0, isLargeArc: progress > 0.5, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }
}

// The accent of a pomodoro phase (2026-12-18): work in the theme's gold (SereneGoldBrush, which the persona's look
// replaces), the break in the green of Themes/Timer.xaml. Everything else of the timer uses the chat theme.
internal static class PomodoroAccent
{
    private const string WorkKey = "SereneGoldBrush";

    // Sets a brush property to the phase's accent; the gold stays a resource reference, so a new persona look
    // repaints it at once.
    public static void Apply(DependencyObject element, DependencyProperty property, PomodoroPhase phase)
    {
        if (phase == PomodoroPhase.Work && element is FrameworkElement fe) fe.SetResourceReference(property, WorkKey);
        else if (phase == PomodoroPhase.Work && element is FrameworkContentElement fce) fce.SetResourceReference(property, WorkKey);
        else element.SetValue(property, BreakBrush(phase));
    }

    // The color of the soft glow around the ring and the numbers.
    public static Color GlowColor(PomodoroPhase phase)
    {
        if (phase != PomodoroPhase.Work) return BreakBrush(phase).Color;
        return Application.Current?.TryFindResource(WorkKey) switch
        {
            SolidColorBrush solid => solid.Color,
            GradientBrush gradient when gradient.GradientStops.Count > 0 => gradient.GradientStops[gradient.GradientStops.Count / 2].Color,
            _ => Color.FromRgb(0xE4, 0xD3, 0xC4)
        };
    }

    public static DropShadowEffect Glow(Color color, double blur, double opacity)
    {
        var effect = new DropShadowEffect { Color = color, BlurRadius = blur, ShadowDepth = 0, Opacity = opacity };
        effect.Freeze();
        return effect;
    }

    private static readonly Dictionary<PomodoroPhase, SolidColorBrush> Breaks = new();

    private static SolidColorBrush BreakBrush(PomodoroPhase phase)
    {
        if (Breaks.TryGetValue(phase, out SolidColorBrush? cached)) return cached;
        Color color = Application.Current?.TryFindResource("TimerBreakColor") is Color c ? c : Color.FromRgb(0x7F, 0xB5, 0x8F);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Breaks[phase] = brush;
        return brush;
    }
}
