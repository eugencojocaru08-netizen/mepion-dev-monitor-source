using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Git;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;
using DevMonitor.Core.Tests.Infrastructure;
using static DevMonitor.Core.Tests.GitHub.GitHubFixtures;

namespace DevMonitor.Core.Tests.GitHub;

public class GhCommandPolicyTests
{
    private static readonly string[] Allowed = [Repo];

    public static TheoryData<string[]> ForbiddenCommands => new()
    {
        new[] { "pr", "list" },
        new[] { "pr", "merge", "1" },
        new[] { "issue", "create" },
        new[] { "repo", "clone", Repo },
        new[] { "auth", "login" },
        new[] { "auth", "token" },
        new[] { "auth", "status", "--show-token" },
        new[] { "--version", "x" },
        new[] { "api" },
        new[] { "api", $"repos/{Repo}/pulls", "-X", "POST" },
        new[] { "api", "-X", "GET", $"repos/{Repo}/pulls" },
        new[] { "api", $"repos/{Repo}/pulls", "--method", "GET" },
        new[] { "api", $"repos/{Repo}/issues", "-f", "title=x" },
        new[] { "api", $"repos/{Repo}/issues", "-F", "title=x" },
        new[] { "api", $"repos/{Repo}/issues", "--field", "title=x" },
        new[] { "api", $"repos/{Repo}/issues", "--raw-field", "title=x" },
        new[] { "api", $"repos/{Repo}/issues", "--input", "body.json" },
        new[] { "api", $"repos/{Repo}/pulls", "--hostname", "evil.example" },
        new[] { "api", $"repos/{Repo}/pulls", "--paginate" },
        new[] { "api", "graphql" },
        new[] { "api", "user" },
        new[] { "api", "repos/other/repo/pulls" },
        new[] { "api", $"repos/{Repo}/git/refs" },
        new[] { "api", $"repos/{Repo}/pulls/1/merge" },
        new[] { "api", $"repos/{Repo}/contents/README.md" },
        new[] { "api", $"repos/{Repo}/branches/feature%2Flocal-only" },
        new[] { "api", $"repos/{Repo}/pulls?head=octo-org:feature/local" },
        new[] { "api", $"repos/{Repo}/pulls?state=open&state=closed" },
        new[] { "api", $"repos/{Repo}/pulls?per_page=10000" },
        new[] { "api", $"repos/{Repo}/commits/main/check-runs" },
        new[] { "api", $"repos/{Repo}/commits/{HeadA}/statuses" },
        new[] { "api", $"repos/{Repo}/compare/main...feature/local" },
        new[] { "api", $"repos/{Repo}/compare/../../user...{HeadA}" },
        new[] { "api", $"repos/{Repo}/../../user" },
        new[] { "api", $"repos/{Repo}/pulls?state=open open" },
        new[] { "api", $"repos/{Repo}/pulls\n-X" },
        Array.Empty<string>(),
    };

    public static TheoryData<string[]> AllowedCommands => new()
    {
        new[] { "--version" },
        new[] { "auth", "status" },
        new[] { "api", $"repos/{Repo}/pulls?state=open&per_page=100" },
        new[] { "api", $"repos/{Repo}/pulls?state=closed&per_page=20&sort=updated&direction=desc" },
        new[] { "api", $"repos/{Repo}/issues?state=open&per_page=100" },
        new[] { "api", $"repos/{Repo}/pulls/12/reviews?per_page=100" },
        new[] { "api", $"repos/{Repo}/commits/{HeadA}/check-runs?per_page=100" },
        new[] { "api", $"repos/{Repo}/commits/{HeadA}/status" },
        new[] { "api", $"repos/{Repo}/compare/main...{HeadA}" },
        new[] { "api", $"repos/{Repo}/compare/feature/base-branch...{HeadA}" },
        new[] { "api", "repos/OCTO-ORG/Demo/pulls" },
    };

    [Theory]
    [MemberData(nameof(ForbiddenCommands))]
    public async Task Forbidden_commands_are_rejected_before_any_process_starts(string[] args)
    {
        var runner = new GhRunner(@"Z:\devmonitor-does-not-exist\gh.exe", Allowed);

        await Assert.ThrowsAsync<GhCommandRejectedException>(() => runner.RunAsync(args));

        Assert.Equal(0, runner.ProcessesStarted);
    }

