using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Git;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;
using DevMonitor.Core.Tests.GitHub;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation;
using DevMonitor.Presentation.ViewModels;
using static DevMonitor.Core.Tests.GitHub.GitHubFixtures;

namespace DevMonitor.Core.Tests.Presentation;

public class GeneralVisualTests
{
    private static async Task<MainViewModel> CreateAsync(GitSandbox sandbox, params GitSandbox[] more)
    {
        var repos = new[] { ("t", sandbox.Work) }.Concat(more.Select((m, i) => ($"r{i}", m.Work))).ToArray();
        var config = States.Config(repos);
        var vm = new MainViewModel(new FakeSource(config) { Live = await States.ReadAsync(config) }, new FakePlatform());
        await vm.InitializeAsync();
        return vm;
    }

    /// <summary>A work branch with one commit that exists only locally.</summary>
    private static void AddUnpublished(GitSandbox sandbox, string branch)
    {
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", branch);
        sandbox.Commit(sandbox.Work, $"{branch.Replace('/', '-')}.txt", "x", $"work on {branch}");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
    }

    [Fact]
    public async Task Map_shows_problem_cells_and_hides_ok_branches_until_show_all()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        for (var i = 0; i < 4; i++)
        {
            sandbox.Git(sandbox.Work, "branch", "--track", $"ok-{i}", "origin/main");
            sandbox.Git(sandbox.Work, "branch", $"ok-{i}", "-u", "origin/main");
        }

        AddUnpublished(sandbox, "feature/unpublished");
        using var vm = await CreateAsync(sandbox);

        var project = Assert.Single(vm.General.Projects);
        Assert.True(project.IsExpanded); // a single project starts expanded
        var branches = project.Sections.Single(s => s.Title == "Branch-uri locale");
        Assert.Contains(branches.Cells, c => c.Name == "feature/unpublished" && c.HasUnpublished && c.Level == StatusLevel.Atentie);
        Assert.DoesNotContain(branches.Cells, c => c.Level == StatusLevel.Ok);
        Assert.True(branches.HiddenOk > 0);
        Assert.Equal(branches.Total, branches.Cells.Count + branches.HiddenOk);

        project.ToggleShowAllCommand.Execute(null);

