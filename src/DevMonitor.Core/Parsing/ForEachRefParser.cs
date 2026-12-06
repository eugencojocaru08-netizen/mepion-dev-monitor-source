using System.Globalization;

namespace DevMonitor.Core.Parsing;

public sealed record RefEntry(
    string RefName,
    string ShortName,
    string ObjectName,
    string? UpstreamRef,
    string? UpstreamShort,
    string? Track,
    DateTimeOffset? CommitterDate,
    string? WorktreePath)
{
    public bool UpstreamGone => string.Equals(Track, "gone", StringComparison.Ordinal);
}

/// <summary>Parses <c>git for-each-ref</c> output produced with <see cref="Format"/> (fields separated by NUL).</summary>
public static class ForEachRefParser
{
    public const string Format =
        "--format=%(refname)%00%(refname:short)%00%(objectname)%00%(upstream)%00%(upstream:short)%00" +
        "%(upstream:track,nobracket)%00%(committerdate:iso-strict)%00%(worktreepath)";

    private const int FieldCount = 8;

    public static IReadOnlyList<RefEntry> Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var result = new List<RefEntry>();
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            var f = line.Split('\0');
            if (f.Length != FieldCount)
            {
                throw new FormatException($"Expected {FieldCount} fields in for-each-ref line, got {f.Length}.");
            }

            DateTimeOffset? date = f[6].Length == 0
                ? null
                : DateTimeOffset.Parse(f[6], CultureInfo.InvariantCulture, DateTimeStyles.None);

            result.Add(new RefEntry(
                f[0],
                f[1],
                f[2],
                NullIfEmpty(f[3]),
                NullIfEmpty(f[4]),
                NullIfEmpty(f[5]),
                date,
                NullIfEmpty(f[7])));
        }

        return result;
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
