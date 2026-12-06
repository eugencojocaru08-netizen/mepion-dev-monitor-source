using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public enum RefKind
{
    LocalBranch,
    RemoteBranch,
    Worktree,
}

/// <summary>A label on a commit: a local branch, a remote-tracking branch or a worktree whose HEAD is there.</summary>
public sealed record RefLabelViewModel(string Name, RefKind Kind, bool IsDefault, string? Key)
{
    public string Tooltip => Kind switch
    {
        RefKind.LocalBranch => $"Branch local {Name}{(IsDefault ? " (ramura implicită)" : string.Empty)}",
        RefKind.RemoteBranch => $"Ref remote-tracking {Name} (din ultimul fetch)",
        _ => $"HEAD-ul worktree-ului {Name}",
    };
}

/// <summary>A commit linked from the detail (parent or child), selectable when it is in the window.</summary>
public sealed record CommitLinkViewModel(string Sha, string ShortSha, string Subject, bool InWindow);

/// <summary>One row of the commit graph.</summary>
public sealed partial class CommitNodeViewModel : ObservableObject
{
    public required GraphCommit Commit { get; init; }

    public required GraphRow Row { get; init; }

    public required IReadOnlyList<RefLabelViewModel> Refs { get; init; }

    /// <summary>No remote-tracking ref contains this commit (computed from the graph itself, no extra git call).</summary>
    public required bool IsUnpublished { get; init; }

    public required string DateText { get; init; }

    public string Sha => Commit.Sha;

    public string ShortSha => Formatting.ShortSha(Commit.Sha);

    public string Subject => Commit.Subject;

    public string Author => Commit.Author;

    /// <summary>Read by screen readers and UI Automation as the row's name.</summary>
    public override string ToString() => $"{ShortSha} {Subject}";

    public bool IsMerge => Commit.Parents.Count > 1;

    public bool HasRefs => Refs.Count > 0;

    /// <summary>Labels shown on the row itself: the first two, so the message keeps its room; all of them are in the detail panel.</summary>
    public IReadOnlyList<RefLabelViewModel> RowRefs => Refs.Count <= RowRefLimit ? Refs : Refs.Take(RowRefLimit).ToList();

    /// <summary>"+3" when the row hides labels, else empty.</summary>
    public string MoreRefsText => Refs.Count > RowRefLimit ? $"+{Refs.Count - RowRefLimit}" : string.Empty;

    public const int RowRefLimit = 2;

    /// <summary>The single label kept on the row while the commit panel narrows the list.</summary>
    public IReadOnlyList<RefLabelViewModel> CompactRowRefs => Refs.Count <= 1 ? Refs : Refs.Take(1).ToList();

    /// <summary>"+n" for the compact row, else empty.</summary>
    public string CompactMoreRefsText => Refs.Count > 1 ? $"+{Refs.Count - 1}" : string.Empty;

    [ObservableProperty]
    private bool _isDimmed;
}

/// <summary>
/// "Commit Graph": the real history of all local and remote-tracking branches (git log --topo-order), drawn with lanes,
/// merges and labels. Selecting a commit highlights its ancestors and descendants; a text filter dims non-matching commits.
/// </summary>
public sealed partial class CommitGraphViewModel(IMonitorDataSource source) : ObservableObject
{
    public const int PageSize = 300;

    public static readonly IReadOnlyList<double> ZoomLevels = [0.75, 1.0, 1.25, 1.5];

    private IReadOnlyList<RepositoryState> _states = [];
    private Dictionary<string, CommitNodeViewModel> _bySha = new(StringComparer.Ordinal);
    private Dictionary<string, List<string>> _children = new(StringComparer.Ordinal);
    private CancellationTokenSource? _cts;
    private string? _pendingSelection;
    private int _zoomIndex = 1;
    private bool _settingRepository;

    public ObservableCollection<CommitNodeViewModel> Commits { get; } = [];

    public ObservableCollection<string> Repositories { get; } = [];

    [ObservableProperty]
    private string? _selectedRepository;

