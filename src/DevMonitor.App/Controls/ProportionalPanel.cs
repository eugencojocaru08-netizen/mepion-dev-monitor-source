using System.Windows;
using System.Windows.Controls;

namespace DevMonitor.App.Controls;

/// <summary>
/// Lays children out in one row, each as wide as its share of the total <see cref="WeightProperty"/>.
/// Used for the stacked distribution bars and gauges; a child with weight 0 gets no width.
/// </summary>
public sealed class ProportionalPanel : Panel
{
    public static readonly DependencyProperty WeightProperty = DependencyProperty.RegisterAttached(
        "Weight", typeof(double), typeof(ProportionalPanel),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsParentArrange | FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(ProportionalPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public static double GetWeight(DependencyObject element) => (double)element.GetValue(WeightProperty);

    public static void SetWeight(DependencyObject element, double value) => element.SetValue(WeightProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren.Cast<UIElement>().ToList();
        var weighted = children.Where(c => Weight(c) > 0).ToList();
        var total = weighted.Sum(Weight);
        var gaps = Math.Max(0, weighted.Count - 1) * Gap;
        var width = Math.Max(0, finalSize.Width - gaps);
        var x = 0.0;
        foreach (var child in children)
        {
            var w = total > 0 && Weight(child) > 0 ? width * Weight(child) / total : 0;
            child.Arrange(new Rect(x, 0, w, finalSize.Height));
            if (w > 0)
            {
                x += w + Gap;
            }
        }

        return finalSize;
    }

    // items hosted by an ItemsControl carry the weight on their container
    private static double Weight(UIElement element) => Math.Max(0, GetWeight(element));
}
