using System.Windows;
using System.Windows.Controls;

namespace DevMonitor.App.Controls;

/// <summary>
/// Hosts content that should fill whatever width its row gives it without asking for more: the child is measured
/// against the real constraint, but the decorator reports a desired width of 0, so long text trims instead of widening
/// the row (and with it the whole list) past the window.
/// </summary>
public sealed class NoDesiredWidth : Decorator
{
    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null)
        {
            return default;
        }

        Child.Measure(constraint);
        return new Size(0, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(arrangeSize));
        return arrangeSize;
    }
}
