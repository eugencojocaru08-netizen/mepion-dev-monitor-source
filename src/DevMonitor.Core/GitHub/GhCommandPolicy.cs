using System.Text.RegularExpressions;

namespace DevMonitor.Core.GitHub;

public sealed class GhCommandRejectedException(string message) : InvalidOperationException(message);

/// <summary>
/// Strict allowlist for the GitHub CLI, validated before a process starts. Allowed: <c>gh --version</c>,
/// <c>gh auth status</c>, and <c>gh api &lt;endpoint&gt;</c> with no other argument (so REST is always GET on github.com).
/// Endpoints are limited to read paths of the configured repositories; only GitHub-provided values
/// (PR numbers, SHAs, base branch names from PR data) appear in them, never local information.
/// One GraphQL call is allowed, and only as the exact argument list built by <see cref="ClosingIssuesArgs"/>:
/// the constant read-only <see cref="ClosingIssuesQuery"/> with owner and name of a configured repository.
/// GraphQL travels as HTTP POST, so "read-only" here means a constant query with no mutation, not "GET only".
/// </summary>
public static partial class GhCommandPolicy
{
    private static readonly HashSet<string> AllowedQueryKeys = new(StringComparer.Ordinal)
    {
        "state", "per_page", "page", "sort", "direction",
    };

    /// <summary>
    /// Issue links of open and merged PRs (closingIssuesReferences exists only in GraphQL). A query, never a mutation;
    /// written without spaces (commas are insignificant in GraphQL) so the no-space rule for arguments still holds.
    /// </summary>
    public const string ClosingIssuesQuery =
        "query($owner:String!,$name:String!){repository(owner:$owner,name:$name){pullRequests(first:100,states:[OPEN,MERGED]," +
        "orderBy:{field:UPDATED_AT,direction:DESC}){nodes{number,closingIssuesReferences(first:25){nodes{number}}}}}}";

    [GeneratedRegex(@"^(?<owner>[A-Za-z0-9-]{1,39})/(?<repo>[A-Za-z0-9._-]{1,100})$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryRegex();

    /// <summary>The only GraphQL command line the policy accepts, for "owner/repo".</summary>
    public static IReadOnlyList<string> ClosingIssuesArgs(string repository)
    {
        var match = RepositoryRegex().Match(repository ?? string.Empty);
        if (!match.Success)
        {
            throw Reject($"'{repository}' is not an owner/repo name");
        }

        return ["api", "graphql", "-f", "query=" + ClosingIssuesQuery, "-f", "owner=" + match.Groups["owner"].Value, "-f", "name=" + match.Groups["repo"].Value];
    }

    [GeneratedRegex(@"^repos/(?<owner>[A-Za-z0-9-]{1,39})/(?<repo>[A-Za-z0-9._-]{1,100})/(?<rest>[^?]+)(\?(?<query>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex EndpointRegex();

    [GeneratedRegex(@"^(pulls|issues|pulls/\d{1,7}/reviews|commits/[0-9a-f]{40}/check-runs|commits/[0-9a-f]{40}/status|compare/[A-Za-z0-9._/-]{1,200}\.\.\.[0-9a-f]{40})$", RegexOptions.CultureInvariant)]
    private static partial Regex PathRegex();

    [GeneratedRegex(@"^(state=(open|closed|all)|per_page=\d{1,3}|page=\d{1,4}|sort=(created|updated)|direction=(asc|desc))$", RegexOptions.CultureInvariant)]
    private static partial Regex QueryPartRegex();

    /// <param name="allowedRepositories">"owner/repo" names from monitor.json (case-insensitive).</param>
    public static void Validate(IReadOnlyList<string> args, IReadOnlyCollection<string> allowedRepositories)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(allowedRepositories);
        if (args.Count == 0)
        {
            throw Reject("empty command");
        }

        foreach (var arg in args)
        {
            if (string.IsNullOrEmpty(arg) || arg.Any(char.IsControl) || arg.Contains(' ', StringComparison.Ordinal))
            {
                throw Reject("empty argument, control character or space");
            }
        }

        switch (args[0])
        {
            case "--version" when args.Count == 1:
                return;
            case "auth" when args.Count == 2 && args[1] == "status":
                return;
            case "api" when args.Count == 8 && args[1] == "graphql":
                ValidateGraphQl(args, allowedRepositories);
                return;
            case "api" when args.Count == 2:
                ValidateEndpoint(args[1], allowedRepositories);
                return;
            case "api":
                // any extra argument could change method (-X, -f, -F, --input), host (--hostname) or output
                throw Reject("'gh api' accepts only the endpoint, no options");
            default:
                throw Reject($"gh '{args[0]}' is not an allowed read-only command");
        }
    }

    private static void ValidateGraphQl(IReadOnlyList<string> args, IReadOnlyCollection<string> allowedRepositories)
    {
        if (args[2] != "-f" || args[3] != "query=" + ClosingIssuesQuery || args[4] != "-f" || args[6] != "-f"
            || !args[5].StartsWith("owner=", StringComparison.Ordinal) || !args[7].StartsWith("name=", StringComparison.Ordinal))
        {
            throw Reject("'gh api graphql' accepts only the constant closing-issues query");
        }

        var fullName = $"{args[5]["owner=".Length..]}/{args[7]["name=".Length..]}";
        if (!RepositoryRegex().IsMatch(fullName) || !allowedRepositories.Contains(fullName, StringComparer.OrdinalIgnoreCase))
        {
            throw Reject($"repository '{fullName}' is not configured in monitor.json");
        }
    }

    private static void ValidateEndpoint(string endpoint, IReadOnlyCollection<string> allowedRepositories)
    {
        if (endpoint.Contains("..", StringComparison.Ordinal) && !endpoint.Contains("/compare/", StringComparison.Ordinal))
        {
            throw Reject("path traversal");
        }

        var match = EndpointRegex().Match(endpoint);
        if (!match.Success)
        {
            throw Reject($"endpoint '{endpoint}' is not a repository read path");
        }

        var fullName = $"{match.Groups["owner"].Value}/{match.Groups["repo"].Value}";
        if (!allowedRepositories.Contains(fullName, StringComparer.OrdinalIgnoreCase))
        {
            throw Reject($"repository '{fullName}' is not configured in monitor.json");
        }

        var rest = match.Groups["rest"].Value;
        if (!PathRegex().IsMatch(rest) || rest.Contains("/../", StringComparison.Ordinal) || rest.StartsWith("compare/.", StringComparison.Ordinal))
        {
            throw Reject($"endpoint path '{rest}' is not allowed");
        }

        if (match.Groups["query"].Success)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in match.Groups["query"].Value.Split('&'))
            {
                var key = part.Split('=')[0];
                if (!QueryPartRegex().IsMatch(part) || !AllowedQueryKeys.Contains(key) || !seen.Add(key))
                {
                    throw Reject($"query parameter '{part}' is not allowed");
                }
            }
        }
    }

    private static GhCommandRejectedException Reject(string reason) => new($"Rejected gh command: {reason}.");
}
