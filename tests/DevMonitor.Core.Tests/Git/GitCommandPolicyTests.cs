using DevMonitor.Core.Git;

namespace DevMonitor.Core.Tests.Git;

public class GitCommandPolicyTests
{
    // A non-existent executable: if validation ever let a command through, Process.Start would fail
    // with a different exception and ProcessesStarted would be non-zero.
    private const string NonExistentGit = @"Z:\devmonitor-does-not-exist\git.exe";

    public static TheoryData<string[]> ForbiddenCommands => new()
    {
        new[] { "fetch" },
        new[] { "fetch", "--all" },
        new[] { "pull" },
        new[] { "push", "origin", "main" },
        new[] { "checkout", "main" },
        new[] { "switch", "main" },
        new[] { "reset", "--hard" },
        new[] { "clean", "-fdx" },
        new[] { "stash" },
        new[] { "stash", "list" },
        new[] { "commit", "-m", "x" },
        new[] { "gc" },
        new[] { "maintenance", "run" },
        new[] { "worktree", "add", "../x" },
        new[] { "worktree", "prune" },
        new[] { "worktree", "list", "--porcelain", "--expire=now" },
        new[] { "config", "--add", "a.b", "c" },
        new[] { "config", "--unset", "a.b" },
        new[] { "config", "a.b", "c" },
        new[] { "config", "--get", "a.b", "--global" },
        new[] { "update-ref", "refs/heads/x", "HEAD" },
        new[] { "branch", "-D", "x" },
        new[] { "remote", "prune", "origin" },
        new[] { "update-index", "--refresh" },
        new[] { "-c", "core.fsmonitor=true", "status", "--porcelain=v2" },
        new[] { "-c", "alias.status=!rm -rf .", "status", "--porcelain=v2" },
        new[] { "-C", "..", "status", "--porcelain=v2" },
        new[] { "--git-dir=../other/.git", "status", "--porcelain=v2" },
        new[] { "--work-tree=..", "status", "--porcelain=v2" },
        new[] { "--exec-path=C:\\evil", "status", "--porcelain=v2" },
        new[] { "rev-parse", "--git-dir" },
        new[] { "status", "--porcelain=v2", "-c", "x=y" },
        new[] { "status" },
        new[] { "status", "--porcelain=v2", "src" },
        new[] { "log", "--output=C:\\x.txt" },
        new[] { "log", "-p" },
        new[] { "log", "--ext-diff" },
        new[] { "log", "--exec-path=x" },
        new[] { "rev-list", "--all", "--objects" },
        new[] { "for-each-ref", "--format=%(refname)", "--exclude=x" },
        new[] { "for-each-ref", "--format=%(refname)", "HEAD" },
        new[] { "for-each-ref", "--format=%(refname)", "refs/heads" },
        new[] { "for-each-ref", "--format=%(signature)", "refs/heads" },
        new[] { "for-each-ref", Core.Parsing.ForEachRefParser.Format, "--sort=refname", "refs/heads" },
        new[] { "log", "--format=%H" },
        new[] { "log", "--format=%G?" },
        new[] { "log", "--format=%GS" },
        new[] { "log", "--format=%GK" },
        new[] { "log", "--format=%cI%G?" },
        new[] { "log", "--pretty=format:%GS" },
        new[] { "log", "--show-signature", "--format=%cI" },
        new[] { "log", "--max-count=0" },
        new[] { "log", "--max-count=101" },
        new[] { "log", "--max-count=-1" },
        new[] { "rev-list", "--max-count=1000", "HEAD" },
        new[] { "log", "--format=%H%x00%cI%x00%s%x00%GS" },
        new[] { "--version", "--build-options" },
        new[] { "ls-files" },
        new[] { "ls-files", "-z", "--", "src" },
        new[] { "ls-files", "-z", "--", ":(attr:filter=lfs) extra" },
        new[] { "ls-files", "-z", "--", ":(attr:filter=$(x))" },
        new[] { "ls-files", "-z", "--others", ":(attr:filter=lfs)" },
        new[] { "status", "--porcelain=v2", "x\0y" },
        new[] { "rev-parse", "HEAD\n--git-dir" },
        Array.Empty<string>(),
    };

