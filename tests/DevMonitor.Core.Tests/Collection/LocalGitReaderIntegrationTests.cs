using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;
using DevMonitor.Core.Tests.Infrastructure;

namespace DevMonitor.Core.Tests.Collection;

public class LocalGitReaderIntegrationTests
{
    private static readonly StatusEvaluator Evaluator = new(new Thresholds());

    private static WorktreeSnapshot MainWorktree(LocalGitSnapshot s) => s.Worktrees.Value!.Single(w => w.IsMain);

    private static BranchSnapshot Branch(LocalGitSnapshot s, string name) => s.Branches.Value!.Single(b => b.Name == name);

    private static RepositoryEvaluation Evaluate(LocalGitSnapshot s) => Evaluator.Evaluate(s, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Clean_and_synced_repository_is_ok_on_every_axis()
    {
        using var sandbox = GitSandbox.CreateWithRemote();

        var snapshot = await sandbox.ReadAsync();

        Assert.Equal(DataSource.LocalGit, snapshot.Worktrees.Source);
        var worktree = Assert.Single(snapshot.Worktrees.Value!);
        Assert.True(worktree.IsMain);
        Assert.Equal("main", worktree.Branch.Value);
        Assert.True(worktree.Status.Value!.IsClean);
        Assert.Equal(OperationInProgress.None, worktree.Operation.Value);

        Assert.Equal("refs/remotes/origin/main", snapshot.DefaultBranch.Value);
        Assert.Equal(DataSource.LocalGit, snapshot.DefaultBranch.Source);

        var main = Branch(snapshot, "main");
        Assert.Equal("origin/main", main.Upstream.Value!.ShortName);
        Assert.False(main.Upstream.Value.IsOtherBranch);
        Assert.False(main.Upstream.Value.IsGone);
        Assert.Equal(new AheadBehind(0, 0), main.VsUpstream.Value);
        Assert.Equal(0, main.UnpublishedCount.Value);
        Assert.Null(main.OldestUnpublishedCommitDate.Value);
        Assert.Equal(new AheadBehind(0, 0), main.VsDefaultBranch.Value);
        Assert.Equal("work", Path.GetFileName(main.CheckedOutIn.Value));
        Assert.Equal(Lifecycle.Unclassified, main.Lifecycle);

        Assert.False(snapshot.Fetch.Value!.NeverFetched);

        var evaluation = Evaluate(snapshot);
        Assert.All(evaluation.Axes.Values, level => Assert.Equal(StatusLevel.Ok, level));
        Assert.Equal(StatusLevel.Ok, evaluation.Overall);
    }

    [Fact]
    public async Task Modified_tracked_file_is_attention_but_publication_stays_ok()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        GitSandbox.WriteFile(sandbox.Work, "README.md", "changed\n");

        var snapshot = await sandbox.ReadAsync();

        var status = MainWorktree(snapshot).Status.Value!;
        Assert.Equal(1, status.Modified);
        Assert.Equal(0, status.Staged);
        var evaluation = Evaluate(snapshot);
        Assert.Equal(StatusLevel.Atentie, evaluation.Axes[Axis.WorkingTree]);
        Assert.Equal(StatusLevel.Ok, evaluation.Axes[Axis.Publication]);
    }

    [Fact]
    public async Task Staged_change_is_counted()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        GitSandbox.WriteFile(sandbox.Work, "README.md", "staged\n");
        sandbox.Git(sandbox.Work, "add", "README.md");

        var snapshot = await sandbox.ReadAsync();

