using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DevMonitor.Core.Evaluation;

namespace DevMonitor.App.Controls;

/// <summary>
/// Status indicator whose shape differs per level, so it never relies on colour alone:
/// OK = filled circle with a check, Atenție = triangle with "!", Problemă = rounded square with "×",
/// Necunoscut = dashed circle with "?", not evaluated (null) = small hollow circle.
/// </summary>
public sealed class StatusGlyph : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = Register<StatusLevel?>(nameof(Level), null);
    public static readonly DependencyProperty OkBrushProperty = Register<Brush?>(nameof(OkBrush), Brushes.Green);
    public static readonly DependencyProperty AttentionBrushProperty = Register<Brush?>(nameof(AttentionBrush), Brushes.Orange);
    public static readonly DependencyProperty ProblemBrushProperty = Register<Brush?>(nameof(ProblemBrush), Brushes.Red);
    public static readonly DependencyProperty UnknownBrushProperty = Register<Brush?>(nameof(UnknownBrush), Brushes.Gray);
    public static readonly DependencyProperty OnStatusBrushProperty = Register<Brush?>(nameof(OnStatusBrush), Brushes.Black);

    public StatusLevel? Level
    {
        get => (StatusLevel?)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public Brush? OkBrush
    {
        get => (Brush?)GetValue(OkBrushProperty);
        set => SetValue(OkBrushProperty, value);
    }

    public Brush? AttentionBrush
    {
        get => (Brush?)GetValue(AttentionBrushProperty);
        set => SetValue(AttentionBrushProperty, value);
    }

    public Brush? ProblemBrush
    {
        get => (Brush?)GetValue(ProblemBrushProperty);
        set => SetValue(ProblemBrushProperty, value);
    }

    public Brush? UnknownBrush
    {
        get => (Brush?)GetValue(UnknownBrushProperty);
        set => SetValue(UnknownBrushProperty, value);
    }

    public Brush? OnStatusBrush
    {
        get => (Brush?)GetValue(OnStatusBrushProperty);
        set => SetValue(OnStatusBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsNaN(Width) ? 14 : Width, double.IsNaN(Height) ? 14 : Height);

    protected override void OnRender(DrawingContext dc)
    {
        ArgumentNullException.ThrowIfNull(dc);
        var s = Math.Min(ActualWidth, ActualHeight);
        if (s <= 0)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = s / 2;
        var mark = new Pen(OnStatusBrush, Math.Max(1.4, s * 0.12)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        switch (Level)
        {
            case StatusLevel.Ok:
                dc.DrawEllipse(OkBrush, null, center, r, r);
                var check = new StreamGeometry();
                using (var g = check.Open())
                {
                    g.BeginFigure(new Point(center.X - r * 0.45, center.Y + r * 0.02), false, false);
                    g.LineTo(new Point(center.X - r * 0.1, center.Y + r * 0.36), true, true);
                    g.LineTo(new Point(center.X + r * 0.48, center.Y - r * 0.34), true, true);
                }

                dc.DrawGeometry(null, mark, check);
                break;

            case StatusLevel.Atentie:
                var triangle = new StreamGeometry();
                using (var g = triangle.Open())
                {
                    g.BeginFigure(new Point(center.X, center.Y - r), true, true);
                    g.LineTo(new Point(center.X + r, center.Y + r * 0.85), true, true);
                    g.LineTo(new Point(center.X - r, center.Y + r * 0.85), true, true);
                }

                dc.DrawGeometry(AttentionBrush, null, triangle);
                dc.DrawLine(mark, new Point(center.X, center.Y - r * 0.35), new Point(center.X, center.Y + r * 0.2));
                dc.DrawEllipse(OnStatusBrush, null, new Point(center.X, center.Y + r * 0.55), s * 0.07, s * 0.07);
                break;

            case StatusLevel.Problema:
                dc.DrawRoundedRectangle(ProblemBrush, null, new Rect(center.X - r, center.Y - r, s, s), s * 0.25, s * 0.25);
                dc.DrawLine(mark, new Point(center.X - r * 0.4, center.Y - r * 0.4), new Point(center.X + r * 0.4, center.Y + r * 0.4));
                dc.DrawLine(mark, new Point(center.X + r * 0.4, center.Y - r * 0.4), new Point(center.X - r * 0.4, center.Y + r * 0.4));
                break;

            case StatusLevel.Necunoscut:
                var dashed = new Pen(UnknownBrush, Math.Max(1.2, s * 0.1)) { DashStyle = new DashStyle([2, 1.5], 0) };
                dc.DrawEllipse(null, dashed, center, r - dashed.Thickness / 2, r - dashed.Thickness / 2);
                var text = new FormattedText("?", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    s * 0.62, UnknownBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
                break;

            default:
                var neutral = new Pen(UnknownBrush, 1.2);
                dc.DrawEllipse(null, neutral, center, r * 0.45, r * 0.45);
                break;
        }
    }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(StatusGlyph),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));
}
