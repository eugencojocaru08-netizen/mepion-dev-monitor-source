using CommunityToolkit.Mvvm.ComponentModel;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

/// <summary>State of one stage of Issue → Branch → PR → CI → Review → Merge.</summary>
public enum FlowStageState
{
    /// <summary>GitHub shows the stage as finished.</summary>
    Done,

    /// <summary>Under way: a draft PR, checks still running.</summary>
    Active,

    /// <summary>Not reached yet: no review given, not merged.</summary>
    Waiting,

    /// <summary>Blocked: failed checks, changes requested.</summary>
    Failed,

    /// <summary>GitHub shows there is none: no linked issue, no linked PR.</summary>
    Absent,

    /// <summary>The PR was closed without merge.</summary>
    Stopped,

    /// <summary>No evidence either way (not read, unavailable, not reported). Never drawn as done.</summary>
    Unknown,
}

public enum FlowStage
{
    Issue,
    Branch,
    PullRequest,
    Checks,
    Review,
    Merge,
}

public sealed record FlowStageViewModel(FlowStage Stage, FlowStageState State, string Value, string Evidence)
{
    public string Name => Names[(int)Stage];

    public string StateLabel => Label(State);

    public string Tooltip => $"{Name}: {Value} ({StateLabel})\n{Evidence}";

    public static readonly IReadOnlyList<string> Names = ["Issue", "Branch", "PR", "CI", "Review", "Merge"];

    public static string Label(FlowStageState state) => state switch
    {
        FlowStageState.Done => "finalizat",
        FlowStageState.Active => "în lucru",
        FlowStageState.Waiting => "în așteptare",
        FlowStageState.Failed => "blocat",
        FlowStageState.Absent => "lipsă",
        FlowStageState.Stopped => "oprit",
        _ => "necunoscut",
    };
}

public enum FlowSection
{
    OpenPullRequests,
    IssuesWithoutPullRequest,
    IssuesUnlinked,
    ClosedPullRequests,
}

/// <summary>One row of the GitHub flow: a pull request (open or recently closed) or an open issue no PR links to.</summary>
public sealed partial class FlowRowViewModel : ObservableObject
{
    public required FlowSection Section { get; init; }

    public required string Repository { get; init; }

    public required int Number { get; init; }

    public required string Title { get; init; }

    /// <summary>"feature/x → main · worktree wt-x" for PRs; labels and assignees for issues.</summary>
    public required string Subtitle { get; init; }

    public required IReadOnlyList<FlowStageViewModel> Stages { get; init; }

    public StatusLevel? Level { get; init; }

    /// <summary>Selection key of the PR (same as everywhere else); null for issue rows.</summary>
    public string? Key { get; init; }

    public PullRequestRowViewModel? PullRequest { get; init; }

    public IssueInfo? Issue { get; init; }

    public required string Url { get; init; }

    public string NumberText => $"#{Number}";

    public string SectionTitle => SectionTitles[(int)Section];

    public bool IsPullRequest => PullRequest is not null;

    public static readonly IReadOnlyList<string> SectionTitles = ["Pull request-uri deschise", "Issues fără PR legat", "Issues deschise · legături necitite", "Pull request-uri închise recent"];

    [ObservableProperty]
    private bool _isDimmed;

    public FlowStageViewModel this[FlowStage stage] => Stages[(int)stage];

    /// <summary>Read by screen readers and UI Automation as the row's name.</summary>
    public override string ToString() => $"{NumberText} {Title}";
}

/// <summary>One bar of the stage overview: how the open PRs stand at a stage.</summary>
public sealed record StageOverviewViewModel(FlowStage Stage, IReadOnlyList<StageCountViewModel> Counts)
{
    public string Name => FlowStageViewModel.Names[(int)Stage];

    public int Total => Counts.Sum(c => c.Count);
}

public sealed partial class StageCountViewModel(FlowStage stage, FlowStageState state, int count) : ObservableObject
{
    public FlowStage Stage { get; } = stage;

    public FlowStageState State { get; } = state;

    public int Count { get; } = count;

    public string Tooltip => $"{FlowStageViewModel.Names[(int)Stage]} · {FlowStageViewModel.Label(State)}: {Count}";

    [ObservableProperty]
    private bool _isActive;
}

