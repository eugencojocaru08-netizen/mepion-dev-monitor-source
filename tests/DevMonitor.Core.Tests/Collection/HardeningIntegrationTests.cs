using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Git;
using DevMonitor.Core.Model;
using DevMonitor.Core.Tests.Infrastructure;

namespace DevMonitor.Core.Tests.Collection;

public class RepositoryRootTests
{
    private static async Task<LocalGitSnapshot> ReadAt(string path) =>
        await new LocalGitReader(new GitRunner()).ReadAsync(new RepositoryConfig { Name = "t", Path = path });

    private static void AssertRejectedAsNotRoot(LocalGitSnapshot snapshot)
    {
        Assert.False(snapshot.Worktrees.IsAvailable);
        Assert.False(snapshot.Branches.IsAvailable);
        Assert.False(snapshot.Fetch.IsAvailable);
        Assert.Contains("nu este rădăcina unui repository", snapshot.Branches.Error, StringComparison.Ordinal);
        var evaluation = new StatusEvaluator(new Thresholds()).Evaluate(snapshot, DateTimeOffset.UtcNow);
        Assert.Equal(StatusLevel.Necunoscut, evaluation.Overall);
    }

    [Fact]
    public async Task Subdirectory_of_a_repository_is_rejected()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Commit(sandbox.Work, "src/file.txt", "x", "add src");

        AssertRejectedAsNotRoot(await ReadAt(Path.Combine(sandbox.Work, "src")));
    }

    [Fact]
    public async Task Untracked_plain_folder_inside_a_parent_repository_is_rejected()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var plain = Path.Combine(sandbox.Work, "not-a-repo");
        Directory.CreateDirectory(plain);

        AssertRejectedAsNotRoot(await ReadAt(plain));
    }

    [Fact]
    public async Task Folder_outside_any_repository_is_rejected()
    {
        using var sandbox = GitSandbox.Create();
        var plain = Path.Combine(sandbox.Root, "plain");
        Directory.CreateDirectory(plain);

        var snapshot = await new LocalGitReader(new GitRunner()).ReadAsync(new RepositoryConfig { Name = "t", Path = plain });

        // Either git finds no repository, or (if the temp dir sits inside one) a different root: both are rejected.
        Assert.False(snapshot.Branches.IsAvailable);
        Assert.Contains("nu este rădăcina unui repository", snapshot.Branches.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exact_root_is_accepted_with_trailing_separator_and_different_case()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var variant = sandbox.Work + Path.DirectorySeparatorChar;
        if (OperatingSystem.IsWindows())
        {
            variant = variant.ToUpperInvariant();
        }

        var snapshot = await ReadAt(variant);

        Assert.True(snapshot.Worktrees.IsAvailable);
        Assert.True(snapshot.Branches.IsAvailable);
    }

    [Fact]
    public async Task Linked_worktree_root_is_accepted_as_its_own_root()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var linked = Path.Combine(sandbox.Root, "wt-root");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "wt-root-branch", linked);

        var snapshot = await ReadAt(linked);

        Assert.True(snapshot.Worktrees.IsAvailable);
        Assert.Equal(2, snapshot.Worktrees.Value!.Count);
    }
}

/// <summary>
/// git status may run clean filters (git-lfs and similar) on stat-dirty files. A fake filter that writes
/// a marker file proves the reader never triggers one.
/// </summary>
public class GitFilterSafetyTests
{
    private const string Marker = "filter-ran.marker";

    /// <summary>A repository whose *.bin files go through a clean filter that leaves a marker file outside the repo.</summary>
    private static GitSandbox CreateFilteredRepository(bool withAttribute)
    {
        var sandbox = GitSandbox.CreateWithRemote();
        var marker = Path.Combine(sandbox.Root, Marker).Replace('\\', '/');
        sandbox.Git(sandbox.Work, "config", "filter.fake.clean", $"echo ran >> '{marker}'; cat");
        sandbox.Git(sandbox.Work, "config", "filter.fake.smudge", "cat");
        if (withAttribute)
        {
            sandbox.Commit(sandbox.Work, ".gitattributes", "*.bin filter=fake\n", "attributes");
        }

        sandbox.Commit(sandbox.Work, "data.bin", "payload\n", "binary");
        sandbox.Git(sandbox.Work, "push", "-q", "origin", "main");
        File.Delete(Path.Combine(sandbox.Root, Marker));

        // stat-dirty without content change: a plain status would have to re-hash through the filter
        File.SetLastWriteTimeUtc(Path.Combine(sandbox.Work, "data.bin"), DateTime.UtcNow.AddMinutes(-30));
        return sandbox;
    }

    [Fact]
    public async Task Status_is_not_read_when_a_tracked_path_uses_a_filter()
    {
        using var sandbox = CreateFilteredRepository(withAttribute: true);
        var before = TreeFingerprint.Capture(sandbox.Root);
        var runner = new GitRunner();

        var snapshot = await new LocalGitReader(runner).ReadAsync(new RepositoryConfig { Name = "t", Path = sandbox.Work });

        Assert.DoesNotContain("status", runner.StartedCommands);
        Assert.False(File.Exists(Path.Combine(sandbox.Root, Marker)));
        Assert.Empty(before.DiffAgainst(TreeFingerprint.Capture(sandbox.Root)));

        var worktree = snapshot.Worktrees.Value!.Single();
        Assert.False(worktree.Status.IsAvailable);
        Assert.Contains("filtre Git", worktree.Status.Error, StringComparison.Ordinal);
        Assert.Contains("fake", worktree.Status.Error, StringComparison.Ordinal);
        Assert.Equal(OperationInProgress.None, worktree.Operation.Value);

        var evaluation = new StatusEvaluator(new Thresholds()).Evaluate(snapshot, DateTimeOffset.UtcNow);
        Assert.Equal(StatusLevel.Necunoscut, evaluation.Axes[Axis.WorkingTree]);
        Assert.Equal(StatusLevel.Ok, evaluation.Axes[Axis.Publication]);
    }

    [Fact]
    public async Task Filter_configured_but_unused_still_reads_status()
    {
        using var sandbox = CreateFilteredRepository(withAttribute: false);
        var runner = new GitRunner();

        var snapshot = await new LocalGitReader(runner).ReadAsync(new RepositoryConfig { Name = "t", Path = sandbox.Work });

        Assert.Contains("status", runner.StartedCommands);
        Assert.True(snapshot.Worktrees.Value!.Single().Status.Value!.IsClean);
    }

    /// <summary>Control experiment: a plain git status in the same setup does run the filter.</summary>
    [Fact]
    public void Control_plain_git_status_runs_the_filter()
    {
        using var sandbox = CreateFilteredRepository(withAttribute: true);

        sandbox.Git(sandbox.Work, "status", "--porcelain=v2");

        Assert.True(File.Exists(Path.Combine(sandbox.Root, Marker)));
    }

    [Theory]
    [InlineData("filter.lfs.clean git-lfs clean -- %f\nfilter.lfs.smudge git-lfs smudge -- %f\nfilter.lfs.process git-lfs filter-process\nfilter.lfs.required true\n", new[] { "lfs" })]
    [InlineData("filter.a.smudge cat\nfilter.b.clean cat\nfilter.c.process x\n", new[] { "b", "c" })]
    [InlineData("filter.empty.clean \nfilter.my.dotted.name.clean cat\n", new[] { "my.dotted.name" })]
    [InlineData("", new string[0])]
    public void Filter_drivers_with_clean_or_process_are_detected(string config, string[] expected)
    {
        Assert.Equal(expected, LocalGitReader.ParseFilterDrivers(config));
    }
}
