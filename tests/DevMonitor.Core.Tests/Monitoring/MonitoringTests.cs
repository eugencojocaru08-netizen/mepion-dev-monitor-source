using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Git;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;
using DevMonitor.Core.Tests.Infrastructure;

namespace DevMonitor.Core.Tests.Monitoring;

public class SnapshotCacheTests
{
    [Fact]
    public async Task Local_snapshot_round_trips_with_values_and_unavailable_reasons()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var wt = Path.Combine(sandbox.Root, "wt-gone");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "wt-gone-branch", wt);
        Directory.Delete(wt, recursive: true);
        GitSandbox.WriteFile(sandbox.Work, "README.md", "changed\n");
        var repo = new RepositoryConfig { Name = "t", Path = sandbox.Work };
        var original = await new LocalGitReader(new GitRunner()).ReadAsync(repo);
        using var cacheDir = GitSandbox.Create();
        var cache = new SnapshotCache(cacheDir.Root);

        await cache.SaveLocalAsync(repo, original);
        var loaded = await cache.LoadLocalAsync(repo);

        Assert.NotNull(loaded);
        Assert.Equal(original.ObservedAt, loaded.ObservedAt);
        Assert.Equal(original.Worktrees.Value!.Count, loaded.Worktrees.Value!.Count);
        var main = loaded.Worktrees.Value.Single(w => w.IsMain);
        Assert.Equal(1, main.Status.Value!.Modified);
        Assert.Equal(DataSource.LocalGit, main.Status.Source);
        var missing = loaded.Worktrees.Value.Single(w => !w.IsMain);
        Assert.False(missing.Status.IsAvailable);
        Assert.Equal(original.Worktrees.Value.Single(w => !w.IsMain).Status.Error, missing.Status.Error);
        Assert.Throws<InvalidOperationException>(() => missing.Status.Value);
        Assert.Equal(original.Branches.Value!.Select(b => b.Name), loaded.Branches.Value!.Select(b => b.Name));
        Assert.Equal(original.Branches.Value![0].VsUpstream.Value, loaded.Branches.Value![0].VsUpstream.Value);
        Assert.Equal(original.Fetch.Value!.LastFetch, loaded.Fetch.Value!.LastFetch);

        var evaluator = new StatusEvaluator(new Thresholds());
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(evaluator.Evaluate(original, now).Axes, evaluator.Evaluate(loaded, now).Axes);
    }

    [Fact]
    public async Task Unavailable_values_serialize_as_null_value_with_error()
    {
        using var cacheDir = GitSandbox.Create();
        var cache = new SnapshotCache(cacheDir.Root);
        var repo = new RepositoryConfig { Name = "x", Path = Path.Combine(cacheDir.Root, "nope") };
        var snapshot = await new LocalGitReader(new GitRunner()).ReadAsync(repo);

        await cache.SaveAsync("probe", repo, snapshot.Branches);
        var json = await File.ReadAllTextAsync(Directory.GetFiles(cacheDir.Root).Single());

        Assert.Contains("\"value\":null", json, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"Unavailable\"", json, StringComparison.Ordinal);
        Assert.Contains("\"error\":", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Damaged_or_missing_cache_is_ignored()
    {
        using var cacheDir = GitSandbox.Create();
        var cache = new SnapshotCache(cacheDir.Root);
        var repo = new RepositoryConfig { Name = "r", Path = @"C:\somewhere" };

        Assert.Null(await cache.LoadLocalAsync(repo));
        await cache.SaveAsync("local", repo, new { broken = true });
        File.WriteAllText(Directory.GetFiles(cacheDir.Root).Single(), "{ not json");

        Assert.Null(await cache.LoadLocalAsync(repo));
    }

    [Fact]
    public async Task Repositories_with_the_same_name_but_different_paths_do_not_share_a_file()
    {
        using var cacheDir = GitSandbox.Create();
        var cache = new SnapshotCache(cacheDir.Root);

        await cache.SaveAsync("local", new RepositoryConfig { Name = "same", Path = @"C:\a" }, new { n = 1 });
        await cache.SaveAsync("local", new RepositoryConfig { Name = "same", Path = @"C:\b" }, new { n = 2 });

        Assert.Equal(2, Directory.GetFiles(cacheDir.Root).Length);
    }
}

public class MonitorServiceTests
{
    [Fact]
    public async Task Refresh_reads_live_and_saves_cache_then_cache_loads_marked()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        using var cacheDir = GitSandbox.Create();
        var config = States.Config(("t", sandbox.Work), ("missing", Path.Combine(sandbox.Root, "nope")));
        var service = new MonitorService(config, new LocalGitReader(new GitRunner()), new SnapshotCache(cacheDir.Root));

        Assert.Empty(await service.LoadCachedAsync());
        var live = await service.RefreshAsync();
        var cached = await service.LoadCachedAsync();

        Assert.Equal(2, live.Count);
        Assert.All(live, s => Assert.False(s.FromCache));
        var single = Assert.Single(cached); // the unreadable repository is not cached
        Assert.True(single.FromCache);
        Assert.Equal("t", single.Config.Name);
        Assert.Equal(StatusLevel.Ok, single.Evaluation.Overall);
    }

    [Fact]
    public async Task Recent_commits_mark_unpublished_ones()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Commit(sandbox.Work, "a.txt", "a", "local only");
        var service = new MonitorService(States.Config(("t", sandbox.Work)), new LocalGitReader(new GitRunner()));

        var commits = await service.ReadRecentCommitsAsync(service.Config.Repositories[0], "refs/heads/main", 10);

        Assert.Equal(DataSource.LocalGit, commits.Source);
        Assert.Equal(2, commits.Value!.Count);
        Assert.Equal("local only", commits.Value[0].Subject);
        Assert.True(commits.Value[0].IsUnpublished);
        Assert.Equal("initial", commits.Value[1].Subject);
        Assert.False(commits.Value[1].IsUnpublished);
        Assert.Equal(40, commits.Value[0].Sha.Length);
    }

    [Fact]
    public async Task Recent_commits_for_an_unknown_ref_are_unavailable_not_empty()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var reader = new LocalGitReader(new GitRunner());

        var commits = await reader.ReadRecentCommitsAsync(sandbox.Work, "refs/heads/does-not-exist", 5);

        Assert.False(commits.IsAvailable);
        Assert.NotNull(commits.Error);
    }

    [Fact]
    public async Task Remote_tracking_refs_are_listed_without_symbolic_head()
    {
        using var sandbox = GitSandbox.CreateWithRemote();

        var snapshot = await sandbox.ReadAsync();

        var remote = Assert.Single(snapshot.RemoteBranches.Value!);
        Assert.Equal("origin/main", remote.Name);
        Assert.Equal("refs/remotes/origin/main", remote.RefName);
    }
}

