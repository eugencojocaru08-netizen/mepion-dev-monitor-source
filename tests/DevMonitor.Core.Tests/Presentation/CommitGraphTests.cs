using DevMonitor.Core.Model;
using DevMonitor.Core.Tests.Git;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.Core.Tests.Presentation;

public class CommitGraphLayoutTests
{
    private static GraphCommit C(string sha, params string[] parents) => new(sha, parents, DateTimeOffset.UnixEpoch, "a", sha);

    /// <summary>Every line leaving a row's bottom enters the next row's top at the same lane.</summary>
    internal static void AssertContinuous(IReadOnlyList<GraphRow> rows)
    {
        for (var i = 0; i + 1 < rows.Count; i++)
        {
            Assert.Equal(rows[i].Bottom.Select(l => l.To).Distinct().Order(), rows[i + 1].Top.Select(l => l.From).Distinct().Order());
        }

        Assert.DoesNotContain(rows[^1].Bottom, l => l.From != l.To); // nothing left dangling after the root
    }

    [Fact]
    public void Linear_history_stays_in_one_lane()
    {
        var rows = CommitGraphLayout.Layout([C("c", "b"), C("b", "a"), C("a")]);

        Assert.All(rows, r => Assert.Equal(0, r.Lane));
        Assert.All(rows, r => Assert.Equal(1, r.Width));
        Assert.Empty(rows[^1].Bottom);
        AssertContinuous(rows);
    }

    [Fact]
    public void Merge_opens_a_lane_for_the_second_parent_and_it_joins_back()
    {
        // m = merge(a2, b1); b1 → a1; a2 → a1
        var rows = CommitGraphLayout.Layout([C("m", "a2", "b1"), C("b1", "a1"), C("a2", "a1"), C("a1")]);

        Assert.Equal(0, rows[0].Lane);
        Assert.Equal([0, 1], rows[0].Bottom.Select(l => l.To).Order());
        Assert.Equal(1, rows[1].Lane); // the merged branch runs in lane 1
        Assert.Equal(0, rows[2].Lane);
        Assert.Equal(0, rows[3].Lane); // the first-parent line stays on the left
        Assert.Contains(rows[2].Bottom, l => l.From == 1 && l.To == 0); // lane 1 joins it toward the fork point
        Assert.NotEqual(rows[0].Color, rows[1].Color);
        AssertContinuous(rows);
    }

    [Fact]
    public void Two_tips_with_a_common_parent_use_two_lanes()
    {
        var rows = CommitGraphLayout.Layout([C("x", "a"), C("y", "a"), C("a")]);

        Assert.Equal(0, rows[0].Lane);
        Assert.Equal(1, rows[1].Lane);
        Assert.Equal(2, rows[1].Width);
        Assert.Contains(rows[1].Bottom, l => l.From == 1 && l.To == 0); // joins the lane already waiting for "a"
        Assert.Equal(0, rows[2].Lane);
        AssertContinuous(rows);
    }

    [Fact]
    public void Freed_lanes_are_reused()
    {
        // t1 and t2 are separate roots; after t1's history ends its lane is free for t2
        var rows = CommitGraphLayout.Layout([C("t1", "r1"), C("r1"), C("t2", "r2"), C("r2")]);

        Assert.All(rows, r => Assert.Equal(0, r.Lane));
    }

    [Fact]
    public async Task Real_history_is_continuous()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        var graph = await new DevMonitor.Core.Collection.LocalGitReader(new DevMonitor.Core.Git.GitRunner()).ReadCommitGraphAsync(sandbox.Work, 100);

        AssertContinuous(CommitGraphLayout.Layout(graph.Value!.Commits));
    }
}

public class CommitGraphViewModelTests
{
    private static async Task<MainViewModel> CreateAsync(GitSandbox sandbox)
    {
        var config = States.Config(("t", sandbox.Work));
        var vm = new MainViewModel(new FakeSource(config) { Live = await States.ReadAsync(config) }, new FakePlatform());
        await vm.InitializeAsync();
        return vm;
    }

    private static async Task<CommitGraphViewModel> ShowGraphAsync(MainViewModel vm)
    {
        vm.Workspace.SetModeCommand.Execute(WorkspaceMode.CommitGraph);
        await vm.Workspace.Graph.LoadAsync();
        return vm.Workspace.Graph;
    }

    private static CommitNodeViewModel Node(CommitGraphViewModel graph, string subject) => graph.Commits.Single(c => c.Subject == subject);

    [Fact]
    public async Task Graph_is_read_only_when_shown()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        var config = States.Config(("t", sandbox.Work));
        var source = new FakeSource(config) { Live = await States.ReadAsync(config) };
        using var vm = new MainViewModel(source, new FakePlatform());
        await vm.InitializeAsync();
        Assert.Equal(0, source.GraphRequests);

        await ShowGraphAsync(vm);

