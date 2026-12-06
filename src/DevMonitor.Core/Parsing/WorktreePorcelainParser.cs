namespace DevMonitor.Core.Parsing;

public sealed record WorktreeEntry(
    string Path,
    string? Head,
    string? BranchRef,
    bool IsBare,
    bool IsDetached,
    bool IsLocked,
    string? LockReason,
    bool IsPrunable,
    string? PrunableReason);

/// <summary>Parses <c>git worktree list --porcelain</c> output, NUL-terminated (-z) or newline-terminated.</summary>
public static class WorktreePorcelainParser
{
    public static IReadOnlyList<WorktreeEntry> Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Contains('\0')
            ? output.Split('\0')
            : output.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        var result = new List<WorktreeEntry>();
        Builder? current = null;
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                if (current is not null)
                {
                    result.Add(current.Build());
                    current = null;
                }

                continue;
            }

            var space = line.IndexOf(' ', StringComparison.Ordinal);
            var key = space < 0 ? line : line[..space];
            var value = space < 0 ? null : line[(space + 1)..];

            if (key == "worktree")
            {
                if (current is not null)
                {
                    result.Add(current.Build());
                }

                current = new Builder(value ?? throw new FormatException("worktree line without a path."));
                continue;
            }

            if (current is null)
            {
                throw new FormatException($"Attribute '{key}' before any worktree line.");
            }

            switch (key)
            {
                case "HEAD":
                    current.Head = value;
                    break;
                case "branch":
                    current.BranchRef = value;
                    break;
                case "bare":
                    current.IsBare = true;
                    break;
                case "detached":
                    current.IsDetached = true;
                    break;
                case "locked":
                    current.IsLocked = true;
                    current.LockReason = value;
                    break;
                case "prunable":
                    current.IsPrunable = true;
                    current.PrunableReason = value;
                    break;
            }
        }

        if (current is not null)
        {
            result.Add(current.Build());
        }

        return result;
    }

    private sealed class Builder(string path)
    {
        public string? Head { get; set; }
        public string? BranchRef { get; set; }
        public bool IsBare { get; set; }
        public bool IsDetached { get; set; }
        public bool IsLocked { get; set; }
        public string? LockReason { get; set; }
        public bool IsPrunable { get; set; }
        public string? PrunableReason { get; set; }

        public WorktreeEntry Build() =>
            new(path, Head, BranchRef, IsBare, IsDetached, IsLocked, LockReason, IsPrunable, PrunableReason);
    }
}
