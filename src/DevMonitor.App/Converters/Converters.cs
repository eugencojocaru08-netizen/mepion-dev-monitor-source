using System.Globalization;
using System.Windows;
using System.Windows.Data;
using DevMonitor.Core.Evaluation;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.App.Converters;

/// <summary>Visible when the value is true / non-null / non-empty; "Invert" reverses it.</summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value switch
        {
            bool b => b,
            string s => s.Length > 0,
            int i => i > 0,
            System.Collections.ICollection c => c.Count > 0,
            null => false,
            _ => true,
        };
        return visible ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Status level → the matching brush resource (or the soft background with ConverterParameter=Soft).</summary>
public sealed class LevelBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value is StatusLevel level ? $"Brush.Status.{level}" : "Brush.Status.Necunoscut";
        if (parameter is "Soft")
        {
            key += ".Soft";
        }

        return Application.Current.TryFindResource(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Status level → Romanian label.</summary>
public sealed class LevelLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is StatusLevel level ? level.ToLabel() : "Neevaluat";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>True when the bound enum value equals the ConverterParameter (for chips and nav items).</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null && parameter is not null && string.Equals(value.ToString(), parameter.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Item kind → section header used by the grouped Git Workspace list.</summary>
public sealed class KindGroupConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        ItemKind.Worktree => "Worktree-uri",
        ItemKind.LocalBranch => "Branch-uri locale",
        _ => "Ref-uri remote-tracking · din ultimul fetch",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Element width → whether it is at least ConverterParameter wide: a bool, or a Visibility when bound to one
/// ("Invert" reverses it). Lets list rows drop secondary columns when a side panel narrows the page.
/// </summary>
public sealed class WidthAtLeastConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var width = value is double d ? d : 0;
        var threshold = double.TryParse(parameter?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 0;
        var wide = (width <= 0 || width >= threshold) ^ Invert; // not measured yet: assume the wide layout
        return targetType == typeof(Visibility) ? (wide ? Visibility.Visible : Visibility.Collapsed) : wide;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>True when the value is not null.</summary>
public sealed class NotNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Flow stage state → brush: finished green, blocked red, running amber, the rest muted or "unknown".</summary>
public sealed class FlowStateBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            FlowStageState.Done => "Brush.Status.Ok",
            FlowStageState.Failed => "Brush.Status.Problema",
            FlowStageState.Active => "Brush.Status.Atentie",
            FlowStageState.Unknown => "Brush.Status.Necunoscut",
            _ => "Brush.TextMuted",
        };
        return Application.Current.TryFindResource(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Flow stage state → Romanian label ("finalizat", "necunoscut"…).</summary>
public sealed class FlowStateLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is FlowStageState state ? FlowStageViewModel.Label(state) : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
