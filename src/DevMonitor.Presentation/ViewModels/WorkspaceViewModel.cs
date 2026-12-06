using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public enum WorkspaceFilter
{
    All,
    NeedsAttention,
    Unpublished,
    NoUpstream,
    WithChanges,
    Diverged,
    WithWorktree,
}

/// <summary>
/// Git Workspace page: worktree cards and the branch map ("Hartă branch-uri"), filters, relation highlighting
/// and the detail pane. The commit graph mode is a separate view model.
/// </summary>
public sealed partial class WorkspaceViewModel(IMonitorDataSource source, IPlatformServices platform, TimeProvider time)
    : ObservableObject
{
    /// <summary>Commits read for the detail pane's history.</summary>
    public const int HistoryCount = 30;

    private List<WorkspaceItemViewModel> _all = [];
    private Dictionary<string, BranchLaneViewModel> _lanes = new(StringComparer.Ordinal);
    private CancellationTokenSource? _detailCts;
    private string? _hoverKey;

    [ObservableProperty]
    private WorkspaceFilter _filter = WorkspaceFilter.All;

    [ObservableProperty]
    private WorkspaceMode _mode = WorkspaceMode.BranchMap;

    [ObservableProperty]
    private WorkspaceItemViewModel? _selectedItem;

    [ObservableProperty]
    private BranchLaneViewModel? _selectedLane;

    [ObservableProperty]
    private DetailViewModel? _detail;

    [ObservableProperty]
    private bool _showMultipleRepositories;

    /// <summary>Show branches whose commits are all on the default branch (hidden by default: no information).</summary>
    [ObservableProperty]
    private bool _showIntegrated;

    /// <summary>Logarithmic bar lengths, so a branch 300 commits behind stays readable next to one 2 behind.</summary>
    [ObservableProperty]
    private bool _isLogScale = true;

    /// <summary>Text filter on branch and worktree names.</summary>
    [ObservableProperty]
    private string _nameFilter = string.Empty;

    /// <summary>Largest ahead or behind value among the shown lanes; every bar uses this one scale.</summary>
    [ObservableProperty]
    private int _maxDistance = 1;

    [ObservableProperty]
    private int _hiddenIntegratedCount;

    public ObservableCollection<WorkspaceItemViewModel> Worktrees { get; } = [];

    public ObservableCollection<WorkspaceItemViewModel> LocalBranches { get; } = [];

    public ObservableCollection<WorkspaceItemViewModel> RemoteBranches { get; } = [];

    /// <summary>All visible rows in display order (worktrees, local branches, remote refs).</summary>
    public ObservableCollection<WorkspaceItemViewModel> VisibleItems { get; } = [];

    public ObservableCollection<WorktreeTileViewModel> WorktreeTiles { get; } = [];

    public ObservableCollection<BranchLaneViewModel> Lanes { get; } = [];

    /// <summary>The "Commit Graph" mode: read only while shown.</summary>
    public CommitGraphViewModel Graph { get; } = new(source);

    private bool _graphWired;

    public bool IsBranchMap => Mode == WorkspaceMode.BranchMap;

    public bool IsCommitGraph => Mode == WorkspaceMode.CommitGraph;

    public string HiddenIntegratedText => HiddenIntegratedCount == 1
        ? "1 branch integrat în ramura implicită este ascuns"
        : $"{HiddenIntegratedCount} branch-uri integrate în ramura implicită sunt ascunse";

    public int NeedsAttentionCount => _all.Count(i => i.Level is { } l && l != StatusLevel.Ok);

    public int UnpublishedCount => _all.Count(i => i.Kind == ItemKind.LocalBranch && i.HasUnpublished);

    public int NoUpstreamCount => _all.Count(i => i.Kind == ItemKind.LocalBranch && i.HasNoUpstream);

    public int WithChangesCount => _all.Count(i => i.Kind == ItemKind.Worktree && HasChanges(i));

    public int DivergedCount => _lanes.Values.Count(l => l.IsDiverged || l.Upstream == UpstreamRelation.Diverged);

    public int WithWorktreeCount => _lanes.Values.Count(l => l.WorktreeName is not null);

    public int TotalCount => _all.Count(i => i.Kind != ItemKind.RemoteBranch);

    public void Update(IReadOnlyList<RepositoryState> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        var selectedKey = SelectedItem?.Key;
        _all = states.SelectMany(WorkspaceItemViewModel.FromRepository).ToList();
        _lanes = _all.Where(i => i.Kind == ItemKind.LocalBranch).Select(BranchLaneViewModel.From).ToDictionary(l => l.Key, StringComparer.Ordinal);
        ShowMultipleRepositories = states.Count > 1;
        foreach (var name in new[] { nameof(NeedsAttentionCount), nameof(UnpublishedCount), nameof(NoUpstreamCount), nameof(TotalCount),
                     nameof(WithChangesCount), nameof(DivergedCount), nameof(WithWorktreeCount) })
        {
            OnPropertyChanged(name);
        }

        ApplyFilter();
        Select(selectedKey);
        WireGraph();
        Graph.Update(states, IsCommitGraph);
    }

    /// <summary>Any item with this key, visible or not (used by other pages' detail panels).</summary>
    public WorkspaceItemViewModel? FindItem(string key) => _all.FirstOrDefault(i => i.Key == key);

    /// <summary>Selects the item with this key if it is visible; otherwise clears the selection.</summary>
    public void Select(string? key)
    {
        SelectedItem = key is null
            ? null
            : VisibleItems.FirstOrDefault(i => i.Key == key);
    }

    /// <summary>Hover on a worktree card or a lane: highlights it and what it is related to; null clears.</summary>
    public void Hover(string? key)
    {
        _hoverKey = key;
        MarkRelations();
    }

    [RelayCommand]
    private void SetFilter(WorkspaceFilter filter) => Filter = filter;

    [RelayCommand]
    private void SetMode(WorkspaceMode mode) => Mode = mode;

    [RelayCommand]
    private void CloseDetail() => SelectedItem = null;

    [RelayCommand]
    private void SelectTile(WorktreeTileViewModel? tile) => Select(tile?.Key);

    [RelayCommand]
    private void ToggleIntegrated() => ShowIntegrated = !ShowIntegrated;

    partial void OnModeChanged(WorkspaceMode value)
    {
        OnPropertyChanged(nameof(IsBranchMap));
        OnPropertyChanged(nameof(IsCommitGraph));
        if (value == WorkspaceMode.CommitGraph)
        {
            WireGraph();
            // the branch selected on the map opens at its head
            if (SelectedLane?.Item.Branch is { } branch && branch.Head.TryGetValue(out var head))
            {
                Graph.SelectSha(head, SelectedLane.RepositoryName);
            }

            _ = Graph.LoadAsync();
        }
    }

    private void WireGraph()
    {
        if (_graphWired)
        {
            return;
        }

        _graphWired = true;
        Graph.NavigateRequested += (_, key) =>
        {
            Mode = WorkspaceMode.BranchMap;
            Filter = WorkspaceFilter.All;
            NameFilter = string.Empty;
            Select(key);
        };
    }

    partial void OnHiddenIntegratedCountChanged(int value) => OnPropertyChanged(nameof(HiddenIntegratedText));

    partial void OnFilterChanged(WorkspaceFilter value) => Reapply();

    partial void OnShowIntegratedChanged(bool value) => Reapply();

    partial void OnNameFilterChanged(string value) => Reapply();

    partial void OnSelectedLaneChanged(BranchLaneViewModel? value)
    {
        if (value is not null && SelectedItem?.Key != value.Key)
        {
            Select(value.Key);
        }
    }

    partial void OnSelectedItemChanged(WorkspaceItemViewModel? value)
    {
        if (value is not null && _lanes.TryGetValue(value.Key, out var hidden) && !Lanes.Contains(hidden))
        {
            ShowIntegrated = true; // a selection from another page must be visible on the map
        }

        SelectedLane = value is null ? null : Lanes.FirstOrDefault(l => l.Key == value.Key);
        MarkRelations();
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = null;
        if (value is null)
        {
            Detail = null;
            return;
        }

        var detail = DetailViewModel.Create(value, platform, time.GetUtcNow());
        Detail = detail;
        _detailCts = new CancellationTokenSource();
        _ = LoadCommitsSafeAsync(detail, _detailCts.Token);
    }

    private async Task LoadCommitsSafeAsync(DetailViewModel detail, CancellationToken token)
    {
        try
        {
            await detail.LoadCommitsAsync(source, HistoryCount, token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Reapply()
    {
        var key = SelectedItem?.Key;
        ApplyFilter();
        Select(key);
    }

    private bool HasChanges(WorkspaceItemViewModel item) =>
        item.Worktree is { } w && w.Status.TryGetValue(out var status) && !status!.IsClean;

    private bool Visible(WorkspaceItemViewModel item)
    {
        if (NameFilter.Length > 0 && !item.Name.Contains(NameFilter.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _lanes.TryGetValue(item.Key, out var lane);
        return Filter switch
        {
            WorkspaceFilter.NeedsAttention => item.Level is { } l && l != StatusLevel.Ok,
            WorkspaceFilter.Unpublished => item.Kind == ItemKind.LocalBranch && item.HasUnpublished,
            WorkspaceFilter.NoUpstream => item.Kind == ItemKind.LocalBranch && item.HasNoUpstream,
            WorkspaceFilter.WithChanges => item.Kind == ItemKind.Worktree ? HasChanges(item)
                : lane?.WorktreeDirty == true,
            WorkspaceFilter.Diverged => lane is not null && (lane.IsDiverged || lane.Upstream == UpstreamRelation.Diverged),
            WorkspaceFilter.WithWorktree => item.Kind == ItemKind.Worktree || lane?.WorktreeName is not null,
            _ => true,
        };
    }

    private void ApplyFilter()
    {
        Replace(Worktrees, _all.Where(i => i.Kind == ItemKind.Worktree && Visible(i)));
        Replace(LocalBranches, _all.Where(i => i.Kind == ItemKind.LocalBranch && Visible(i))
            .OrderByDescending(i => i.Level).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase));
        Replace(RemoteBranches, _all.Where(i => i.Kind == ItemKind.RemoteBranch && Visible(i)));
        Replace(VisibleItems, Worktrees.Concat(LocalBranches).Concat(RemoteBranches).ToList());

        Replace(WorktreeTiles, Worktrees.Select(WorktreeTileViewModel.From));
        var lanes = LocalBranches.Select(i => _lanes[i.Key]).ToList();
        var shown = lanes.Where(l => ShowIntegrated || !l.IsIntegrated || Filter != WorkspaceFilter.All || NameFilter.Length > 0).ToList();
        HiddenIntegratedCount = lanes.Count - shown.Count;
        // the default branch first (it is the axis), then by severity and name
        Replace(Lanes, shown.OrderByDescending(l => l.IsDefault).ThenByDescending(l => l.Level).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase));
        MaxDistance = Math.Max(1, Lanes.Where(l => l.HasDistance).Select(l => Math.Max(l.Ahead, l.Behind)).DefaultIfEmpty(1).Max());
        MarkRelations();
    }

    /// <summary>Marks the selected or hovered element and its relations (worktree ↔ branch); dims the rest while hovering.</summary>
    private void MarkRelations()
    {
        var related = RelatedKeys(_hoverKey ?? SelectedItem?.Key);
        // hovering another card dims the rest, but never the selection the detail panel is showing
        var selected = RelatedKeys(SelectedItem?.Key);
        var dim = _hoverKey is not null;
        foreach (var lane in Lanes)
        {
            lane.IsRelated = related.Contains(lane.Key);
            lane.IsDimmed = dim && !lane.IsRelated && !selected.Contains(lane.Key);
        }

        foreach (var tile in WorktreeTiles)
        {
            tile.IsRelated = related.Contains(tile.Key);
            tile.IsDimmed = dim && !tile.IsRelated && !selected.Contains(tile.Key);
        }
    }

    /// <summary>The key itself plus its worktree (for a branch) or its branch (for a worktree).</summary>
    private HashSet<string> RelatedKeys(string? focus)
    {
        var related = new HashSet<string>(StringComparer.Ordinal);
        if (focus is null)
        {
            return related;
        }

        related.Add(focus);
        if (_lanes.TryGetValue(focus, out var lane) && lane.WorktreeKey is not null)
        {
            related.Add(lane.WorktreeKey);
        }

        foreach (var tile in WorktreeTiles.Where(t => t.Key == focus && t.BranchKey is not null))
        {
            related.Add(tile.BranchKey!);
        }

        return related;
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
