using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Tests.Evaluation;

public class StatusEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly StatusEvaluator Evaluator = new(new Thresholds());

    private static Observed<T> Git<T>(T value) => Observed.FromLocalGit(value, Now);

    private static Observed<T> Missing<T>() => Observed.Unavailable<T>("read failed", Now);

    private static WorkingTreeStatus Status(int staged = 0, int modified = 0, int untracked = 0, int conflicts = 0, bool detached = false) =>
        new(staged, modified, untracked, conflicts, "abc", detached ? null : "main", detached, null, null, null);

    private static WorktreeSnapshot Worktree(
        WorkingTreeStatus? status = null,
        OperationInProgress operation = OperationInProgress.None,
        bool exists = true,
        bool statusAvailable = true) => new()
        {
            Path = @"C:\repo",
            IsMain = true,
            Lifecycle = Lifecycle.Unclassified,
            DirectoryExists = Git(exists),
            IsBare = Git(false),
            Head = Git<string?>("abc"),
            Branch = Git<string?>("main"),
            IsDetached = Git(status?.IsDetached ?? false),
            IsLocked = Git(false),
            IsPrunable = Git(!exists),
            Status = statusAvailable && exists ? Git(status ?? Status()) : Missing<WorkingTreeStatus>(),
            Operation = exists ? Git(operation) : Missing<OperationInProgress>(),
        };

    private static BranchSnapshot Branch(
        Observed<UpstreamInfo?>? upstream = null,
        AheadBehind? vsUpstream = null,
        int unpublished = 0,
        DateTimeOffset? oldestUnpublished = null,
        bool unpublishedAvailable = true) => new()
        {
            Name = "feature/x",
            Lifecycle = Lifecycle.Unclassified,
            Head = Git("abc"),
            LastCommitDate = Git<DateTimeOffset?>(Now),
            Upstream = upstream ?? Git<UpstreamInfo?>(Own()),
            VsUpstream = Git<AheadBehind?>(vsUpstream ?? new AheadBehind(0, 0)),
            UnpublishedCount = unpublishedAvailable ? Git(unpublished) : Missing<int>(),
            OldestUnpublishedCommitDate = Git(oldestUnpublished),
            VsDefaultBranch = Git<AheadBehind?>(new AheadBehind(0, 0)),
            CheckedOutIn = Git<string?>(null),
        };

    private static UpstreamInfo Own(bool gone = false) => new("refs/remotes/origin/feature/x", "origin/feature/x", gone, false);

    private static UpstreamInfo Other() => new("refs/remotes/origin/main", "origin/main", false, true);

    // ---- WorkingTree ----

    [Fact]
    public void WorkingTree_clean_is_ok() =>
        Assert.Equal(StatusLevel.Ok, Evaluator.EvaluateWorkingTree(Worktree()).Level);

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, 1)]
    public void WorkingTree_local_changes_are_attention(int staged, int modified, int untracked) =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateWorkingTree(Worktree(Status(staged, modified, untracked))).Level);

    [Fact]
    public void WorkingTree_detached_head_is_attention() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateWorkingTree(Worktree(Status(detached: true))).Level);

    [Fact]
    public void WorkingTree_conflicts_are_problem() =>
        Assert.Equal(StatusLevel.Problema, Evaluator.EvaluateWorkingTree(Worktree(Status(conflicts: 1))).Level);

    [Theory]
    [InlineData(OperationInProgress.Merge)]
    [InlineData(OperationInProgress.Rebase)]
    [InlineData(OperationInProgress.CherryPick)]
    [InlineData(OperationInProgress.Revert)]
    public void WorkingTree_operation_in_progress_is_problem(OperationInProgress operation) =>
        Assert.Equal(StatusLevel.Problema, Evaluator.EvaluateWorkingTree(Worktree(operation: operation)).Level);

    [Fact]
    public void WorkingTree_missing_directory_is_problem() =>
        Assert.Equal(StatusLevel.Problema, Evaluator.EvaluateWorkingTree(Worktree(exists: false)).Level);

    [Fact]
    public void WorkingTree_unreadable_status_is_unknown_not_ok() =>
        Assert.Equal(StatusLevel.Necunoscut, Evaluator.EvaluateWorkingTree(Worktree(statusAvailable: false)).Level);

    // ---- Publication ----

    [Fact]
    public void Publication_nothing_unpublished_is_ok() =>
        Assert.Equal(StatusLevel.Ok, Evaluator.EvaluatePublication(Branch(), Now).Level);

    [Fact]
    public void Publication_recent_unpublished_is_attention_without_stale_flag()
    {
        var result = Evaluator.EvaluatePublication(Branch(unpublished: 2, oldestUnpublished: Now.AddDays(-1)), Now);

        Assert.Equal(StatusLevel.Atentie, result.Level);
        Assert.Empty(result.Flags);
    }

    [Fact]
    public void Publication_old_unpublished_is_attention_with_stale_flag_never_problem()
    {
        var result = Evaluator.EvaluatePublication(Branch(unpublished: 2, oldestUnpublished: Now.AddDays(-400)), Now);

        Assert.Equal(StatusLevel.Atentie, result.Level);
        Assert.Contains(StatusEvaluator.StaleFlag, result.Flags);
    }

    [Fact]
    public void Publication_stale_threshold_is_configurable()
    {
        var evaluator = new StatusEvaluator(new Thresholds { StaleUnpublishedDays = 3 });

        var result = evaluator.EvaluatePublication(Branch(unpublished: 1, oldestUnpublished: Now.AddDays(-4)), Now);

        Assert.Contains(StatusEvaluator.StaleFlag, result.Flags);
        Assert.Empty(Evaluator.EvaluatePublication(Branch(unpublished: 1, oldestUnpublished: Now.AddDays(-4)), Now).Flags);
    }

    [Fact]
    public void Publication_unavailable_count_is_unknown_not_ok() =>
        Assert.Equal(StatusLevel.Necunoscut, Evaluator.EvaluatePublication(Branch(unpublishedAvailable: false), Now).Level);

    // ---- UpstreamSync ----

    [Fact]
    public void Upstream_own_in_sync_is_ok() =>
        Assert.Equal(StatusLevel.Ok, Evaluator.EvaluateUpstreamSync(Branch()).Level);

    [Fact]
    public void Upstream_only_ahead_is_attention() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateUpstreamSync(Branch(vsUpstream: new(2, 0), unpublished: 2)).Level);

    [Fact]
    public void Upstream_only_behind_is_attention() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateUpstreamSync(Branch(vsUpstream: new(0, 5))).Level);

    [Fact]
    public void Upstream_missing_is_attention() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateUpstreamSync(Branch(upstream: Git<UpstreamInfo?>(null))).Level);

    [Fact]
    public void Upstream_on_another_branch_is_attention_even_in_sync() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateUpstreamSync(Branch(upstream: Git<UpstreamInfo?>(Other()))).Level);

    [Fact]
    public void Upstream_diverged_with_unpublished_is_problem() =>
        Assert.Equal(StatusLevel.Problema, Evaluator.EvaluateUpstreamSync(Branch(vsUpstream: new(1, 1), unpublished: 1)).Level);

    [Fact]
    public void Upstream_on_another_branch_diverged_with_unpublished_is_attention_not_problem()
    {
        // e.g. chore/sprinkler-connection-probe tracking origin/main, +2/-122 with unpublished commits
        var result = Evaluator.EvaluateUpstreamSync(Branch(upstream: Git<UpstreamInfo?>(Other()), vsUpstream: new(2, 122), unpublished: 2));

        Assert.Equal(StatusLevel.Atentie, result.Level);
    }

    [Fact]
    public void Upstream_on_another_branch_diverged_with_unknown_unpublished_is_attention() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateUpstreamSync(
            Branch(upstream: Git<UpstreamInfo?>(Other()), vsUpstream: new(1, 1), unpublishedAvailable: false)).Level);

    [Fact]
    public void Upstream_diverged_without_unpublished_is_attention() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateUpstreamSync(Branch(vsUpstream: new(1, 1), unpublished: 0)).Level);

    [Fact]
    public void Upstream_gone_with_unpublished_is_problem() =>
        Assert.Equal(StatusLevel.Problema, Evaluator.EvaluateUpstreamSync(Branch(upstream: Git<UpstreamInfo?>(Own(gone: true)), unpublished: 3)).Level);

    [Fact]
    public void Upstream_gone_without_unpublished_is_attention() =>
        Assert.Equal(StatusLevel.Atentie, Evaluator.EvaluateUpstreamSync(Branch(upstream: Git<UpstreamInfo?>(Own(gone: true)))).Level);

    [Fact]
    public void Upstream_unreadable_is_unknown() =>
        Assert.Equal(StatusLevel.Necunoscut, Evaluator.EvaluateUpstreamSync(Branch(upstream: Missing<UpstreamInfo?>())).Level);

    [Fact]
    public void Upstream_diverged_with_unknown_unpublished_is_unknown_not_attention() =>
        Assert.Equal(StatusLevel.Necunoscut, Evaluator.EvaluateUpstreamSync(Branch(vsUpstream: new(1, 1), unpublishedAvailable: false)).Level);

    // ---- Freshness ----

    [Theory]
    [InlineData(1, StatusLevel.Ok)]
    [InlineData(24, StatusLevel.Ok)]
    [InlineData(25, StatusLevel.Atentie)]
    [InlineData(24 * 7, StatusLevel.Atentie)]
    [InlineData(24 * 7 + 1, StatusLevel.Problema)]
    public void Freshness_follows_thresholds(int hoursAgo, StatusLevel expected) =>
        Assert.Equal(expected, Evaluator.EvaluateFreshness(Git(new FetchInfo(Now.AddHours(-hoursAgo))), Now).Level);

    [Fact]
    public void Freshness_never_fetched_is_attention_with_unconfirmed_flag()
    {
        var result = Evaluator.EvaluateFreshness(Git(new FetchInfo(null)), Now);

        Assert.Equal(StatusLevel.Atentie, result.Level);
        Assert.Contains(StatusEvaluator.NotConfirmedFlag, result.Flags);
        Assert.Contains("nu poate fi confirmată", result.Reasons[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Freshness_unreadable_is_unknown() =>
        Assert.Equal(StatusLevel.Necunoscut, Evaluator.EvaluateFreshness(Missing<FetchInfo>(), Now).Level);

    [Fact]
    public void Freshness_thresholds_are_configurable()
    {
        var evaluator = new StatusEvaluator(new Thresholds { FetchStaleHours = 1, FetchProblemDays = 2 });

        Assert.Equal(StatusLevel.Atentie, evaluator.EvaluateFreshness(Git(new FetchInfo(Now.AddHours(-2))), Now).Level);
        Assert.Equal(StatusLevel.Problema, evaluator.EvaluateFreshness(Git(new FetchInfo(Now.AddDays(-3))), Now).Level);
    }

    // ---- Repository level ----

    private static LocalGitSnapshot Repository(
        IReadOnlyList<WorktreeSnapshot>? worktrees = null,
        IReadOnlyList<BranchSnapshot>? branches = null,
        bool branchesAvailable = true) => new()
        {
            Name = "repo",
            Path = @"C:\repo",
            ObservedAt = Now,
            CommonGitDir = Git(@"C:\repo\.git"),
            DefaultBranch = Git("refs/remotes/origin/main"),
            Fetch = Git(new FetchInfo(Now.AddHours(-1))),
            Worktrees = Git(worktrees ?? [Worktree()]),
            Branches = branchesAvailable ? Git(branches ?? [Branch()]) : Missing<IReadOnlyList<BranchSnapshot>>(),
            RemoteBranches = Git<IReadOnlyList<RemoteBranchSnapshot>>([]),
        };

    [Fact]
    public void Clean_but_unpublished_is_not_ok()
    {
        var evaluation = Evaluator.Evaluate(Repository(branches: [Branch(vsUpstream: new(1, 0), unpublished: 1)]), Now);

        Assert.Equal(StatusLevel.Ok, evaluation.Axes[Axis.WorkingTree]);
        Assert.Equal(StatusLevel.Atentie, evaluation.Axes[Axis.Publication]);
        Assert.Equal(StatusLevel.Atentie, evaluation.Overall);
    }

    [Fact]
    public void Overall_is_the_worst_axis_and_axes_stay_separate()
    {
        var evaluation = Evaluator.Evaluate(Repository(
            worktrees: [Worktree(Status(conflicts: 1))],
            branches: [Branch()]), Now);

        Assert.Equal(StatusLevel.Problema, evaluation.Axes[Axis.WorkingTree]);
        Assert.Equal(StatusLevel.Ok, evaluation.Axes[Axis.Publication]);
        Assert.Equal(StatusLevel.Ok, evaluation.Axes[Axis.UpstreamSync]);
        Assert.Equal(StatusLevel.Problema, evaluation.Overall);
    }

    [Fact]
    public void Unavailable_branches_make_branch_axes_unknown()
    {
        var evaluation = Evaluator.Evaluate(Repository(branchesAvailable: false), Now);

        Assert.Equal(StatusLevel.Necunoscut, evaluation.Axes[Axis.Publication]);
        Assert.Equal(StatusLevel.Necunoscut, evaluation.Axes[Axis.UpstreamSync]);
        Assert.Equal(StatusLevel.Necunoscut, evaluation.Overall);
    }

    [Fact]
    public void Unknown_ranks_between_attention_and_problem()
    {
        Assert.Equal(StatusLevel.Necunoscut, new[] { StatusLevel.Ok, StatusLevel.Atentie, StatusLevel.Necunoscut }.Worst());
        Assert.Equal(StatusLevel.Problema, new[] { StatusLevel.Necunoscut, StatusLevel.Problema }.Worst());
        Assert.Equal("Problemă", StatusLevel.Problema.ToLabel());
        Assert.Equal("Atenție", StatusLevel.Atentie.ToLabel());
    }
}
