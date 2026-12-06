using System.ComponentModel;
using System.Globalization;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Git;
using DevMonitor.Core.Model;
using DevMonitor.Core.Parsing;

namespace DevMonitor.Core.Collection;

/// <summary>
/// Reads the local Git state of one repository. All git access goes through <see cref="GitRunner"/>;
/// everything else (operation markers, FETCH_HEAD age) is read-only file metadata.
/// </summary>
public sealed class LocalGitReader
{
    private readonly GitRunner _git;
    private readonly TimeProvider _time;
    private readonly int _maxParallelism;

    public LocalGitReader(GitRunner git, TimeProvider? time = null, int maxParallelism = 4)
    {
        _git = git;
        _time = time ?? TimeProvider.System;
        _maxParallelism = Math.Max(1, maxParallelism);
    }

    public async Task<LocalGitSnapshot> ReadAsync(RepositoryConfig repo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var at = _time.GetUtcNow();
        var root = PathUtil.Normalize(repo.Path);

        var rootError = await RootErrorAsync(root, cancellationToken).ConfigureAwait(false);
        if (rootError is not null)
        {
            return Unavailable(repo.Name, root, at, rootError);
        }

        var commonDir = await RunAsync(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"],
            r => PathUtil.Normalize(FirstLine(r.StdOut)), cancellationToken).ConfigureAwait(false);
        var worktrees = await ReadWorktreesAsync(root, repo.Lifecycle, cancellationToken).ConfigureAwait(false);
        var defaultBranch = await ReadDefaultBranchAsync(root, cancellationToken).ConfigureAwait(false);
        var branches = await ReadBranchesAsync(root, repo.Lifecycle, defaultBranch, cancellationToken).ConfigureAwait(false);
        var remoteBranches = await RunAsync(root, ["for-each-ref", ForEachRefParser.Format, "refs/remotes"],
            r => (IReadOnlyList<RemoteBranchSnapshot>)ForEachRefParser.Parse(r.StdOut)
                .Where(e => !e.RefName.EndsWith("/HEAD", StringComparison.Ordinal))
                .Select(e => new RemoteBranchSnapshot(e.ShortName, e.RefName, e.ObjectName, e.CommitterDate))
                .ToList(),
            cancellationToken).ConfigureAwait(false);
        var fetch = commonDir.TryGetValue(out var dir)
            ? ReadFetch(dir!)
            : Observed.Unavailable<FetchInfo>(commonDir.Error ?? "git dir necunoscut", Now());

        return new LocalGitSnapshot
        {
            Name = repo.Name,
            Path = root,
            ObservedAt = at,
            CommonGitDir = commonDir,
            DefaultBranch = defaultBranch,
            Fetch = fetch,
            Worktrees = worktrees,
            Branches = branches,
            RemoteBranches = remoteBranches,
        };
    }

