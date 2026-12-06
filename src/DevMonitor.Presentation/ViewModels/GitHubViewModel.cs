using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public sealed record PullRequestRowViewModel(
    PullRequestAssessment Assessment,
    RepositoryState Repository,
    string Number,
    string Title,
    string Branch,
    string StateLabel,
    string ReviewLabel,
    string ChecksLabel,
    string BehindLabel,
    string LocalLabel,
    StatusLevel Level,
    string Reason)
{
    /// <summary>Second line of the row: details for open PRs, only the local association for closed ones.</summary>
    public string Summary => IsOpen
        ? $"{ChecksLabel} · {ReviewLabel} · {BehindLabel} · {LocalLabel}"
        : LocalLabel;

    public string Key => $"{Repository.Config.Name}#{Assessment.PullRequest.Info.Number}";

    public bool IsOpen => Assessment.PullRequest.Info.State == PullRequestState.Open;
}

public sealed record IssueRowViewModel(string Number, string Title, string Labels, string Assignees, string Updated, string Url, string Repository);

public sealed partial class ProjectLinkViewModel(string name, string url, IPlatformServices platform)
{
    public string Name { get; } = name;

    public string Url { get; } = url;

    [RelayCommand]
    private void Open() => platform.OpenUrl(Url);
}

/// <param name="Level">Null = informational.</param>
public sealed record InfoRowViewModel(string Label, string Value, StatusLevel? Level, string Source);

/// <summary>PR detail: "GitHub acum" (from GitHub) and "Local" (from local remote-tracking refs) side by side, never merged.</summary>
public sealed partial class PullRequestDetailViewModel(PullRequestRowViewModel row, IPlatformServices platform, Action<string>? navigate = null)
{
    public PullRequestRowViewModel Row { get; } = row;

    public string Title => $"#{Row.Assessment.PullRequest.Info.Number} {Row.Assessment.PullRequest.Info.Title}";

    public string Url => Row.Assessment.PullRequest.Info.Url;

    public StatusLevel Level => Row.Level;

    public string Verdict => Row.Level.ToLabel();

    public string Reason => Row.Reason;

    public string GitHubHeader { get; init; } = string.Empty;

    public string LocalHeader { get; init; } = string.Empty;

    public IReadOnlyList<InfoRowViewModel> GitHubRows { get; init; } = [];

    public IReadOnlyList<InfoRowViewModel> LocalRows { get; init; } = [];

    /// <summary>Issue → Branch → PR → CI → Review → Merge for this PR.</summary>
    public IReadOnlyList<FlowStageViewModel> Stages { get; init; } = [];

    /// <summary>"Local: branch feature/x · worktree wt-x" or why there is none.</summary>
    public string LocalSummary { get; init; } = string.Empty;

    public string? LocalBranchKey { get; init; }

    public string? WorktreeKey { get; init; }

    public string? WorktreeName { get; init; }

    public bool CanOpenBranch => LocalBranchKey is not null && navigate is not null;

    public bool CanOpenWorktree => WorktreeKey is not null && navigate is not null;

    [RelayCommand]
    private void OpenOnGitHub() => platform.OpenUrl(Url);

    [RelayCommand]
    private void OpenBranch()
    {
        if (LocalBranchKey is not null)
        {
            navigate?.Invoke(LocalBranchKey);
        }
    }

    [RelayCommand]
    private void OpenWorktree()
    {
        if (WorktreeKey is not null)
        {
            navigate?.Invoke(WorktreeKey);
        }
    }
}

/// <summary>Detail of an open issue: its flow and the PRs GitHub links to it.</summary>
public sealed partial class IssueDetailViewModel(FlowRowViewModel row, IPlatformServices platform)
{
    public FlowRowViewModel Row { get; } = row;

    public string Title => $"#{Row.Number} {Row.Title}";

    public string Labels => Row.Issue is { } i && i.Labels.Count > 0 ? string.Join(", ", i.Labels) : "fără etichetă";

    public string Assignees => Row.Issue is { } i && i.Assignees.Count > 0 ? string.Join(", ", i.Assignees) : "neasignat";

    public string Updated => Row.Issue is { } i ? Formatting.DateTime(i.UpdatedAt) : string.Empty;

