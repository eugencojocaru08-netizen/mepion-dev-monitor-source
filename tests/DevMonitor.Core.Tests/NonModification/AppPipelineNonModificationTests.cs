using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Git;
using DevMonitor.Core.Monitoring;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.Core.Tests.NonModification;

/// <summary>
/// Runs the whole app data pipeline (live read, cache write and reload, view models, every detail pane
/// with its commit history) against a busy sandbox and proves nothing in it changed.
/// </summary>
public class AppPipelineNonModificationTests
{
    [Fact]
    public async Task Full_app_pipeline_modifies_nothing_in_the_monitored_repository()
    {
        using var sandbox = NonModificationTests.CreateBusyRepository(out _);
        using var cacheDir = GitSandbox.Create(); // the cache lives outside the monitored tree
        var config = new MonitorConfig { Repositories = [new RepositoryConfig { Name = "busy", Path = sandbox.Work }] };
        var service = new MonitorService(config, new LocalGitReader(new GitRunner()), new SnapshotCache(cacheDir.Root));
        var before = TreeFingerprint.Capture(sandbox.Root);

        using (var vm = new MainViewModel(service, new FakePlatform()))
        {
            await vm.InitializeAsync();
            await vm.RefreshCommand.ExecuteAsync(null);
            foreach (var item in vm.Workspace.VisibleItems.ToList())
            {
                vm.Workspace.SelectedItem = item;
                await vm.Workspace.Detail!.LoadCommitsAsync(service);
            }

            Assert.True(vm.Workspace.VisibleItems.Count >= 6);
        }

        Assert.Single(await service.LoadCachedAsync());
        Assert.Empty(before.DiffAgainst(TreeFingerprint.Capture(sandbox.Root)));
    }

    [Fact]
    public async Task Pipeline_with_github_online_then_offline_modifies_nothing()
    {
        using var sandbox = NonModificationTests.CreateBusyRepository(out _);
        using var cacheDir = GitSandbox.Create();
        var config = new MonitorConfig
        {
            Repositories = [new RepositoryConfig { Name = "busy", Path = sandbox.Work, GitHub = GitHub.GitHubFixtures.Repo }],
        };
        var gh = new GitHub.FakeGhClient(GitHub.GitHubFixtures.Responses(), [GitHub.GitHubFixtures.Repo]);
        var service = new MonitorService(config, new LocalGitReader(new GitRunner()), new SnapshotCache(cacheDir.Root),
            gitHub: new Core.GitHub.GitHubReader(gh));
        var before = TreeFingerprint.Capture(sandbox.Root);

        using (var vm = new MainViewModel(service, new FakePlatform()))
        {
            await vm.InitializeAsync();
            gh.FailWith = "offline";
            await vm.RefreshCommand.ExecuteAsync(null);
            foreach (var pr in vm.GitHub.PullRequests.ToList())
            {
                vm.GitHub.SelectedPullRequest = pr;
            }

            Assert.Contains("offline", vm.GitHubReadText, StringComparison.Ordinal);
        }

        Assert.Empty(before.DiffAgainst(TreeFingerprint.Capture(sandbox.Root)));
    }
}
