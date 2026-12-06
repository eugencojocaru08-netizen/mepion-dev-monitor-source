using CommunityToolkit.Mvvm.ComponentModel;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public enum WorkspaceMode
{
    BranchMap,
    CommitGraph,
}

/// <summary>How a branch relates to its upstream, for the upstream column of the branch map.</summary>
public enum UpstreamRelation
{
    Unknown,
    None,
    Gone,
    InSync,
    Ahead,
    Behind,
    Diverged,
}

/// <summary>
/// One row of "Hartă branch-uri": a local branch drawn against the default branch (origin/main).
/// Left of the axis: commits the branch is behind; right: commits ahead, split into published and unpublished.
/// </summary>
public sealed partial class BranchLaneViewModel : ObservableObject
{
    public required WorkspaceItemViewModel Item { get; init; }

    public string Key => Item.Key;

    public string Name => Item.Name;

    /// <summary>Read by screen readers and UI Automation as the row's name.</summary>
    public override string ToString() => Name;

    public string RepositoryName => Item.RepositoryName;

    public StatusLevel? Level => Item.Level;

    public string Reason => Item.Reason;

    /// <summary>The lifecycle the user set in monitor.json; empty when unclassified (never inferred).</summary>
    public required string LifecycleLabel { get; init; }

    public bool HasLifecycle => LifecycleLabel.Length > 0;

    public required bool IsDefault { get; init; }

    /// <summary>False when ahead/behind against the default branch could not be read: no bars are drawn.</summary>
    public required bool HasDistance { get; init; }

    public required int Behind { get; init; }

    public required int AheadPublished { get; init; }

    public required int AheadUnpublished { get; init; }

    public int Ahead => AheadPublished + AheadUnpublished;

    /// <summary>All commits are on the default branch and nothing is checked out: shown only on demand.</summary>
    public bool IsIntegrated => !IsDefault && HasDistance && Ahead == 0 && WorktreeName is null;

    public bool IsDiverged => HasDistance && Ahead > 0 && Behind > 0;

    public required UpstreamRelation Upstream { get; init; }

    public required string UpstreamText { get; init; }

    public required string UpstreamTooltip { get; init; }

    public string? WorktreeName { get; init; }

    public string? WorktreeKey { get; init; }

    public bool WorktreeDirty { get; init; }

    public string? PullRequestLabel { get; init; }

    public StatusLevel? PullRequestLevel { get; init; }

    public string? PullRequestKey { get; init; }

    public string DistanceTooltip => !HasDistance
        ? "Distanța față de ramura implicită nu poate fi citită"
        : $"față de {DefaultName}: −{Behind} în urmă · +{Ahead} înainte ({AheadPublished} publicate, {AheadUnpublished} nepublicate)";

    public required string DefaultName { get; init; }

    /// <summary>Selected, or related to the selected/hovered element (its worktree or PR).</summary>
    [ObservableProperty]
    private bool _isRelated;

    [ObservableProperty]
    private bool _isDimmed;

    public static BranchLaneViewModel From(WorkspaceItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var branch = item.Branch ?? throw new ArgumentException("Not a local branch.", nameof(item));
        var state = item.Repository;
        var defaultName = DefaultBranchName(state.Snapshot);
        var vsDefault = branch.VsDefaultBranch.TryGetValue(out var ab) ? ab : null;
        var unpublished = branch.UnpublishedCount.TryGetValue(out var n) ? n : 0;
        var ahead = vsDefault?.Ahead ?? 0;
        // unpublished commits are on no remote ref, so they are part of "ahead" of origin/main
        var aheadUnpublished = Math.Min(unpublished, ahead);

        string? worktreeName = null;
        string? worktreeKey = null;
        var dirty = false;
        if (branch.CheckedOutIn.TryGetValue(out var path) && path is not null)
        {
            worktreeName = System.IO.Path.GetFileName(path);
            worktreeKey = SelectionKey.For(item.RepositoryName, MapCellKind.Worktree, worktreeName);
            var worktree = state.Snapshot.Worktrees.TryGetValue(out var wts) ? wts!.FirstOrDefault(w => w.Path == path) : null;
            dirty = worktree is not null && worktree.Status.TryGetValue(out var status) && !status!.IsClean;
        }

        var (relation, text, tooltip) = Describe(branch);
        var pr = state.GitHub is { } gh ? GitHubViewModel.Find(gh, branch.Name) : null;
        return new BranchLaneViewModel
        {
            Item = item,
            LifecycleLabel = Formatting.Lifecycle(branch.Lifecycle),
            IsDefault = branch.Name == defaultName,
            HasDistance = vsDefault is not null,
            Behind = vsDefault?.Behind ?? 0,
            AheadPublished = ahead - aheadUnpublished,
            AheadUnpublished = aheadUnpublished,
            Upstream = relation,
            UpstreamText = text,
            UpstreamTooltip = tooltip,
            WorktreeName = worktreeName,
            WorktreeKey = worktreeKey,
            WorktreeDirty = dirty,
            DefaultName = defaultName.Length > 0 ? $"origin/{defaultName}" : "ramura implicită",
            PullRequestLabel = pr is null ? null : $"#{pr.PullRequest.Info.Number} {PrState(pr)}",
            PullRequestLevel = pr?.PullRequest.Info.State == PullRequestState.Open ? pr.Level : null,
            PullRequestKey = pr is null ? null : SelectionKey.PullRequest(item.RepositoryName, pr.PullRequest.Info.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
    }

    /// <summary>"main" for refs/remotes/origin/main; empty when unknown.</summary>
    public static string DefaultBranchName(LocalGitSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.DefaultBranch.TryGetValue(out var reference) || reference is null)
        {
            return string.Empty;
        }

        var parts = reference.Split('/');
        return parts.Length >= 4 && parts[0] == "refs" && parts[1] == "remotes" ? string.Join('/', parts[3..]) : reference;
    }

    private static string PrState(PullRequestAssessment pr) => pr.PullRequest.Info.State switch
    {
        PullRequestState.Merged => "integrat",
        PullRequestState.Closed => "închis",
        _ when pr.PullRequest.Info.IsDraft => "draft",
        _ => pr.Level switch
        {
            StatusLevel.Problema => "problemă",
            StatusLevel.Atentie => "atenție",
            StatusLevel.Necunoscut => "necunoscut",
            _ => "OK",
        },
    };

    private static (UpstreamRelation, string, string) Describe(BranchSnapshot branch)
    {
        if (!branch.Upstream.TryGetValue(out var upstream))
        {
            return (UpstreamRelation.Unknown, "necitit", branch.Upstream.Error ?? string.Empty);
        }

        if (upstream is null)
        {
            return (UpstreamRelation.None, "fără upstream", "Branch-ul nu are upstream configurat");
        }

        if (upstream.IsGone)
        {
            return (UpstreamRelation.Gone, "dispărut", $"{upstream.ShortName} nu mai există în ultimul fetch");
        }

        if (!branch.VsUpstream.TryGetValue(out var ab) || ab is null)
        {
            return (UpstreamRelation.Unknown, upstream.ShortName, "Ahead/behind față de upstream nu poate fi citit");
        }

        var relation = ab.IsDiverged ? UpstreamRelation.Diverged
            : ab.Ahead > 0 ? UpstreamRelation.Ahead
            : ab.Behind > 0 ? UpstreamRelation.Behind
            : UpstreamRelation.InSync;
        var text = relation == UpstreamRelation.InSync ? "sincron" : $"↑{ab.Ahead} ↓{ab.Behind}";
        return (relation, text, $"față de {upstream.ShortName}: +{ab.Ahead} / −{ab.Behind}{(upstream.IsOtherBranch ? " (altă ramură)" : string.Empty)}");
    }
}

/// <summary>A worktree as a card above the branch map: path, branch and a bar of its local changes.</summary>
public sealed partial class WorktreeTileViewModel : ObservableObject
{
    public required WorkspaceItemViewModel Item { get; init; }

