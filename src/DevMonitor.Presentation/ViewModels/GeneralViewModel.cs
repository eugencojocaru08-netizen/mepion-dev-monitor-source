using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public sealed record AttentionRowViewModel(
    AttentionItem Item,
    string Title,
    string Detail,
    string Context,
    StatusLevel Level)
{
    public bool IsGroup => Item.IsGroup;

    public AttentionExplanation? Explanation { get; init; }

    /// <summary>What to show in bold: the concrete cause when known, else the builder's title.</summary>
    public string Headline => Explanation?.Cause is { Length: > 0 } cause ? cause : Title;

    public IReadOnlyList<string> Evidence => Explanation?.Evidence ?? [Detail];

    /// <summary>Selection key of the single entity, or null for groups and repository-wide rows.</summary>
    public string? Key { get; init; }

    public string EntityLabel => Item.Kind switch
    {
        EntityKind.Repository => Item.Repository,
        EntityKind.Worktree => $"worktree {System.IO.Path.GetFileName(Item.Members[0])}",
        EntityKind.PullRequest => $"PR #{Item.Members[0]}",
        _ when Item.IsGroup => $"{Item.Count} branch-uri",
        _ => $"branch {Item.Members[0]}",
    };

    /// <summary>Read by screen readers and UI Automation as the row's name.</summary>
    public override string ToString() => $"{EntityLabel}: {Headline}";
}

/// <summary>One indicator tile at the top of General. <see cref="Fraction"/> drives an optional gauge (null = no gauge).</summary>
public sealed record KpiViewModel(string Value, string Label, StatusLevel? Level, string Tooltip, double? Fraction = null)
{
    public double Remainder => Fraction is { } f ? 1 - f : 0;

    public override string ToString() => $"{Label}: {Value}";
}

/// <summary>Distribution of one axis: entity counts per level, in severity order.</summary>
public sealed record DistributionRowViewModel(Axis Axis, string Label, string Entities, IReadOnlyList<DistributionSegmentViewModel> Segments)
{
    public int Total => Segments.Sum(s => s.Count);

    public bool IsEmpty => Total == 0;
}

public sealed partial class DistributionSegmentViewModel(Axis axis, StatusLevel level, int count, string entities) : ObservableObject
{
    public Axis Axis { get; } = axis;

    public StatusLevel Level { get; } = level;

    public int Count { get; } = count;

    public string Tooltip { get; } = $"{Formatting.Axis(axis)} · {level.ToLabel()}: {count} {entities}. Clic pentru filtrare.";

    [ObservableProperty]
    private bool _isActive;
}

/// <param name="Level">Null = not read (e.g. GitHub before it is available).</param>
public sealed record AxisPillViewModel(string Label, StatusLevel? Level, string Tooltip);

public sealed record WorktreeCardViewModel(
    string Name,
    string Repository,
    string Branch,
    string Path,
    StatusLevel Level,
    IReadOnlyList<AxisPillViewModel> Pills,
    string Key);

/// <summary>
/// Overview page: indicators, the "Necesită intervenție" list (priority zone, each row explained),
/// the project map grouped per repository and the status distribution, which filters both.
/// </summary>
public sealed partial class GeneralViewModel : ObservableObject
{
    private readonly Dictionary<string, (bool Expanded, bool ShowAll)> _groupState = new(StringComparer.Ordinal);
    private List<AttentionRowViewModel> _allAttention = [];

    [ObservableProperty]
    private int _problems;

    [ObservableProperty]
    private int _attention;

    [ObservableProperty]
    private int _unknown;

    [ObservableProperty]
    private string _worktreesOk = "0/0";

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private string _emptyText = "Nicio dată citită încă.";

    /// <summary>Active distribution filter (axis and level), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilter), nameof(FilterText))]
    private DistributionSegmentViewModel? _filter;

    /// <summary>Key of the entity selected on the map or in the list (drives the side panel).</summary>
    [ObservableProperty]
    private string? _selectedKey;

    public bool HasFilter => Filter is not null;

    public string FilterText => Filter is null ? string.Empty : $"{Formatting.Axis(Filter.Axis)} · {Filter.Level.ToLabel()}";

    public ObservableCollection<KpiViewModel> Kpis { get; } = [];

    public ObservableCollection<AttentionRowViewModel> AttentionItems { get; } = [];

    public ObservableCollection<ProjectGroupViewModel> Projects { get; } = [];

    public ObservableCollection<DistributionRowViewModel> Distribution { get; } = [];