        Assert.True(source.GraphRequests > 0);
        Assert.Equal(6, vm.Workspace.Graph.Commits.Count);
        Assert.False(vm.Workspace.Graph.IsTruncated);
    }

    [Fact]
    public async Task Labels_merges_and_unpublished_commits_come_from_real_refs()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        using var vm = await CreateAsync(sandbox);
        var graph = await ShowGraphAsync(vm);

        var merge = Node(graph, "merge feature");
        Assert.True(merge.IsMerge);
        Assert.Contains(merge.Refs, r => r.Kind == RefKind.LocalBranch && r.Name == "main" && r.IsDefault);
        Assert.Contains(merge.Refs, r => r.Kind == RefKind.RemoteBranch && r.Name == "origin/main");
        Assert.Contains(merge.Refs, r => r.Kind == RefKind.Worktree);
        Assert.DoesNotContain(merge.Refs, r => r.Name.EndsWith("/HEAD", StringComparison.Ordinal));
        Assert.False(merge.IsUnpublished);
        Assert.False(Node(graph, "feature one").IsUnpublished); // pushed through the merge

        var wip = Node(graph, "local only");
        Assert.True(wip.IsUnpublished);
        Assert.Contains(wip.Refs, r => r.Kind == RefKind.LocalBranch && r.Name == "wip");
        Assert.True(graph.LaneCount >= 2);
    }

    [Fact]
    public async Task Selection_keeps_ancestors_and_descendants_and_dims_the_rest()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        using var vm = await CreateAsync(sandbox);
        var graph = await ShowGraphAsync(vm);

        graph.SelectedCommit = Node(graph, "feature two");

        Assert.False(Node(graph, "feature one").IsDimmed); // ancestor
        Assert.False(Node(graph, "merge feature").IsDimmed); // descendant
        Assert.False(Node(graph, "local only").IsDimmed); // descendant through the merge
        Assert.True(Node(graph, "main moves").IsDimmed); // other side of the merge
        Assert.Equal(["feature one"], graph.SelectedParents.Select(p => p.Subject));
        Assert.Equal(["merge feature"], graph.SelectedChildren.Select(p => p.Subject));

        graph.SelectLinkCommand.Execute(graph.SelectedParents[0]);
        Assert.Equal("feature one", graph.SelectedCommit?.Subject);

        graph.ClearSelectionCommand.Execute(null);
        Assert.All(graph.Commits, c => Assert.False(c.IsDimmed));
    }

    [Fact]
    public async Task Text_filter_dims_commits_that_do_not_match()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        using var vm = await CreateAsync(sandbox);
        var graph = await ShowGraphAsync(vm);

        graph.FilterText = "feature";

        Assert.False(Node(graph, "feature one").IsDimmed);
        Assert.False(Node(graph, "merge feature").IsDimmed);
        Assert.True(Node(graph, "local only").IsDimmed);

        graph.FilterText = "wip"; // branch names match too
        Assert.False(Node(graph, "local only").IsDimmed);
    }

    [Fact]
    public async Task Branch_selected_on_the_map_opens_at_its_head_and_a_label_goes_back()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        using var vm = await CreateAsync(sandbox);
        var ws = vm.Workspace;
        ws.SelectedItem = ws.FindItem(SelectionKey.For("t", MapCellKind.LocalBranch, "wip"));

        var graph = await ShowGraphAsync(vm);

        Assert.Equal("local only", graph.SelectedCommit?.Subject);

        graph.OpenRefCommand.Execute(Node(graph, "merge feature").Refs.Single(r => r.Kind == RefKind.LocalBranch));

        Assert.True(ws.IsBranchMap);
        Assert.Equal("main", ws.SelectedLane?.Name);
    }

    [Fact]
    public async Task Window_grows_on_demand_and_zoom_scales_lanes()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        using var vm = await CreateAsync(sandbox);
        var graph = vm.Workspace.Graph;
        graph.Count = 3;
        await ShowGraphAsync(vm);
        Assert.True(graph.IsTruncated);
        Assert.Equal(3, graph.Commits.Count);

        await graph.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(3 + CommitGraphViewModel.PageSize, graph.Count);
        Assert.Equal(6, graph.Commits.Count);
        Assert.False(graph.IsTruncated);

        var width = graph.LaneWidth;
        graph.ZoomInCommand.Execute(null);
        Assert.True(graph.LaneWidth > width);
        graph.ZoomOutCommand.Execute(null);
        graph.ZoomOutCommand.Execute(null);
        graph.ZoomOutCommand.Execute(null);
        Assert.Equal(0.75, graph.Zoom);
    }

    [Fact]
    public void Busy_windows_pack_lanes_instead_of_pushing_messages_away()
    {
        var graph = new CommitGraphViewModel(new FakeSource(States.Config()));

        graph.LaneCount = 3;
        Assert.Equal(graph.LaneWidth, graph.GraphLaneWidth);

        graph.LaneCount = 28;
        Assert.Equal(7, graph.GraphLaneWidth); // 14 lanes' worth of room shared by 28

        graph.LaneCount = 60;
        Assert.Equal(Math.Round(graph.LaneWidth * 0.3), graph.GraphLaneWidth); // never tighter than 30 %
        Assert.True(graph.GraphWidth < 20 * graph.LaneWidth);
        Assert.Equal(61 * graph.GraphLaneWidth, graph.GraphWidth);
    }

    [Fact]
    public async Task Commit_rows_have_readable_names_and_show_at_most_two_labels()
    {
        using var sandbox = CommitGraphReadTests.CreateHistory();
        using var vm = await CreateAsync(sandbox);
        var graph = await ShowGraphAsync(vm);

        var merge = Node(graph, "merge feature");
        Assert.Equal($"{merge.ShortSha} merge feature", merge.ToString());
        Assert.True(merge.Refs.Count >= 3); // main, origin/main and the worktree
        Assert.Equal(CommitNodeViewModel.RowRefLimit, merge.RowRefs.Count);
        Assert.Equal($"+{merge.Refs.Count - 2}", merge.MoreRefsText);
        Assert.Single(merge.CompactRowRefs);
        Assert.Equal($"+{merge.Refs.Count - 1}", merge.CompactMoreRefsText);
    }

    [Fact]
    public async Task Unreadable_history_is_reported_not_drawn()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        using var vm = await CreateAsync(sandbox);
        GitSandbox.DeleteDirectory(sandbox.Work);

        var graph = await ShowGraphAsync(vm);

        Assert.True(graph.HasError);
        Assert.Empty(graph.Commits);
        Assert.StartsWith("Istoricul nu poate fi citit", graph.StatusText, StringComparison.Ordinal);
    }
}