    [ObservableProperty]
    private CommitNodeViewModel? _selectedCommit;

    [ObservableProperty]
    private int _count = PageSize;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isTruncated;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    /// <summary>Widest row in lanes; every cell uses this width so the graph column lines up.</summary>
    [ObservableProperty]
    private int _laneCount = 1;

    [ObservableProperty]
    private double _zoom = 1.0;

    [ObservableProperty]
    private string _filterText = string.Empty;

    public bool ShowRepositoryPicker => Repositories.Count > 1;

    public double LaneWidth => Math.Round(14 * Zoom);

    public double RowHeight => Math.Round(26 * Zoom);

    /// <summary>Lanes drawn at full spacing; busier windows pack their lanes tighter instead of pushing the messages away.</summary>
    public const int SpacedLanes = 14;

    /// <summary>Distance between lanes as drawn: <see cref="LaneWidth"/>, down to 30 % of it when there are many lanes.</summary>
    public double GraphLaneWidth => LaneCount <= SpacedLanes ? LaneWidth
        : Math.Max(Math.Round(LaneWidth * 0.3), Math.Floor(SpacedLanes * LaneWidth / LaneCount));

    public double GraphWidth => LaneCount * GraphLaneWidth + GraphLaneWidth;

    public IReadOnlyList<CommitLinkViewModel> SelectedParents => SelectedCommit is null ? []
        : SelectedCommit.Commit.Parents.Select(Link).ToList();

    public IReadOnlyList<CommitLinkViewModel> SelectedChildren => SelectedCommit is null ? []
        : (_children.TryGetValue(SelectedCommit.Sha, out var c) ? c : []).Select(Link).ToList();

    /// <summary>Raised when a branch or worktree label asks to be shown on the branch map.</summary>
    public event EventHandler<string>? NavigateRequested;