        Assert.Equal(1, MainWorktree(snapshot).Status.Value!.Staged);
        Assert.Equal(StatusLevel.Atentie, Evaluate(snapshot).Axes[Axis.WorkingTree]);
    }

    [Fact]
    public async Task Untracked_files_are_counted_individually()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        GitSandbox.WriteFile(sandbox.Work, "new/a.txt", "a");
        GitSandbox.WriteFile(sandbox.Work, "new/b.txt", "b");

        var snapshot = await sandbox.ReadAsync();

        Assert.Equal(2, MainWorktree(snapshot).Status.Value!.Untracked);
        Assert.Equal(StatusLevel.Atentie, Evaluate(snapshot).Axes[Axis.WorkingTree]);
    }

    [Fact]
    public async Task Merge_conflict_is_detected_as_problem_with_operation_in_progress()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "topic");
        sandbox.Commit(sandbox.Work, "README.md", "topic\n", "topic change");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        sandbox.Commit(sandbox.Work, "README.md", "main\n", "main change");
        var (code, _, _) = GitSandbox.GitRaw(sandbox.Work, new(), "merge", "topic");
        Assert.NotEqual(0, code);

        var snapshot = await sandbox.ReadAsync();

        var worktree = MainWorktree(snapshot);
        Assert.Equal(1, worktree.Status.Value!.Conflicts);
        Assert.Equal(OperationInProgress.Merge, worktree.Operation.Value);
        Assert.Equal(StatusLevel.Problema, Evaluate(snapshot).Axes[Axis.WorkingTree]);
    }

    [Fact]
    public async Task Ahead_branch_has_unpublished_commit()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Commit(sandbox.Work, "a.txt", "a", "local only");

        var snapshot = await sandbox.ReadAsync();

        var main = Branch(snapshot, "main");
        Assert.Equal(new AheadBehind(1, 0), main.VsUpstream.Value);
        Assert.Equal(1, main.UnpublishedCount.Value);
        var evaluation = Evaluate(snapshot);
        Assert.Equal(StatusLevel.Ok, evaluation.Axes[Axis.WorkingTree]);
        Assert.Equal(StatusLevel.Atentie, evaluation.Axes[Axis.Publication]);
        Assert.Equal(StatusLevel.Atentie, evaluation.Axes[Axis.UpstreamSync]);
        Assert.Equal(StatusLevel.Atentie, evaluation.Overall); // clean does not mean synced
    }

    [Fact]
    public async Task Behind_branch_is_attention_without_unpublished_commits()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var other = sandbox.CloneOther();
        sandbox.Commit(other, "b.txt", "b", "from elsewhere");
        sandbox.Git(other, "push", "origin", "main");
        sandbox.Git(sandbox.Work, "fetch", "origin");

        var snapshot = await sandbox.ReadAsync();

        var main = Branch(snapshot, "main");
        Assert.Equal(new AheadBehind(0, 1), main.VsUpstream.Value);
        Assert.Equal(0, main.UnpublishedCount.Value);
        Assert.Equal(new AheadBehind(0, 1), main.VsDefaultBranch.Value);
        var evaluation = Evaluate(snapshot);
        Assert.Equal(StatusLevel.Ok, evaluation.Axes[Axis.Publication]);
        Assert.Equal(StatusLevel.Atentie, evaluation.Axes[Axis.UpstreamSync]);
    }

    [Fact]
    public async Task Diverged_branch_with_unpublished_commits_is_problem()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var other = sandbox.CloneOther();
        sandbox.Commit(other, "b.txt", "b", "from elsewhere");
        sandbox.Git(other, "push", "origin", "main");
        sandbox.Commit(sandbox.Work, "a.txt", "a", "local only");
        sandbox.Git(sandbox.Work, "fetch", "origin");

        var snapshot = await sandbox.ReadAsync();

        var main = Branch(snapshot, "main");
        Assert.Equal(new AheadBehind(1, 1), main.VsUpstream.Value);
        Assert.Equal(1, main.UnpublishedCount.Value);
        Assert.Equal(StatusLevel.Problema, Evaluate(snapshot).Branches.Single(b => b.Name == "main").UpstreamSync.Level);
    }

    [Fact]
    public async Task Branch_without_upstream_is_attention()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "no-upstream");

        var snapshot = await sandbox.ReadAsync();

        var branch = Branch(snapshot, "no-upstream");
        Assert.True(branch.Upstream.IsAvailable);
        Assert.Null(branch.Upstream.Value);
        Assert.Null(branch.VsUpstream.Value);
        Assert.Equal(0, branch.UnpublishedCount.Value);
        Assert.Null(branch.CheckedOutIn.Value);
        var evaluation = Evaluate(snapshot).Branches.Single(b => b.Name == "no-upstream");
        Assert.Equal(StatusLevel.Atentie, evaluation.UpstreamSync.Level);
        Assert.Equal(StatusLevel.Ok, evaluation.Publication.Level);
    }

    [Fact]
    public async Task Upstream_gone_with_unpublished_commits_is_problem_and_without_is_attention()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "gone-clean");
        sandbox.Git(sandbox.Work, "push", "-q", "-u", "origin", "gone-clean");
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "gone-dirty");
        sandbox.Commit(sandbox.Work, "a.txt", "a", "pushed then remote deleted");
        sandbox.Git(sandbox.Work, "push", "-q", "-u", "origin", "gone-dirty");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        var other = sandbox.CloneOther();
        sandbox.Git(other, "push", "-q", "origin", "--delete", "gone-clean", "gone-dirty");
        sandbox.Git(sandbox.Work, "fetch", "--prune", "origin");

        var snapshot = await sandbox.ReadAsync();

        var dirty = Branch(snapshot, "gone-dirty");
        Assert.True(dirty.Upstream.Value!.IsGone);
        Assert.Null(dirty.VsUpstream.Value);
        Assert.Equal(1, dirty.UnpublishedCount.Value);
        var clean = Branch(snapshot, "gone-clean");
        Assert.True(clean.Upstream.Value!.IsGone);
        Assert.Equal(0, clean.UnpublishedCount.Value);

        var evaluation = Evaluate(snapshot);
        Assert.Equal(StatusLevel.Problema, evaluation.Branches.Single(b => b.Name == "gone-dirty").UpstreamSync.Level);
        Assert.Equal(StatusLevel.Atentie, evaluation.Branches.Single(b => b.Name == "gone-clean").UpstreamSync.Level);
    }

    [Fact]
    public async Task Upstream_tracking_another_branch_is_attention_even_when_in_sync()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "--track", "tracks-main", "origin/main");

        var snapshot = await sandbox.ReadAsync();

        var branch = Branch(snapshot, "tracks-main");
        Assert.True(branch.Upstream.Value!.IsOtherBranch);
        Assert.Equal(new AheadBehind(0, 0), branch.VsUpstream.Value);
        Assert.Equal(StatusLevel.Atentie, Evaluate(snapshot).Branches.Single(b => b.Name == "tracks-main").UpstreamSync.Level);
    }

    [Fact]
    public async Task Branch_tracking_main_and_diverged_with_unpublished_is_attention()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "probe", "--track", "origin/main");
        sandbox.Commit(sandbox.Work, "probe.txt", "p", "probe work");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        var other = sandbox.CloneOther();
        sandbox.Commit(other, "b.txt", "b", "main moves on");
        sandbox.Git(other, "push", "-q", "origin", "main");
        sandbox.Git(sandbox.Work, "fetch", "origin");

        var snapshot = await sandbox.ReadAsync();

        var probe = Branch(snapshot, "probe");
        Assert.True(probe.Upstream.Value!.IsOtherBranch);
        Assert.Equal(new AheadBehind(1, 1), probe.VsUpstream.Value);
        Assert.Equal(1, probe.UnpublishedCount.Value);
        Assert.Equal(StatusLevel.Atentie, Evaluate(snapshot).Branches.Single(b => b.Name == "probe").UpstreamSync.Level);
    }

    [Fact]
    public async Task Old_unpublished_commits_are_flagged_but_remain_attention()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "old-work");
        sandbox.Commit(sandbox.Work, "old.txt", "o", "old", DateTimeOffset.UtcNow.AddDays(-30));
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "new-work", "main");
        sandbox.Commit(sandbox.Work, "new.txt", "n", "new", DateTimeOffset.UtcNow.AddHours(-1));
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");

        var snapshot = await sandbox.ReadAsync();

        var old = Branch(snapshot, "old-work");
        Assert.Equal(1, old.UnpublishedCount.Value);
        Assert.True(old.OldestUnpublishedCommitDate.Value < DateTimeOffset.UtcNow.AddDays(-29));

        var evaluation = Evaluate(snapshot);
        var oldEval = evaluation.Branches.Single(b => b.Name == "old-work").Publication;
        var newEval = evaluation.Branches.Single(b => b.Name == "new-work").Publication;
        Assert.Equal(StatusLevel.Atentie, oldEval.Level);
        Assert.Contains(StatusEvaluator.StaleFlag, oldEval.Flags);
        Assert.Equal(StatusLevel.Atentie, newEval.Level);
        Assert.DoesNotContain(StatusEvaluator.StaleFlag, newEval.Flags);
    }

    [Fact]
    public async Task Linked_worktree_is_listed_with_its_branch()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "wt-branch", Path.Combine(sandbox.Root, "wt-extra"));
        GitSandbox.WriteFile(Path.Combine(sandbox.Root, "wt-extra"), "x.txt", "untracked in linked worktree");

        var snapshot = await sandbox.ReadAsync();

        Assert.Equal(2, snapshot.Worktrees.Value!.Count);
        var linked = snapshot.Worktrees.Value.Single(w => !w.IsMain);
        Assert.Equal("wt-extra", Path.GetFileName(linked.Path));
        Assert.Equal("wt-branch", linked.Branch.Value);
        Assert.Equal(1, linked.Status.Value!.Untracked);
        Assert.Equal(OperationInProgress.None, linked.Operation.Value);
        Assert.Equal("wt-extra", Path.GetFileName(Branch(snapshot, "wt-branch").CheckedOutIn.Value));
        Assert.True(MainWorktree(snapshot).Status.Value!.IsClean);
    }

    [Fact]
    public async Task Missing_worktree_directory_is_problem_and_status_unavailable()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var wt = Path.Combine(sandbox.Root, "wt-missing");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "wt-missing-branch", wt);
        Directory.Delete(wt, recursive: true);

        var snapshot = await sandbox.ReadAsync();

        var missing = snapshot.Worktrees.Value!.Single(w => !w.IsMain);
        Assert.False(missing.DirectoryExists.Value);
        Assert.True(missing.IsPrunable.Value);
        Assert.False(missing.Status.IsAvailable);
        Assert.NotNull(missing.Status.Error);
        Assert.Equal(StatusLevel.Problema, Evaluate(snapshot).Worktrees.Single(w => w.Path == missing.Path).WorkingTree.Level);
    }

    [Fact]
    public async Task Detached_head_is_attention()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "--detach");

        var snapshot = await sandbox.ReadAsync();

        var worktree = MainWorktree(snapshot);
        Assert.True(worktree.IsDetached.Value);
        Assert.True(worktree.Status.Value!.IsDetached);
        Assert.Equal(StatusLevel.Atentie, Evaluate(snapshot).Axes[Axis.WorkingTree]);
    }

    [Fact]
    public async Task Never_fetched_repository_is_freshness_attention()
    {
        using var sandbox = GitSandbox.CreateLocalOnly();

        var snapshot = await sandbox.ReadAsync();

        Assert.True(snapshot.Fetch.Value!.NeverFetched);
        Assert.False(snapshot.DefaultBranch.IsAvailable);
        Assert.Equal(1, Branch(snapshot, "main").UnpublishedCount.Value);
        Assert.False(Branch(snapshot, "main").VsDefaultBranch.IsAvailable);
        var evaluation = Evaluate(snapshot);
        Assert.Equal(StatusLevel.Atentie, evaluation.Axes[Axis.Freshness]);
        Assert.Equal(StatusLevel.Atentie, evaluation.Overall);
    }

    [Theory]
    [InlineData(-3, StatusLevel.Atentie)]
    [InlineData(-10, StatusLevel.Problema)]
    public async Task Fetch_age_comes_from_fetch_head_mtime(int days, StatusLevel expected)
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        File.SetLastWriteTimeUtc(Path.Combine(sandbox.Work, ".git", "FETCH_HEAD"), DateTime.UtcNow.AddDays(days));

        var snapshot = await sandbox.ReadAsync();

        Assert.Equal(expected, Evaluate(snapshot).Axes[Axis.Freshness]);
    }

    [Fact]
    public async Task Missing_repository_path_is_unavailable_never_default()
    {
        var snapshot = await new LocalGitReader(new Core.Git.GitRunner()).ReadAsync(new RepositoryConfig
        {
            Name = "missing",
            Path = Path.Combine(Path.GetTempPath(), "devmonitor-tests", "does-not-exist-" + Guid.NewGuid().ToString("N")),
        });

        Assert.False(snapshot.Worktrees.IsAvailable);
        Assert.False(snapshot.Branches.IsAvailable);
        Assert.False(snapshot.Fetch.IsAvailable);
        Assert.Equal(DataSource.Unavailable, snapshot.Branches.Source);
        Assert.Throws<InvalidOperationException>(() => snapshot.Branches.Value);
        var evaluation = Evaluate(snapshot);
        Assert.All(evaluation.Axes.Values, level => Assert.Equal(StatusLevel.Necunoscut, level));
    }

    [Fact]
    public async Task Lifecycle_comes_only_from_configuration()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "feature/agent-claude-x");
        var config = new RepositoryConfig
        {
            Name = "test",
            Path = sandbox.Work,
            Lifecycle = new LifecycleConfig { Branches = { ["main"] = Lifecycle.Active } },
        };

        var snapshot = await sandbox.ReadAsync(config);

        Assert.Equal(Lifecycle.Active, Branch(snapshot, "main").Lifecycle);
        Assert.Equal(Lifecycle.Unclassified, Branch(snapshot, "feature/agent-claude-x").Lifecycle);
        Assert.Equal(Lifecycle.Unclassified, MainWorktree(snapshot).Lifecycle);
    }

    [Theory]
    [InlineData("MERGE_HEAD", false, OperationInProgress.Merge)]
    [InlineData("REBASE_HEAD", false, OperationInProgress.Rebase)]
    [InlineData("rebase-merge", true, OperationInProgress.Rebase)]
    [InlineData("rebase-apply", true, OperationInProgress.Rebase)]
    [InlineData("CHERRY_PICK_HEAD", false, OperationInProgress.CherryPick)]
    [InlineData("REVERT_HEAD", false, OperationInProgress.Revert)]
    public void Operation_markers_are_detected(string marker, bool isDirectory, OperationInProgress expected)
    {
        using var sandbox = GitSandbox.Create();
        var target = Path.Combine(sandbox.Root, marker);
        if (isDirectory)
        {
            Directory.CreateDirectory(target);
        }
        else
        {
            File.WriteAllText(target, "x");
        }

        Assert.Equal(expected, LocalGitReader.DetectOperation(sandbox.Root));
    }

    [Fact]
    public void No_marker_means_no_operation()
    {
        using var sandbox = GitSandbox.Create();

        Assert.Equal(OperationInProgress.None, LocalGitReader.DetectOperation(sandbox.Root));
    }
}