    public string Key => Item.Key;

    public string Name => Item.Name;

    /// <summary>Read by screen readers and UI Automation as the row's name.</summary>
    public override string ToString() => Name;

    public StatusLevel? Level => Item.Level;

    public string Reason => Item.Reason;

    public required string Path { get; init; }

    public required string BranchLabel { get; init; }

    public string? BranchKey { get; init; }

    public required bool IsMain { get; init; }

    public int Staged { get; init; }

    public int Modified { get; init; }

    public int Untracked { get; init; }

    public int Conflicts { get; init; }

    public bool IsClean => Staged + Modified + Untracked + Conflicts == 0;

    /// <summary>Short labels such as "rebase în curs", "blocat", "director lipsă".</summary>
    public required IReadOnlyList<string> Tags { get; init; }

    public string ChangesText => IsClean ? "curat" : string.Join("  ", new[]
    {
        Conflicts > 0 ? $"C {Conflicts}" : null,
        Staged > 0 ? $"S {Staged}" : null,
        Modified > 0 ? $"M {Modified}" : null,
        Untracked > 0 ? $"U {Untracked}" : null,
    }.OfType<string>());

    public string ChangesTooltip => IsClean ? "Arbore de lucru curat"
        : $"{Conflicts} în conflict · {Staged} în index · {Modified} modificate · {Untracked} neurmărite";

    [ObservableProperty]
    private bool _isRelated;

    [ObservableProperty]
    private bool _isDimmed;

    public static WorktreeTileViewModel From(WorkspaceItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var worktree = item.Worktree ?? throw new ArgumentException("Not a worktree.", nameof(item));
        var branch = worktree.Branch.TryGetValue(out var b) ? b : null;
        var status = worktree.Status.TryGetValue(out var s) ? s : null;
        var tags = new List<string>();
        if (worktree.IsMain)
        {
            tags.Add("principal");
        }

        if (worktree.DirectoryExists.TryGetValue(out var exists) && !exists)
        {
            tags.Add("director lipsă");
        }

        if (worktree.Operation.TryGetValue(out var op) && op != OperationInProgress.None)
        {
            tags.Add($"{op.ToString().ToLowerInvariant()} în curs");
        }

        if (worktree.IsLocked.TryGetValue(out var locked) && locked)
        {
            tags.Add("blocat");
        }

        if (worktree.IsPrunable.TryGetValue(out var prunable) && prunable)
        {
            tags.Add("prunable");
        }

        if (!worktree.Status.IsAvailable && !(worktree.DirectoryExists.TryGetValue(out var e) && !e))
        {
            tags.Add("stare necitită");
        }

        return new WorktreeTileViewModel
        {
            Item = item,
            Path = worktree.Path,
            BranchLabel = branch ?? "HEAD detașat",
            BranchKey = branch is null ? null : SelectionKey.For(item.RepositoryName, MapCellKind.LocalBranch, branch),
            IsMain = worktree.IsMain,
            Staged = status?.Staged ?? 0,
            Modified = status?.Modified ?? 0,
            Untracked = status?.Untracked ?? 0,
            Conflicts = status?.Conflicts ?? 0,
            Tags = tags,
        };
    }
}