/// <summary>
/// Builds the six stages from what GitHub and the local repository report. Issue links come only from
/// closingIssuesReferences; a stage without evidence is Unknown, never Done.
/// </summary>
public static class GitHubFlow
{
    public static IReadOnlyList<FlowStageViewModel> ForPullRequest(GitHubState gitHub, PullRequestAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(gitHub);
        ArgumentNullException.ThrowIfNull(assessment);
        var pr = assessment.PullRequest;
        var info = pr.Info;
        var source = Source(gitHub);
        return
        [
            IssueStage(gitHub, info.Number, source),
            BranchStage(assessment, source),
            PullRequestStage(info, source),
            ChecksStage(pr, source),
            ReviewStage(pr, source),
            MergeStage(info, source),
        ];
    }

    public static IReadOnlyList<FlowStageViewModel> ForIssue(GitHubState gitHub, IssueInfo issue)
    {
        ArgumentNullException.ThrowIfNull(gitHub);
        ArgumentNullException.ThrowIfNull(issue);
        var source = Source(gitHub);
        var linksRead = gitHub.Snapshot.ClosingIssues.IsAvailable;
        var noPr = linksRead
            ? new FlowStageViewModel(FlowStage.PullRequest, FlowStageState.Absent, "niciun PR legat",
                $"Niciun PR deschis sau integrat recent nu îl închide (closingIssuesReferences) · {source}")
            : new FlowStageViewModel(FlowStage.PullRequest, FlowStageState.Unknown, "necitit",
                $"Legăturile issue → PR nu pot fi citite: {gitHub.Snapshot.ClosingIssues.Error}");
        var next = linksRead ? FlowStageState.Waiting : FlowStageState.Unknown;
        var nextValue = linksRead ? "fără PR" : "necitit";
        return
        [
            new(FlowStage.Issue, FlowStageState.Done, $"#{issue.Number} deschis", $"Issue deschis pe GitHub · {source}"),
            new(FlowStage.Branch, FlowStageState.Unknown, "nelegat",
                "Un branch se leagă de issue doar printr-un PR; numele branch-urilor nu sunt folosite"),
            noPr,
            new(FlowStage.Checks, next, nextValue, "Verificările rulează pe un PR"),
            new(FlowStage.Review, next, nextValue, "Review-ul se face pe un PR"),
            new(FlowStage.Merge, next, nextValue, "Se închide prin merge-ul unui PR"),
        ];
    }