    [RelayCommand]
    private void OpenOnGitHub() => platform.OpenUrl(Row.Url);
}

/// <summary>GitHub page: pull requests, open issues (filterable by label) and configured project links.</summary>
public sealed partial class GitHubViewModel(IPlatformServices platform) : ObservableObject
{
    public const string AllLabels = "Toate etichetele";

    private List<IssueRowViewModel> _allIssues = [];
    private Dictionary<string, IReadOnlyList<string>> _issueLabels = [];

    public ObservableCollection<PullRequestRowViewModel> PullRequests { get; } = [];

    public ObservableCollection<IssueRowViewModel> Issues { get; } = [];

    public ObservableCollection<string> Labels { get; } = [];

    public ObservableCollection<ProjectLinkViewModel> Projects { get; } = [];

    /// <summary>Flow rows shown (after the stage filter and the label filter for issues).</summary>
    public ObservableCollection<FlowRowViewModel> Flows { get; } = [];

    /// <summary>One stacked bar per stage over the open PRs; a segment click filters the rows.</summary>
    public ObservableCollection<StageOverviewViewModel> StageOverview { get; } = [];

    private List<FlowRowViewModel> _allFlows = [];
    private bool _rebuildingOverview;

    /// <summary>Set by the shell: navigates to a selection key on another page (local branch, worktree).</summary>
    public Action<string>? Navigate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStageFilter), nameof(StageFilterText))]
    private StageCountViewModel? _stageFilter;

    [ObservableProperty]
    private FlowRowViewModel? _selectedFlow;

    [ObservableProperty]
    private IssueDetailViewModel? _issueDetail;

    [ObservableProperty]
    private int _openPullRequestCount;

    public bool HasStageFilter => StageFilter is not null;

    public string StageFilterText => StageFilter is { } f
        ? $"Filtru: {FlowStageViewModel.Names[(int)f.Stage]} · {FlowStageViewModel.Label(f.State)}"
        : string.Empty;

    [ObservableProperty]
    private string _selectedLabel = AllLabels;

    [ObservableProperty]
    private PullRequestRowViewModel? _selectedPullRequest;

    [ObservableProperty]
    private PullRequestDetailViewModel? _detail;

    /// <summary>Explanation shown above the lists: not configured, offline from snapshot, or unavailable.</summary>
    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private bool _statusIsWarning;

    [ObservableProperty]
    private int _needsAttentionCount;

    [ObservableProperty]
    private bool _showRepository;

    public void Update(IReadOnlyList<RepositoryState> states, Thresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(thresholds);
        var selectedKey = SelectedPullRequest?.Key;
        ShowRepository = states.Count > 1;

        PullRequests.Clear();
        _allIssues = [];
        _issueLabels = [];
        Projects.Clear();
        var notes = new List<string>();
        var warning = false;

        foreach (var state in states)
        {
            foreach (var project in state.Config.Projects)
            {
                Projects.Add(new ProjectLinkViewModel(project.Name, project.Url, platform));
            }

            if (state.GitHub is not { } gitHub)
            {
                notes.Add($"{state.Config.Name}: niciun repository GitHub configurat (cheia „github” din monitor.json).");
                continue;
            }

            if (gitHub.FromCache)
            {
                warning = true;
                notes.Add($"{state.Config.Name}: GitHub offline · din snapshot de la {Formatting.Time(gitHub.Snapshot.ObservedAt)}. {gitHub.Error}");
            }
            else if (!gitHub.IsAvailable)
            {
                warning = true;
                notes.Add($"{state.Config.Name}: GitHub indisponibil și fără snapshot. {gitHub.Error}");
            }

            foreach (var assessment in gitHub.PullRequests
                         .OrderBy(a => a.PullRequest.Info.State != PullRequestState.Open)
                         .ThenByDescending(a => a.Level)
                         .ThenByDescending(a => a.PullRequest.Info.UpdatedAt))
            {
                PullRequests.Add(BuildRow(state, assessment, thresholds));
            }

            if (gitHub.Snapshot.Issues.TryGetValue(out var issues))
            {
                foreach (var issue in issues!)
                {
                    var row = new IssueRowViewModel($"#{issue.Number}", issue.Title,
                        issue.Labels.Count == 0 ? "fără etichetă" : string.Join(", ", issue.Labels),
                        issue.Assignees.Count == 0 ? "neasignat" : string.Join(", ", issue.Assignees),
                        Formatting.DateTime(issue.UpdatedAt), issue.Url, state.Config.Name);
                    _allIssues.Add(row);
                    _issueLabels[$"{state.Config.Name}{row.Number}"] = issue.Labels;
                }
            }
            else if (gitHub.IsAvailable)
            {
                notes.Add($"{state.Config.Name}: issues indisponibile: {gitHub.Snapshot.Issues.Error}");
            }
        }

        var labels = _issueLabels.Values.SelectMany(l => l).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        Labels.Clear();
        Labels.Add(AllLabels);
        foreach (var label in labels)
        {
            Labels.Add(label);
        }

        if (!Labels.Contains(SelectedLabel))
        {
            SelectedLabel = AllLabels;
        }

        ApplyIssueFilter();
        var selectedFlow = SelectedFlow is { } sf ? (sf.Repository, sf.Number, sf.IsPullRequest) : default;
        _allFlows = BuildFlows(states);
        BuildOverview();
        ApplyFlowFilter();
        SelectedFlow = selectedFlow.Repository is null ? null
            : Flows.FirstOrDefault(f => f.Repository == selectedFlow.Repository && f.Number == selectedFlow.Number && f.IsPullRequest == selectedFlow.IsPullRequest);
        NeedsAttentionCount = PullRequests.Count(p => p.IsOpen && p.Level != StatusLevel.Ok);
        OpenPullRequestCount = PullRequests.Count(p => p.IsOpen);
        StatusText = notes.Count == 0 ? null : string.Join(Environment.NewLine, notes);
        StatusIsWarning = warning;
        SelectedPullRequest = selectedKey is null ? null : PullRequests.FirstOrDefault(p => p.Key == selectedKey);
    }

    public void Select(int number) => SelectedPullRequest = PullRequests.FirstOrDefault(p => p.Assessment.PullRequest.Info.Number == number);

    public void SelectKey(string key) => SelectedPullRequest = PullRequests.FirstOrDefault(p => p.Key == key);

    /// <summary>Detail of the PR with this key without selecting it (for the General side panel).</summary>
    public PullRequestDetailViewModel? DetailFor(string key) =>
        PullRequests.FirstOrDefault(p => p.Key == key) is { } row ? BuildDetail(row) : null;

    partial void OnSelectedLabelChanged(string value)
    {
        ApplyIssueFilter();
        ApplyFlowFilter();
    }

    partial void OnSelectedPullRequestChanged(PullRequestRowViewModel? value)
    {
        Detail = value is null ? null : BuildDetail(value);
        if (value is not null && SelectedFlow?.Key != value.Key)
        {
            SelectedFlow = Flows.FirstOrDefault(f => f.Key == value.Key);
        }
    }

    partial void OnSelectedFlowChanged(FlowRowViewModel? value)
    {
        IssueDetail = value is { IsPullRequest: false } ? new IssueDetailViewModel(value, platform) : null;
        var pr = value?.PullRequest;
        if (pr is not null || value is not null)
        {
            SelectedPullRequest = pr;
        }
    }

    partial void OnStageFilterChanged(StageCountViewModel? value)
    {
        foreach (var count in StageOverview.SelectMany(o => o.Counts))
        {
            count.IsActive = ReferenceEquals(count, value);
        }

        if (!_rebuildingOverview)
        {
            ApplyFlowFilter();
        }
    }

    [RelayCommand]
    private void CloseDetail()
    {
        SelectedPullRequest = null;
        SelectedFlow = null;
    }

    [RelayCommand]
    private void ToggleStageFilter(StageCountViewModel? count) =>
        StageFilter = count is null || ReferenceEquals(StageFilter, count) ? null : count;

    [RelayCommand]
    private void ClearStageFilter() => StageFilter = null;

    private List<FlowRowViewModel> BuildFlows(IReadOnlyList<RepositoryState> states)
    {
        var flows = new List<FlowRowViewModel>();
        foreach (var state in states)
        {
            if (state.GitHub is not { } gitHub || !gitHub.IsAvailable)
            {
                continue;
            }

            foreach (var row in PullRequests.Where(p => p.Repository == state))
            {
                var info = row.Assessment.PullRequest.Info;
                flows.Add(new FlowRowViewModel
                {
                    Section = row.IsOpen ? FlowSection.OpenPullRequests : FlowSection.ClosedPullRequests,
                    Repository = state.Config.Name,
                    Number = info.Number,
                    Title = info.Title,
                    Subtitle = $"{info.HeadRef} → {info.BaseRef} · {row.LocalLabel}",
                    Stages = GitHubFlow.ForPullRequest(gitHub, row.Assessment),
                    Level = row.IsOpen ? row.Level : null,
                    Key = row.Key,
                    PullRequest = row,
                    Url = info.Url,
                });
            }

            if (!gitHub.Snapshot.Issues.TryGetValue(out var issues))
            {
                continue;
            }

            foreach (var issue in issues!.OrderByDescending(i => i.UpdatedAt))
            {
                var closing = GitHubFlow.PullRequestsClosing(gitHub.Snapshot, issue.Number);
                if (closing is { Count: > 0 })
                {
                    continue; // shown through the PR that closes it
                }

                flows.Add(new FlowRowViewModel
                {
                    Section = closing is null ? FlowSection.IssuesUnlinked : FlowSection.IssuesWithoutPullRequest,
                    Repository = state.Config.Name,
                    Number = issue.Number,
                    Title = issue.Title,
                    Subtitle = $"{(issue.Labels.Count == 0 ? "fără etichetă" : string.Join(", ", issue.Labels))} · {(issue.Assignees.Count == 0 ? "neasignat" : string.Join(", ", issue.Assignees))}",
                    Stages = GitHubFlow.ForIssue(gitHub, issue),
                    Issue = issue,
                    Url = issue.Url,
                });
            }
        }

        return flows.OrderBy(f => f.Section).ToList();
    }

    private void BuildOverview()
    {
        var keep = StageFilter is { } f ? (f.Stage, f.State) : default((FlowStage, FlowStageState)?);
        StageOverview.Clear();
        var open = _allFlows.Where(f => f.Section == FlowSection.OpenPullRequests).ToList();
        StageCountViewModel? restored = null;
        foreach (var stage in Enum.GetValues<FlowStage>())
        {
            var counts = open.GroupBy(r => r[stage].State).OrderBy(g => g.Key)
                .Select(g => new StageCountViewModel(stage, g.Key, g.Count())).ToList();
            restored ??= counts.FirstOrDefault(c => keep is { } k && c.Stage == k.Item1 && c.State == k.Item2);
            StageOverview.Add(new StageOverviewViewModel(stage, counts));
        }

        _rebuildingOverview = true; // the caller filters once afterwards
        StageFilter = restored;
        _rebuildingOverview = false;
        if (restored is not null)
        {
            restored.IsActive = true;
        }
    }

    private void ApplyFlowFilter()
    {
        var selected = SelectedFlow;
        Flows.Clear();
        foreach (var flow in _allFlows)
        {
            if (StageFilter is { } f && (flow.Section != FlowSection.OpenPullRequests || flow[f.Stage].State != f.State))
            {
                continue;
            }

            if (flow.Issue is { } issue && SelectedLabel != AllLabels && !issue.Labels.Contains(SelectedLabel, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            Flows.Add(flow);
        }

        if (selected is not null && !Flows.Contains(selected))
        {
            SelectedFlow = null;
        }
    }

    [RelayCommand]
    private void OpenIssue(IssueRowViewModel? issue)
    {
        if (issue is not null)
        {
            platform.OpenUrl(issue.Url);
        }
    }

    private void ApplyIssueFilter()
    {
        Issues.Clear();
        foreach (var issue in _allIssues.Where(i => SelectedLabel == AllLabels ||
                     _issueLabels[$"{i.Repository}{i.Number}"].Contains(SelectedLabel, StringComparer.OrdinalIgnoreCase)))
        {
            Issues.Add(issue);
        }
    }

    private static PullRequestRowViewModel BuildRow(RepositoryState state, PullRequestAssessment assessment, Thresholds thresholds)
    {
        var pr = assessment.PullRequest;
        var info = pr.Info;
        var stateLabel = info.State switch
        {
            PullRequestState.Merged => "Integrat",
            PullRequestState.Closed => "Închis",
            _ => info.IsDraft ? "Draft" : "Ready",
        };
        var review = !pr.Review.TryGetValue(out var r) ? info.State == PullRequestState.Open ? "review ?" : "—"
            : r switch
            {
                ReviewState.Approved => "aprobat",
                ReviewState.ChangesRequested => "modificări cerute",
                ReviewState.Commented => "comentarii",
                _ => "fără review",
            };
        var checks = !pr.Checks.TryGetValue(out var c) ? info.State == PullRequestState.Open ? "verificări ?" : "—"
            : c!.State switch
            {
                ChecksState.Success => $"verificări OK ({c.Total})",
                ChecksState.Failure => $"{c.Failed} eșuate",
                ChecksState.Pending => $"{c.Pending} în curs",
                _ => "fără verificări",
            };
        var behind = !pr.BehindBase.TryGetValue(out var b) ? info.State == PullRequestState.Open ? "bază ?" : "—"
            : $"−{b} față de {info.BaseRef} (limită {thresholds.PrBehindLimit})";
        var local = LocalLabel(assessment.Local);
        return new PullRequestRowViewModel(assessment, state, $"#{info.Number}", info.Title, info.HeadRef, stateLabel, review, checks, behind,
            local, assessment.Level, string.Join("; ", assessment.Reasons));
    }

    private static string LocalLabel(PullRequestLocalLink link) =>
        link.IsFork ? "fork · fără asociere locală"
        : link.WorktreePath is { } path ? $"worktree {Path.GetFileName(path)}"
        : link.LocalBranch is not null ? "branch local"
        : "fără branch local";

    private PullRequestDetailViewModel BuildDetail(PullRequestRowViewModel row)
    {
        var assessment = row.Assessment;
        var pr = assessment.PullRequest;
        var info = pr.Info;
        var gitHub = row.Repository.GitHub!;
        var source = gitHub.FromCache
            ? $"GitHub · snapshot de la {Formatting.Time(gitHub.Snapshot.ObservedAt)} (offline)"
            : $"GitHub · citit {Formatting.Time(gitHub.Snapshot.ObservedAt)}";

        var gitHubRows = new List<InfoRowViewModel>
        {
            new("Stare", row.StateLabel + (info.IsDraft ? " (Draft este informativ)" : string.Empty), null, source),
            new("Branch", $"{info.HeadRef} → {info.BaseRef}", null, source),
            new("Head SHA", Formatting.ShortSha(info.HeadSha), null, source),
            new("Verificări", row.ChecksLabel, CheckLevel(pr), source),
            new("Review", row.ReviewLabel, pr.Review.TryGetValue(out var rv) && rv == ReviewState.ChangesRequested ? StatusLevel.Atentie : null, source),
            new("Față de bază", row.BehindLabel, null, source),
            new("Autor", info.Author ?? "—", null, source),
        };

        var link = assessment.Local;
        var localSource = link.LocalReadAt is { } read
            ? $"Git local · citit {Formatting.Time(read)} · ultimul fetch {(link.LastFetch is { } f ? Formatting.DateTime(f) : "niciunul")}"
            : "Git local necitit";
        var comparison = link.Comparison switch
        {
            LocalHeadComparison.Same => ("identic cu GitHub", (StatusLevel?)StatusLevel.Ok),
            LocalHeadComparison.Different => ("diferit de GitHub · fetch-ul îl faci tu", StatusLevel.Atentie),
            LocalHeadComparison.NoRemoteTracking => ("lipsește din fetch-ul local · fetch-ul îl faci tu", StatusLevel.Atentie),
            LocalHeadComparison.Unknown => ("ref-urile remote-tracking nu pot fi citite", StatusLevel.Necunoscut),
            _ => (link.IsFork ? "fork: nu se compară" : "PR închis: nu se compară", null),
        };
        var localRows = new List<InfoRowViewModel>
        {
            new("Branch local", link.LocalBranch ?? "nu există", null, localSource),
            new("Worktree", link.WorktreePath ?? "nu este scos", null, localSource),
            new(link.RemoteTrackingRef ?? $"origin/{info.HeadRef}", link.RemoteTrackingSha is { } s ? Formatting.ShortSha(s) : "—", null, localSource),
            new("Comparație head", comparison.Item1, comparison.Item2, "comparat local, fără niciun apel către GitHub"),
        };

        var repo = row.Repository.Config.Name;
        var worktreeName = link.WorktreePath is { } wp ? Path.GetFileName(wp) : null;
        var localSummary = link.IsFork ? "PR din fork: nu are branch local asociat"
            : link.LocalBranch is null ? $"Branch-ul {info.HeadRef} nu există local"
            : worktreeName is not null ? $"Branch local {link.LocalBranch} · scos în worktree-ul {worktreeName}"
            : $"Branch local {link.LocalBranch} · nu este scos în niciun worktree";
        return new PullRequestDetailViewModel(row, platform, Navigate)
        {
            Stages = GitHubFlow.ForPullRequest(gitHub, assessment),
            LocalSummary = localSummary,
            LocalBranchKey = link.LocalBranch is { } lb ? SelectionKey.For(repo, MapCellKind.LocalBranch, lb) : null,
            WorktreeKey = worktreeName is not null ? SelectionKey.For(repo, MapCellKind.Worktree, worktreeName) : null,
            WorktreeName = worktreeName,
            GitHubHeader = gitHub.FromCache
                ? $"GitHub · offline · din snapshot de la {Formatting.Time(gitHub.Snapshot.ObservedAt)}"
                : $"GitHub acum · citit {Formatting.Time(gitHub.Snapshot.ObservedAt)}",
            LocalHeader = $"Local · remote-tracking din fetch {(link.LastFetch is { } lf ? Formatting.Time(lf) : "—")}",
            GitHubRows = gitHubRows,
            LocalRows = localRows,
        };
    }

    private static StatusLevel? CheckLevel(PullRequestSnapshot pr) =>
        !pr.Checks.TryGetValue(out var c) ? pr.Info.State == PullRequestState.Open ? StatusLevel.Necunoscut : null
        : c!.State switch
        {
            ChecksState.Failure => StatusLevel.Problema,
            ChecksState.Pending => StatusLevel.Atentie,
            ChecksState.Success => StatusLevel.Ok,
            _ => null,
        };

    /// <summary>GitHub pill for a branch: the open PR's level, a merged PR as OK, otherwise "fără PR".</summary>
    public static AxisPillViewModel PillFor(RepositoryState state, string? branch)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.GitHub is not { } gitHub)
        {
            return new AxisPillViewModel("GitHub", null, "Niciun repository GitHub configurat");
        }

        if (!gitHub.IsAvailable)
        {
            return new AxisPillViewModel("GitHub", StatusLevel.Necunoscut, $"GitHub indisponibil: {gitHub.Error}");
        }

        var suffix = gitHub.FromCache ? $" (offline · snapshot {Formatting.Time(gitHub.Snapshot.ObservedAt)})" : string.Empty;
        if (branch is null)
        {
            return new AxisPillViewModel("GitHub", null, "HEAD detașat: fără PR" + suffix);
        }

        var match = Find(gitHub, branch);
        if (match is null)
        {
            return new AxisPillViewModel("GitHub", null, "Fără PR pentru acest branch" + suffix);
        }

        var info = match.PullRequest.Info;
        var level = gitHub.FromCache && match.Level == StatusLevel.Ok ? StatusLevel.Atentie : match.Level;
        return new AxisPillViewModel("GitHub", level, $"PR #{info.Number}: {string.Join("; ", match.Reasons)}{suffix}");
    }

    /// <summary>The open PR for a branch (preferred), else the most recent closed one.</summary>
    public static PullRequestAssessment? Find(GitHubState gitHub, string branch)
    {
        ArgumentNullException.ThrowIfNull(gitHub);
        var candidates = gitHub.PullRequests.Where(a => !a.Local.IsFork && a.PullRequest.Info.HeadRef == branch).ToList();
        return candidates.FirstOrDefault(a => a.PullRequest.Info.State == PullRequestState.Open)
               ?? candidates.OrderByDescending(a => a.PullRequest.Info.UpdatedAt).FirstOrDefault();
    }
}
