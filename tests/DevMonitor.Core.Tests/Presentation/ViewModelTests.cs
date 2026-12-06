using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.Core.Tests.Presentation;

public class MainViewModelTests
{
    [Fact]
    public async Task Initialize_shows_live_data_and_timestamps()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var config = States.Config(("t", sandbox.Work));
        var source = new FakeSource(config) { Live = await States.ReadAsync(config) };
        var platform = new FakePlatform();
        using var vm = new MainViewModel(source, platform);

        await vm.InitializeAsync();

        Assert.Equal(1, source.RefreshCalls);
        Assert.False(vm.IsShowingCache);
        Assert.StartsWith("Git local citit ", vm.LocalReadText, StringComparison.Ordinal);
        Assert.StartsWith("Ultimul fetch (de tine) ", vm.LastFetchText, StringComparison.Ordinal);
        Assert.Equal(sandbox.Work, vm.PageSubtitle, ignoreCase: true);
        Assert.Equal("1/1", vm.General.WorktreesOk);
        Assert.True(vm.General.IsEmpty);
        Assert.Null(vm.ErrorText);
        Assert.Equal([MainViewModel.AllRepositories, "t"], vm.RepositoryOptions.Select(o => o.Label));
    }

    [Fact]
    public async Task Failed_live_read_keeps_cached_data_marked_offline_and_shows_the_error()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var config = States.Config(("t", sandbox.Work));
        var source = new FakeSource(config)
        {
            Cached = States.AsCached(await States.ReadAsync(config)),
            RefreshFailure = new InvalidOperationException("git indisponibil"),
        };
        using var vm = new MainViewModel(source, new FakePlatform());

        await vm.InitializeAsync();

        Assert.True(vm.IsShowingCache);
        Assert.Contains("offline · din snapshot", vm.LocalReadText, StringComparison.Ordinal);
        Assert.Contains("git indisponibil", vm.ErrorText, StringComparison.Ordinal);
        Assert.Contains(vm.FreshnessPills, p => p.Text.Contains("snapshot", StringComparison.Ordinal) && p.Level == StatusLevel.Atentie);
        Assert.Equal("1/1", vm.General.WorktreesOk);
    }

    [Fact]
    public async Task No_configured_repository_shows_the_setup_panel_not_an_empty_dashboard()
    {
        var source = new FakeSource(new Core.Configuration.MonitorConfig());
        using var vm = new MainViewModel(source, new FakePlatform());

        await vm.InitializeAsync();

        Assert.True(vm.NeedsSetup);
        Assert.False(vm.ShowsDashboard);
        Assert.Equal(0, source.RefreshCalls);
        Assert.Null(vm.ErrorText);
        Assert.False(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task Repository_picker_filters_every_page()
    {
        using var first = GitSandbox.CreateWithRemote();
        using var second = GitSandbox.CreateWithRemote();
        second.Git(second.Work, "branch", "only-in-second");
        var config = States.Config(("one", first.Work), ("two", second.Work));
        using var vm = new MainViewModel(new FakeSource(config) { Live = await States.ReadAsync(config) }, new FakePlatform());
        await vm.InitializeAsync();

        Assert.Equal("2/2", vm.General.WorktreesOk);
        Assert.Equal("2 repository-uri", vm.PageSubtitle);
        Assert.True(vm.Workspace.ShowMultipleRepositories);

        vm.SelectedRepository = vm.RepositoryOptions.Single(o => o.Label == "one");

        Assert.Equal("1/1", vm.General.WorktreesOk);
        Assert.DoesNotContain(vm.Workspace.LocalBranches, i => i.Name == "only-in-second");
        Assert.False(vm.Workspace.ShowMultipleRepositories);
    }

    [Fact]
    public async Task Opening_an_attention_row_selects_the_entity_in_workspace()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "--track", "tracks-main", "origin/main");
        var config = States.Config(("t", sandbox.Work));
        var source = new FakeSource(config) { Live = await States.ReadAsync(config) };
        using var vm = new MainViewModel(source, new FakePlatform());
        await vm.InitializeAsync();
        var row = vm.General.AttentionItems.Single(r => r.Title == "tracks-main");

        vm.OpenAttentionCommand.Execute(row);

        Assert.Equal(AppPage.Workspace, vm.CurrentPage);
        Assert.Equal("tracks-main", vm.Workspace.SelectedItem?.Name);
        Assert.NotNull(vm.Workspace.Detail);
    }

    [Fact]
    public void Theme_preference_is_loaded_applied_and_saved()
    {
        var platform = new FakePlatform { StoredLight = true };
        using var vm = new MainViewModel(new FakeSource(new Core.Configuration.MonitorConfig()), platform);

        Assert.True(vm.IsLightTheme);
        Assert.Equal([true], platform.AppliedThemes);

        vm.ToggleThemeCommand.Execute(null);

        Assert.False(vm.IsLightTheme);
        Assert.Equal([true, false], platform.AppliedThemes);
        Assert.Equal([false], platform.SavedThemes);
    }
}