    public ObservableCollection<WorktreeCardViewModel> WorktreeCards { get; } = [];

    public int AttentionTotal => _allAttention.Count;

    /// <summary>Fills the page from the selected repositories. <paramref name="gitHubPill"/> supplies the GitHub pill per worktree.</summary>
    public void Update(
        IReadOnlyList<RepositoryState> states,
        Thresholds thresholds,
        Func<RepositoryState, WorktreeSnapshot, AxisPillViewModel>? gitHubPill = null,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(thresholds);
        var at = now ?? DateTimeOffset.UtcNow;
        var assessments = states.Select(s => s.Assessment).ToList();
        var counters = AttentionBuilder.Count(assessments);
        var prItems = PullRequestItems(states);
        Problems = counters.Problems + prItems.Count(i => i.Level == StatusLevel.Problema);
        Attention = counters.Attention + prItems.Count(i => i.Level == StatusLevel.Atentie);
        Unknown = counters.Unknown + prItems.Count(i => i.Level == StatusLevel.Necunoscut);
        WorktreesOk = $"{counters.WorktreesOk}/{counters.WorktreesTotal}";

        var multiRepo = states.Count > 1;
        var byName = states.ToDictionary(s => s.Config.Name, StringComparer.Ordinal);
        _allAttention = AttentionBuilder.Build(assessments, thresholds).Concat(prItems)
            .OrderByDescending(i => i.Level).ThenBy(i => i.Kind).ThenBy(i => i.IsGroup)
            .Select(item =>
            {
                var context = $"{(multiRepo ? item.Repository + " · " : string.Empty)}{Formatting.Axis(item.Axis)}";
                var state = byName[item.Repository];
                return new AttentionRowViewModel(item, item.Title, item.Detail, context, item.Level)
                {
                    Explanation = AttentionExplainer.Explain(item, state, thresholds, at),
                    Key = KeyOf(item),
                };
            })
            .ToList();
        OnPropertyChanged(nameof(AttentionTotal));

        BuildKpis(states, counters, thresholds, at);
        BuildProjects(states);
        BuildDistribution();

        WorktreeCards.Clear();
        foreach (var state in states)
        {
            if (!state.Snapshot.Worktrees.TryGetValue(out var worktrees))
            {
                continue;
            }

            foreach (var worktree in worktrees!)
            {
                WorktreeCards.Add(BuildCard(state, worktree, gitHubPill));
            }
        }

        // keep the filter if the same axis/level still exists
        var previous = Filter;
        Filter = previous is null ? null
            : Distribution.SelectMany(d => d.Segments).FirstOrDefault(s => s.Axis == previous.Axis && s.Level == previous.Level);
        ApplyFilter();
        EmptyText = states.Count == 0 ? "Nicio dată citită încă." : "Nimic nu necesită intervenție în datele citite.";
        if (SelectedKey is not null && !Projects.SelectMany(p => p.Cells).Any(c => c.Key == SelectedKey))
        {
            SelectedKey = null;
        }

        MarkSelection();
    }

    /// <summary>Toggles the distribution filter: the same segment again clears it.</summary>
    [RelayCommand]
    private void ToggleFilter(DistributionSegmentViewModel? segment) =>
        Filter = segment is null || ReferenceEquals(segment, Filter) ? null : segment;

    [RelayCommand]
    private void ClearFilter() => Filter = null;

    [RelayCommand]
    private void SelectCell(MapCellViewModel? cell) => SelectedKey = cell?.Key;

    partial void OnFilterChanged(DistributionSegmentViewModel? value)
    {
        foreach (var segment in Distribution.SelectMany(d => d.Segments))
        {
            segment.IsActive = ReferenceEquals(segment, value);
        }

        ApplyFilter();
    }

    partial void OnSelectedKeyChanged(string? value) => MarkSelection();

    private void MarkSelection()
    {
        foreach (var cell in Projects.SelectMany(p => p.Cells))
        {
            cell.IsSelected = cell.Key == SelectedKey;
        }
    }

