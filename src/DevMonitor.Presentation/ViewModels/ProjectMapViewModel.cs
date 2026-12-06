using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public enum MapCellKind
{
    Worktree,
    LocalBranch,
    PullRequest,
}

/// <summary>One entity on the project map. Its levels per axis drive the distribution filter.</summary>
public sealed partial class MapCellViewModel : ObservableObject
{
    public MapCellViewModel(
        string repository,
        MapCellKind kind,
        string name,
        StatusLevel? level,
        IReadOnlyDictionary<Axis, StatusLevel> axes,
        bool hasUnpublished,
        string tooltip)
    {
        Repository = repository;
        Kind = kind;
        Name = name;
        Level = level;
        Axes = axes;
        HasUnpublished = hasUnpublished;
        Tooltip = tooltip;
    }

    public string Repository { get; }

    public MapCellKind Kind { get; }

    public string Name { get; }

    /// <summary>Null = not evaluated (e.g. GitHub not read).</summary>
    public StatusLevel? Level { get; }

    public IReadOnlyDictionary<Axis, StatusLevel> Axes { get; }

    public bool HasUnpublished { get; }

    public string Tooltip { get; }

    /// <summary>Same key format as the Git Workspace items and the GitHub rows, so selection can move between pages.</summary>
    public string Key => SelectionKey.For(Repository, Kind, Name);

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>True when a distribution filter is active and this cell does not match it.</summary>
    [ObservableProperty]
    private bool _isDimmed;

    public bool Matches(Axis axis, StatusLevel level) => Axes.TryGetValue(axis, out var l) && l == level;
}

/// <param name="HiddenOk">OK cells not shown until "Arată toate" (they carry no information worth a cell).</param>
public sealed record MapSectionViewModel(string Title, IReadOnlyList<MapCellViewModel> Cells, int HiddenOk, int Total)
{
    public string Header => $"{Title} · {Total}";

    public string HiddenText => HiddenOk == 1 ? "+1 OK" : $"+{HiddenOk} OK";

    public bool IsEmpty => Total == 0;
}

/// <summary>Count of entities at one level, drawn as a proportional segment.</summary>
public sealed record LevelCount(StatusLevel Level, int Count)
{
    public string Tooltip => $"{Level.ToLabel()}: {Count}";
}

/// <summary>A project (configured repository) on the map: header always visible, sections when expanded.</summary>
public sealed partial class ProjectGroupViewModel : ObservableObject
{
    private readonly RepositoryState _state;
    private readonly List<MapCellViewModel> _cells;

    public ProjectGroupViewModel(RepositoryState state, IReadOnlyList<MapCellViewModel> cells, bool expanded, bool showAll)
    {
        _state = state;
        _cells = cells.ToList();
        _isExpanded = expanded;
        _showAll = showAll;
        Levels = [.. Enum.GetValues<StatusLevel>()
            .Select(l => new LevelCount(l, _cells.Count(c => c.Level == l)))
            .Where(c => c.Count > 0)
            .OrderByDescending(c => c.Level)];
        Level = new[] { state.Evaluation.Overall }.Concat(_cells.Where(c => c.Level is not null).Select(c => c.Level!.Value)).Worst();
        Freshness = state.Evaluation.Freshness.Level;
        FreshnessText = state.Snapshot.Fetch.TryGetValue(out var fetch)
            ? fetch!.LastFetch is { } last ? $"fetch {Formatting.Age(last, state.Snapshot.ObservedAt)}" : "niciun fetch"
            : "fetch necunoscut";
        BuildSections();
    }

    public string Name => _state.Config.Name;

    public string Path => _state.Snapshot.Path;

    public StatusLevel Level { get; }

    public StatusLevel Freshness { get; }

    public string FreshnessText { get; }

    public IReadOnlyList<LevelCount> Levels { get; }

    public IEnumerable<MapCellViewModel> Cells => _cells;

    public int ProblemCount => _cells.Count(c => c.Level == StatusLevel.Problema);

    public int AttentionCount => _cells.Count(c => c.Level == StatusLevel.Atentie);

    public string Summary
    {
        get
        {
            var worktrees = _cells.Count(c => c.Kind == MapCellKind.Worktree);
            var branches = _cells.Count(c => c.Kind == MapCellKind.LocalBranch);
            var prs = _cells.Count(c => c.Kind == MapCellKind.PullRequest);
            var parts = new List<string> { Plural(worktrees, "worktree", "worktree-uri"), Plural(branches, "branch", "branch-uri") };
            if (_state.GitHub is not null)
            {
                parts.Add(Plural(prs, "PR deschis", "PR deschise"));
            }

            return string.Join(" · ", parts);
        }
    }

