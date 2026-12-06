using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace DevMonitor.App.Controls;

/// <summary>
/// One branch drawn against the default branch: a vertical axis in the middle, commits behind to the left,
/// commits ahead to the right (published solid, unpublished hatched), counts beside the bars and a ring
/// for the worktree where the branch is checked out (filled when it has local changes).
/// Drawn directly on the DrawingContext: one element per row, so long virtualized lists stay cheap.
/// </summary>
public sealed class BranchLaneBar : FrameworkElement
{
    public static readonly DependencyProperty BehindProperty = Register(nameof(Behind), 0);
    public static readonly DependencyProperty AheadPublishedProperty = Register(nameof(AheadPublished), 0);
    public static readonly DependencyProperty AheadUnpublishedProperty = Register(nameof(AheadUnpublished), 0);
    public static readonly DependencyProperty MaxValueProperty = Register(nameof(MaxValue), 1);
    public static readonly DependencyProperty IsLogScaleProperty = Register(nameof(IsLogScale), true);
    public static readonly DependencyProperty HasDistanceProperty = Register(nameof(HasDistance), true);
    public static readonly DependencyProperty HasWorktreeProperty = Register(nameof(HasWorktree), false);
    public static readonly DependencyProperty WorktreeDirtyProperty = Register(nameof(WorktreeDirty), false);
    public static readonly DependencyProperty IsDefaultProperty = Register(nameof(IsDefault), false);
    public static readonly DependencyProperty AxisBrushProperty = Register<Brush?>(nameof(AxisBrush), Brushes.SteelBlue);
    public static readonly DependencyProperty BehindBrushProperty = Register<Brush?>(nameof(BehindBrush), Brushes.Gray);
    public static readonly DependencyProperty PublishedBrushProperty = Register<Brush?>(nameof(PublishedBrush), Brushes.SteelBlue);
    public static readonly DependencyProperty UnpublishedBrushProperty = Register<Brush?>(nameof(UnpublishedBrush), Brushes.DarkOrange);
    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush), Brushes.Gray);
    public static readonly DependencyProperty RingBrushProperty = Register<Brush?>(nameof(RingBrush), Brushes.White);
    public static readonly DependencyProperty DirtyBrushProperty = Register<Brush?>(nameof(DirtyBrush), Brushes.Orange);
    public static readonly DependencyProperty BackgroundBrushProperty = Register<Brush?>(nameof(BackgroundBrush), Brushes.Black);

    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public int Behind { get => (int)GetValue(BehindProperty); set => SetValue(BehindProperty, value); }

    public int AheadPublished { get => (int)GetValue(AheadPublishedProperty); set => SetValue(AheadPublishedProperty, value); }

    public int AheadUnpublished { get => (int)GetValue(AheadUnpublishedProperty); set => SetValue(AheadUnpublishedProperty, value); }

    public int MaxValue { get => (int)GetValue(MaxValueProperty); set => SetValue(MaxValueProperty, value); }

    public bool IsLogScale { get => (bool)GetValue(IsLogScaleProperty); set => SetValue(IsLogScaleProperty, value); }

    public bool HasDistance { get => (bool)GetValue(HasDistanceProperty); set => SetValue(HasDistanceProperty, value); }

    public bool HasWorktree { get => (bool)GetValue(HasWorktreeProperty); set => SetValue(HasWorktreeProperty, value); }

    public bool WorktreeDirty { get => (bool)GetValue(WorktreeDirtyProperty); set => SetValue(WorktreeDirtyProperty, value); }

    public bool IsDefault { get => (bool)GetValue(IsDefaultProperty); set => SetValue(IsDefaultProperty, value); }

    public Brush? AxisBrush { get => (Brush?)GetValue(AxisBrushProperty); set => SetValue(AxisBrushProperty, value); }

    public Brush? BehindBrush { get => (Brush?)GetValue(BehindBrushProperty); set => SetValue(BehindBrushProperty, value); }

    public Brush? PublishedBrush { get => (Brush?)GetValue(PublishedBrushProperty); set => SetValue(PublishedBrushProperty, value); }

    public Brush? UnpublishedBrush { get => (Brush?)GetValue(UnpublishedBrushProperty); set => SetValue(UnpublishedBrushProperty, value); }

    public Brush? TextBrush { get => (Brush?)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }

    public Brush? RingBrush { get => (Brush?)GetValue(RingBrushProperty); set => SetValue(RingBrushProperty, value); }

    public Brush? DirtyBrush { get => (Brush?)GetValue(DirtyBrushProperty); set => SetValue(DirtyBrushProperty, value); }

    /// <summary>Fill behind the worktree ring, so it reads as hollow on the row background.</summary>
    public Brush? BackgroundBrush { get => (Brush?)GetValue(BackgroundBrushProperty); set => SetValue(BackgroundBrushProperty, value); }

    /// <summary>Fraction of the half-width used by <paramref name="value"/> commits, on a linear or log2 scale.</summary>
    public static double Scale(int value, int max, bool log)
    {
        if (value <= 0 || max <= 0)
        {
            return 0;
        }

        var fraction = log ? Math.Log2(1 + value) / Math.Log2(1 + Math.Max(max, value)) : (double)value / Math.Max(max, value);
        return Math.Max(0.02, fraction); // one commit stays visible
    }

    // asks for no width of its own: the lane takes whatever its column gives it, and never widens the row
    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 200 : 0, double.IsNaN(Height) ? 18 : Height);

    protected override void OnRender(DrawingContext dc)
    {
        ArgumentNullException.ThrowIfNull(dc);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var mid = Math.Round(width / 2);
        var labelRoom = 64.0; // keeps the counts inside the control at full length
        var half = Math.Max(0, mid - labelRoom);
        var barTop = Math.Round(height / 2 - 5);
        const double barHeight = 10;

        if (HasDistance)
        {
            var behindWidth = half * Scale(Behind, MaxValue, IsLogScale);
            var ahead = AheadPublished + AheadUnpublished;
            var aheadWidth = half * Scale(ahead, MaxValue, IsLogScale);
            var publishedWidth = ahead == 0 ? 0 : aheadWidth * AheadPublished / ahead;
            var unpublishedWidth = aheadWidth - publishedWidth;

            if (behindWidth > 0)
            {
                dc.PushOpacity(0.55);
                dc.DrawRoundedRectangle(BehindBrush, null, new Rect(mid - 2 - behindWidth, barTop, behindWidth, barHeight), 2, 2);
                dc.Pop();
                DrawLabel(dc, Behind.ToString(CultureInfo.InvariantCulture), mid - 2 - behindWidth - 4, height, dpi, alignRight: true);
            }

            if (publishedWidth > 0)
            {
                dc.DrawRoundedRectangle(PublishedBrush, null, new Rect(mid + 2, barTop, publishedWidth, barHeight), 2, 2);
            }

            if (unpublishedWidth > 0)
            {
                var rect = new Rect(mid + 2 + publishedWidth, barTop, unpublishedWidth, barHeight);
                dc.DrawRoundedRectangle(Hatch(UnpublishedBrush), new Pen(UnpublishedBrush, 1), rect, 2, 2);
            }

            var endX = mid + 2 + aheadWidth;
            if (ahead > 0)
            {
                var label = AheadUnpublished > 0 ? $"{ahead} · {AheadUnpublished} nepubl." : ahead.ToString(CultureInfo.InvariantCulture);
                DrawLabel(dc, label, endX + (HasWorktree ? 14 : 4), height, dpi, alignRight: false,
                    AheadUnpublished > 0 ? UnpublishedBrush : TextBrush);
            }

            if (HasWorktree)
            {
                var cx = ahead > 0 ? endX + 4 : mid;
                var fill = WorktreeDirty ? DirtyBrush : BackgroundBrush;
                dc.DrawEllipse(fill, new Pen(WorktreeDirty ? DirtyBrush : RingBrush, 2), new Point(cx, height / 2), 5.5, 5.5);
            }
        }
        else
        {
            DrawLabel(dc, "distanță necunoscută", mid + 8, height, dpi, alignRight: false);
        }

        // the axis is the default branch; on its own row it is drawn thicker
        dc.DrawRectangle(AxisBrush, null, new Rect(mid - (IsDefault ? 1.5 : 1), 0, IsDefault ? 3 : 2, height));
    }

    private void DrawLabel(DrawingContext dc, string text, double x, double height, double dpi, bool alignRight, Brush? brush = null)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 10.5, brush ?? TextBrush, dpi);
        var left = alignRight ? x - formatted.Width : x;
        dc.DrawText(formatted, new Point(Math.Max(0, Math.Min(left, ActualWidth - formatted.Width)), (height - formatted.Height) / 2));
    }

    private static Brush Hatch(Brush? color)
    {
        var brush = new DrawingBrush(new GeometryDrawing(color, null, Geometry.Parse("M0,4 L4,0 L5,0 L5,1 L1,5 L0,5 Z")))
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 5, 5),
            ViewportUnits = BrushMappingMode.Absolute,
            Opacity = 0.9,
        };
        brush.Freeze();
        return brush;
    }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(BranchLaneBar),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));
}
