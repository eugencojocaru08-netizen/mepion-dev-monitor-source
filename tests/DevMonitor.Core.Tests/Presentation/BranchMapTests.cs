using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.Core.Tests.Presentation;

public class BranchMapTests
{
    private static async Task<MainViewModel> CreateAsync(GitSandbox sandbox)
    {
        var config = States.Config(("t", sandbox.Work));
        var vm = new MainViewModel(new FakeSource(config) { Live = await States.ReadAsync(config) }, new FakePlatform());
        await vm.InitializeAsync();
        return vm;
    }

    private static string Key(string branch) => SelectionKey.For("t", MapCellKind.LocalBranch, branch);

    [Fact]
    public async Task Lane_splits_ahead_into_published_and_unpublished_and_counts_behind()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "feature/a");
        sandbox.Commit(sandbox.Work, "a1.txt", "1", "a1");
        sandbox.Git(sandbox.Work, "push", "-q", "-u", "origin", "feature/a");
        sandbox.Commit(sandbox.Work, "a2.txt", "2", "a2");
        sandbox.Commit(sandbox.Work, "a3.txt", "3", "a3");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        var other = sandbox.CloneOther();
        sandbox.Commit(other, "m.txt", "m", "main moves");
        sandbox.Git(other, "push", "-q", "origin", "main");
        sandbox.Git(sandbox.Work, "fetch", "-q", "origin");

        using var vm = await CreateAsync(sandbox);

        var lane = vm.Workspace.Lanes.Single(l => l.Name == "feature/a");
        Assert.True(lane.HasDistance);
        Assert.Equal(1, lane.AheadPublished);
        Assert.Equal(2, lane.AheadUnpublished);
        Assert.Equal(1, lane.Behind);
        Assert.True(lane.IsDiverged);
        Assert.Equal(UpstreamRelation.Ahead, lane.Upstream);
        Assert.Equal("↑2 ↓0", lane.UpstreamText);
        Assert.Contains("origin/main", lane.DistanceTooltip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_branch_is_first_and_integrated_branches_are_hidden_until_asked()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "merged-1");
        sandbox.Git(sandbox.Work, "branch", "merged-2");
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "zz-work");
        sandbox.Commit(sandbox.Work, "w.txt", "w", "work");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");

        using var vm = await CreateAsync(sandbox);
        var ws = vm.Workspace;

        Assert.True(ws.Lanes[0].IsDefault);
        Assert.Equal("main", ws.Lanes[0].Name);
        Assert.Equal("main", ws.Lanes[0].ToString()); // automation name, not the type name
        Assert.DoesNotContain(ws.Lanes, l => l.Name.StartsWith("merged-", StringComparison.Ordinal));
        Assert.Equal(2, ws.HiddenIntegratedCount);
        Assert.Contains("2 branch-uri integrate", ws.HiddenIntegratedText, StringComparison.Ordinal);

        ws.ToggleIntegratedCommand.Execute(null);

        Assert.Contains(ws.Lanes, l => l.Name == "merged-1" && l.IsIntegrated);
        Assert.Equal(0, ws.HiddenIntegratedCount);
    }

    [Fact]
    public async Task Selecting_a_hidden_integrated_branch_shows_it_on_the_map()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "merged-1");
        using var vm = await CreateAsync(sandbox);
        var ws = vm.Workspace;
        Assert.DoesNotContain(ws.Lanes, l => l.Name == "merged-1");

        ws.SelectedItem = ws.FindItem(Key("merged-1"));

        Assert.True(ws.ShowIntegrated);
        Assert.Equal("merged-1", ws.SelectedLane?.Name);
    }

    [Fact]
    public async Task Worktree_links_to_its_branch_and_hover_dims_unrelated_elements()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var wtPath = Path.Combine(sandbox.Root, "wt-feature");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "feature/wt", wtPath);
        sandbox.Commit(wtPath, "f.txt", "f", "feature commit");
        GitSandbox.WriteFile(wtPath, "dirty.txt", "x");
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "other");
        sandbox.Commit(sandbox.Work, "o.txt", "o", "other");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");

        using var vm = await CreateAsync(sandbox);
        var ws = vm.Workspace;

        var lane = ws.Lanes.Single(l => l.Name == "feature/wt");
        Assert.Equal("wt-feature", lane.WorktreeName);
        Assert.True(lane.WorktreeDirty);
        var tile = ws.WorktreeTiles.Single(t => t.Name == "wt-feature");
        Assert.Equal(Key("feature/wt"), tile.BranchKey);
        Assert.Equal(1, tile.Untracked);
        Assert.False(tile.IsClean);

        ws.Hover(tile.Key);

        Assert.True(lane.IsRelated);
        Assert.False(lane.IsDimmed);
        Assert.True(ws.Lanes.Single(l => l.Name == "other").IsDimmed);
        Assert.True(ws.WorktreeTiles.Single(t => t.IsMain).IsDimmed);

        ws.Hover(null);

        Assert.All(ws.Lanes, l => Assert.False(l.IsDimmed));

        // the lane the detail panel shows stays lit while another card is hovered
        var other = ws.Lanes.Single(l => l.Name == "other");
        ws.Select(other.Key);
        ws.Hover(tile.Key);
        Assert.False(other.IsDimmed);
        Assert.True(ws.WorktreeTiles.Single(t => t.IsMain).IsDimmed);
    }

    [Fact]
    public async Task New_filters_select_dirty_worktrees_diverged_branches_and_checked_out_branches()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        var wtPath = Path.Combine(sandbox.Root, "wt-x");
        sandbox.Git(sandbox.Work, "worktree", "add", "-q", "-b", "feature/x", wtPath);
        GitSandbox.WriteFile(wtPath, "dirty.txt", "x");
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "diverged");
        sandbox.Commit(sandbox.Work, "d.txt", "d", "d");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        var other = sandbox.CloneOther();
        sandbox.Commit(other, "m.txt", "m", "main moves");
        sandbox.Git(other, "push", "-q", "origin", "main");
        sandbox.Git(sandbox.Work, "fetch", "-q", "origin");

        using var vm = await CreateAsync(sandbox);
        var ws = vm.Workspace;

        ws.SetFilterCommand.Execute(WorkspaceFilter.WithChanges);
        Assert.Equal(["wt-x"], ws.WorktreeTiles.Select(t => t.Name));
        Assert.Equal(["feature/x"], ws.Lanes.Select(l => l.Name));
        Assert.Equal(1, ws.WithChangesCount);

        ws.SetFilterCommand.Execute(WorkspaceFilter.Diverged);
        Assert.Equal(["diverged"], ws.Lanes.Select(l => l.Name));

        ws.SetFilterCommand.Execute(WorkspaceFilter.WithWorktree);
        Assert.Equal(["feature/x", "main"], ws.Lanes.Select(l => l.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, ws.WithWorktreeCount);
    }

    [Fact]
    public async Task Name_filter_keeps_matching_lanes_and_tiles()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "agent/alpha");
        sandbox.Git(sandbox.Work, "branch", "agent/beta");
        using var vm = await CreateAsync(sandbox);
        var ws = vm.Workspace;

        ws.NameFilter = "alp";

        Assert.Equal(["agent/alpha"], ws.Lanes.Select(l => l.Name));
        Assert.Empty(ws.WorktreeTiles);
    }

    [Fact]
    public async Task Max_distance_is_shared_by_all_shown_lanes()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "long");
        for (var i = 0; i < 5; i++)
        {
            sandbox.Commit(sandbox.Work, $"l{i}.txt", "l", $"l{i}");
        }

        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "short", "main");
        sandbox.Commit(sandbox.Work, "s.txt", "s", "s");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");

        using var vm = await CreateAsync(sandbox);

        Assert.Equal(5, vm.Workspace.MaxDistance);
    }

    [Fact]
    public async Task Lifecycle_label_comes_only_from_configuration()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "branch", "agent/waiting-for-review");
        sandbox.Git(sandbox.Work, "branch", "preserved/old");
        using var vm = await CreateAsync(sandbox);
        vm.Workspace.ShowIntegrated = true;

        // names suggest a state, but nothing is configured: no label is inferred
        Assert.All(vm.Workspace.Lanes, l => Assert.False(l.HasLifecycle));
    }

    [Fact]
    public async Task Configured_lifecycle_is_shown_on_the_lane()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "checkout", "-q", "-b", "kept");
        sandbox.Commit(sandbox.Work, "k.txt", "k", "k");
        sandbox.Git(sandbox.Work, "checkout", "-q", "main");
        var config = new DevMonitor.Core.Configuration.MonitorConfig
        {
            Repositories =
            [
                new DevMonitor.Core.Configuration.RepositoryConfig
                {
                    Name = "t",
                    Path = sandbox.Work,
                    Lifecycle = new DevMonitor.Core.Configuration.LifecycleConfig
                    {
                        Branches = { ["kept"] = DevMonitor.Core.Model.Lifecycle.Preserved },
                    },
                },
            ],
        };
        using var vm = new MainViewModel(new FakeSource(config) { Live = await States.ReadAsync(config) }, new FakePlatform());
        await vm.InitializeAsync();

        Assert.Equal("Păstrat", vm.Workspace.Lanes.Single(l => l.Name == "kept").LifecycleLabel);
    }

    [Fact]
    public async Task Mode_switch_exposes_branch_map_and_commit_graph_flags()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        using var vm = await CreateAsync(sandbox);
        var ws = vm.Workspace;
        Assert.True(ws.IsBranchMap);

        ws.SetModeCommand.Execute(WorkspaceMode.CommitGraph);

        Assert.True(ws.IsCommitGraph);
        Assert.False(ws.IsBranchMap);
    }
}
