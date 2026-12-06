using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Git;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;
using DevMonitor.Core.Tests.GitHub;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation;
using DevMonitor.Presentation.ViewModels;
using static DevMonitor.Core.Tests.GitHub.GitHubFixtures;

namespace DevMonitor.Core.Tests.Presentation;

public sealed class GitHubFlowTests : IDisposable
{
    private readonly GitSandbox _sandbox = GitSandbox.CreateWithRemote();
    private readonly GitSandbox _cache = GitSandbox.Create();

    public GitHubFlowTests()
    {
        _sandbox.Git(_sandbox.Work, "branch", "feature/ready");
        _sandbox.Git(_sandbox.Work, "worktree", "add", "-q", Path.Combine(_sandbox.Root, "wt-ready"), "feature/ready");
    }

    public void Dispose()
    {
        _sandbox.Dispose();
        _cache.Dispose();
    }

    private MonitorConfig Config => new()
    {
        Repositories = [new RepositoryConfig { Name = "t", Path = _sandbox.Work, GitHub = Repo }],
    };

    private async Task<(IReadOnlyList<RepositoryState> States, FakeGhClient Gh)> ReadAsync(Action<Dictionary<string, string>>? change = null)
    {
        var responses = Responses();
        change?.Invoke(responses);
        var gh = new FakeGhClient(responses, [Repo]);
        var states = await new MonitorService(Config, new LocalGitReader(new GitRunner()), new SnapshotCache(_cache.Root),
            gitHub: new GitHubReader(gh)).RefreshAsync();
        return (states, gh);
    }

    private static GitHubViewModel Vm(IReadOnlyList<RepositoryState> states)
    {
        var vm = new GitHubViewModel(new FakePlatform());
        vm.Update(states, new Thresholds());
        return vm;
    }

    private static FlowRowViewModel Pr(GitHubViewModel vm, int number) => vm.Flows.Single(f => f.IsPullRequest && f.Number == number);

    private static FlowStageState[] States(FlowRowViewModel row) => [.. row.Stages.Select(s => s.State)];

