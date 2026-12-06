using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.GitHub;

public enum LocalHeadComparison
{
    /// <summary>Closed/merged PR, or a fork: no comparison with local remote-tracking refs.</summary>
    NotApplicable,

    /// <summary>origin/&lt;head&gt; from the last fetch has the same SHA as GitHub now.</summary>
    Same,

    /// <summary>origin/&lt;head&gt; differs from GitHub: the local fetch is older (or newer pushes exist).</summary>
    Different,

    /// <summary>No origin/&lt;head&gt; in the local remote-tracking refs.</summary>
    NoRemoteTracking,

    /// <summary>Local remote-tracking refs could not be read.</summary>
    Unknown,
}

/// <summary>
/// Matching between a GitHub PR and local Git, done entirely on this machine from the PR's head branch name.
/// GitHub values and local values stay separate fields.
/// </summary>
public sealed record PullRequestLocalLink(
    bool IsFork,
    string? LocalBranch,
    string? WorktreePath,
    string? RemoteTrackingRef,
    string? RemoteTrackingSha,
    DateTimeOffset? LocalReadAt,
    DateTimeOffset? LastFetch,
    LocalHeadComparison Comparison);

public sealed record PullRequestAssessment(
    PullRequestSnapshot PullRequest,
    PullRequestLocalLink Local,
    StatusLevel Level,
    IReadOnlyList<string> Reasons);

/// <summary>GitHub axis per pull request. Draft is informational and never raises the level.</summary>
public static class GitHubEvaluator
{
    public static IReadOnlyList<PullRequestAssessment> Assess(
        GitHubSnapshot gitHub, string repository, LocalGitSnapshot? local, Thresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(gitHub);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (!gitHub.PullRequests.TryGetValue(out var prs))
        {
            return [];
        }

        return prs!.Select(pr => Assess(pr, repository, local, thresholds)).ToList();
    }

    public static PullRequestAssessment Assess(PullRequestSnapshot pr, string repository, LocalGitSnapshot? local, Thresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(pr);
        ArgumentNullException.ThrowIfNull(thresholds);
        var link = Link(pr.Info, repository, local);
        var info = pr.Info;

        if (info.State != PullRequestState.Open)
        {
            var closedReason = info.State == PullRequestState.Merged ? "Integrat" : "Închis fără integrare";
            return new PullRequestAssessment(pr, link, StatusLevel.Ok, [closedReason]);
        }

        var levels = new List<StatusLevel> { StatusLevel.Ok };
        var reasons = new List<string>();

        if (!pr.Checks.TryGetValue(out var checks))
        {
            levels.Add(StatusLevel.Necunoscut);
            reasons.Add($"Verificările nu pot fi citite: {pr.Checks.Error}");
        }
        else
        {
            switch (checks!.State)
            {
                case ChecksState.Failure:
                    levels.Add(StatusLevel.Problema);
                    reasons.Add($"Verificări eșuate: {checks.Failed} din {checks.Total}");
                    break;
                case ChecksState.Pending:
                    levels.Add(StatusLevel.Atentie);
                    reasons.Add($"Verificări în curs: {checks.Pending} din {checks.Total}");
                    break;
                case ChecksState.None:
                    reasons.Add("Fără verificări CI");
                    break;
            }
        }

        if (!pr.Review.TryGetValue(out var review))
        {
            levels.Add(StatusLevel.Necunoscut);
            reasons.Add($"Review-ul nu poate fi citit: {pr.Review.Error}");
        }
        else if (review == ReviewState.ChangesRequested)
        {
            levels.Add(StatusLevel.Atentie);
            reasons.Add("Review: modificări cerute");
        }

        if (!pr.BehindBase.TryGetValue(out var behind))
        {
            levels.Add(StatusLevel.Necunoscut);
            reasons.Add($"Distanța față de bază nu poate fi citită: {pr.BehindBase.Error}");
        }
        else if (behind > thresholds.PrBehindLimit)
        {
            levels.Add(StatusLevel.Atentie);
            reasons.Add($"În urma bazei {info.BaseRef} cu {behind} commit-uri (limită {thresholds.PrBehindLimit})");
        }

        switch (link.Comparison)
        {
            case LocalHeadComparison.Different:
                levels.Add(StatusLevel.Atentie);
                reasons.Add($"{link.RemoteTrackingRef} local diferă de head-ul de pe GitHub: fetch-ul îl faci tu");
                break;
            case LocalHeadComparison.NoRemoteTracking:
                levels.Add(StatusLevel.Atentie);
                reasons.Add($"origin/{info.HeadRef} nu există în fetch-ul local: fetch-ul îl faci tu");
                break;
        }

        if (info.IsDraft)
        {
            reasons.Add("Draft (informativ)");
        }

        if (reasons.Count == 0 || levels.Worst() == StatusLevel.Ok && reasons.All(r => r is "Draft (informativ)" or "Fără verificări CI"))
        {
            reasons.Insert(0, "Verificări OK, sincronizat cu fetch-ul local");
        }

        return new PullRequestAssessment(pr, link, levels.Worst(), reasons);
    }

    /// <summary>Local association by head branch name, computed locally. Forks are never matched to local branches.</summary>
    public static PullRequestLocalLink Link(PullRequestInfo pr, string repository, LocalGitSnapshot? local)
    {
        ArgumentNullException.ThrowIfNull(pr);
        var isFork = pr.HeadRepository is not null && !string.Equals(pr.HeadRepository, repository, StringComparison.OrdinalIgnoreCase);
        if (local is null || isFork)
        {
            return new PullRequestLocalLink(isFork, null, null, null, null, local?.ObservedAt, LastFetch(local), LocalHeadComparison.NotApplicable);
        }

        var branch = local.Branches.TryGetValue(out var branches)
            ? branches!.FirstOrDefault(b => b.Name == pr.HeadRef)
            : null;
        var worktree = branch?.CheckedOutIn.TryGetValue(out var path) == true ? path : null;
        var remoteRef = $"origin/{pr.HeadRef}";

        if (pr.State != PullRequestState.Open)
        {
            return new PullRequestLocalLink(false, branch?.Name, worktree, remoteRef, null, local.ObservedAt, LastFetch(local), LocalHeadComparison.NotApplicable);
        }

        if (!local.RemoteBranches.TryGetValue(out var remotes))
        {
            return new PullRequestLocalLink(false, branch?.Name, worktree, remoteRef, null, local.ObservedAt, LastFetch(local), LocalHeadComparison.Unknown);
        }

        var remote = remotes!.FirstOrDefault(r => r.Name == remoteRef);
        var comparison = remote is null ? LocalHeadComparison.NoRemoteTracking
            : string.Equals(remote.Head, pr.HeadSha, StringComparison.OrdinalIgnoreCase) ? LocalHeadComparison.Same
            : LocalHeadComparison.Different;
        return new PullRequestLocalLink(false, branch?.Name, worktree, remoteRef, remote?.Head, local.ObservedAt, LastFetch(local), comparison);
    }

    private static DateTimeOffset? LastFetch(LocalGitSnapshot? local) =>
        local is not null && local.Fetch.TryGetValue(out var fetch) ? fetch!.LastFetch : null;
}
