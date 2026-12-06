namespace DevMonitor.Core.Git;

public sealed class GitCommandRejectedException(string message) : InvalidOperationException(message);

/// <summary>
/// Strict allowlist of read-only git invocations. Anything not explicitly listed is rejected
/// before a process is started. Callers cannot pass global options (such as -c, -C, --git-dir,
/// --exec-path); the runner adds its own fixed safety options.
/// </summary>
public static class GitCommandPolicy
{
    private static readonly HashSet<string> RevParseFlags = new(StringComparer.Ordinal)
    {
        "--absolute-git-dir", "--git-common-dir", "--path-format=absolute", "--show-toplevel",
        "--abbrev-ref", "--symbolic-full-name", "--verify", "--quiet",
        "--is-inside-work-tree", "--is-bare-repository",
    };

    private static readonly HashSet<string> StatusFlags = new(StringComparer.Ordinal)
    {
        "--porcelain=v2", "--branch", "-z",
        "--untracked-files=all", "--untracked-files=normal", "--untracked-files=no", "--ignore-submodules=dirty",
    };

    /// <summary>Largest history window a caller may request with --max-count.</summary>
    public const int MaxCountLimit = 100;

    private static readonly string[] MaxCountFlags =
        Enumerable.Range(1, MaxCountLimit).Select(n => $"--max-count={n}").ToArray();

    private static readonly HashSet<string> RevListFlags = new(
        new[] { "--count", "--left-right", "--not", "--remotes" }.Concat(MaxCountFlags), StringComparer.Ordinal);

    /// <summary>Log format for unpublished-commit dates: committer date, ISO 8601.</summary>
    public const string LogDateFormat = "--format=%cI";

    /// <summary>Log format for recent history: full SHA, committer date and subject, NUL-separated.</summary>
    public const string RecentCommitsFormat = "--format=%H%x00%cI%x00%s";

    // Only these two exact formats: no signature (%G*) or other placeholders that start external programs.
    private static readonly HashSet<string> LogFlags = new(
        new[] { "-1", "--not", "--remotes", LogDateFormat, RecentCommitsFormat }.Concat(MaxCountFlags), StringComparer.Ordinal);

    /// <summary>
    /// Log format for the commit graph: full SHA, parent SHAs (space-separated), committer date, author name and subject,
    /// NUL-separated. Plain commit fields only: no signatures, no mailmap, no diff.
    /// </summary>
    public const string GraphFormat = "--format=%H%x00%P%x00%cI%x00%an%x00%s";

    /// <summary>Largest commit graph window a caller may request.</summary>
    public const int GraphMaxCountLimit = 2000;

    // The graph read is one exact shape: log --topo-order <GraphFormat> --max-count=N --branches --remotes [HEAD].
    private static readonly HashSet<string> GraphFlags = new(
        new[] { GraphFormat, "--topo-order", "--branches", "--remotes" }
            .Concat(Enumerable.Range(1, GraphMaxCountLimit).Select(n => $"--max-count={n}")), StringComparer.Ordinal);

    // The only for-each-ref format allowed is the one the parser reads.
    private static readonly HashSet<string> ForEachRefFlags = new(StringComparer.Ordinal) { Parsing.ForEachRefParser.Format };

    // ls-files is allowed only to ask which tracked paths use a given filter driver (reads the index, never runs filters).
    private static readonly System.Text.RegularExpressions.Regex FilterPathspec =
        new(@"^:\(attr:filter=[A-Za-z0-9._-]+\)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);



    public static void Validate(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            throw Reject("empty command");
        }

        foreach (var arg in args)
        {
            if (string.IsNullOrEmpty(arg) || arg.Contains('\0') || arg.Contains('\n') || arg.Contains('\r'))
            {
                throw Reject("empty or control-character argument");
            }
        }

        var rest = args.Skip(1).ToArray();
        switch (args[0])
        {
            case "rev-parse":
                ValidateArguments("rev-parse", rest, RevParseFlags, [], _ => true);
                break;
            case "for-each-ref":
                ValidateArguments("for-each-ref", rest, ForEachRefFlags, [],
                    positional => positional.StartsWith("refs/", StringComparison.Ordinal));
                break;
            case "worktree":
                if (rest.Length < 2 || rest[0] != "list" || rest[1] != "--porcelain" ||
                    rest.Skip(2).Any(a => a != "-z"))
                {
                    throw Reject("only 'worktree list --porcelain [-z]' is allowed");
                }

                break;
            case "status":
                ValidateArguments("status", rest, StatusFlags, [], _ => false);
                if (!rest.Contains("--porcelain=v2"))
                {
                    throw Reject("status requires --porcelain=v2");
                }

                break;
            case "rev-list":
                ValidateArguments("rev-list", rest, RevListFlags, [], _ => true);
                break;
            case "log" when rest.Contains(GraphFormat):
                ValidateArguments("log", rest, GraphFlags, [], positional => positional == "HEAD");
                if (!rest.Contains("--topo-order") || rest.Distinct(StringComparer.Ordinal).Count() != rest.Length)
                {
                    throw Reject("the graph log requires --topo-order and no repeated arguments");
                }

                break;
            case "log":
                ValidateArguments("log", rest, LogFlags, [], _ => true);
                break;
            case "config":
                if (rest.Length is < 2 or > 3 || (rest[0] != "--get" && rest[0] != "--get-regexp") ||
                    rest.Skip(1).Any(a => a.StartsWith('-')))
                {
                    throw Reject("only 'config --get <key>' or 'config --get-regexp <pattern>' is allowed");
                }

                break;
            case "--version":
                if (rest.Length != 0)
                {
                    throw Reject("'--version' takes no arguments");
                }

                break;
            case "ls-files":
                if (rest.Length != 3 || rest[0] != "-z" || rest[1] != "--" || !FilterPathspec.IsMatch(rest[2]))
                {
                    throw Reject("only 'ls-files -z -- :(attr:filter=<driver>)' is allowed");
                }

                break;
            default:
                throw Reject($"git '{args[0]}' is not an allowed read-only command");
        }
    }

    private static void ValidateArguments(
        string command,
        string[] arguments,
        HashSet<string> flags,
        string[] prefixes,
        Func<string, bool> positionalAllowed)
    {
        foreach (var arg in arguments)
        {
            if (arg.StartsWith('-'))
            {
                if (!flags.Contains(arg) && !prefixes.Any(p => arg.StartsWith(p, StringComparison.Ordinal)))
                {
                    throw Reject($"option '{arg}' is not allowed for git {command}");
                }
            }
            else if (!positionalAllowed(arg))
            {
                throw Reject($"argument '{arg}' is not allowed for git {command}");
            }
        }
    }

    private static GitCommandRejectedException Reject(string reason) => new($"Rejected git command: {reason}.");
}
