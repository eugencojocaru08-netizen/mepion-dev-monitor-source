using DevMonitor.Core.Model;

namespace DevMonitor.Core.GitHub;

public enum PullRequestState
{
    Open,
    Closed,
    Merged,
}

public enum ReviewState
{
    None,
    Commented,
    Approved,
    ChangesRequested,
}

public enum ChecksState
{
    None,
    Pending,
    Success,
    Failure,
}

public sealed record PullRequestInfo(
    int Number,
    string Title,
    PullRequestState State,
    bool IsDraft,
    string HeadRef,
    string HeadSha,
    string? HeadRepository,
    string BaseRef,
    string Url,
    string? Author,
    DateTimeOffset UpdatedAt);

public sealed record IssueInfo(
    int Number,
    string Title,
    string Url,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string> Assignees,
    string? Author,
    DateTimeOffset UpdatedAt);

/// <param name="Total">Number of check runs plus commit statuses.</param>
public sealed record ChecksSummary(ChecksState State, int Total, int Failed, int Pending);

/// <summary>A pull request with the details read for it (open PRs only; closed ones are listed without details).</summary>
public sealed record PullRequestSnapshot
{
    public required PullRequestInfo Info { get; init; }

    public required Observed<ReviewState> Review { get; init; }

    public required Observed<ChecksSummary> Checks { get; init; }

    /// <summary>Commits on the base branch that the PR head does not contain (GitHub compare base...head).</summary>
    public required Observed<int> BehindBase { get; init; }
}

/// <summary>Issues a PR will close, as GitHub links them (closingIssuesReferences); nothing is derived from names.</summary>
public sealed record ClosingReference(int PullRequest, IReadOnlyList<int> Issues);

/// <summary>Everything read from GitHub for one repository. Contains no local Git data.</summary>
public sealed record GitHubSnapshot
{
    public required string Repository { get; init; }

    public required DateTimeOffset ObservedAt { get; init; }

    public required Observed<IReadOnlyList<PullRequestSnapshot>> PullRequests { get; init; }

    public required Observed<IReadOnlyList<IssueInfo>> Issues { get; init; }

    /// <summary>Issue links of open and recently merged PRs. Snapshots cached before this existed read as unavailable.</summary>
    public Observed<IReadOnlyList<ClosingReference>> ClosingIssues { get; init; } =
        Observed.Unavailable<IReadOnlyList<ClosingReference>>("Legăturile issue → PR nu au fost citite", DateTimeOffset.MinValue);

    public bool IsAvailable => PullRequests.IsAvailable;
}