    [Theory]
    [MemberData(nameof(AllowedCommands))]
    public void Allowed_read_commands_pass(string[] args) => GhCommandPolicy.Validate(args, Allowed);

    [Fact]
    public void Runner_requires_an_absolute_executable() =>
        Assert.Throws<ArgumentException>(() => new GhRunner("gh.exe", Allowed));

    [Fact]
    public void Start_info_disables_prompts_fixes_host_and_never_runs_inside_a_repository()
    {
        var psi = GhRunner.CreateStartInfo(@"C:\tools\gh.exe", ["api", $"repos/{Repo}/pulls"], Allowed);

        Assert.False(psi.UseShellExecute);
        Assert.Equal(Path.GetTempPath(), psi.WorkingDirectory);
        Assert.Equal("1", psi.Environment["GH_PROMPT_DISABLED"]);
        Assert.False(psi.Environment.ContainsKey("GH_HOST"));
        Assert.False(psi.Environment.ContainsKey("GH_REPO"));
        Assert.Equal(["api", $"repos/{Repo}/pulls"], psi.ArgumentList);
    }
}

public class GitHubJsonParserTests
{
    [Fact]
    public void Pull_requests_map_state_draft_merge_and_head_repository()
    {
        var open = GitHubJsonParser.ParsePullRequests(OpenPulls);
        var closed = GitHubJsonParser.ParsePullRequests(ClosedPulls);

        Assert.Equal([12, 13, 14], open.Select(p => p.Number));
        Assert.All(open, p => Assert.Equal(PullRequestState.Open, p.State));
        Assert.False(open[0].IsDraft);
        Assert.True(open[1].IsDraft);
        Assert.Equal("feature/ready", open[0].HeadRef);
        Assert.Equal(HeadA, open[0].HeadSha);
        Assert.Equal("main", open[0].BaseRef);
        Assert.Equal("someone/demo-fork", open[2].HeadRepository);
        Assert.Equal("https://github.com/octo-org/demo/pull/12", open[0].Url);

        Assert.Equal(PullRequestState.Merged, closed[0].State);
        Assert.Equal(PullRequestState.Closed, closed[1].State);
        Assert.Null(closed[2].HeadRepository);
    }

    [Fact]
    public void Issues_skip_pull_requests_and_keep_labels_and_assignees()
    {
        var issues = GitHubJsonParser.ParseIssues(Issues);

        Assert.Equal([21, 22], issues.Select(i => i.Number));
        Assert.Equal(["bug", "p1"], issues[0].Labels);
        Assert.Equal(["dev"], issues[0].Assignees);
        Assert.Empty(issues[1].Labels);
    }

    [Theory]
    [InlineData(ReviewsChangesRequested, ReviewState.ChangesRequested)]
    [InlineData(ReviewsApprovedAfterDismissal, ReviewState.Approved)]
    [InlineData(ReviewsCommentsOnly, ReviewState.Commented)]
    [InlineData(NoReviews, ReviewState.None)]
    public void Reviews_use_the_latest_decision_per_reviewer(string json, ReviewState expected) =>
        Assert.Equal(expected, GitHubJsonParser.ParseReviews(json));

    [Theory]
    [InlineData(CheckRunsSuccess, StatusEmpty, ChecksState.Success, 2, 0, 0)]
    [InlineData(CheckRunsFailure, StatusEmpty, ChecksState.Failure, 2, 1, 0)]
    [InlineData(CheckRunsPending, StatusEmpty, ChecksState.Pending, 1, 0, 1)]
    [InlineData(CheckRunsSuccess, StatusError, ChecksState.Failure, 3, 1, 0)]
    [InlineData(NoCheckRuns, StatusEmpty, ChecksState.None, 0, 0, 0)]
    public void Checks_combine_check_runs_and_statuses(string runs, string status, ChecksState state, int total, int failed, int pending)
    {
        var summary = GitHubJsonParser.ParseChecks(runs, status);

        Assert.Equal(new ChecksSummary(state, total, failed, pending), summary);
    }