    /// <summary>New repository states (after a refresh). Reloads when the graph is shown.</summary>
    public void Update(IReadOnlyList<RepositoryState> states, bool active)
    {
        ArgumentNullException.ThrowIfNull(states);
        _states = states;
        var names = states.Select(s => s.Config.Name).ToList();
        if (!names.SequenceEqual(Repositories))
        {
            Repositories.Clear();
            foreach (var name in names)
            {
                Repositories.Add(name);
            }

            OnPropertyChanged(nameof(ShowRepositoryPicker));
        }

        if (SelectedRepository is null || !names.Contains(SelectedRepository))
        {
            _settingRepository = true; // loaded below when shown
            SelectedRepository = names.FirstOrDefault();
            _settingRepository = false;
        }

        if (active)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Selects the commit with this SHA once it is loaded (e.g. the head of the branch selected on the map).</summary>
    public void SelectSha(string? sha, string? repository = null)
    {
        if (repository is not null && repository != SelectedRepository && Repositories.Contains(repository))
        {
            _pendingSelection = sha;
            SelectedRepository = repository;
            return;
        }

        if (sha is not null && _bySha.TryGetValue(sha, out var node))
        {
            SelectedCommit = node;
        }
        else
        {
            _pendingSelection = sha;
        }
    }

    public async Task LoadAsync()
    {
        var state = _states.FirstOrDefault(s => s.Config.Name == SelectedRepository);
        if (state is null)
        {
            Commits.Clear();
            StatusText = "Niciun repository configurat.";
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = _cts = new CancellationTokenSource();
        var keep = _pendingSelection ?? SelectedCommit?.Sha;
        IsLoading = true;
        HasError = false;
        StatusText = "Se citește istoricul…";
        try
        {
            var graph = await source.ReadCommitGraphAsync(state.Config, Count, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (!graph.TryGetValue(out var value))
            {
                Commits.Clear();
                _bySha.Clear();
                HasError = true;
                StatusText = $"Istoricul nu poate fi citit: {graph.Error}";
                return;
            }

            Build(state, value!);
            IsTruncated = value!.IsTruncated;
            StatusText = $"{value.Commits.Count} commit-uri{(value.IsTruncated ? " (cele mai noi)" : string.Empty)} · toate branch-urile locale și remote-tracking · {Formatting.Provenance(graph)}";
            _pendingSelection = null;
            SelectedCommit = keep is not null && _bySha.TryGetValue(keep, out var node) ? node : null;
            ApplyHighlight();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                IsLoading = false;
            }
        }
    }

    partial void OnSelectedRepositoryChanged(string? value)
    {
        SelectedCommit = null;
        if (!_settingRepository)
        {
            _ = LoadAsync();
        }
    }

    partial void OnSelectedCommitChanged(CommitNodeViewModel? value)
    {
        OnPropertyChanged(nameof(SelectedParents));
        OnPropertyChanged(nameof(SelectedChildren));
        ApplyHighlight();
    }

    partial void OnFilterTextChanged(string value) => ApplyHighlight();

    partial void OnLaneCountChanged(int value)
    {
        OnPropertyChanged(nameof(GraphLaneWidth));
        OnPropertyChanged(nameof(GraphWidth));
    }

    partial void OnZoomChanged(double value)
    {
        OnPropertyChanged(nameof(LaneWidth));
        OnPropertyChanged(nameof(RowHeight));
        OnPropertyChanged(nameof(GraphLaneWidth));
        OnPropertyChanged(nameof(GraphWidth));
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        Count = Math.Min(Count + PageSize, Core.Git.GitCommandPolicy.GraphMaxCountLimit - 1);
        await LoadAsync();
    }

    [RelayCommand]
    private void ZoomIn() => SetZoom(_zoomIndex + 1);

    [RelayCommand]
    private void ZoomOut() => SetZoom(_zoomIndex - 1);

    [RelayCommand]
    private void SelectLink(CommitLinkViewModel? link)
    {
        if (link is not null && _bySha.TryGetValue(link.Sha, out var node))
        {
            SelectedCommit = node;
        }
    }

    [RelayCommand]
    private void OpenRef(RefLabelViewModel? label)
    {
        if (label?.Key is { } key)
        {
            NavigateRequested?.Invoke(this, key);
        }
    }

    [RelayCommand]
    private void ClearSelection() => SelectedCommit = null;

    private void SetZoom(int index)
    {
        _zoomIndex = Math.Clamp(index, 0, ZoomLevels.Count - 1);
        Zoom = ZoomLevels[_zoomIndex];
    }

    private CommitLinkViewModel Link(string sha) => _bySha.TryGetValue(sha, out var node)
        ? new CommitLinkViewModel(sha, node.ShortSha, node.Subject, true)
        : new CommitLinkViewModel(sha, Formatting.ShortSha(sha), "în afara ferestrei citite", false);

    private void Build(RepositoryState state, CommitGraph graph)
    {
        var rows = CommitGraphLayout.Layout(graph.Commits);
        var refs = RefsBySha(state);
        var published = Published(graph.Commits, state.Snapshot);
        _children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var commit in graph.Commits)
        {
            foreach (var parent in commit.Parents)
            {
                if (!_children.TryGetValue(parent, out var list))
                {
                    _children[parent] = list = [];
                }

                list.Add(commit.Sha);
            }
        }

        Commits.Clear();
        _bySha = new Dictionary<string, CommitNodeViewModel>(StringComparer.Ordinal);
        for (var i = 0; i < graph.Commits.Count; i++)
        {
            var commit = graph.Commits[i];
            var node = new CommitNodeViewModel
            {
                Commit = commit,
                Row = rows[i],
                Refs = refs.TryGetValue(commit.Sha, out var labels) ? labels : [],
                IsUnpublished = !published.Contains(commit.Sha),
                DateText = Formatting.DateTime(commit.Date),
            };
            _bySha[commit.Sha] = node;
            Commits.Add(node);
        }

        LaneCount = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(r => r.Width));
    }