public class WorkspaceViewModelTests
{
    private static async Task<(MainViewModel Vm, FakeSource Source, FakePlatform Platform)> CreateAsync(GitSandbox sandbox)
    {
        var config = States.Config(("t", sandbox.Work));
        var source = new FakeSource(config) { Live = await States.ReadAsync(config) };
        var platform = new FakePlatform();
        var vm = new MainViewModel(source, platform);
        await vm.InitializeAsync();
        return (vm, source, platform);
    }

    [Fact]
    public async Task Filters_select_the_matching_rows_and_counts()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "no-upstream");
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "unpublished");
        sandbox.Commit(sandbox.Work, "u.txt", "u", "unpublished");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        var (vm, _, _) = await CreateAsync(sandbox);
        using var _vm = vm;
        var ws = vm.Workspace;

        Assert.Single(ws.Worktrees);
        Assert.Equal(3, ws.LocalBranches.Count);
        Assert.Single(ws.RemoteBranches);
        Assert.Equal(1, ws.UnpublishedCount);
        Assert.Equal(2, ws.NoUpstreamCount);

        ws.SetFilterCommand.Execute(WorkspaceFilter.NoUpstream);
        Assert.Equal(["no-upstream", "unpublished"], ws.LocalBranches.Select(b => b.Name).Order());
        Assert.Empty(ws.Worktrees);
        Assert.Empty(ws.RemoteBranches);

        ws.SetFilterCommand.Execute(WorkspaceFilter.Unpublished);
        Assert.Equal(["unpublished"], ws.LocalBranches.Select(b => b.Name));

        ws.SetFilterCommand.Execute(WorkspaceFilter.NeedsAttention);
        Assert.All(ws.VisibleItems, i => Assert.NotEqual(StatusLevel.Ok, i.Level));
    }

    [Fact]
    public async Task Selecting_a_branch_builds_the_detail_and_loads_its_history()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "--track", "tracks-main", "origin/main");
        var (vm, source, platform) = await CreateAsync(sandbox);
        using var _vm = vm;

        vm.Workspace.SelectedItem = vm.Workspace.LocalBranches.Single(b => b.Name == "tracks-main");
        var detail = vm.Workspace.Detail!;
        await Task.Delay(50);

        Assert.Equal("Branch local", detail.KindLabel);
        Assert.Equal(StatusLevel.Atentie, detail.VerdictLevel);
        Assert.Contains(detail.AxisRows, r => r.Axis == "Upstream" && r.Value.StartsWith("origin/main", StringComparison.Ordinal));
        Assert.Contains(detail.AxisRows, r => r.Axis == "Fișiere" && r.Level is null);
        Assert.All(detail.AxisRows.Where(r => r.Level is not null), r => Assert.False(string.IsNullOrEmpty(r.Source)));
        Assert.Equal(["refs/heads/tracks-main"], source.CommitRequests);
        Assert.Equal(2, detail.Commits.Count);
        Assert.True(detail.Commits[0].IsUnpublished);

        Assert.False(detail.CopyPathCommand.CanExecute(null)); // not checked out: no path
        detail.CopyBranchCommand.Execute(null);
        Assert.Equal(["tracks-main"], platform.Copied);
    }

    [Fact]
    public async Task Worktree_detail_shows_path_flags_hints_and_worst_verdict()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var linked = Path.Combine(sandbox.Root, "some-folder");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "feature/other-name", linked);
        var (vm, _, platform) = await CreateAsync(sandbox);
        using var _vm = vm;

        vm.Workspace.SelectedItem = vm.Workspace.Worktrees.Single(w => w.Name == "some-folder");
        var detail = vm.Workspace.Detail!;

        Assert.Equal("Worktree legat", detail.KindLabel);
        Assert.Equal("feature/other-name", detail.BranchName);
        Assert.Contains(detail.Hints, h => h.Contains("nu seamănă", StringComparison.Ordinal));
        Assert.Equal(StatusLevel.Atentie, detail.VerdictLevel); // files OK, but the branch has no upstream
        Assert.Contains("Upstream", detail.VerdictReason, StringComparison.Ordinal);
        Assert.True(detail.OpenInExplorerCommand.CanExecute(null));
        detail.OpenInExplorerCommand.Execute(null);
        Assert.Single(platform.Opened);
    }

    [Fact]
    public async Task Missing_worktree_directory_cannot_be_opened_and_reads_as_missing()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var linked = Path.Combine(sandbox.Root, "gone");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "gone-branch", linked);
        Directory.Delete(linked, recursive: true);
        var (vm, _, _) = await CreateAsync(sandbox);
        using var _vm = vm;

        vm.Workspace.SelectedItem = vm.Workspace.Worktrees.Single(w => w.Name == "gone");
        var detail = vm.Workspace.Detail!;

        Assert.Equal(StatusLevel.Problema, detail.VerdictLevel);
        Assert.Contains(detail.AxisRows, r => r.Axis == "Fișiere" && r.Value == "director lipsă");
        Assert.Contains(detail.Flags, f => f.StartsWith("Poate fi curățat", StringComparison.Ordinal));
        Assert.False(detail.OpenInExplorerCommand.CanExecute(null));
    }

    [Fact]
    public async Task Selection_survives_a_refresh()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "keep-me");
        var (vm, _, _) = await CreateAsync(sandbox);
        using var _vm = vm;
        vm.Workspace.SelectedItem = vm.Workspace.LocalBranches.Single(b => b.Name == "keep-me");

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("keep-me", vm.Workspace.SelectedItem?.Name);
    }
}

public class GeneralViewModelTests
{
    [Fact]
    public void No_data_is_not_reported_as_nothing_to_flag()
    {
        var general = new GeneralViewModel();

        general.Update([], new Core.Configuration.Thresholds());

        Assert.True(general.IsEmpty);
        Assert.Equal("Nicio dată citită încă.", general.EmptyText);
        Assert.Equal("0/0", general.WorktreesOk);
    }

    [Fact]
    public async Task Worktree_cards_have_four_axis_pills_and_github_is_not_read()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var config = States.Config(("t", sandbox.Work));
        var general = new GeneralViewModel();

        general.Update(await States.ReadAsync(config), config.Thresholds);

        var card = Assert.Single(general.WorktreeCards);
        Assert.Equal(["Fișiere", "Publicare", "Upstream", "GitHub"], card.Pills.Select(p => p.Label));
        Assert.Null(card.Pills[3].Level);
        Assert.Equal(StatusLevel.Ok, card.Level);
        Assert.Equal("main", card.Branch);
    }
}