    [Fact]
    public async Task Ready_pr_shows_its_linked_issue_and_waits_only_for_merge()
    {
        var (states, _) = await ReadAsync();
        var row = Pr(Vm(states), 12);

        Assert.Equal(
            [FlowStageState.Done, FlowStageState.Done, FlowStageState.Done, FlowStageState.Done, FlowStageState.Done, FlowStageState.Waiting],
            States(row));
        Assert.Equal("#21", row[FlowStage.Issue].Value);
        Assert.Contains("Bug in X", row[FlowStage.Issue].Evidence, StringComparison.Ordinal);
        Assert.Contains("closingIssuesReferences", row[FlowStage.Issue].Evidence, StringComparison.Ordinal);
        Assert.Contains("worktree-ul wt-ready", row[FlowStage.Branch].Evidence, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Draft_with_running_checks_is_in_progress_and_has_no_linked_issue()
    {
        var (states, _) = await ReadAsync();
        var row = Pr(Vm(states), 13);

        Assert.Equal(FlowStageState.Absent, row[FlowStage.Issue].State);
        Assert.Equal("fără issue", row[FlowStage.Issue].Value);
        Assert.Equal($"#13 {row.Title}", row.ToString()); // automation name
        Assert.Equal(FlowStageState.Active, row[FlowStage.PullRequest].State);
        Assert.Equal(FlowStageState.Active, row[FlowStage.Checks].State);
        Assert.Equal(FlowStageState.Waiting, row[FlowStage.Review].State);
    }

    [Fact]
    public async Task Stages_without_evidence_are_unknown_never_done()
    {
        var (states, _) = await ReadAsync();
        var vm = Vm(states);

        Assert.Equal(FlowStageState.Unknown, Pr(vm, 14)[FlowStage.Checks].State); // no checks reported
        var merged = Pr(vm, 9);
        Assert.Equal(FlowStageState.Unknown, merged[FlowStage.Checks].State); // closed PRs are not detailed
        Assert.Equal(FlowStageState.Unknown, merged[FlowStage.Review].State);
        Assert.Equal(FlowStageState.Done, merged[FlowStage.Merge].State);
        var closed = Pr(vm, 8);
        Assert.Equal(FlowStageState.Unknown, closed[FlowStage.Issue].State); // not among open/merged PRs queried
        Assert.Equal(FlowStageState.Stopped, closed[FlowStage.Merge].State);
    }

    [Fact]
    public async Task Issues_closed_by_a_pr_are_shown_through_it_and_the_rest_have_no_pr()
    {
        var (states, _) = await ReadAsync();
        var vm = Vm(states);

        var issue = Assert.Single(vm.Flows, f => !f.IsPullRequest);
        Assert.Equal(22, issue.Number);
        Assert.Equal(FlowSection.IssuesWithoutPullRequest, issue.Section);
        Assert.Equal(FlowStageState.Done, issue[FlowStage.Issue].State);
        Assert.Equal(FlowStageState.Unknown, issue[FlowStage.Branch].State); // never linked by branch name
        Assert.Equal(FlowStageState.Absent, issue[FlowStage.PullRequest].State);
        Assert.Equal([FlowSection.OpenPullRequests, FlowSection.IssuesWithoutPullRequest, FlowSection.ClosedPullRequests],
            vm.Flows.Select(f => f.Section).Distinct());
    }

    [Fact]
    public async Task Unreadable_links_make_issue_stages_unknown()
    {
        var (states, _) = await ReadAsync(r => r.Remove("graphql"));
        var vm = Vm(states);

        Assert.Equal(FlowStageState.Unknown, Pr(vm, 12)[FlowStage.Issue].State);
        var issues = vm.Flows.Where(f => !f.IsPullRequest).ToList();
        Assert.Equal([21, 22], issues.Select(i => i.Number).Order());
        Assert.All(issues, i => Assert.Equal(FlowSection.IssuesUnlinked, i.Section));
        Assert.All(issues, i => Assert.Equal(FlowStageState.Unknown, i[FlowStage.PullRequest].State));
    }

    [Fact]
    public async Task Links_survive_offline_from_the_snapshot()
    {
        await ReadAsync();
        var gh = new FakeGhClient(Responses(), [Repo]) { FailWith = "offline" };
        var offline = await new MonitorService(Config, new LocalGitReader(new GitRunner()), new SnapshotCache(_cache.Root),
            gitHub: new GitHubReader(gh)).RefreshAsync();

        var row = Pr(Vm(offline), 12);

        Assert.Equal(FlowStageState.Done, row[FlowStage.Issue].State);
        Assert.Contains("offline", row[FlowStage.Issue].Evidence, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stage_overview_counts_open_prs_and_a_segment_filters_rows()
    {
        var (states, _) = await ReadAsync();
        var vm = Vm(states);

        var ci = vm.StageOverview.Single(o => o.Stage == FlowStage.Checks);
        Assert.Equal(3, ci.Total);
        Assert.Equal([FlowStageState.Done, FlowStageState.Active, FlowStageState.Unknown], ci.Counts.Select(c => c.State));

        var unknown = ci.Counts.Single(c => c.State == FlowStageState.Unknown);
        vm.ToggleStageFilterCommand.Execute(unknown);

        Assert.Equal([14], vm.Flows.Select(f => f.Number));
        Assert.True(unknown.IsActive);
        Assert.Equal("Filtru: CI · necunoscut", vm.StageFilterText);

        vm.Update(states, new Thresholds()); // a refresh keeps the filter
        Assert.Equal([14], vm.Flows.Select(f => f.Number));

        vm.ClearStageFilterCommand.Execute(null);
        Assert.Equal(7, vm.Flows.Count); // 3 open + 1 issue + 3 closed
    }

    [Fact]
    public async Task Label_filter_applies_to_issue_rows_only()
    {
        var (states, _) = await ReadAsync(r => r.Remove("graphql"));
        var vm = Vm(states);

        vm.SelectedLabel = "bug";

        Assert.Equal([21], vm.Flows.Where(f => !f.IsPullRequest).Select(f => f.Number));
        Assert.Equal(6, vm.Flows.Count(f => f.IsPullRequest));
    }

    [Fact]
    public async Task Pr_detail_points_to_local_branch_and_worktree_and_navigates_there()
    {
        var (states, _) = await ReadAsync();
        var config = Config;
        using var main = new MainViewModel(new FakeSource(config) { Live = states }, new FakePlatform());
        await main.InitializeAsync();

        main.GoTo(SelectionKey.PullRequest("t", "12"));

        var detail = main.GitHub.Detail!;
        Assert.Equal(Pr(main.GitHub, 12), main.GitHub.SelectedFlow);
        Assert.Equal("Branch local feature/ready · scos în worktree-ul wt-ready", detail.LocalSummary);
        Assert.Equal(SelectionKey.For("t", MapCellKind.LocalBranch, "feature/ready"), detail.LocalBranchKey);
        Assert.Equal(SelectionKey.For("t", MapCellKind.Worktree, "wt-ready"), detail.WorktreeKey);
        Assert.Equal(6, detail.Stages.Count);
        Assert.True(detail.CanOpenWorktree);

        detail.OpenWorktreeCommand.Execute(null);

        Assert.Equal(AppPage.Workspace, main.CurrentPage);
        Assert.Equal("wt-ready", main.Workspace.SelectedItem?.Name);
    }

    [Fact]
    public async Task Fork_pr_has_no_local_link()
    {
        var (states, _) = await ReadAsync();
        var vm = Vm(states);

        vm.SelectedFlow = Pr(vm, 14);

        Assert.Equal("PR din fork: nu are branch local asociat", vm.Detail!.LocalSummary);
        Assert.False(vm.Detail.CanOpenBranch);
    }

    [Fact]
    public async Task Selecting_an_issue_row_opens_the_issue_detail()
    {
        var (states, _) = await ReadAsync();
        var vm = Vm(states);
        vm.SelectedFlow = Pr(vm, 12);

        vm.SelectedFlow = vm.Flows.Single(f => !f.IsPullRequest);

        Assert.Null(vm.Detail);
        Assert.Equal("#22 Plan Y", vm.IssueDetail!.Title);

        vm.CloseDetailCommand.Execute(null);
        Assert.Null(vm.IssueDetail);
        Assert.Null(vm.SelectedFlow);
    }
}