    public static TheoryData<string[]> AllowedCommands => new()
    {
        new[] { "rev-parse", "--path-format=absolute", "--git-common-dir" },
        new[] { "rev-parse", "--absolute-git-dir" },
        new[] { "rev-parse", "--symbolic-full-name", "refs/remotes/origin/HEAD" },
        new[] { "rev-parse", "--verify", "--quiet", "refs/remotes/origin/main" },
        new[] { "for-each-ref", Core.Parsing.ForEachRefParser.Format, "refs/heads" },
        new[] { "worktree", "list", "--porcelain" },
        new[] { "worktree", "list", "--porcelain", "-z" },
        new[] { "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all" },
        new[] { "rev-list", "--count", "refs/heads/x", "--not", "--remotes" },
        new[] { "rev-list", "--left-right", "--count", "refs/heads/x...refs/remotes/origin/main" },
        new[] { "log", "--format=%cI", "refs/heads/x", "--not", "--remotes" },
        new[] { "log", "-1", "--format=%cI" },
        new[] { "--version" },
        new[] { "log", "--format=%H%x00%cI%x00%s", "--max-count=15", "refs/heads/main" },
        new[] { "rev-list", "--max-count=100", "refs/heads/main", "--not", "--remotes" },
        new[] { "ls-files", "-z", "--", ":(attr:filter=lfs)" },
        new[] { "ls-files", "-z", "--", ":(attr:filter=my.driver-1)" },
        new[] { "config", "--get", "remote.origin.url" },
        new[] { "config", "--get-regexp", @"^branch\." },
    };

    [Theory]
    [MemberData(nameof(ForbiddenCommands))]
    public async Task Forbidden_commands_are_rejected_before_any_process_starts(string[] args)
    {
        var runner = new GitRunner(NonExistentGit);

        await Assert.ThrowsAsync<GitCommandRejectedException>(() => runner.RunAsync(Path.GetTempPath(), args));

        Assert.Equal(0, runner.ProcessesStarted);
    }

    [Theory]
    [MemberData(nameof(ForbiddenCommands))]
    public void Forbidden_commands_fail_validation(string[] args)
    {
        Assert.Throws<GitCommandRejectedException>(() => GitCommandPolicy.Validate(args));
    }

    [Theory]
    [MemberData(nameof(AllowedCommands))]
    public void Allowed_read_only_commands_pass_validation(string[] args)
    {
        GitCommandPolicy.Validate(args);
    }

    [Fact]
    public void Start_info_prepends_safety_options_and_sets_environment()
    {
        var psi = GitRunner.CreateStartInfo(new GitRunner().GitExecutable, Path.GetTempPath(), ["status", "--porcelain=v2"]);

        var expectedPrefix = new[]
        {
            "--no-optional-locks", "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false",
        };
        Assert.Equal(expectedPrefix, psi.ArgumentList.Take(expectedPrefix.Length));
        Assert.Equal(["status", "--porcelain=v2"], psi.ArgumentList.TakeLast(2));
        Assert.False(psi.UseShellExecute);
        Assert.Equal("0", psi.Environment["GIT_OPTIONAL_LOCKS"]);
        Assert.Equal("0", psi.Environment["GIT_TERMINAL_PROMPT"]);
        Assert.Equal("1", psi.Environment["GIT_NO_LAZY_FETCH"]);
        Assert.Equal("", psi.Environment["GIT_ALLOW_PROTOCOL"]);
        Assert.DoesNotContain(psi.Environment.Keys, k =>
            k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) &&
            k is not "GIT_OPTIONAL_LOCKS" and not "GIT_TERMINAL_PROMPT" and not "GIT_PAGER" and not "GIT_NO_LAZY_FETCH" and not "GIT_ALLOW_PROTOCOL");
    }

    [Fact]
    public async Task Allowed_command_runs_and_counts_one_process()
    {
        var runner = new GitRunner();

        var result = await runner.RunAsync(Path.GetTempPath(), ["rev-parse", "--is-inside-work-tree"]);

        Assert.Equal(1, runner.ProcessesStarted);
        Assert.NotNull(result.StdErr);
    }

    [Fact]
    public async Task Cancellation_is_honoured()
    {
        var runner = new GitRunner();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => runner.RunAsync(Path.GetTempPath(), ["rev-parse", "--is-inside-work-tree"], cts.Token));
    }
}