    /// <summary>PR numbers that close <paramref name="issue"/>; null when the links were not read.</summary>
    public static IReadOnlyList<int>? PullRequestsClosing(GitHubSnapshot snapshot, int issue)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.ClosingIssues.TryGetValue(out var refs)
            ? refs!.Where(r => r.Issues.Contains(issue)).Select(r => r.PullRequest).ToList()
            : null;
    }

    public static StatusLevel LevelOf(FlowStageState state) => state switch
    {
        FlowStageState.Done => StatusLevel.Ok,
        FlowStageState.Failed => StatusLevel.Problema,
        FlowStageState.Active => StatusLevel.Atentie,
        _ => StatusLevel.Necunoscut,
    };

    private static string Source(GitHubState gitHub) => gitHub.FromCache
        ? $"GitHub · snapshot de la {Formatting.Time(gitHub.Snapshot.ObservedAt)} (offline)"
        : $"GitHub · citit {Formatting.Time(gitHub.Snapshot.ObservedAt)}";

    private static FlowStageViewModel IssueStage(GitHubState gitHub, int number, string source)
    {
        var links = gitHub.Snapshot.ClosingIssues;
        if (!links.TryGetValue(out var refs))
        {
            return new(FlowStage.Issue, FlowStageState.Unknown, "necitit", $"Legăturile issue → PR nu pot fi citite: {links.Error}");
        }

        var match = refs!.FirstOrDefault(r => r.PullRequest == number);
        if (match is null)
        {
            return new(FlowStage.Issue, FlowStageState.Unknown, "necitit",
                "PR-ul nu este printre cele 100 de PR-uri deschise sau integrate citite pentru legături");
        }

        if (match.Issues.Count == 0)
        {
            return new(FlowStage.Issue, FlowStageState.Absent, "fără issue",
                $"GitHub nu raportează niciun issue pe care PR-ul îl închide (closingIssuesReferences) · {source}");
        }

        var titles = gitHub.Snapshot.Issues.TryGetValue(out var issues) ? issues! : [];
        var text = string.Join(", ", match.Issues.Select(n => $"#{n}"));
        var detail = string.Join("; ", match.Issues.Select(n =>
            titles.FirstOrDefault(i => i.Number == n) is { } i ? $"#{n} {i.Title}" : $"#{n}"));
        return new(FlowStage.Issue, FlowStageState.Done, text, $"Închide {detail} (closingIssuesReferences) · {source}");
    }

    private static FlowStageViewModel BranchStage(PullRequestAssessment assessment, string source)
    {
        var info = assessment.PullRequest.Info;
        var link = assessment.Local;
        if (info.HeadRef.Length == 0)
        {
            return new(FlowStage.Branch, FlowStageState.Unknown, "necunoscut", "GitHub nu a raportat branch-ul head");
        }

        var local = link.IsFork ? "din fork, fără asociere locală"
            : link.WorktreePath is { } path ? $"local în worktree-ul {Path.GetFileName(path)}"
            : link.LocalBranch is not null ? "există și local"
            : "nu există local";
        return new(FlowStage.Branch, FlowStageState.Done, info.HeadRef, $"Head pe GitHub: {info.HeadRef} → {info.BaseRef}; {local} · {source}");
    }

    private static FlowStageViewModel PullRequestStage(PullRequestInfo info, string source) => info.State switch
    {
        PullRequestState.Open when info.IsDraft => new(FlowStage.PullRequest, FlowStageState.Active, "draft", $"PR deschis ca draft · {source}"),
        PullRequestState.Open => new(FlowStage.PullRequest, FlowStageState.Done, "gata de review", $"PR deschis, nu este draft · {source}"),
        PullRequestState.Merged => new(FlowStage.PullRequest, FlowStageState.Done, "integrat", $"PR integrat · {source}"),
        _ => new(FlowStage.PullRequest, FlowStageState.Stopped, "închis", $"PR închis fără merge · {source}"),
    };

    private static FlowStageViewModel ChecksStage(PullRequestSnapshot pr, string source)
    {
        if (!pr.Checks.TryGetValue(out var checks))
        {
            return new(FlowStage.Checks, FlowStageState.Unknown, "necitit", pr.Checks.Error ?? "Verificările nu au fost citite");
        }

        return checks!.State switch
        {
            ChecksState.Success => new(FlowStage.Checks, FlowStageState.Done, $"OK ({checks.Total})", $"Toate cele {checks.Total} verificări au trecut · {source}"),
            ChecksState.Failure => new(FlowStage.Checks, FlowStageState.Failed, $"{checks.Failed} eșuate", $"{checks.Failed} din {checks.Total} verificări au eșuat · {source}"),
            ChecksState.Pending => new(FlowStage.Checks, FlowStageState.Active, $"{checks.Pending} în curs", $"{checks.Pending} din {checks.Total} verificări rulează · {source}"),
            _ => new(FlowStage.Checks, FlowStageState.Unknown, "fără verificări", $"GitHub nu raportează nicio verificare pentru head · {source}"),
        };
    }

    private static FlowStageViewModel ReviewStage(PullRequestSnapshot pr, string source)
    {
        if (!pr.Review.TryGetValue(out var review))
        {
            return new(FlowStage.Review, FlowStageState.Unknown, "necitit", pr.Review.Error ?? "Review-urile nu au fost citite");
        }

        return review switch
        {
            ReviewState.Approved => new(FlowStage.Review, FlowStageState.Done, "aprobat", $"Aprobat, fără modificări cerute ulterior · {source}"),
            ReviewState.ChangesRequested => new(FlowStage.Review, FlowStageState.Failed, "modificări cerute", $"Un reviewer a cerut modificări · {source}"),
            ReviewState.Commented => new(FlowStage.Review, FlowStageState.Waiting, "doar comentarii", $"Există comentarii, dar nicio aprobare · {source}"),
            _ => new(FlowStage.Review, FlowStageState.Waiting, "fără review", $"Niciun review trimis · {source}"),
        };
    }

    private static FlowStageViewModel MergeStage(PullRequestInfo info, string source) => info.State switch
    {
        PullRequestState.Merged => new(FlowStage.Merge, FlowStageState.Done, $"în {info.BaseRef}", $"Integrat în {info.BaseRef} · {source}"),
        PullRequestState.Closed => new(FlowStage.Merge, FlowStageState.Stopped, "închis fără merge", $"PR închis fără merge · {source}"),
        _ => new(FlowStage.Merge, FlowStageState.Waiting, "deschis", $"Încă neintegrat în {info.BaseRef} · {source}"),
    };
}