    private void ApplyFilter()
    {
        var filter = Filter;
        foreach (var project in Projects)
        {
            var projectMatches = filter is { Axis: Axis.Freshness } && project.Freshness == filter.Level;
            foreach (var cell in project.Cells)
            {
                cell.IsDimmed = filter is not null && !projectMatches && !cell.Matches(filter.Axis, filter.Level);
            }

            // a filter that hits hidden OK cells shows them
            if (filter is { Level: StatusLevel.Ok } && project.Cells.Any(c => !c.IsDimmed && c.Kind == MapCellKind.LocalBranch))
            {
                project.ShowAll = true;
            }
        }

        AttentionItems.Clear();
        foreach (var row in _allAttention.Where(r => filter is null || (r.Item.Axis == filter.Axis && r.Level == filter.Level)))
        {
            AttentionItems.Add(row);
        }

        IsEmpty = AttentionItems.Count == 0;
    }

    private void BuildKpis(IReadOnlyList<RepositoryState> states, StatusCounters counters, Thresholds thresholds, DateTimeOffset now)
    {
        Kpis.Clear();
        Kpis.Add(new KpiViewModel(Problems.ToString(System.Globalization.CultureInfo.InvariantCulture), "Probleme", StatusLevel.Problema,
            "Worktree-uri, branch-uri, repository-uri și PR-uri cu cel puțin o axă în stare Problemă"));
        Kpis.Add(new KpiViewModel(Attention.ToString(System.Globalization.CultureInfo.InvariantCulture), "Atenție", StatusLevel.Atentie,
            "Entități în stare Atenție (cea mai rea axă)"));
        Kpis.Add(new KpiViewModel(Unknown.ToString(System.Globalization.CultureInfo.InvariantCulture), "Necunoscut", StatusLevel.Necunoscut,
            "Valori care nu au putut fi citite; nu sunt înlocuite cu 0 sau OK"));
        Kpis.Add(new KpiViewModel(WorktreesOk, "Worktree-uri curate",
            counters.WorktreesOk == counters.WorktreesTotal ? StatusLevel.Ok : StatusLevel.Atentie,
            "Worktree-uri fără modificări locale, din totalul citit",
            counters.WorktreesTotal == 0 ? null : (double)counters.WorktreesOk / counters.WorktreesTotal));

        var fetches = states.Select(s => s.Snapshot.Fetch).Where(f => f.IsAvailable).Select(f => f.Value!.LastFetch).ToList();
        var freshness = states.Select(s => s.Evaluation.Freshness.Level).DefaultIfEmpty(StatusLevel.Necunoscut).Worst();
        if (fetches.Count == 0 || fetches.Any(f => f is null))
        {
            Kpis.Add(new KpiViewModel(fetches.Count == 0 ? "—" : "niciunul", "Ultimul fetch (de tine)", freshness,
                string.Join("; ", states.SelectMany(s => s.Evaluation.Freshness.Reasons))));
        }
        else
        {
            // the oldest fetch among the shown repositories is the one that limits trust
            var oldest = fetches.Min(f => f!.Value);
            var hours = Math.Max(0, (now - oldest).TotalHours);
            Kpis.Add(new KpiViewModel(hours < 48 ? $"{(int)hours} h" : $"{(int)(hours / 24)} zile",
                $"Ultimul fetch · prag {thresholds.FetchStaleHours}\u00A0h", freshness,
                $"Cel mai vechi fetch dintre repository-urile afișate: {Formatting.DateTime(oldest)}",
                Math.Min(1, hours / thresholds.FetchStaleHours)));
        }
    }

    private void BuildProjects(IReadOnlyList<RepositoryState> states)
    {
        foreach (var project in Projects)
        {
            _groupState[project.Name] = (project.IsExpanded, project.ShowAll);
        }

        Projects.Clear();
        foreach (var state in states)
        {
            var cells = ProjectGroupViewModel.BuildCells(state);
            var hasIssues = cells.Any(c => c.Level is { } l && l != StatusLevel.Ok) || state.Evaluation.Overall != StatusLevel.Ok;
            var (expanded, showAll) = _groupState.TryGetValue(state.Config.Name, out var saved)
                ? saved
                : (states.Count == 1 || hasIssues, false);
            Projects.Add(new ProjectGroupViewModel(state, cells, expanded, showAll));
        }
    }

    private void BuildDistribution()
    {
        Distribution.Clear();
        var cells = Projects.SelectMany(p => p.Cells).ToList();
        Distribution.Add(Row(Axis.WorkingTree, "worktree-uri", cells.Where(c => c.Kind == MapCellKind.Worktree).Select(c => c.Axes[Axis.WorkingTree])));
        Distribution.Add(Row(Axis.Publication, "branch-uri", cells.Where(c => c.Kind == MapCellKind.LocalBranch).Select(c => c.Axes[Axis.Publication])));
        Distribution.Add(Row(Axis.UpstreamSync, "branch-uri", cells.Where(c => c.Kind == MapCellKind.LocalBranch).Select(c => c.Axes[Axis.UpstreamSync])));
        Distribution.Add(Row(Axis.Freshness, "repository-uri", Projects.Select(p => p.Freshness)));
        if (cells.Any(c => c.Kind == MapCellKind.PullRequest))
        {
            Distribution.Add(Row(Axis.GitHub, "PR deschise", cells.Where(c => c.Kind == MapCellKind.PullRequest).Select(c => c.Axes[Axis.GitHub])));
        }
    }

