using System.Globalization;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;

namespace DevMonitor.Presentation;

/// <summary>Romanian display strings. Times are shown in the local time zone.</summary>
public static class Formatting
{
    private static readonly CultureInfo Ro = CultureInfo.GetCultureInfo("ro-RO");

    public static TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;

    public static string Time(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, TimeZone).ToString("HH:mm", Ro);

    public static string DateTime(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, TimeZone).ToString("dd.MM.yyyy HH:mm", Ro);

    public static string Age(DateTimeOffset value, DateTimeOffset now)
    {
        var age = now - value;
        return age.TotalMinutes < 1 ? "acum"
            : age.TotalHours < 1 ? $"acum {(int)age.TotalMinutes} min"
            : age.TotalDays < 2 ? $"acum {(int)age.TotalHours} h"
            : $"acum {(int)age.TotalDays} zile";
    }

    public static string Source(DataSource source) => source switch
    {
        DataSource.LocalGit => "Git local",
        DataSource.GitHub => "GitHub",
        DataSource.Inferred => "dedus",
        _ => "indisponibil",
    };

    /// <summary>"Git local · citit 20:14", or the error for an unavailable value.</summary>
    public static string Provenance<T>(Observed<T> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.IsAvailable
            ? $"{Source(value.Source)} · citit {Time(value.ObservedAt)}"
            : $"Indisponibil: {value.Error}";
    }

    public static string Axis(Axis axis) => axis switch
    {
        Core.Evaluation.Axis.WorkingTree => "Fișiere",
        Core.Evaluation.Axis.Publication => "Publicare",
        Core.Evaluation.Axis.UpstreamSync => "Upstream",
        Core.Evaluation.Axis.GitHub => "GitHub",
        _ => "Prospețime",
    };

    /// <summary>Lifecycle set by the user in monitor.json; empty for unclassified (never inferred).</summary>
    public static string Lifecycle(Lifecycle lifecycle) => lifecycle switch
    {
        Core.Model.Lifecycle.Active => "Activ",
        Core.Model.Lifecycle.Waiting => "În așteptare",
        Core.Model.Lifecycle.Preserved => "Păstrat",
        _ => string.Empty,
    };

    public static string ShortSha(string? sha) => string.IsNullOrEmpty(sha) ? "—" : sha.Length > 10 ? sha[..10] : sha;

    public static string WorkingTreeValue(WorkingTreeStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (status.IsClean)
        {
            return "curat";
        }

        var parts = new List<string>();
        if (status.Modified > 0)
        {
            parts.Add($"{status.Modified} modificate");
        }

        if (status.Staged > 0)
        {
            parts.Add($"{status.Staged} în index");
        }

        if (status.Untracked > 0)
        {
            parts.Add($"{status.Untracked} neurmărite");
        }

        if (status.Conflicts > 0)
        {
            parts.Add($"{status.Conflicts} în conflict");
        }

        return string.Join(" · ", parts);
    }
}
