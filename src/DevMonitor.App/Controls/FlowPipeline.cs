using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.App.Controls;

/// <summary>
/// Issue → Branch → PR → CI → Review → Merge as six connected nodes. Finished stages are filled, blocked ones red,
/// running ones a ring with a dot, waiting ones hollow, and stages without evidence a dashed ring with "?"
/// (never drawn as finished). Optional stage names above and values below. One element per row.
/// </summary>
public sealed class FlowPipeline : FrameworkElement
{
    public static readonly DependencyProperty StagesProperty = Register<IReadOnlyList<FlowStageViewModel>?>(nameof(Stages), null);
    public static readonly DependencyProperty ShowNamesProperty = Register(nameof(ShowNames), false);
    public static readonly DependencyProperty ShowValuesProperty = Register(nameof(ShowValues), true);
    public static readonly DependencyProperty DoneBrushProperty = Register<Brush?>(nameof(DoneBrush), Brushes.SeaGreen);
    public static readonly DependencyProperty ActiveBrushProperty = Register<Brush?>(nameof(ActiveBrush), Brushes.Orange);
    public static readonly DependencyProperty FailedBrushProperty = Register<Brush?>(nameof(FailedBrush), Brushes.IndianRed);
    public static readonly DependencyProperty MutedBrushProperty = Register<Brush?>(nameof(MutedBrush), Brushes.Gray);
    public static readonly DependencyProperty UnknownBrushProperty = Register<Brush?>(nameof(UnknownBrush), Brushes.SlateGray);
    public static readonly DependencyProperty TrackBrushProperty = Register<Brush?>(nameof(TrackBrush), Brushes.DimGray);
    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), Brushes.Gray);
    public static readonly DependencyProperty OnFillBrushProperty = Register<Brush?>(nameof(OnFillBrush), Brushes.White);
    public static readonly DependencyProperty BackgroundBrushProperty = Register<Brush?>(nameof(BackgroundBrush), Brushes.Black);

    private const double Radius = 6.5;
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface StrongFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public IReadOnlyList<FlowStageViewModel>? Stages { get => (IReadOnlyList<FlowStageViewModel>?)GetValue(StagesProperty); set => SetValue(StagesProperty, value); }

    public bool ShowNames { get => (bool)GetValue(ShowNamesProperty); set => SetValue(ShowNamesProperty, value); }

    public bool ShowValues { get => (bool)GetValue(ShowValuesProperty); set => SetValue(ShowValuesProperty, value); }

    public Brush? DoneBrush { get => (Brush?)GetValue(DoneBrushProperty); set => SetValue(DoneBrushProperty, value); }

    public Brush? ActiveBrush { get => (Brush?)GetValue(ActiveBrushProperty); set => SetValue(ActiveBrushProperty, value); }

    public Brush? FailedBrush { get => (Brush?)GetValue(FailedBrushProperty); set => SetValue(FailedBrushProperty, value); }

    public Brush? MutedBrush { get => (Brush?)GetValue(MutedBrushProperty); set => SetValue(MutedBrushProperty, value); }

    public Brush? UnknownBrush { get => (Brush?)GetValue(UnknownBrushProperty); set => SetValue(UnknownBrushProperty, value); }

    public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    /// <summary>Glyphs drawn on filled nodes (check, cross).</summary>
    public Brush? OnFillBrush { get => (Brush?)GetValue(OnFillBrushProperty); set => SetValue(OnFillBrushProperty, value); }

    public Brush? BackgroundBrush { get => (Brush?)GetValue(BackgroundBrushProperty); set => SetValue(BackgroundBrushProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 16 + (ShowNames ? 15 : 0) + (ShowValues ? 15 : 0);
        return new Size(double.IsInfinity(availableSize.Width) ? 420 : availableSize.Width, height);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        if (Stages is { Count: > 0 } stages)
        {
            var index = IndexAt(e.GetPosition(this).X, stages.Count);
            ToolTip = stages[index].Tooltip;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        ArgumentNullException.ThrowIfNull(dc);
        if (Stages is not { Count: > 0 } stages || ActualWidth <= 0)
        {
            return;
        }

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // hit-testable for tooltips
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var slot = ActualWidth / stages.Count;
        var cy = (ShowNames ? 15 : 0) + 8;

        for (var i = 0; i < stages.Count - 1; i++)
        {
            var done = stages[i].State == FlowStageState.Done && stages[i + 1].State == FlowStageState.Done;
            var x1 = X(i, slot) + Radius + 2;
            var x2 = X(i + 1, slot) - Radius - 2;
            if (x2 > x1)
            {
                dc.DrawRectangle(done ? DoneBrush : TrackBrush, null, new Rect(x1, cy - 1, x2 - x1, 2));
            }
        }

        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            var center = new Point(X(i, slot), cy);
            DrawNode(dc, stage.State, center, dpi);
            if (ShowNames)
            {
                DrawText(dc, stage.Name, center.X, 0, slot - 4, dpi, StrongFace, TextBrush);
            }

            if (ShowValues)
            {
                DrawText(dc, stage.Value, center.X, cy + Radius + 3, slot - 4, dpi, Face, ValueBrush(stage.State));
            }
        }
    }

    private static double X(int index, double slot) => Math.Round(slot * index + slot / 2);

    private int IndexAt(double x, int count) => Math.Clamp((int)(x / (ActualWidth / count)), 0, count - 1);

    private Brush? ValueBrush(FlowStageState state) => state switch
    {
        FlowStageState.Failed => FailedBrush,
        FlowStageState.Active => ActiveBrush,
        _ => TextBrush,
    };

    private void DrawNode(DrawingContext dc, FlowStageState state, Point c, double dpi)
    {
        switch (state)
        {
            case FlowStageState.Done:
                dc.DrawEllipse(DoneBrush, null, c, Radius, Radius);
                DrawPath(dc, "M-3,0 L-1,2.5 L3.2,-2.4", c);
                break;
            case FlowStageState.Failed:
                dc.DrawEllipse(FailedBrush, null, c, Radius, Radius);
                DrawPath(dc, "M-2.5,-2.5 L2.5,2.5 M2.5,-2.5 L-2.5,2.5", c);
                break;
            case FlowStageState.Active:
                dc.DrawEllipse(BackgroundBrush, new Pen(ActiveBrush, 2), c, Radius - 1, Radius - 1);
                dc.DrawEllipse(ActiveBrush, null, c, 2.6, 2.6);
                break;
            case FlowStageState.Stopped:
                dc.DrawEllipse(MutedBrush, null, c, Radius, Radius);
                DrawPath(dc, "M-3,0 L3,0", c);
                break;
            case FlowStageState.Absent:
                dc.DrawEllipse(BackgroundBrush, new Pen(MutedBrush, 1.5) { DashStyle = new DashStyle([1.5, 1.5], 0) }, c, Radius - 1, Radius - 1);
                break;
            case FlowStageState.Unknown:
                dc.DrawEllipse(BackgroundBrush, new Pen(UnknownBrush, 1.5) { DashStyle = new DashStyle([2, 1.5], 0) }, c, Radius - 1, Radius - 1);
                var q = new FormattedText("?", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, StrongFace, 9, UnknownBrush, dpi);
                dc.DrawText(q, new Point(c.X - q.Width / 2, c.Y - q.Height / 2));
                break;
            default: // Waiting
                dc.DrawEllipse(BackgroundBrush, new Pen(MutedBrush, 1.5), c, Radius - 1, Radius - 1);
                break;
        }
    }

    private void DrawPath(DrawingContext dc, string data, Point center)
    {
        var geometry = Geometry.Parse(data).Clone();
        geometry.Transform = new TranslateTransform(center.X, center.Y);
        dc.DrawGeometry(null, new Pen(OnFillBrush, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geometry);
    }

    private static void DrawText(DrawingContext dc, string text, double centerX, double top, double maxWidth, double dpi, Typeface face, Brush? brush)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10.5, brush ?? Brushes.Gray, dpi)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
        };
        dc.DrawText(formatted, new Point(centerX - formatted.MaxTextWidth / 2, top));
    }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(FlowPipeline),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));
}
