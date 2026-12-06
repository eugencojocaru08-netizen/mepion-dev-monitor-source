using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Git;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;
using DevMonitor.Core.Tests.GitHub;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation.ViewModels;
using static DevMonitor.Core.Tests.GitHub.GitHubFixtures;

namespace DevMonitor.Core.Tests.Presentation;

public class GitHubViewModelTests
{
    private static async Task<(IReadOnlyList<RepositoryState> Online, IReadOnlyList<RepositoryState> Offline, GitSandbox Sandbox, GitSandbox Cache)> ReadAsync()
    {
        var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "feature/ready");
        var cacheDir = GitSandbox.Create();
        var config = new MonitorConfig
        {
            Repositories =
            [
                new RepositoryConfig
                {
                    Name = "t", Path = sandbox.Work, GitHub = Repo,
                    Projects = [new ProjectLink { Name = "Roadmap", Url = "https://github.com/orgs/octo-org/projects/1" }],
                },
            ],
        };
        var gh = new FakeGhClient(Responses(), [Repo]);
        var cache = new SnapshotCache(cacheDir.Root);
        var reader = new LocalGitReader(new GitRunner());
        var online = await new MonitorService(config, reader, cache, gitHub: new GitHubReader(gh)).RefreshAsync();
        gh.FailWith = "offline";
        var offline = await new MonitorService(config, reader, cache, gitHub: new GitHubReader(gh)).RefreshAsync();
        return (online, offline, sandbox, cacheDir);
    }

    [Fact]
    public async Task Rows_detail_labels_and_projects_are_built_from_github_and_local_separately()
    {
        var (online, _, sandbox, cache) = await ReadAsync();
        using var s = sandbox;
        using var c = cache;
        var platform = new FakePlatform();
        var vm = new GitHubViewModel(platform);

        vm.Update(online, new Thresholds());

        Assert.Equal(6, vm.PullRequests.Count);
        Assert.True(vm.PullRequests.Take(3).All(p => p.IsOpen)); // open first
        var draft = vm.PullRequests.Single(p => p.Number == "#13");
        Assert.Equal("Draft", draft.StateLabel);
        Assert.Equal(StatusLevel.Atentie, draft.Level); // pending checks and far behind; draft itself is informational
        var fork = vm.PullRequests.Single(p => p.Number == "#14");
        Assert.Equal("fork · fără asociere locală", fork.LocalLabel);
        Assert.Equal("Integrat", vm.PullRequests.Single(p => p.Number == "#9").StateLabel);
        Assert.Equal(2, vm.Issues.Count);
        Assert.Equal([GitHubViewModel.AllLabels, "bug", "p1"], vm.Labels);
        Assert.Equal("Roadmap", Assert.Single(vm.Projects).Name);
        Assert.Null(vm.StatusText);

        vm.SelectedLabel = "bug";
        Assert.Equal("#21", Assert.Single(vm.Issues).Number);

        vm.Select(12);
        var detail = vm.Detail!;
        Assert.StartsWith("GitHub acum · citit ", detail.GitHubHeader, StringComparison.Ordinal);
        Assert.StartsWith("Local · remote-tracking din fetch", detail.LocalHeader, StringComparison.Ordinal);
        Assert.All(detail.GitHubRows, r => Assert.StartsWith("GitHub", r.Source, StringComparison.Ordinal));
        Assert.Contains(detail.LocalRows, r => r.Label == "Branch local" && r.Value == "feature/ready");
        Assert.Contains(detail.LocalRows, r => r.Label == "Comparație head" && r.Level == StatusLevel.Atentie); // not in local fetch
        detail.OpenOnGitHubCommand.Execute(null);
        Assert.Equal(["https://github.com/octo-org/demo/pull/12"], platform.OpenedUrls);
    }

    [Fact]
    public async Task Offline_snapshot_is_announced_and_marked_in_detail_and_pills()
    {
        var (_, offline, sandbox, cache) = await ReadAsync();
        using var s = sandbox;
        using var c = cache;
        var vm = new GitHubViewModel(new FakePlatform());

        vm.Update(offline, new Thresholds());

        Assert.True(vm.StatusIsWarning);
        Assert.Contains("offline · din snapshot", vm.StatusText, StringComparison.Ordinal);
        vm.Select(12);
        Assert.Contains("offline", vm.Detail!.GitHubHeader, StringComparison.Ordinal);

        var pill = GitHubViewModel.PillFor(offline[0], "feature/ready");
        Assert.Equal(StatusLevel.Atentie, pill.Level); // OK from a snapshot is shown as Attention
        Assert.Contains("offline", pill.Tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pills_cover_not_configured_unavailable_and_no_pr()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var local = await States.ReadAsync(States.Config(("t", sandbox.Work)));
        var notConfigured = local[0];
        var unavailable = local[0] with
        {
            GitHub = new GitHubState(GitHubReader.Unavailable(Repo, DateTimeOffset.UtcNow, "gh lipsă"), false, [], "gh lipsă"),
        };

        Assert.Null(GitHubViewModel.PillFor(notConfigured, "main").Level);
        Assert.Equal(StatusLevel.Necunoscut, GitHubViewModel.PillFor(unavailable, "main").Level);
    }

    [Fact]
    public async Task Main_view_model_reports_github_read_offline_and_unavailable_states()
    {
        var (online, offline, sandbox, cache) = await ReadAsync();
        using var s = sandbox;
        using var c = cache;
        var config = new MonitorConfig { Repositories = [online[0].Config] };

        using var live = new MainViewModel(new FakeSource(config) { Live = online }, new FakePlatform());
        await live.InitializeAsync();
        using var snap = new MainViewModel(new FakeSource(config) { Live = offline }, new FakePlatform());
        await snap.InitializeAsync();

        Assert.StartsWith("GitHub citit ", live.GitHubReadText, StringComparison.Ordinal);
        Assert.True(live.GitHubBadge >= 1);
        Assert.Contains(live.General.WorktreeCards[0].Pills, p => p.Label == "GitHub");
        Assert.Equal(2, live.General.AttentionItems.Count(r => r.Item.Kind == EntityKind.PullRequest)); // #12 (not in local fetch), #13
        var prRow = live.General.AttentionItems.Single(r => r.Title.StartsWith("PR #13 ", StringComparison.Ordinal));
        Assert.StartsWith("PR #13 ", prRow.Title, StringComparison.Ordinal);
        Assert.Equal("GitHub", prRow.Context);
        live.OpenAttentionCommand.Execute(prRow);
        Assert.Equal(AppPage.GitHub, live.CurrentPage);
        Assert.Equal("#13", live.GitHub.SelectedPullRequest?.Number);

        Assert.Contains("offline · din snapshot", snap.GitHubReadText, StringComparison.Ordinal);
        Assert.Contains(snap.FreshnessPills, p => p.Text.StartsWith("GitHub · offline", StringComparison.Ordinal) && p.Level == StatusLevel.Atentie);
    }
}