    /// <summary>Commits reachable from a remote-tracking ref inside the window (a tip outside the window has no descendants in it).</summary>
    private static HashSet<string> Published(IReadOnlyList<GraphCommit> commits, LocalGitSnapshot snapshot)
    {
        var parents = commits.ToDictionary(c => c.Sha, c => c.Parents, StringComparer.Ordinal);
        var stack = new Stack<string>(snapshot.RemoteBranches.TryGetValue(out var remotes)
            ? remotes!.Select(r => r.Head).Where(parents.ContainsKey)
            : []);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        while (stack.Count > 0)
        {
            var sha = stack.Pop();
            if (!reached.Add(sha))
            {
                continue;
            }

            foreach (var parent in parents[sha])
            {
                if (parents.ContainsKey(parent))
                {
                    stack.Push(parent);
                }
            }
        }

        return reached;
    }

    private static Dictionary<string, List<RefLabelViewModel>> RefsBySha(RepositoryState state)
    {
        var result = new Dictionary<string, List<RefLabelViewModel>>(StringComparer.Ordinal);
        void Add(string sha, RefLabelViewModel label)
        {
            if (!result.TryGetValue(sha, out var list))
            {
                result[sha] = list = [];
            }

            list.Add(label);
        }

        var repo = state.Config.Name;
        var snapshot = state.Snapshot;
        var defaultName = BranchLaneViewModel.DefaultBranchName(snapshot);
        if (snapshot.Worktrees.TryGetValue(out var worktrees))
        {
            foreach (var worktree in worktrees!)
            {
                if (worktree.Head.TryGetValue(out var head) && head is not null)
                {
                    var name = System.IO.Path.GetFileName(worktree.Path);
                    Add(head, new RefLabelViewModel(name, RefKind.Worktree, false, SelectionKey.For(repo, MapCellKind.Worktree, name)));
                }
            }
        }

        if (snapshot.Branches.TryGetValue(out var branches))
        {
            foreach (var branch in branches!)
            {
                if (branch.Head.TryGetValue(out var head) && head is not null)
                {
                    Add(head, new RefLabelViewModel(branch.Name, RefKind.LocalBranch, branch.Name == defaultName,
                        SelectionKey.For(repo, MapCellKind.LocalBranch, branch.Name)));
                }
            }
        }

        if (snapshot.RemoteBranches.TryGetValue(out var remotes))
        {
            foreach (var remote in remotes!.Where(r => !r.Name.EndsWith("/HEAD", StringComparison.Ordinal)))
            {
                Add(remote.Head, new RefLabelViewModel(remote.Name, RefKind.RemoteBranch,
                    defaultName.Length > 0 && remote.Name.EndsWith("/" + defaultName, StringComparison.Ordinal), null));
            }
        }

        return result;
    }

    /// <summary>With a selection: everything that is not an ancestor or descendant is dimmed. With a filter: non-matches are dimmed.</summary>
    private void ApplyHighlight()
    {
        HashSet<string>? related = null;
        if (SelectedCommit is { } selected)
        {
            related = new HashSet<string>(StringComparer.Ordinal);
            Walk(selected.Sha, sha => _bySha.TryGetValue(sha, out var n) ? n.Commit.Parents : [], related);
            Walk(selected.Sha, sha => _children.TryGetValue(sha, out var c) ? c : [], related);
        }

        var filter = FilterText.Trim();
        foreach (var node in Commits)
        {
            var matches = filter.Length == 0
                || node.Subject.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || node.Sha.StartsWith(filter, StringComparison.OrdinalIgnoreCase)
                || node.Author.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || node.Refs.Any(r => r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
            node.IsDimmed = !matches || (related is not null && !related.Contains(node.Sha));
        }
    }

    private static void Walk(string start, Func<string, IEnumerable<string>> next, HashSet<string> seen)
    {
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var sha = stack.Pop();
            if (!seen.Add(sha) && sha != start)
            {
                continue;
            }

            foreach (var n in next(sha))
            {
                if (!seen.Contains(n))
                {
                    stack.Push(n);
                }
            }
        }
    }
}