    /// <summary>
    /// The newest <paramref name="count"/> commits reachable from local branches, remote-tracking branches and HEAD,
    /// children before parents (git log --topo-order). One extra commit is asked for to tell whether the window is complete.
    /// </summary>
    public async Task<Observed<CommitGraph>> ReadCommitGraphAsync(
        string repositoryPath, int count, CancellationToken cancellationToken = default)
    {
        count = Math.Clamp(count, 1, GitCommandPolicy.GraphMaxCountLimit - 1);
        var root = PathUtil.Normalize(repositoryPath);
        return await RunAsync(root,
            ["log", "--topo-order", GitCommandPolicy.GraphFormat, $"--max-count={count + 1}", "--branches", "--remotes", "HEAD"],
            r =>
            {
                var commits = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.TrimEnd('\r').Split('\0', 5))
                    .Where(f => f.Length == 5)
                    .Select(f => new GraphCommit(
                        f[0],
                        f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                        DateTimeOffset.Parse(f[2], CultureInfo.InvariantCulture, DateTimeStyles.None),
                        f[3],
                        f[4]))
                    .ToList();
                return new CommitGraph(commits.Take(count).ToList(), commits.Count > count);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Recent history of a ref (newest first), each commit tagged when no remote-tracking ref contains it.
    /// <paramref name="reference"/> is a full ref name (refs/heads/..., refs/remotes/...) or a commit SHA.
    /// </summary>
    public async Task<Observed<IReadOnlyList<CommitInfo>>> ReadRecentCommitsAsync(
        string repositoryPath, string reference, int count = 15, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        count = Math.Clamp(count, 1, GitCommandPolicy.MaxCountLimit);
        var root = PathUtil.Normalize(repositoryPath);
        var maxCount = $"--max-count={count}";

        var unpublished = await RunAsync(root, ["rev-list", maxCount, reference, "--not", "--remotes"],
            r => r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
        if (!unpublished.TryGetValue(out var unpublishedShas))
        {
            return Observed.Unavailable<IReadOnlyList<CommitInfo>>(unpublished.Error!, unpublished.ObservedAt);
        }

        return await RunAsync(root, ["log", GitCommandPolicy.RecentCommitsFormat, maxCount, reference],
            r => (IReadOnlyList<CommitInfo>)r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.TrimEnd('\r').Split('\0', 3))
                .Where(f => f.Length == 3)
                .Select(f => new CommitInfo(
                    f[0],
                    DateTimeOffset.Parse(f[1], CultureInfo.InvariantCulture, DateTimeStyles.None),
                    f[2],
                    unpublishedShas!.Contains(f[0])))
                .ToList(),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks a folder the user wants to add: it must be exactly a repository root (same rule as <see cref="ReadAsync"/>).
    /// Also reads remote.origin.url (config --get, read-only) to suggest owner/repo when it is a github.com URL.
    /// </summary>
    public async Task<RepositoryCandidate> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var root = PathUtil.Normalize(path);
        var rootError = await RootErrorAsync(root, cancellationToken).ConfigureAwait(false);
        if (rootError is not null)
        {
            return new RepositoryCandidate(root, rootError, null);
        }

        // exit code 1 = key not set
        var origin = await RunAsync(root, ["config", "--get", "remote.origin.url"], r => r.StdOut.Trim(),
            cancellationToken, allowedExitCodes: [0, 1]).ConfigureAwait(false);
        return new RepositoryCandidate(root, null, origin.TryGetValue(out var url) ? GitHubRemote.TryParse(url) : null);
    }

    /// <summary>Null when <paramref name="root"/> exists and is exactly a repository root; otherwise why not.</summary>
    private async Task<string?> RootErrorAsync(string root, CancellationToken ct)
    {
        if (!Directory.Exists(root))
        {
            return $"Directorul depozitului nu există: {root}";
        }

        // The configured path must be exactly a repository root; otherwise git would silently read a parent repository.
        var topLevel = await RunAsync(root, ["rev-parse", "--show-toplevel"],
            r => PathUtil.Normalize(FirstLine(r.StdOut)), ct).ConfigureAwait(false);
        if (!topLevel.TryGetValue(out var top))
        {
            return $"Calea configurată nu este rădăcina unui repository Git: {topLevel.Error}";
        }

        return PathUtil.SameDirectory(top!, root)
            ? null
            : $"Calea configurată nu este rădăcina unui repository Git (rădăcina găsită: {top})";
    }

    private static LocalGitSnapshot Unavailable(string name, string root, DateTimeOffset at, string error) => new()
    {
        Name = name,
        Path = root,
        ObservedAt = at,
        CommonGitDir = Observed.Unavailable<string>(error, at),
        DefaultBranch = Observed.Unavailable<string>(error, at),
        Fetch = Observed.Unavailable<FetchInfo>(error, at),
        Worktrees = Observed.Unavailable<IReadOnlyList<WorktreeSnapshot>>(error, at),
        Branches = Observed.Unavailable<IReadOnlyList<BranchSnapshot>>(error, at),
        RemoteBranches = Observed.Unavailable<IReadOnlyList<RemoteBranchSnapshot>>(error, at),
    };

    private async Task<Observed<IReadOnlyList<WorktreeSnapshot>>> ReadWorktreesAsync(
        string root, LifecycleConfig lifecycle, CancellationToken ct)
    {
        var list = await RunAsync(root, ["worktree", "list", "--porcelain", "-z"],
            r => WorktreePorcelainParser.Parse(r.StdOut), ct).ConfigureAwait(false);
        if (!list.TryGetValue(out var entries))
        {
            return Observed.Unavailable<IReadOnlyList<WorktreeSnapshot>>(list.Error!, list.ObservedAt);
        }

        var snapshots = await ForEachLimitedAsync(entries!.Select((e, i) => (Entry: e, IsMain: i == 0)).ToList(),
            item => ReadWorktreeAsync(item.Entry, item.IsMain, lifecycle, list.ObservedAt, ct)).ConfigureAwait(false);
        return Observed.FromLocalGit<IReadOnlyList<WorktreeSnapshot>>(snapshots, list.ObservedAt);
    }

    private async Task<WorktreeSnapshot> ReadWorktreeAsync(
        WorktreeEntry entry,
        bool isMain,
        LifecycleConfig lifecycle,
        DateTimeOffset listedAt,
        CancellationToken ct)
    {
        var path = PathUtil.Normalize(entry.Path);
        var exists = Directory.Exists(path);

        Observed<WorkingTreeStatus> status;
        Observed<OperationInProgress> operation;
        if (entry.IsBare)
        {
            status = Observed.Unavailable<WorkingTreeStatus>("Depozit bare: nu are arbore de lucru", Now());
            operation = Observed.Unavailable<OperationInProgress>("Depozit bare", Now());
        }
        else if (!exists)
        {
            status = Observed.Unavailable<WorkingTreeStatus>($"Directorul worktree-ului lipsește: {path}", Now());
            operation = Observed.Unavailable<OperationInProgress>($"Directorul worktree-ului lipsește: {path}", Now());
        }
        else
        {
            // git status may run clean filters (e.g. git-lfs) on stat-dirty files, and a filter can write.
            // If any tracked path uses a configured filter driver, the status is not read at all.
            var filtersInUse = await FindFiltersInUseAsync(path, ct).ConfigureAwait(false);
            if (!filtersInUse.TryGetValue(out var inUse))
            {
                status = Observed.Unavailable<WorkingTreeStatus>(
                    $"Nu se poate verifica dacă repository-ul folosește filtre Git, deci starea fișierelor nu se citește: {filtersInUse.Error}",
                    filtersInUse.ObservedAt);
            }
            else if (inUse!.Count > 0)
            {
                status = Observed.Unavailable<WorkingTreeStatus>(
                    $"Repository-ul folosește filtre Git ({string.Join(", ", inUse)}, de ex. LFS); starea fișierelor nu se citește ca să nu ruleze filtrele",
                    filtersInUse.ObservedAt);
            }
            else
            {
                status = await RunAsync(path, ["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all", "--ignore-submodules=dirty"],
                    r => StatusPorcelainV2Parser.Parse(r.StdOut), ct).ConfigureAwait(false);
            }

            var gitDir = await RunAsync(path, ["rev-parse", "--absolute-git-dir"],
                r => PathUtil.Normalize(FirstLine(r.StdOut)), ct).ConfigureAwait(false);
            operation = gitDir.TryGetValue(out var dir)
                ? Observed.FromLocalGit(DetectOperation(dir!), Now())
                : Observed.Unavailable<OperationInProgress>(gitDir.Error!, gitDir.ObservedAt);
        }

        var branch = entry.BranchRef is { } b && b.StartsWith("refs/heads/", StringComparison.Ordinal)
            ? b["refs/heads/".Length..]
            : entry.BranchRef;

        return new WorktreeSnapshot
        {
            Path = path,
            IsMain = isMain,
            Lifecycle = lifecycle.ForWorktree(path),
            DirectoryExists = Observed.FromLocalGit(exists, Now()),
            IsBare = Observed.FromLocalGit(entry.IsBare, listedAt),
            Head = Observed.FromLocalGit(entry.Head, listedAt),
            Branch = Observed.FromLocalGit(branch, listedAt),
            IsDetached = Observed.FromLocalGit(entry.IsDetached, listedAt),
            IsLocked = Observed.FromLocalGit(entry.IsLocked, listedAt),
            IsPrunable = Observed.FromLocalGit(entry.IsPrunable, listedAt),
            Status = status,
            Operation = operation,
        };
    }

    private static readonly System.Text.RegularExpressions.Regex SafeDriverName =
        new("^[A-Za-z0-9._-]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Configured filter drivers that have a clean or process command (the ones status could run).</summary>
    public static IReadOnlyList<string> ParseFilterDrivers(string configOutput)
    {
        var drivers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var raw in configOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var space = raw.IndexOf(' ', StringComparison.Ordinal);
            var key = space < 0 ? raw : raw[..space];
            var value = space < 0 ? string.Empty : raw[(space + 1)..].Trim();
            var lastDot = key.LastIndexOf('.');
            if (!key.StartsWith("filter.", StringComparison.Ordinal) || lastDot <= "filter.".Length || value.Length == 0)
            {
                continue;
            }

            var variable = key[(lastDot + 1)..];
            if (variable is "clean" or "process")
            {
                drivers.Add(key["filter.".Length..lastDot]);
            }
        }

        return drivers.ToList();
    }

    private async Task<Observed<IReadOnlyList<string>>> FindFiltersInUseAsync(
        string worktree, CancellationToken ct)
    {
        var filterDrivers = await RunAsync(worktree, ["config", "--get-regexp", @"^filter\."],
            r => ParseFilterDrivers(r.StdOut), ct, allowedExitCodes: [0, 1]).ConfigureAwait(false);
        if (!filterDrivers.TryGetValue(out var drivers))
        {
            return Observed.Unavailable<IReadOnlyList<string>>(filterDrivers.Error!, filterDrivers.ObservedAt);
        }

        var inUse = new List<string>();
        foreach (var driver in drivers!)
        {
            if (!SafeDriverName.IsMatch(driver))
            {
                return Observed.Unavailable<IReadOnlyList<string>>($"nume de filtru neobișnuit: '{driver}'", Now());
            }

            var tracked = await RunAsync(worktree, ["ls-files", "-z", "--", $":(attr:filter={driver})"],
                r => r.StdOut.Length > 0, ct).ConfigureAwait(false);
            if (!tracked.TryGetValue(out var any))
            {
                return Observed.Unavailable<IReadOnlyList<string>>(tracked.Error!, tracked.ObservedAt);
            }

            if (any)
            {
                inUse.Add(driver);
            }
        }

        return Observed.FromLocalGit<IReadOnlyList<string>>(inUse, Now());
    }

    /// <summary>Detects an operation in progress from marker files in the worktree's own git dir (read-only).</summary>
    public static OperationInProgress DetectOperation(string gitDir)
    {
        if (File.Exists(Path.Combine(gitDir, "REBASE_HEAD")) ||
            Directory.Exists(Path.Combine(gitDir, "rebase-merge")) ||
            Directory.Exists(Path.Combine(gitDir, "rebase-apply")))
        {
            return OperationInProgress.Rebase;
        }

        if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD")))
        {
            return OperationInProgress.Merge;
        }

        if (File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD")))
        {
            return OperationInProgress.CherryPick;
        }

        if (File.Exists(Path.Combine(gitDir, "REVERT_HEAD")))
        {
            return OperationInProgress.Revert;
        }

        return OperationInProgress.None;
    }

    private async Task<Observed<string>> ReadDefaultBranchAsync(string root, CancellationToken ct)
    {
        var originHead = await RunAsync(root, ["rev-parse", "--symbolic-full-name", "refs/remotes/origin/HEAD"],
            r => FirstLine(r.StdOut), ct).ConfigureAwait(false);
        if (originHead.TryGetValue(out var reference) && reference!.StartsWith("refs/remotes/", StringComparison.Ordinal))
        {
            return originHead!;
        }

        // origin/HEAD is not set: fall back to a conventional name, marked as inferred.
        foreach (var candidate in new[] { "refs/remotes/origin/main", "refs/remotes/origin/master" })
        {
            var verified = await RunAsync(root, ["rev-parse", "--verify", "--quiet", candidate], r => true, ct)
                .ConfigureAwait(false);
            if (verified.IsAvailable)
            {
                return Observed.Inferred(candidate, verified.ObservedAt);
            }
        }

        return Observed.Unavailable<string>("Ramura implicită a remote-ului origin nu poate fi determinată", Now());
    }

    private async Task<Observed<IReadOnlyList<BranchSnapshot>>> ReadBranchesAsync(
        string root, LifecycleConfig lifecycle, Observed<string> defaultBranch, CancellationToken ct)
    {
        var refs = await RunAsync(root, ["for-each-ref", ForEachRefParser.Format, "refs/heads"],
            r => ForEachRefParser.Parse(r.StdOut), ct).ConfigureAwait(false);
        if (!refs.TryGetValue(out var entries))
        {
            return Observed.Unavailable<IReadOnlyList<BranchSnapshot>>(refs.Error!, refs.ObservedAt);
        }

        // exit code 1 = no matching keys, which is a valid (empty) answer
        var branchConfig = await RunAsync(root, ["config", "--get-regexp", @"^branch\."],
            r => ParseBranchConfig(r.StdOut), ct, allowedExitCodes: [0, 1]).ConfigureAwait(false);

        var branches = await ForEachLimitedAsync(entries!.ToList(),
            e => ReadBranchAsync(root, e, lifecycle, defaultBranch, branchConfig, refs.ObservedAt, ct)).ConfigureAwait(false);
        return Observed.FromLocalGit<IReadOnlyList<BranchSnapshot>>(branches, refs.ObservedAt);
    }

    private async Task<BranchSnapshot> ReadBranchAsync(
        string root,
        RefEntry entry,
        LifecycleConfig lifecycle,
        Observed<string> defaultBranch,
        Observed<Dictionary<string, BranchConfig>> branchConfig,
        DateTimeOffset listedAt,
        CancellationToken ct)
    {
        var name = entry.ShortName;
        var refName = entry.RefName;

        Observed<UpstreamInfo?> upstream;
        if (entry.UpstreamRef is null)
        {
            upstream = Observed.FromLocalGit<UpstreamInfo?>(null, listedAt);
        }
        else if (branchConfig.TryGetValue(out var config))
        {
            var own = config!.TryGetValue(name, out var bc) &&
                bc.Remote is not null && bc.Remote != "." &&
                string.Equals(bc.Merge, refName, StringComparison.Ordinal);
            upstream = Observed.FromLocalGit<UpstreamInfo?>(
                new UpstreamInfo(entry.UpstreamRef, entry.UpstreamShort ?? entry.UpstreamRef, entry.UpstreamGone, !own),
                listedAt);
        }
        else
        {
            upstream = Observed.Unavailable<UpstreamInfo?>(branchConfig.Error!, branchConfig.ObservedAt);
        }

        Observed<AheadBehind?> vsUpstream;
        if (!upstream.TryGetValue(out var up))
        {
            vsUpstream = Observed.Unavailable<AheadBehind?>(upstream.Error!, upstream.ObservedAt);
        }
        else if (up is null || up.IsGone)
        {
            vsUpstream = Observed.FromLocalGit<AheadBehind?>(null, listedAt);
        }
        else
        {
            vsUpstream = await LeftRightAsync(root, refName, up.RefName, ct).ConfigureAwait(false);
        }

        var unpublished = await RunAsync(root, ["rev-list", "--count", refName, "--not", "--remotes"],
            r => ParseInt(FirstLine(r.StdOut)), ct).ConfigureAwait(false);

        Observed<DateTimeOffset?> oldestUnpublished;
        if (!unpublished.TryGetValue(out var count))
        {
            oldestUnpublished = Observed.Unavailable<DateTimeOffset?>(unpublished.Error!, unpublished.ObservedAt);
        }
        else if (count == 0)
        {
            oldestUnpublished = Observed.FromLocalGit<DateTimeOffset?>(null, unpublished.ObservedAt);
        }
        else
        {
            oldestUnpublished = await RunAsync(root, ["log", GitCommandPolicy.LogDateFormat, refName, "--not", "--remotes"],
                r => (DateTimeOffset?)ParseOldestDate(r.StdOut), ct).ConfigureAwait(false);
        }

        Observed<AheadBehind?> vsDefault = defaultBranch.TryGetValue(out var defaultRef)
            ? await LeftRightAsync(root, refName, defaultRef!, ct).ConfigureAwait(false)
            : Observed.Unavailable<AheadBehind?>(defaultBranch.Error!, defaultBranch.ObservedAt);

        return new BranchSnapshot
        {
            Name = name,
            Lifecycle = lifecycle.ForBranch(name),
            Head = Observed.FromLocalGit(entry.ObjectName, listedAt),
            LastCommitDate = Observed.FromLocalGit(entry.CommitterDate, listedAt),
            Upstream = upstream,
            VsUpstream = vsUpstream,
            UnpublishedCount = unpublished,
            OldestUnpublishedCommitDate = oldestUnpublished,
            VsDefaultBranch = vsDefault,
            CheckedOutIn = Observed.FromLocalGit(entry.WorktreePath is null ? null : PathUtil.Normalize(entry.WorktreePath), listedAt),
        };
    }

    private Task<Observed<AheadBehind?>> LeftRightAsync(string root, string left, string right, CancellationToken ct) =>
        RunAsync(root, ["rev-list", "--left-right", "--count", $"{left}...{right}"], r =>
        {
            var parts = FirstLine(r.StdOut).Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                throw new FormatException($"Unexpected rev-list --left-right output: '{r.StdOut.Trim()}'.");
            }

            return (AheadBehind?)new AheadBehind(ParseInt(parts[0]), ParseInt(parts[1]));
        }, ct);

    private Observed<FetchInfo> ReadFetch(string commonDir)
    {
        try
        {
            // FETCH_HEAD is per worktree: the newest one across the repository counts.
            var candidates = new List<string> { Path.Combine(commonDir, "FETCH_HEAD") };
            var worktreesDir = Path.Combine(commonDir, "worktrees");
            if (Directory.Exists(worktreesDir))
            {
                candidates.AddRange(Directory.EnumerateDirectories(worktreesDir).Select(d => Path.Combine(d, "FETCH_HEAD")));
            }

            DateTimeOffset? newest = null;
            foreach (var file in candidates.Where(File.Exists))
            {
                var time = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                if (newest is null || time > newest)
                {
                    newest = time;
                }
            }

            return Observed.FromLocalGit(new FetchInfo(newest), Now());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Observed.Unavailable<FetchInfo>(ex.Message, Now());
        }
    }

    private async Task<Observed<T>> RunAsync<T>(
        string workingDirectory,
        IReadOnlyList<string> args,
        Func<GitResult, T> parse,
        CancellationToken ct,
        int[]? allowedExitCodes = null)
    {
        try
        {
            var result = await _git.RunAsync(workingDirectory, args, ct).ConfigureAwait(false);
            var at = Now();
            if (!(allowedExitCodes ?? [0]).Contains(result.ExitCode))
            {
                var message = result.StdErr.Trim();
                return Observed.Unavailable<T>(
                    $"git {args[0]} a eșuat (cod {result.ExitCode}){(message.Length > 0 ? ": " + message : string.Empty)}", at);
            }

            return Observed.FromLocalGit(parse(result), at);
        }
        catch (Exception ex) when (ex is TimeoutException or FormatException or IOException or Win32Exception)
        {
            return Observed.Unavailable<T>(ex.Message, Now());
        }
    }

    private async Task<IReadOnlyList<TResult>> ForEachLimitedAsync<TItem, TResult>(
        IReadOnlyList<TItem> items, Func<TItem, Task<TResult>> work)
    {
        using var gate = new SemaphoreSlim(_maxParallelism);
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await work(item).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private DateTimeOffset Now() => _time.GetUtcNow();

    private static string FirstLine(string output)
    {
        var line = output.Split('\n')[0].Trim();
        return line.Length > 0 ? line : throw new FormatException("git returned empty output.");
    }

    private static int ParseInt(string value) => int.Parse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseOldestDate(string output)
    {
        // log lists newest first; take the minimum to be robust against clock skew between commits
        var dates = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => DateTimeOffset.Parse(l, CultureInfo.InvariantCulture, DateTimeStyles.None))
            .ToList();
        return dates.Count > 0 ? dates.Min() : throw new FormatException("No unpublished commit dates returned.");
    }

    private sealed record BranchConfig(string? Remote, string? Merge);

    private static Dictionary<string, BranchConfig> ParseBranchConfig(string output)
    {
        var result = new Dictionary<string, BranchConfig>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var space = raw.IndexOf(' ', StringComparison.Ordinal);
            if (space < 0)
            {
                continue;
            }

            var key = raw[..space];
            var value = raw[(space + 1)..];
            var lastDot = key.LastIndexOf('.');
            if (!key.StartsWith("branch.", StringComparison.Ordinal) || lastDot <= "branch.".Length)
            {
                continue;
            }

            var branch = key["branch.".Length..lastDot];
            var variable = key[(lastDot + 1)..];
            result.TryGetValue(branch, out var existing);
            existing ??= new BranchConfig(null, null);
            result[branch] = variable switch
            {
                "remote" => existing with { Remote = value },
                "merge" => existing with { Merge = value },
                _ => existing,
            };
        }

        return result;
    }
}