public class AttentionBuilderTests
{
    [Fact]
    public async Task Same_cause_branches_are_grouped_from_the_threshold_and_problems_stay_individual()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        foreach (var name in new[] { "a", "b", "c" })
        {
            sandbox.Git(sandbox.Work, "branch", "no-up-" + name);
        }

        sandbox.Git(sandbox.Work, "branch", "--track", "tracks-1", "origin/main");
        sandbox.Git(sandbox.Work, "branch", "--track", "tracks-2", "origin/main");
        GitSandbox.WriteFile(sandbox.Work, "README.md", "dirty\n");
        var state = (await States.ReadAsync(States.Config(("t", sandbox.Work)))).Single();

        var items = AttentionBuilder.Build([state.Assessment], new Thresholds());

        var group = Assert.Single(items, i => i.IsGroup);
        Assert.Equal("3 branch-uri locale fără upstream", group.Title);
        Assert.Equal(["no-up-a", "no-up-b", "no-up-c"], group.Members.Order());
        Assert.Equal(2, items.Count(i => !i.IsGroup && i.Kind == EntityKind.LocalBranch)); // 2 < threshold: individual
        Assert.Contains(items, i => i.Kind == EntityKind.Worktree && i.Level == StatusLevel.Atentie);
    }

    [Fact]
    public async Task Items_are_sorted_by_severity_then_entity_kind()
    {
        using var sandbox = GitSandbox.CreateLocalOnly();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "topic");
        sandbox.Commit(sandbox.Work, "README.md", "topic\n", "topic");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        sandbox.Commit(sandbox.Work, "README.md", "main\n", "main");
        GitSandbox.GitRaw(sandbox.Work, new(), "merge", "topic");
        var state = (await States.ReadAsync(States.Config(("t", sandbox.Work)))).Single();

        var items = AttentionBuilder.Build([state.Assessment], new Thresholds());

        Assert.Equal(StatusLevel.Problema, items[0].Level);
        Assert.Equal(EntityKind.Worktree, items[0].Kind);
        Assert.True(items.Zip(items.Skip(1)).All(p => p.First.Level >= p.Second.Level));
    }

    [Fact]
    public async Task Counters_count_entities_by_their_worst_axis()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "no-upstream");
        sandbox.Commit(sandbox.Work, "a.txt", "a", "unpublished on main");
        var state = (await States.ReadAsync(States.Config(("t", sandbox.Work)))).Single();

        var counters = AttentionBuilder.Count([state.Assessment]);

        Assert.Equal(0, counters.Problems);
        Assert.Equal(2, counters.Attention); // main (ahead + unpublished) and no-upstream
        Assert.Equal(0, counters.Unknown);
        Assert.Equal(1, counters.WorktreesOk);
        Assert.Equal(1, counters.WorktreesTotal);
    }

    [Fact]
    public async Task Unreadable_repository_counts_as_unknown()
    {
        using var sandbox = GitSandbox.Create();
        var state = (await States.ReadAsync(States.Config(("x", Path.Combine(sandbox.Root, "nope"))))).Single();

        var counters = AttentionBuilder.Count([state.Assessment]);
        var items = AttentionBuilder.Build([state.Assessment], new Thresholds());

        Assert.True(counters.Unknown >= 2);
        Assert.All(items, i => Assert.Equal(StatusLevel.Necunoscut, i.Level));
    }
}

