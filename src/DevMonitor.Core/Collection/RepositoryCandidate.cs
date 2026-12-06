using System.Text.RegularExpressions;

namespace DevMonitor.Core.Collection;

/// <summary>A folder the user wants to add. <paramref name="Error"/> is null when it is exactly a repository root.</summary>
/// <param name="GitHub">owner/repo derived from remote.origin.url when it points to github.com; otherwise null.</param>
public sealed record RepositoryCandidate(string Path, string? Error, string? GitHub)
{
    public bool IsValid => Error is null;
}

/// <summary>Derives owner/repo from a github.com remote URL (https, ssh or scp-like). Anything else returns null.</summary>
public static partial class GitHubRemote
{
    public static string? TryParse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var match = RemotePattern().Match(url.Trim());
        return match.Success ? $"{match.Groups["owner"].Value}/{match.Groups["repo"].Value}" : null;
    }

    [GeneratedRegex(@"^(?:https://(?:[^@/]+@)?github\.com/|ssh://git@github\.com(?::22)?/|git@github\.com:)(?<owner>[A-Za-z0-9-]{1,39})/(?<repo>[A-Za-z0-9._-]{1,100}?)(?:\.git)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RemotePattern();
}