    public string NeedsText => (ProblemCount, AttentionCount) switch
    {
        (0, 0) => "nimic de rezolvat",
        (0, var a) => $"{a} atenție",
        (var p, 0) => p == 1 ? "1 problemă" : $"{p} probleme",
        var (p, a) => $"{(p == 1 ? "1 problemă" : $"{p} probleme")} · {a} atenție",
    };

    public ObservableCollection<MapSectionViewModel> Sections { get; } = [];

    public bool HasHiddenCells => _cells.Any(c => c.Level == StatusLevel.Ok);

    public string ShowAllText => ShowAll ? "Ascunde OK" : "Arată toate";

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAllText))]
    private bool _showAll;

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void ToggleShowAll() => ShowAll = !ShowAll;

    partial void OnShowAllChanged(bool value) => BuildSections();

    private void BuildSections()
    {
        Sections.Clear();
        Add("Worktree-uri", MapCellKind.Worktree, alwaysShow: true);
        Add("Branch-uri locale", MapCellKind.LocalBranch, alwaysShow: false);
        if (_state.GitHub is not null)
        {
            Add("PR deschise", MapCellKind.PullRequest, alwaysShow: true);
        }
    }

    private void Add(string title, MapCellKind kind, bool alwaysShow)
    {
        var all = _cells.Where(c => c.Kind == kind).ToList();
        var shown = alwaysShow || ShowAll ? all : all.Where(c => c.Level != StatusLevel.Ok).ToList();
        Sections.Add(new MapSectionViewModel(title, shown, all.Count - shown.Count, all.Count));
    }

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>Cells for one repository: every worktree, every local branch and every open PR.</summary>
    public static IReadOnlyList<MapCellViewModel> BuildCells(RepositoryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var repo = state.Config.Name;
        var cells = new List<MapCellViewModel>();
        var evaluation = state.Evaluation;

        if (state.Snapshot.Worktrees.TryGetValue(out var worktrees))
        {
            foreach (var worktree in worktrees!)
            {
                var eval = evaluation.Worktrees.FirstOrDefault(w => w.Path == worktree.Path)?.WorkingTree;
                var level = eval?.Level ?? StatusLevel.Necunoscut;
                var branch = worktree.Branch.TryGetValue(out var b) && b is not null ? b : "HEAD detașat";
                var name = System.IO.Path.GetFileName(worktree.Path);
                cells.Add(new MapCellViewModel(repo, MapCellKind.Worktree, name, level,
                    new Dictionary<Axis, StatusLevel> { [Axis.WorkingTree] = level }, hasUnpublished: false,
                    $"Worktree {name} · {branch}\n{level.ToLabel()}: {(eval is null ? "neevaluat" : string.Join("; ", eval.Reasons))}"));
            }
        }

        if (state.Snapshot.Branches.TryGetValue(out var branches))
        {
            foreach (var branch in branches!.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase))
            {
                var eval = evaluation.Branches.FirstOrDefault(e => e.Name == branch.Name);
                var axes = eval is null
                    ? new Dictionary<Axis, StatusLevel> { [Axis.Publication] = StatusLevel.Necunoscut, [Axis.UpstreamSync] = StatusLevel.Necunoscut }
                    : new Dictionary<Axis, StatusLevel> { [Axis.Publication] = eval.Publication.Level, [Axis.UpstreamSync] = eval.UpstreamSync.Level };
                var level = axes.Values.Worst();
                var unpublished = branch.UnpublishedCount.TryGetValue(out var n) && n > 0;
                var reasons = eval is null
                    ? "neevaluat"
                    : string.Join("; ", new[] { eval.Publication, eval.UpstreamSync }.Where(r => r.Level != StatusLevel.Ok)
                        .SelectMany(r => r.Reasons).DefaultIfEmpty("publicat și sincronizat"));
                cells.Add(new MapCellViewModel(repo, MapCellKind.LocalBranch, branch.Name, level, axes, unpublished,
                    $"Branch {branch.Name}\n{level.ToLabel()}: {reasons}"));
            }
        }

        if (state.GitHub is { } gitHub)
        {
            foreach (var assessment in gitHub.PullRequests.Where(a => a.PullRequest.Info.State == PullRequestState.Open)
                         .OrderBy(a => a.PullRequest.Info.Number))
            {
                var info = assessment.PullRequest.Info;
                cells.Add(new MapCellViewModel(repo, MapCellKind.PullRequest,
                    info.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), assessment.Level,
                    new Dictionary<Axis, StatusLevel> { [Axis.GitHub] = assessment.Level }, hasUnpublished: false,
                    $"PR #{info.Number} {info.Title}{(info.IsDraft ? " (draft)" : string.Empty)}\n{assessment.Level.ToLabel()}: {string.Join("; ", assessment.Reasons)}"));
            }
        }

        return cells;
    }
}