public class AppPathsTests
{
    [Fact]
    public void Config_lookup_prefers_argument_then_exe_folder_then_appdata()
    {
        using var sandbox = GitSandbox.Create();
        var exeDir = Directory.CreateDirectory(Path.Combine(sandbox.Root, "exe")).FullName;
        var roaming = Directory.CreateDirectory(Path.Combine(sandbox.Root, "roaming")).FullName;
        var explicitFile = Path.Combine(sandbox.Root, "explicit.json");

        Assert.Null(AppPaths.FindConfig([], exeDir, roaming).Found);

        File.WriteAllText(Path.Combine(roaming, "monitor.json"), "{}");
        Assert.Equal(Path.Combine(roaming, "monitor.json"), AppPaths.FindConfig([], exeDir, roaming).Found);

        File.WriteAllText(Path.Combine(exeDir, "monitor.json"), "{}");
        Assert.Equal(Path.Combine(exeDir, "monitor.json"), AppPaths.FindConfig([], exeDir, roaming).Found);

        File.WriteAllText(explicitFile, "{}");
        var (found, candidates, explicitlySelected) = AppPaths.FindConfig(["--config", explicitFile], exeDir, roaming);
        Assert.True(explicitlySelected);
        Assert.Throws<ArgumentException>(() => AppPaths.FindConfig(["--config"], exeDir, roaming));
        Assert.False(AppPaths.FindConfig(["--select", "--config"], exeDir, roaming).Explicit);
        Assert.False(AppPaths.FindConfig(["--SELECT", "--config", explicitFile], exeDir, roaming).Explicit);
        Assert.Equal(explicitFile, found);
        Assert.Equal(new[] { explicitFile }, candidates);
        var missing = Path.Combine(sandbox.Root, "missing.json");
        Assert.Equal(missing, AppPaths.FindConfig(["--config", missing], exeDir, roaming).Found);
    }
}
