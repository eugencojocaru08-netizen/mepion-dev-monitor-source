using System.Windows;
using System.Windows.Media;
using DevMonitor.Presentation;

namespace DevMonitor.App.Controls;

/// <summary>
/// The graph part of one commit row: lines entering from the row above, the commit node, and lines leaving to the
/// row below (curves where a lane changes). Each row draws only itself, so the graph stays virtualized.
/// Merge commits are hollow; unpublished commits get a dashed outer ring.
/// </summary>
public sealed class CommitGraphCell : FrameworkElement
{
    public static readonly DependencyProperty RowProperty = Register<GraphRow?>(nameof(Row), null);
    public static readonly DependencyProperty LaneWidthProperty = Register(nameof(LaneWidth), 14.0);
    public static readonly DependencyProperty IsMergeProperty = Register(nameof(IsMerge), false);
    public static readonly DependencyProperty IsUnpublishedProperty = Register(nameof(IsUnpublished), false);
    public static readonly DependencyProperty IsSelectedProperty = Register(nameof(IsSelected), false);
    public static readonly DependencyProperty UnpublishedBrushProperty = Register<Brush?>(nameof(UnpublishedBrush), Brushes.DarkOrange);
    public static readonly DependencyProperty BackgroundBrushProperty = Register<Brush?>(nameof(BackgroundBrush), Brushes.Black);
    public static readonly DependencyProperty SelectedBrushProperty = Register<Brush?>(nameof(SelectedBrush), Brushes.White);

    /// <summary>Lane colors, readable on dark and light backgrounds.</summary>
    private static readonly Brush[] Palette = new[]
    {
        "#4C8DFF", "#2BB673", "#E5A50A", "#C061CB", "#E66100", "#1FB5C1", "#E64980", "#8F9BB3",
    }.Select(c =>
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
        brush.Freeze();
        return (Brush)brush;
    }).ToArray();

    private static readonly Pen[] Pens = Palette.Select(b =>
    {
        var pen = new Pen(b, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }).ToArray();

    public GraphRow? Row { get => (GraphRow?)GetValue(RowProperty); set => SetValue(RowProperty, value); }

    public double LaneWidth { get => (double)GetValue(LaneWidthProperty); set => SetValue(LaneWidthProperty, value); }

    public bool IsMerge { get => (bool)GetValue(IsMergeProperty); set => SetValue(IsMergeProperty, value); }

    public bool IsUnpublished { get => (bool)GetValue(IsUnpublishedProperty); set => SetValue(IsUnpublishedProperty, value); }

    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    public Brush? UnpublishedBrush { get => (Brush?)GetValue(UnpublishedBrushProperty); set => SetValue(UnpublishedBrushProperty, value); }

    public Brush? BackgroundBrush { get => (Brush?)GetValue(BackgroundBrushProperty); set => SetValue(BackgroundBrushProperty, value); }

    public Brush? SelectedBrush { get => (Brush?)GetValue(SelectedBrushProperty); set => SetValue(SelectedBrushProperty, value); }

    public static Brush LaneBrush(int color) => Palette[((color % Palette.Length) + Palette.Length) % Palette.Length];

    // the width comes from the view model (GraphWidth); never ask for the room offered, or the cell would push the message away
    protected override Size MeasureOverride(Size availableSize) =>
        new(0, double.IsInfinity(availableSize.Height) ? 26 : availableSize.Height);

    protected override void OnRender(DrawingContext dc)
    {
        ArgumentNullException.ThrowIfNull(dc);
        if (Row is not { } row || ActualHeight <= 0)
        {
            return;
        }

        var h = ActualHeight;
        var mid = Math.Round(h / 2);
        var maxX = ActualWidth;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, h)));

        foreach (var line in row.Top)
        {
            DrawLine(dc, line, 0, mid, maxX);
        }

        foreach (var line in row.Bottom)
        {
            DrawLine(dc, line, mid, h, maxX);
        }

        var center = new Point(X(row.Lane), mid);
        var radius = Math.Max(3, LaneWidth * 0.3);
        var brush = LaneBrush(row.Color);
        if (IsUnpublished)
        {
            dc.DrawEllipse(null, new Pen(UnpublishedBrush, 1.5) { DashStyle = new DashStyle([1.6, 1.2], 0) }, center, radius + 3.2, radius + 3.2);
        }

        if (IsMerge)
        {
            dc.DrawEllipse(BackgroundBrush, new Pen(brush, 2), center, radius - 0.5, radius - 0.5);
        }
        else
        {
            dc.DrawEllipse(brush, new Pen(BackgroundBrush, 1.2), center, radius, radius);
        }

        if (IsSelected)
        {
            dc.DrawEllipse(null, new Pen(SelectedBrush, 1.5), center, radius + (IsUnpublished ? 5.5 : 3), radius + (IsUnpublished ? 5.5 : 3));
        }

        dc.Pop();
    }

    private double X(int lane) => Math.Round(LaneWidth * lane + LaneWidth / 2 + 4);

    private void DrawLine(DrawingContext dc, GraphLine line, double y1, double y2, double maxX)
    {
        var x1 = X(line.From);
        var x2 = X(line.To);
        if (x1 > maxX && x2 > maxX)
        {
            return;
        }

        var pen = Pens[((line.Color % Pens.Length) + Pens.Length) % Pens.Length];
        if (line.From == line.To)
        {
            dc.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
            return;
        }

        var figure = new PathFigure { StartPoint = new Point(x1, y1) };
        var my = (y1 + y2) / 2;
        figure.Segments.Add(new BezierSegment(new Point(x1, my), new Point(x2, my), new Point(x2, y2), true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(CommitGraphCell),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));
}
