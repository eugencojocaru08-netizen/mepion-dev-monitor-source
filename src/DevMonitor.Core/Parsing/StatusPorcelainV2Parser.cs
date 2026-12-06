using System.Globalization;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Parsing;

/// <summary>Parses <c>git status --porcelain=v2 --branch</c> output, NUL-terminated (-z) or newline-terminated.</summary>
public static class StatusPorcelainV2Parser
{
    public static WorkingTreeStatus Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var nulTerminated = output.Contains('\0');
        var entries = nulTerminated
            ? output.Split('\0')
            : output.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        int staged = 0, modified = 0, untracked = 0, conflicts = 0;
        string? oid = null, head = null, upstream = null;
        int? ahead = null, behind = null;
        var detached = false;

        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Length == 0)
            {
                continue;
            }

            switch (entry[0])
            {
                case '#':
                    ParseHeader(entry, ref oid, ref head, ref detached, ref upstream, ref ahead, ref behind);
                    break;
                case '1':
                case '2':
                    if (entry.Length < 4 || entry[1] != ' ')
                    {
                        throw new FormatException($"Invalid changed entry: '{entry}'.");
                    }

                    if (entry[2] != '.')
                    {
                        staged++;
                    }

                    if (entry[3] != '.')
                    {
                        modified++;
                    }

                    if (entry[0] == '2' && nulTerminated)
                    {
                        i++; // with -z the original path of a rename/copy is the next entry
                    }

                    break;
                case 'u':
                    conflicts++;
                    break;
                case '?':
                    untracked++;
                    break;
                case '!':
                    break;
                default:
                    throw new FormatException($"Unknown status entry: '{entry}'.");
            }
        }

        return new WorkingTreeStatus(staged, modified, untracked, conflicts, oid, head, detached, upstream, ahead, behind);
    }

    private static void ParseHeader(
        string entry,
        ref string? oid,
        ref string? head,
        ref bool detached,
        ref string? upstream,
        ref int? ahead,
        ref int? behind)
    {
        var parts = entry.Split(' ', 3);
        if (parts.Length < 3)
        {
            return;
        }

        switch (parts[1])
        {
            case "branch.oid":
                oid = parts[2] == "(initial)" ? null : parts[2];
                break;
            case "branch.head":
                detached = parts[2] == "(detached)";
                head = detached ? null : parts[2];
                break;
            case "branch.upstream":
                upstream = parts[2];
                break;
            case "branch.ab":
                var ab = parts[2].Split(' ');
                if (ab.Length != 2 || !ab[0].StartsWith('+') || !ab[1].StartsWith('-'))
                {
                    throw new FormatException($"Invalid branch.ab header: '{entry}'.");
                }

                ahead = int.Parse(ab[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);
                behind = int.Parse(ab[1].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);
                break;
        }
    }
}
