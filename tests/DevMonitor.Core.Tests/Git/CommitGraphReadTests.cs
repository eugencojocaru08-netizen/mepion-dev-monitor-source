using DevMonitor.Core.Collection;
using DevMonitor.Core.Git;
using DevMonitor.Core.Tests.Infrastructure;

namespace DevMonitor.Core.Tests.Git;

public class CommitGraphPolicyTests
{
    private static readonly string Format = GitCommandPolicy.GraphFormat;

    public static TheoryData<string[]> Allowed => new()
    {
        new[] { "log", "--topo-order", Format, "--max-count=301", "--branches", "--remotes", "HEAD" },
        new[] { "log", "--topo-order", Format, "--max-count=2000", "--branches", "--remotes" },
        new[] { "log", Format, "--topo-order", "--max-count=1" },
    };

    public static TheoryData<string[]> Rejected => new()
    {
        new[] { "log", "--topo-order", Format, "--max-count=2001", "--branches" },
        new[] { "log", "--topo-order", Format, "--max-count=0" },
        new[] { "log", Format, "--max-count=10", "--branches" },
        new[] { "log", "--topo-order", Format, "--all" },
        new[] { "log", "--topo-order", Format, "-p" },
        new[] { "log", "--topo-order", Format, "--not", "--remotes" },
        new[] { "log", "--topo-order", Format, "refs/heads/main" },
        new[] { "log", "--topo-order", Format, "--branches", "--branches" },
        new[] { "log", "--topo-order", Format, "--output=C:\\x.txt" },
        new[] { "log", "--topo-order", Format + "%x00%GS" },
        new[] { "log", "--topo-order", "--format=%H%x00%P%x00%cI%x00%aN%x00%s" },
        new[] { "log", "--topo-order", GitCommandPolicy.RecentCommitsFormat, "--max-count=10", "HEAD" },
        new[] { "log", GitCommandPolicy.RecentCommitsFormat, "--branches" },
        new[] { "log", GitCommandPolicy.RecentCommitsFormat, "--max-count=300" },
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public void Graph_read_shape_is_allowed(string[] args) => GitCommandPolicy.Validate(args);

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Anything_else_is_rejected(string[] args) =>
        Assert.Throws<GitCommandRejectedException>(() => GitCommandPolicy.Validate(args));

    [Fact]
    public void Format_reads_plain_commit_fields_only()
    {
        Assert.DoesNotContain("%G", Format, StringComparison.Ordinal);
        Assert.DoesNotContain("%aN", Format, StringComparison.Ordinal); // no mailmap lookup
        Assert.Equal("--format=%H%x00%P%x00%cI%x00%an%x00%s", Format);
    }
}

public class CommitGraphReadTests
{
    /// <summary>main ← merge of feature (2 commits, --no-ff), plus a local-only branch "wip".</summary>
    internal static GitSandbox CreateHistory()
    {
        var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "feature");
        sandbox.Commit(sandbox.Work, "f1.txt", "1", "feature one");
        sandbox.Commit(sandbox.Work, "f2.txt", "2", "feature two");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        sandbox.Commit(sandbox.Work, "m1.txt", "1", "main moves");
        sandbox.Git(sandbox.Work, "merge", "-q", "--no-ff", "-m", "merge feature", "feature");
        sandbox.Git(sandbox.Work, "push", "-q", "origin", "main");
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "wip");
        sandbox.Commit(sandbox.Work, "w.txt", "w", "local only");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        return sandbox;
    }

    [Fact]
    public async Task Reads_real_history_with_parents_in_topological_order()
    {
        using var sandbox = CreateHistory();

        var graph = await new LocalGitReader(new GitRunner()).ReadCommitGraphAsync(sandbox.Work, 100);

        var commits = graph.Value!.Commits;
        Assert.False(graph.Value.IsTruncated);
        Assert.Equal(6, commits.Count); // initial, f1, f2, m1, merge, wip
        var merge = commits.Single(c => c.Subject == "merge feature");
        Assert.Equal(2, merge.Parents.Count);
        Assert.All(commits.Where(c => c.Subject != "initial" && c != merge), c => Assert.Single(c.Parents));
        // children always come before their parents
        var index = commits.Select((c, i) => (c.Sha, i)).ToDictionary(x => x.Sha, x => x.i);
        Assert.All(commits, c => Assert.All(c.Parents, p => Assert.True(index[p] > index[c.Sha])));
        Assert.Contains(commits, c => c.Subject == "local only");
    }

    [Fact]
    public async Task A_small_window_is_marked_truncated()
    {
        using var sandbox = CreateHistory();

        var graph = await new LocalGitReader(new GitRunner()).ReadCommitGraphAsync(sandbox.Work, 3);

        Assert.Equal(3, graph.Value!.Commits.Count);
        Assert.True(graph.Value.IsTruncated);
    }
}
