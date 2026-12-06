namespace DevMonitor.Core.Model;

/// <summary>Lifecycle of a branch or worktree. Set only by the user in configuration; never inferred.</summary>
public enum Lifecycle
{
    Unclassified,
    Active,
    Waiting,
    Preserved,
}

public enum OperationInProgress
{
    None,
    Merge,
    Rebase,
    CherryPick,
    Revert,
}

public sealed record WorkingTreeStatus(
    int Staged,
    int Modified,
    int Untracked,
    int Conflicts,
    string? Oid,
    string? BranchHead,
    bool IsDetached,
    string? Upstream,
    int? Ahead,
    int? Behind)
{
    public bool IsClean => Staged == 0 && Modified == 0 && Untracked == 0 && Conflicts == 0;
}

public sealed record AheadBehind(int Ahead, int Behind)
{
    public bool IsDiverged => Ahead > 0 && Behind > 0;
}

/// <param name="RefName">Full upstream ref, e.g. refs/remotes/origin/feature/x.</param>
/// <param name="IsGone">The upstream is configured but the ref no longer exists.</param>
/// <param name="IsOtherBranch">The upstream tracks a different branch name (e.g. origin/main) or a local branch.</param>
public sealed record UpstreamInfo(string RefName, string ShortName, bool IsGone, bool IsOtherBranch);

public sealed record FetchInfo(DateTimeOffset? LastFetch)
{
    public bool NeverFetched => LastFetch is null;
}

public sealed record WorktreeSnapshot
{
    public required string Path { get; init; }
    public required bool IsMain { get; init; }
    public required Lifecycle Lifecycle { get; init; }
    public required Observed<bool> DirectoryExists { get; init; }
    public required Observed<bool> IsBare { get; init; }
    public required Observed<string?> Head { get; init; }
    public required Observed<string?> Branch { get; init; }
    public required Observed<bool> IsDetached { get; init; }
    public required Observed<bool> IsLocked { get; init; }
    public required Observed<bool> IsPrunable { get; init; }
    public required Observed<WorkingTreeStatus> Status { get; init; }
    public required Observed<OperationInProgress> Operation { get; init; }
}

public sealed record BranchSnapshot
{
    public required string Name { get; init; }
    public required Lifecycle Lifecycle { get; init; }
    public required Observed<string> Head { get; init; }
    public required Observed<DateTimeOffset?> LastCommitDate { get; init; }

    /// <summary>Null value = no upstream configured.</summary>
    public required Observed<UpstreamInfo?> Upstream { get; init; }

    /// <summary>Null value = not applicable (no upstream, or upstream gone).</summary>
    public required Observed<AheadBehind?> VsUpstream { get; init; }

    /// <summary>Commits reachable from the branch but from no remote-tracking ref.</summary>
    public required Observed<int> UnpublishedCount { get; init; }

    /// <summary>Committer date of the oldest unpublished commit; null value when there are none.</summary>
    public required Observed<DateTimeOffset?> OldestUnpublishedCommitDate { get; init; }

    public required Observed<AheadBehind?> VsDefaultBranch { get; init; }

    /// <summary>Path of the worktree where the branch is checked out; null value when it is not.</summary>
    public required Observed<string?> CheckedOutIn { get; init; }
}

/// <summary>Everything read from local Git for one repository. Contains no GitHub data.</summary>
public sealed record LocalGitSnapshot
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required Observed<string> CommonGitDir { get; init; }

    /// <summary>Remote default branch ref, e.g. refs/remotes/origin/main.</summary>
    public required Observed<string> DefaultBranch { get; init; }

    public required Observed<FetchInfo> Fetch { get; init; }
    public required Observed<IReadOnlyList<WorktreeSnapshot>> Worktrees { get; init; }
    public required Observed<IReadOnlyList<BranchSnapshot>> Branches { get; init; }

    /// <summary>Remote-tracking refs as of the last fetch (refs/remotes, without the symbolic */HEAD).</summary>
    public required Observed<IReadOnlyList<RemoteBranchSnapshot>> RemoteBranches { get; init; }
}

/// <param name="Name">Short name, e.g. origin/feature/x.</param>
public sealed record RemoteBranchSnapshot(string Name, string RefName, string Head, DateTimeOffset? LastCommitDate);

/// <summary>One commit of a ref's recent history; <see cref="IsUnpublished"/> = reachable from no remote-tracking ref.</summary>
public sealed record CommitInfo(string Sha, DateTimeOffset Date, string Subject, bool IsUnpublished);

/// <summary>One commit of the graph, as git reports it (parents in order: first parent first).</summary>
public sealed record GraphCommit(string Sha, IReadOnlyList<string> Parents, DateTimeOffset Date, string Author, string Subject);

/// <summary>The newest commits of all local and remote-tracking branches, in topological order (children first).</summary>
/// <param name="IsTruncated">More commits exist beyond the window.</param>
public sealed record CommitGraph(IReadOnlyList<GraphCommit> Commits, bool IsTruncated);