    [Fact]
    public void Compare_reads_behind_by() => Assert.Equal(7, GitHubJsonParser.ParseBehindBy(Compare(7)));

    [Fact]
    public void Non_array_list_response_is_rejected() =>
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => GitHubJsonParser.ParsePullRequests("""{ "message": "Not Found" }"""));
}

public class GitHubEvaluatorTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static PullRequestSnapshot Pr(
        ChecksState checks = ChecksState.Success,
        ReviewState review = ReviewState.None,
        int behind = 0,
        bool draft = false,
        PullRequestState state = PullRequestState.Open,
        bool checksAvailable = true,
        string? headRepo = Repo) => new()
        {
            Info = new PullRequestInfo(1, "t", state, draft, "feature/x", HeadA, headRepo, "main", "https://github.com/x", "dev", Now),
            Review = Observed.FromGitHub(review, Now),
            Checks = checksAvailable ? Observed.FromGitHub(new ChecksSummary(checks, 1, checks == ChecksState.Failure ? 1 : 0, checks == ChecksState.Pending ? 1 : 0), Now)
                : Observed.Unavailable<ChecksSummary>("offline", Now),
            BehindBase = Observed.FromGitHub(behind, Now),
        };

    private static StatusLevel Level(PullRequestSnapshot pr) => GitHubEvaluator.Assess(pr, Repo, null, new Thresholds()).Level;

    [Fact]
    public void Healthy_open_pr_is_ok() => Assert.Equal(StatusLevel.Ok, Level(Pr()));

    [Fact]
    public void Failed_checks_are_a_problem() => Assert.Equal(StatusLevel.Problema, Level(Pr(ChecksState.Failure)));

    [Fact]
    public void Pending_checks_are_attention() => Assert.Equal(StatusLevel.Atentie, Level(Pr(ChecksState.Pending)));

    [Fact]
    public void Changes_requested_is_attention() => Assert.Equal(StatusLevel.Atentie, Level(Pr(review: ReviewState.ChangesRequested)));

    [Theory]
    [InlineData(20, StatusLevel.Ok)]
    [InlineData(21, StatusLevel.Atentie)]
    public void Behind_base_uses_the_configurable_limit(int behind, StatusLevel expected) =>
        Assert.Equal(expected, Level(Pr(behind: behind)));

    [Fact]
    public void Draft_is_informational_only()
    {
        var assessment = GitHubEvaluator.Assess(Pr(draft: true), Repo, null, new Thresholds());

        Assert.Equal(StatusLevel.Ok, assessment.Level);
        Assert.Contains("Draft (informativ)", assessment.Reasons);
    }

    [Fact]
    public void Merged_and_closed_prs_are_ok() =>
        Assert.Equal(StatusLevel.Ok, Level(Pr(ChecksState.Failure, state: PullRequestState.Merged)));

    [Fact]
    public void Unreadable_checks_are_unknown_not_ok() => Assert.Equal(StatusLevel.Necunoscut, Level(Pr(checksAvailable: false)));

    [Fact]
    public void Fork_pull_requests_are_never_matched_locally()
    {
        var link = GitHubEvaluator.Link(Pr(headRepo: "someone/fork").Info, Repo, null);

        Assert.True(link.IsFork);
        Assert.Equal(LocalHeadComparison.NotApplicable, link.Comparison);
    }
}