        branches = project.Sections.Single(s => s.Title == "Branch-uri locale");
        Assert.Equal(0, branches.HiddenOk);
        Assert.Equal(branches.Total, branches.Cells.Count);
        Assert.Equal("Ascunde OK", project.ShowAllText);
    }

    [Fact]
    public async Task Expansion_and_show_all_survive_a_refresh()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        using var vm = await CreateAsync(sandbox);
        var project = vm.General.Projects[0];
        project.IsExpanded = false;
        project.ShowAll = true;

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.General.Projects[0].IsExpanded);
        Assert.True(vm.General.Projects[0].ShowAll);
    }

    [Fact]
    public async Task Clean_projects_start_collapsed_when_several_are_shown()
    {
        using var clean = GitSandbox.CreateWithRemote();
        using var dirty = GitSandbox.CreateWithRemote();
        GitSandbox.WriteFile(dirty.Work, "wip.txt", "x");
        clean.Git(clean.Work, "fetch", "-q");
        using var vm = await CreateAsync(dirty, clean);

        Assert.True(vm.General.Projects.Single(p => p.Name == "t").IsExpanded);
        var other = vm.General.Projects.Single(p => p.Name == "r0");
        Assert.Equal(other.Level != StatusLevel.Ok, other.IsExpanded);
    }

    [Fact]
    public async Task Distribution_counts_entities_per_axis_and_filters_map_and_list()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        AddUnpublished(sandbox, "feature/a");
        GitSandbox.WriteFile(sandbox.Work, "wip.txt", "x");
        using var vm = await CreateAsync(sandbox);
        var general = vm.General;

        var publication = general.Distribution.Single(d => d.Axis == Axis.Publication);
        Assert.Equal(2, publication.Total); // main + feature/a
        var unpublished = publication.Segments.Single(s => s.Level == StatusLevel.Atentie);
        Assert.Equal(1, unpublished.Count);
        Assert.Equal(1, general.Distribution.Single(d => d.Axis == Axis.WorkingTree).Total);
        Assert.Equal(1, general.Distribution.Single(d => d.Axis == Axis.Freshness).Total);
        Assert.DoesNotContain(general.Distribution, d => d.Axis == Axis.GitHub); // no GitHub configured

        general.ToggleFilterCommand.Execute(unpublished);

        Assert.True(unpublished.IsActive);
        Assert.Equal("Publicare · Atenție", general.FilterText);
        var cells = general.Projects[0].Cells.ToList();
        Assert.False(cells.Single(c => c.Name == "feature/a").IsDimmed);
        Assert.True(cells.Single(c => c.Kind == MapCellKind.Worktree).IsDimmed);
        Assert.All(general.AttentionItems, r => Assert.Equal(Axis.Publication, r.Item.Axis));
        Assert.NotEmpty(general.AttentionItems);

        general.ToggleFilterCommand.Execute(unpublished); // same segment again clears

        Assert.Null(general.Filter);
        Assert.All(cells, c => Assert.False(c.IsDimmed));
        Assert.Contains(general.AttentionItems, r => r.Item.Axis == Axis.WorkingTree);
    }

    [Fact]
    public async Task Attention_rows_explain_cause_evidence_impact_and_suggestion()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        AddUnpublished(sandbox, "feature/a");
        sandbox.Git(sandbox.Work, "branch", "--track", "tracks-main", "origin/main");
        GitSandbox.WriteFile(sandbox.Work, "wip.txt", "x");
        File.Delete(Path.Combine(sandbox.Work, ".git", "FETCH_HEAD"));
        using var vm = await CreateAsync(sandbox);
        var rows = vm.General.AttentionItems;

        var unpublished = rows.Single(r => r.Item.Axis == Axis.Publication && r.Item.Members[0] == "feature/a");
        Assert.Equal("Commit-uri nepublicate pe feature/a", unpublished.Headline);
        Assert.Contains(unpublished.Evidence, e => e.StartsWith("1 commit-uri pe feature/a", StringComparison.Ordinal));
        Assert.Contains(unpublished.Evidence, e => e.StartsWith("Cel mai vechi:", StringComparison.Ordinal));
        Assert.False(string.IsNullOrEmpty(unpublished.Explanation!.Impact));
        Assert.Contains("push", unpublished.Explanation.Suggestion, StringComparison.Ordinal);
        Assert.StartsWith("Git local · citit ", unpublished.Explanation.Source, StringComparison.Ordinal);
        Assert.Equal("branch feature/a", unpublished.EntityLabel);
        Assert.Equal(SelectionKey.For("t", MapCellKind.LocalBranch, "feature/a"), unpublished.Key);

        var noUpstream = rows.Single(r => r.Item.Axis == Axis.UpstreamSync && r.Item.Members[0] == "feature/a");
        Assert.Equal("feature/a nu are upstream", noUpstream.Headline);

        var other = rows.Single(r => r.Item.Members[0] == "tracks-main");
        Assert.Equal("tracks-main urmărește altă ramură (origin/main)", other.Headline);

        var worktree = rows.Single(r => r.Item.Kind == EntityKind.Worktree);
        Assert.StartsWith("Modificări locale necomise în worktree-ul work", worktree.Headline, StringComparison.Ordinal);
        Assert.Contains("1 neurmărite", worktree.Evidence);

        var freshness = rows.Single(r => r.Item.Axis == Axis.Freshness);
        Assert.Equal("Niciun fetch înregistrat", freshness.Headline);
        Assert.Null(freshness.Key);
    }

    [Fact]
    public async Task Grouped_rows_list_each_member_with_its_values()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        foreach (var name in new[] { "a", "b", "c" })
        {
            AddUnpublished(sandbox, name);
        }

        using var vm = await CreateAsync(sandbox);

        var group = vm.General.AttentionItems.Single(r => r.IsGroup && r.Item.Axis == Axis.Publication);
        Assert.Equal("3 branch-uri", group.EntityLabel);
        Assert.Equal(3, group.Evidence.Count);
        Assert.All(group.Evidence, e => Assert.Contains("1 nepublicate", e, StringComparison.Ordinal));
        Assert.Null(group.Key);
    }

    [Fact]
    public async Task Rows_and_indicators_have_readable_automation_names()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        AddUnpublished(sandbox, "a");
        using var vm = await CreateAsync(sandbox);

        var row = vm.General.AttentionItems.First();
        Assert.Equal($"{row.EntityLabel}: {row.Headline}", row.ToString());
        Assert.Equal("Worktree-uri curate: 1/1", vm.General.Kpis[3].ToString());
    }

    [Fact]
    public async Task Selecting_a_cell_opens_the_side_panel_and_open_moves_to_workspace()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        AddUnpublished(sandbox, "feature/a");
        using var vm = await CreateAsync(sandbox);
        var cell = vm.General.Projects[0].Cells.Single(c => c.Name == "feature/a");

        vm.General.SelectCellCommand.Execute(cell);

        Assert.True(cell.IsSelected);
        var detail = Assert.IsType<DetailViewModel>(vm.GeneralDetail);
        Assert.Equal("feature/a", detail.Title);
        Assert.Equal(AppPage.General, vm.CurrentPage);

        vm.OpenSelectionCommand.Execute(null);

        Assert.Equal(AppPage.Workspace, vm.CurrentPage);
        Assert.Equal("feature/a", vm.Workspace.SelectedItem?.Name);

        vm.CloseGeneralDetailCommand.Execute(null);
        Assert.Null(vm.GeneralDetail);
        Assert.False(cell.IsSelected);
    }

    [Fact]
    public async Task Clicking_a_single_entity_row_selects_it_and_a_group_row_opens_workspace()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        GitSandbox.WriteFile(sandbox.Work, "wip.txt", "x");
        foreach (var name in new[] { "a", "b", "c" })
        {
            AddUnpublished(sandbox, name);
        }

        using var vm = await CreateAsync(sandbox);
        var worktreeRow = vm.General.AttentionItems.Single(r => r.Item.Kind == EntityKind.Worktree);

        vm.SelectAttentionCommand.Execute(worktreeRow);

        Assert.Equal(AppPage.General, vm.CurrentPage);
        Assert.IsType<DetailViewModel>(vm.GeneralDetail);

        vm.SelectAttentionCommand.Execute(vm.General.AttentionItems.First(r => r.IsGroup));

        Assert.Equal(AppPage.Workspace, vm.CurrentPage);
        Assert.Equal(WorkspaceFilter.NeedsAttention, vm.Workspace.Filter);
    }

    [Fact]
    public async Task Kpis_show_counters_clean_worktree_ratio_and_fetch_age()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        using var vm = await CreateAsync(sandbox);

        Assert.Equal(["Probleme", "Atenție", "Necunoscut", "Worktree-uri curate", "Ultimul fetch · prag 24\u00A0h"],
            vm.General.Kpis.Select(k => k.Label));
        var worktrees = vm.General.Kpis[3];
        Assert.Equal("1/1", worktrees.Value);
        Assert.Equal(1.0, worktrees.Fraction);
        var fetch = vm.General.Kpis[4];
        Assert.Equal("0 h", fetch.Value);
        Assert.Equal(StatusLevel.Ok, fetch.Level);
    }

    [Fact]
    public async Task Never_fetched_kpi_says_so_instead_of_an_age()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        File.Delete(Path.Combine(sandbox.Work, ".git", "FETCH_HEAD"));
        using var vm = await CreateAsync(sandbox);

        var fetch = vm.General.Kpis[4];
        Assert.Equal("niciunul", fetch.Value);
        Assert.Null(fetch.Fraction);
        Assert.Equal(StatusLevel.Atentie, fetch.Level);
    }

    [Fact]
    public async Task Quick_search_ranks_prefix_matches_first_and_jumps_to_the_entity()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "feature/export");
        sandbox.Git(sandbox.Work, "branch", "export-old");
        using var vm = await CreateAsync(sandbox);

        vm.Search.Query = "export";

        Assert.True(vm.Search.IsOpen);
        Assert.Equal(["export-old", "feature/export"], vm.Search.Results.Select(r => r.Label));
        Assert.Equal("export-old", vm.Search.SelectedResult?.Label);
        vm.Search.Move(1);
        Assert.Equal("feature/export", vm.Search.SelectedResult?.Label);

        vm.OpenSearchResultCommand.Execute(null);

        Assert.Equal(AppPage.Workspace, vm.CurrentPage);
        Assert.Equal("feature/export", vm.Workspace.SelectedItem?.Name);
        Assert.Equal(string.Empty, vm.Search.Query);
        Assert.False(vm.Search.IsOpen);
    }

    [Fact]
    public async Task Pull_requests_appear_on_the_map_and_open_in_the_side_panel()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "feature/ready");
        using var cacheDir = GitSandbox.Create();
        var config = new MonitorConfig { Repositories = [new RepositoryConfig { Name = "t", Path = sandbox.Work, GitHub = Repo }] };
        var service = new MonitorService(config, new LocalGitReader(new GitRunner()), new SnapshotCache(cacheDir.Root),
            gitHub: new GitHubReader(new FakeGhClient(Responses(), [Repo])));
        using var vm = new MainViewModel(new FakeSource(config) { Live = await service.RefreshAsync() }, new FakePlatform());
        await vm.InitializeAsync();

        var prs = vm.General.Projects[0].Sections.Single(s => s.Title == "PR deschise");
        Assert.Equal(prs.Total, prs.Cells.Count); // open PRs are always shown
        Assert.Contains(vm.General.Distribution, d => d.Axis == Axis.GitHub);
        var cell = prs.Cells.Single(c => c.Name == "13");

        vm.General.SelectCellCommand.Execute(cell);

        var detail = Assert.IsType<PullRequestDetailViewModel>(vm.GeneralDetail);
        Assert.StartsWith("#13 ", detail.Title, StringComparison.Ordinal);
        var row = vm.General.AttentionItems.Single(r => r.Item.Kind == EntityKind.PullRequest && r.Item.Members[0] == "13");
        Assert.Equal("PR #13", row.EntityLabel);
        Assert.StartsWith("GitHub · citit ", row.Explanation!.Source, StringComparison.Ordinal);

        vm.Search.Query = "#13";
        Assert.Equal(MapCellKind.PullRequest, vm.Search.Results[0].Kind);
        vm.OpenSearchResultCommand.Execute(null);
        Assert.Equal(AppPage.GitHub, vm.CurrentPage);
        Assert.Equal("#13", vm.GitHub.SelectedPullRequest?.Number);
    }
}
