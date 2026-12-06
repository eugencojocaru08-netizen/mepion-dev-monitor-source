using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Monitoring;

/// <summary>GitHub data for one repository, kept separate from local Git.</summary>
/// <param name="FromCache">True when the live GitHub read failed and the last saved snapshot is shown.</param>
/// <param name="Error">Why the live read failed (null when it succeeded).</param>
public sealed record GitHubState(GitHubSnapshot Snapshot, bool FromCache, IReadOnlyList<PullRequestAssessment> PullRequests, string? Error)
{
    public bool IsAvailable => Snapshot.IsAvailable;
}

/// <summary>State of one configured repository as shown by the app.</summary>
/// <param name="FromCache">True when the local snapshot was loaded from the cache instead of read live.</param>
public sealed record RepositoryState(RepositoryConfig Config, LocalGitSnapshot Snapshot, RepositoryEvaluation Evaluation, bool FromCache)
{
    /// <summary>Null when no GitHub repository is configured.</summary>
    public GitHubState? GitHub { get; init; }

    public RepositoryAssessment Assessment => new(Snapshot, Evaluation);
}

/// <summary>Source of monitor data for the UI. Implemented by <see cref="MonitorService"/>; faked in tests.</summary>
public interface IMonitorDataSource
{
    MonitorConfig Config { get; }

    Task<IReadOnlyList<RepositoryState>> LoadCachedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RepositoryState>> RefreshAsync(CancellationToken cancellationToken = default);

    Task<Observed<IReadOnlyList<CommitInfo>>> ReadRecentCommitsAsync(
        RepositoryConfig repository, string reference, int count, CancellationToken cancellationToken = default);

    Task<Observed<CommitGraph>> ReadCommitGraphAsync(RepositoryConfig repository, int count, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads every configured repository (local Git only, never fetch) and, when configured, its GitHub data.
/// Keeps the last successful snapshots in a local cache for offline display.
/// </summary>
/// <param name="gitHub">Null when gh is not usable; <paramref name="gitHubUnavailableReason"/> then explains why.</param>
public sealed class MonitorService(
    MonitorConfig config,
    LocalGitReader reader,
    SnapshotCache? cache = null,
    TimeProvider? time = null,
    GitHubReader? gitHub = null,
    string? gitHubUnavailableReason = null)
    : IMonitorDataSource
{
    public const string GitHubCacheKind = "github";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly StatusEvaluator _evaluator = new(config.Thresholds);

    public MonitorConfig Config { get; } = config;

    public async Task<IReadOnlyList<RepositoryState>> LoadCachedAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<RepositoryState>();
        if (cache is null)
        {
            return result;
        }

        foreach (var repo in Config.Repositories)
        {
            var snapshot = await cache.LoadLocalAsync(repo, cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
            {
                continue;
            }

            GitHubState? gitHubState = null;
            if (repo.GitHub is not null)
            {
                var cachedGitHub = await cache.LoadAsync<GitHubSnapshot>(GitHubCacheKind, repo, cancellationToken).ConfigureAwait(false);
                gitHubState = cachedGitHub is null || !string.Equals(cachedGitHub.Repository, repo.GitHub, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : new GitHubState(cachedGitHub, true, GitHubEvaluator.Assess(cachedGitHub, repo.GitHub, snapshot, Config.Thresholds), null);
            }

            result.Add(new RepositoryState(repo, snapshot, _evaluator.Evaluate(snapshot, _time.GetUtcNow()), FromCache: true)
            {
                GitHub = gitHubState,
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<RepositoryState>> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<RepositoryState>();
        foreach (var repo in Config.Repositories)
        {
            var snapshot = await reader.ReadAsync(repo, cancellationToken).ConfigureAwait(false);
            if (cache is not null && snapshot.Worktrees.IsAvailable)
            {
                await cache.SaveLocalAsync(repo, snapshot, cancellationToken).ConfigureAwait(false);
            }

            var gitHubState = repo.GitHub is null ? null : await ReadGitHubAsync(repo, snapshot, cancellationToken).ConfigureAwait(false);
            result.Add(new RepositoryState(repo, snapshot, _evaluator.Evaluate(snapshot, _time.GetUtcNow()), FromCache: false)
            {
                GitHub = gitHubState,
            });
        }

        return result;
    }

    public Task<Observed<IReadOnlyList<CommitInfo>>> ReadRecentCommitsAsync(
        RepositoryConfig repository, string reference, int count, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return reader.ReadRecentCommitsAsync(repository.Path, reference, count, cancellationToken);
    }

    public Task<Observed<CommitGraph>> ReadCommitGraphAsync(RepositoryConfig repository, int count, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return reader.ReadCommitGraphAsync(repository.Path, count, cancellationToken);
    }

    private async Task<GitHubState> ReadGitHubAsync(RepositoryConfig repo, LocalGitSnapshot local, CancellationToken ct)
    {
        var fullName = repo.GitHub!;
        var live = gitHub is null
            ? GitHubReader.Unavailable(fullName, _time.GetUtcNow(), gitHubUnavailableReason ?? "GitHub CLI (gh) indisponibil")
            : await gitHub.ReadAsync(fullName, Config.Thresholds.PrHistoryLimit, ct).ConfigureAwait(false);

        if (live.IsAvailable)
        {
            if (cache is not null)
            {
                await cache.SaveAsync(GitHubCacheKind, repo, live, ct).ConfigureAwait(false);
            }

            return new GitHubState(live, false, GitHubEvaluator.Assess(live, fullName, local, Config.Thresholds), null);
        }

        var error = live.PullRequests.Error;
        var cached = cache is null ? null : await cache.LoadAsync<GitHubSnapshot>(GitHubCacheKind, repo, ct).ConfigureAwait(false);
        return cached is null || !string.Equals(cached.Repository, fullName, StringComparison.OrdinalIgnoreCase)
            ? new GitHubState(live, false, [], error)
            : new GitHubState(cached, true, GitHubEvaluator.Assess(cached, fullName, local, Config.Thresholds), error);
    }
}