    private static DistributionRowViewModel Row(Axis axis, string entities, IEnumerable<StatusLevel> levels)
    {
        var list = levels.ToList();
        var segments = new[] { StatusLevel.Ok, StatusLevel.Atentie, StatusLevel.Necunoscut, StatusLevel.Problema }
            .Select(l => new DistributionSegmentViewModel(axis, l, list.Count(x => x == l), entities))
            .Where(s => s.Count > 0)
            .ToList();
        return new DistributionRowViewModel(axis, Formatting.Axis(axis), entities, segments);
    }

    private static string? KeyOf(AttentionItem item) => item switch
    {
        { IsGroup: true } or { Kind: EntityKind.Repository } => null,
        { Kind: EntityKind.Worktree } => SelectionKey.For(item.Repository, MapCellKind.Worktree, System.IO.Path.GetFileName(item.Members[0])),
        { Kind: EntityKind.PullRequest } => SelectionKey.PullRequest(item.Repository, item.Members[0]),
        _ => SelectionKey.For(item.Repository, MapCellKind.LocalBranch, item.Members[0]),
    };

    /// <summary>Open pull requests that are not OK (GitHub axis), one row each; Members[0] is the PR number.</summary>
    private static List<AttentionItem> PullRequestItems(IReadOnlyList<RepositoryState> states) =>
        states.Where(s => s.GitHub is not null)
            .SelectMany(s => s.GitHub!.PullRequests
                .Where(a => a.PullRequest.Info.State == Core.GitHub.PullRequestState.Open && a.Level != StatusLevel.Ok)
                .Select(a => new AttentionItem(s.Config.Name, EntityKind.PullRequest, a.Level, Axis.GitHub,
                    $"PR #{a.PullRequest.Info.Number} {a.PullRequest.Info.Title}",
                    string.Join("; ", a.Reasons) + (s.GitHub.FromCache ? " (offline · din snapshot)" : string.Empty),
                    [a.PullRequest.Info.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)])))
            .ToList();

    private static WorktreeCardViewModel BuildCard(
        RepositoryState state,
        WorktreeSnapshot worktree,
        Func<RepositoryState, WorktreeSnapshot, AxisPillViewModel>? gitHubPill)
    {
        var evaluation = state.Evaluation;
        var files = evaluation.Worktrees.FirstOrDefault(w => w.Path == worktree.Path)?.WorkingTree;
        var branchName = worktree.Branch.TryGetValue(out var b) ? b : null;
        var branchEval = branchName is null ? null : evaluation.Branches.FirstOrDefault(e => e.Name == branchName);

        var pills = new List<AxisPillViewModel>
        {
            new("Fișiere", files?.Level ?? StatusLevel.Necunoscut, files is null ? "neevaluat" : string.Join("; ", files.Reasons)),
            branchEval is null
                ? new AxisPillViewModel("Publicare", null, "fără branch (HEAD detașat)")
                : new AxisPillViewModel("Publicare", branchEval.Publication.Level, string.Join("; ", branchEval.Publication.Reasons)),
            branchEval is null
                ? new AxisPillViewModel("Upstream", null, "fără branch (HEAD detașat)")
                : new AxisPillViewModel("Upstream", branchEval.UpstreamSync.Level, string.Join("; ", branchEval.UpstreamSync.Reasons)),
            gitHubPill?.Invoke(state, worktree) ?? new AxisPillViewModel("GitHub", null, "GitHub nu este citit"),
        };

        var level = pills.Where(p => p.Level is not null).Select(p => p.Level!.Value).Worst();
        return new WorktreeCardViewModel(
            System.IO.Path.GetFileName(worktree.Path),
            state.Config.Name,
            branchName ?? "HEAD detașat",
            worktree.Path,
            level,
            pills,
            $"{state.Config.Name}|{ItemKind.Worktree}|{System.IO.Path.GetFileName(worktree.Path)}");
    }
}
