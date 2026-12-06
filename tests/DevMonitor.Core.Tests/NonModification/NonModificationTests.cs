using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Tests.Infrastructure;

namespace DevMonitor.Core.Tests.NonModification;

/// <summary>
/// Proves that a full snapshot read leaves every file under the sandbox (all .git directories,
/// including worktrees/ and every index, and all working trees) byte-for-byte and mtime identical.
/// </summary>
public class NonModificationTests
{
    /// <summary>
    /// Builds a repository with a linked worktree, local changes, untracked files, several branch
    /// states, and tracked files whose mtime was touched without changing content (so a plain
    /// <c>git status</c> would refresh and rewrite the index).
    /// </summary>
    internal static GitSandbox CreateBusyRepository(out string linkedWorktree)
    {
        var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Commit(sandbox.Work, "src/tracked.txt", "tracked\n", "add tracked");
        sandbox.Git(sandbox.Work, "push", "-q", "origin", "main");
        sandbox.Git(sandbox.Work, "branch", "no-upstream");
        sandbox.Git(sandbox.Work, "branch", "--track", "tracks-main", "origin/main");
        sandbox.Commit(sandbox.Work, "local.txt", "local\n", "unpublished", DateTimeOffset.UtcNow.AddDays(-40));

        linkedWorktree = Path.Combine(sandbox.Root, "wt-linked");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "linked-branch", linkedWorktree);
        sandbox.Commit(linkedWorktree, "linked.txt", "linked\n", "linked commit");

        GitSandbox.WriteFile(sandbox.Work, "README.md", "modified\n");
        GitSandbox.WriteFile(sandbox.Work, "untracked/new.txt", "untracked\n");
        GitSandbox.WriteFile(linkedWorktree, "linked-untracked.txt", "untracked\n");

        TouchWithoutChange(Path.Combine(sandbox.Work, "src", "tracked.txt"));
        TouchWithoutChange(Path.Combine(linkedWorktree, "src", "tracked.txt"));
        return sandbox;
    }

    internal static void TouchWithoutChange(string file)
    {
        var content = File.ReadAllBytes(file);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-30));
        Assert.Equal(content, File.ReadAllBytes(file));
    }

    private static IEnumerable<string> IndexFiles(GitSandbox sandbox)
    {
        var gitDir = Path.Combine(sandbox.Work, ".git");
        yield return Path.Combine(gitDir, "index");
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(gitDir, "worktrees")))
        {
            yield return Path.Combine(dir, "index");
        }
    }

    private static Dictionary<string, (byte[] Bytes, DateTime Mtime)> CaptureIndexes(GitSandbox sandbox) =>
        IndexFiles(sandbox).ToDictionary(p => p, p => (File.ReadAllBytes(p), File.GetLastWriteTimeUtc(p)));

    [Fact]
    public async Task Full_snapshot_read_modifies_nothing_with_linked_worktree_and_stat_dirty_files()
    {
        using var sandbox = CreateBusyRepository(out _);
        var indexesBefore = CaptureIndexes(sandbox);
        Assert.Equal(2, indexesBefore.Count);
        var before = TreeFingerprint.Capture(sandbox.Root);

        var snapshot = await sandbox.ReadAsync();
        var evaluation = new StatusEvaluator(new Thresholds()).Evaluate(snapshot, DateTimeOffset.UtcNow);

        var after = TreeFingerprint.Capture(sandbox.Root);
        Assert.Empty(before.DiffAgainst(after));
        foreach (var (path, (bytes, mtime)) in indexesBefore)
        {
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(mtime, File.GetLastWriteTimeUtc(path));
        }

        // sanity: the read actually saw the state it was supposed to read
        Assert.Equal(2, snapshot.Worktrees.Value!.Count);
        Assert.True(snapshot.Branches.Value!.Count >= 4);
        Assert.Equal(StatusLevel.Atentie, evaluation.Axes[Axis.WorkingTree]);
    }

    [Fact]
    public async Task Repeated_reads_during_merge_conflict_modify_nothing()
    {
        using var sandbox = CreateBusyRepository(out _);
        sandbox.Git(sandbox.Work, "checkout", "-q", "-f", "main");
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "topic");
        sandbox.Commit(sandbox.Work, "README.md", "topic\n", "topic");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        sandbox.Commit(sandbox.Work, "README.md", "main\n", "main");
        GitSandbox.GitRaw(sandbox.Work, new(), "merge", "topic");
        TouchWithoutChange(Path.Combine(sandbox.Work, "src", "tracked.txt"));
        var before = TreeFingerprint.Capture(sandbox.Root);

        for (var i = 0; i < 3; i++)
        {
            await sandbox.ReadAsync();
        }

        Assert.Empty(before.DiffAgainst(TreeFingerprint.Capture(sandbox.Root)));
    }

    /// <summary>
    /// Control experiment: the same setup read with a plain <c>git status</c> (no protections)
    /// does rewrite the index. This proves the trap above is real and the protections are what prevent it.
    /// </summary>
    [Fact]
    public void Control_plain_git_status_rewrites_the_index_in_the_same_setup()
    {
        using var sandbox = CreateBusyRepository(out _);
        var index = Path.Combine(sandbox.Work, ".git", "index");
        var bytesBefore = File.ReadAllBytes(index);

        sandbox.Git(sandbox.Work, "status", "--porcelain=v2");

        Assert.NotEqual(bytesBefore, File.ReadAllBytes(index));
    }
}