public class GitHubAssociationTests
{
    [Fact]
    public async Task Pr_head_is_matched_to_local_branch_worktree_and_remote_tracking_ref()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var wt = Path.Combine(sandbox.Root, "wt-feature");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "feature/x", wt);
        sandbox.Commit(wt, "x.txt", "x", "feature work");
        sandbox.Git(wt, "push", "-q", "-u", "origin", "feature/x");
        var pushedSha = sandbox.Git(wt, "rev-parse", "HEAD").Trim();
        var local = await sandbox.ReadAsync();
        var pr = new PullRequestInfo(5, "t", PullRequestState.Open, false, "feature/x", pushedSha, "o/r", "main", "https://github.com/o/r/pull/5", null, DateTimeOffset.UtcNow);

        var same = GitHubEvaluator.Link(pr, "o/r", local);
        var different = GitHubEvaluator.Link(pr with { HeadSha = new string('e', 40) }, "o/r", local);
        var missing = GitHubEvaluator.Link(pr with { HeadRef = "feature/not-fetched" }, "o/r", local);

        Assert.Equal("feature/x", same.LocalBranch);
        Assert.Equal("wt-feature", Path.GetFileName(same.WorktreePath));
        Assert.Equal("origin/feature/x", same.RemoteTrackingRef);
        Assert.Equal(LocalHeadComparison.Same, same.Comparison);
        Assert.Equal(LocalHeadComparison.Different, different.Comparison);
        Assert.Equal(LocalHeadComparison.NoRemoteTracking, missing.Comparison);
        Assert.Null(missing.LocalBranch);

        var assessment = GitHubEvaluator.Assess(new PullRequestSnapshot
        {
            Info = pr with { HeadSha = new string('e', 40) },
            Review = Observed.FromGitHub(ReviewState.None, DateTimeOffset.UtcNow),
            Checks = Observed.FromGitHub(new ChecksSummary(ChecksState.Success, 1, 0, 0), DateTimeOffset.UtcNow),
            BehindBase = Observed.FromGitHub(0, DateTimeOffset.UtcNow),
        }, "o/r", local, new Thresholds());
        Assert.Equal(StatusLevel.Atentie, assessment.Level);
        Assert.Contains(assessment.Reasons, r => r.Contains("fetch-ul îl faci tu", StringComparison.Ordinal));
    }
}

public class GitHubReaderTests
{
    [Fact]
    public async Task Reads_lists_and_open_pr_details_without_sending_local_information()
    {
        var gh = new FakeGhClient(Responses(), [Repo]);

        var snapshot = await new GitHubReader(gh).ReadAsync(Repo, 20);

        Assert.Equal(DataSource.GitHub, snapshot.PullRequests.Source);
        var prs = snapshot.PullRequests.Value!;
        Assert.Equal(6, prs.Count);
        var ready = prs.Single(p => p.Info.Number == 12);
        Assert.Equal(ReviewState.Approved, ready.Review.Value);
        Assert.Equal(ChecksState.Success, ready.Checks.Value!.State);
        Assert.Equal(2, ready.BehindBase.Value);
        Assert.False(prs.Single(p => p.Info.Number == 9).Checks.IsAvailable); // closed: not detailed
        Assert.Equal(2, snapshot.Issues.Value!.Count);

        // only list endpoints and GitHub-provided numbers, SHAs and base refs: no local data
        Assert.All(gh.Endpoints.Where(e => e != "graphql"), e => Assert.StartsWith($"repos/{Repo}/", e, StringComparison.Ordinal));
        Assert.DoesNotContain(gh.Endpoints, e => e.Contains("feature/", StringComparison.Ordinal));
        Assert.Equal(3 + 1 + 3 * 4, gh.Endpoints.Count); // lists, the closing-issues query, details of 3 open PRs
        Assert.Single(gh.Endpoints, "graphql");
        Assert.Equal([21], snapshot.ClosingIssues.Value!.Single(r => r.PullRequest == 12).Issues);
    }

    [Fact]
    public async Task Failed_list_read_is_unavailable_with_the_gh_error()
    {
        var gh = new FakeGhClient(Responses(), [Repo]) { FailWith = "error connecting to api.github.com" };

        var snapshot = await new GitHubReader(gh).ReadAsync(Repo, 20);

        Assert.False(snapshot.IsAvailable);
        Assert.Contains("error connecting", snapshot.PullRequests.Error, StringComparison.Ordinal);
        Assert.False(snapshot.Issues.IsAvailable);
    }

    [Fact]
    public async Task Missing_detail_endpoint_makes_only_that_value_unknown()
    {
        var responses = Responses();
        responses.Remove($"repos/{Repo}/compare/main...{HeadA}");
        var snapshot = await new GitHubReader(new FakeGhClient(responses, [Repo])).ReadAsync(Repo, 20);

        var ready = snapshot.PullRequests.Value!.Single(p => p.Info.Number == 12);
        Assert.False(ready.BehindBase.IsAvailable);
        Assert.True(ready.Checks.IsAvailable);
        Assert.Equal(StatusLevel.Necunoscut, GitHubEvaluator.Assess(ready, Repo, null, new Thresholds()).Level);
    }
}

public class GitHubOfflineTests
{

    [Fact]
    public async Task Remapping_a_local_repository_does_not_display_previous_github_data()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        using var cacheDir = GitSandbox.Create();
        var original = new RepositoryConfig { Name = "demo", Path = sandbox.Work, GitHub = Repo };
        var cache = new SnapshotCache(cacheDir.Root);
        var reader = new LocalGitReader(new GitRunner());
        var online = new MonitorService(new MonitorConfig { Repositories = [original] }, reader, cache,
            gitHub: new GitHubReader(new FakeGhClient(Responses(), [Repo])));
        await online.RefreshAsync();

        var remapped = original with { GitHub = "example/another-repository" };
        var offline = new MonitorService(new MonitorConfig { Repositories = [remapped] }, reader, cache);
        Assert.Null((await offline.LoadCachedAsync()).Single().GitHub);
        var state = (await offline.RefreshAsync()).Single().GitHub;
        Assert.False(state!.IsAvailable);
        Assert.False(state.FromCache);
    }

    [Fact]
    public void Incomplete_check_run_page_cannot_be_summarized_as_passing()
    {
        const string page = """{ "total_count": 2, "check_runs": [{ "status": "completed", "conclusion": "success" }] }""";
        Assert.Throws<FormatException>(() => GitHubJsonParser.ParseChecks(page, """{ "statuses": [] }"""));
    }

    [Fact]
    public async Task Live_failure_falls_back_to_the_cached_github_snapshot_marked_offline()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        using var cacheDir = GitSandbox.Create();
        var config = new MonitorConfig { Repositories = [new RepositoryConfig { Name = "t", Path = sandbox.Work, GitHub = Repo }] };
        var gh = new FakeGhClient(Responses(), [Repo]);
        var cache = new SnapshotCache(cacheDir.Root);
        var reader = new LocalGitReader(new GitRunner());

        var online = (await new MonitorService(config, reader, cache, gitHub: new GitHubReader(gh)).RefreshAsync()).Single();
        gh.FailWith = "error connecting to api.github.com";
        var offline = (await new MonitorService(config, reader, cache, gitHub: new GitHubReader(gh)).RefreshAsync()).Single();
        var noGh = (await new MonitorService(config, reader, cache, gitHubUnavailableReason: "gh lipsă").RefreshAsync()).Single();

        Assert.False(online.GitHub!.FromCache);
        Assert.Null(online.GitHub.Error);
        Assert.True(offline.GitHub!.FromCache);
        Assert.Contains("error connecting", offline.GitHub.Error, StringComparison.Ordinal);
        Assert.Equal(online.GitHub.Snapshot.ObservedAt, offline.GitHub.Snapshot.ObservedAt);
        Assert.Equal(6, offline.GitHub.PullRequests.Count);
        Assert.True(noGh.GitHub!.FromCache);
        Assert.Equal("gh lipsă", noGh.GitHub.Error);
        Assert.False(offline.FromCache); // local Git is still read live
    }

    [Fact]
    public async Task Without_cache_github_is_unavailable_and_local_data_still_reads()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var config = new MonitorConfig { Repositories = [new RepositoryConfig { Name = "t", Path = sandbox.Work, GitHub = Repo }] };

        var state = (await new MonitorService(config, new LocalGitReader(new GitRunner()), gitHubUnavailableReason: "gh lipsă").RefreshAsync()).Single();

        Assert.False(state.GitHub!.IsAvailable);
        Assert.False(state.GitHub.FromCache);
        Assert.Empty(state.GitHub.PullRequests);
        Assert.Equal(StatusLevel.Ok, state.Evaluation.Overall);
    }

    [Fact]
    public async Task Repository_without_github_config_never_calls_gh()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var gh = new FakeGhClient(Responses(), [Repo]);
        var config = new MonitorConfig { Repositories = [new RepositoryConfig { Name = "t", Path = sandbox.Work }] };

        var state = (await new MonitorService(config, new LocalGitReader(new GitRunner()), gitHub: new GitHubReader(gh)).RefreshAsync()).Single();

        Assert.Null(state.GitHub);
        Assert.Empty(gh.Endpoints);
    }
}
