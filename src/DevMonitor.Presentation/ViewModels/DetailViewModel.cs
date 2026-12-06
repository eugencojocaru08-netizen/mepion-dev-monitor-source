using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

/// <param name="Level">Null = not applicable (shown neutral).</param>
public sealed record AxisRowViewModel(string Axis, StatusLevel? Level, string Value, string Explanation, string Source);

public sealed record CommitRowViewModel(string ShortSha, string Sha, string Date, string Subject, bool IsUnpublished);

/// <summary>Right-hand detail pane for a selected workspace item. Only viewing actions; no Git actions.</summary>
public sealed partial class DetailViewModel : ObservableObject
{
    private readonly IPlatformServices _platform;

    private DetailViewModel(WorkspaceItemViewModel item, IPlatformServices platform)
    {
        Item = item;
        _platform = platform;
    }

    public WorkspaceItemViewModel Item { get; }

    public string Title => Item.Name;

    public string KindLabel => Item.Kind switch
    {
        ItemKind.Worktree => Item.Worktree?.IsMain == true ? "Worktree principal" : "Worktree legat",
        ItemKind.LocalBranch => "Branch local",
        _ => "Ref remote-tracking (din ultimul fetch)",
    };

    public string RepositoryName => Item.RepositoryName;

    public string? Path { get; private init; }

    public string? BranchName { get; private init; }

    public string HeadSha { get; private init; } = "—";

    /// <summary>Worst level across the evaluated axis rows (the same rule as the overview cards).</summary>
    public StatusLevel? VerdictLevel => AxisRows.Any(r => r.Level is not null)
        ? AxisRows.Where(r => r.Level is not null).Select(r => r.Level!.Value).Worst()
        : Item.Level;

    public string Verdict => VerdictLevel is { } l ? l.ToLabel() : "Neevaluat";

    public string VerdictReason => VerdictLevel is null or StatusLevel.Ok
        ? Item.Reason
        : string.Join("; ", AxisRows.Where(r => r.Level is { } l && l != StatusLevel.Ok).Select(r => $"{r.Axis}: {r.Explanation}"));

    public IReadOnlyList<AxisRowViewModel> AxisRows { get; private init; } = [];

    public IReadOnlyList<string> Hints { get; private init; } = [];

    public IReadOnlyList<string> Flags { get; private init; } = [];

    public ObservableCollection<CommitRowViewModel> Commits { get; } = [];

    [ObservableProperty]
    private string _commitsStatus = string.Empty;

    /// <summary>Ref used to read the recent history, or null when none applies.</summary>
    public string? HistoryReference { get; private init; }

    public bool CanOpenFolder => Path is not null && System.IO.Directory.Exists(Path);

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private void OpenInExplorer() => _platform.OpenFolder(Path!);

    [RelayCommand(CanExecute = nameof(HasPath))]
    private void CopyPath() => _platform.CopyText(Path!);

    [RelayCommand(CanExecute = nameof(HasBranch))]
    private void CopyBranch() => _platform.CopyText(BranchName!);

    public bool HasPath => Path is not null;

    public bool HasBranch => !string.IsNullOrEmpty(BranchName);

    public async Task LoadCommitsAsync(IMonitorDataSource source, int count = 15, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        Commits.Clear();
        if (HistoryReference is null)
        {
            CommitsStatus = "Nu există un ref pentru istoric.";
            return;
        }

        CommitsStatus = "Se citește istoricul…";
        var commits = await source.ReadRecentCommitsAsync(Item.Repository.Config, HistoryReference, count, cancellationToken);
        if (!commits.TryGetValue(out var list))
        {
            CommitsStatus = $"Istoricul nu poate fi citit: {commits.Error}";
            return;
        }

        foreach (var commit in list!)
        {
            Commits.Add(new CommitRowViewModel(Formatting.ShortSha(commit.Sha), commit.Sha,
                Formatting.DateTime(commit.Date), commit.Subject, commit.IsUnpublished));
        }

        CommitsStatus = list.Count == 0 ? "Fără commit-uri." : $"Ultimele {list.Count} commit-uri · {Formatting.Provenance(commits)}";
    }

    public static DetailViewModel Create(WorkspaceItemViewModel item, IPlatformServices platform, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        var state = item.Repository;
        var snapshot = state.Snapshot;
        var evaluation = state.Evaluation;
        var freshnessRow = new AxisRowViewModel("Prospețime", evaluation.Freshness.Level, FetchValue(snapshot.Fetch),
            string.Join("; ", evaluation.Freshness.Reasons), Formatting.Provenance(snapshot.Fetch));

        switch (item.Kind)
        {
            case ItemKind.Worktree:
            {
                var worktree = item.Worktree!;
                var branchName = worktree.Branch.TryGetValue(out var b) ? b : null;
                var branch = branchName is null ? null : FindBranch(state, branchName);
                var branchEval = branchName is null ? null : evaluation.Branches.FirstOrDefault(e => e.Name == branchName);
                var rows = new List<AxisRowViewModel> { WorkingTreeRow(worktree, item.WorktreeEvaluation) };
                rows.AddRange(BranchRows(branch, branchEval, worktree.IsDetached.TryGetValue(out var d) && d));
                rows.Add(GitHubRow(state, branchName));
                rows.Add(freshnessRow);
                return new DetailViewModel(item, platform)
                {
                    Path = worktree.Path,
                    BranchName = branchName,
                    HeadSha = worktree.Head.TryGetValue(out var head) ? Formatting.ShortSha(head) : "—",
                    AxisRows = rows,
                    Flags = WorktreeFlags(worktree),
                    Hints = WorktreeHints(worktree, branchName, branch, now),
                    HistoryReference = worktree.DirectoryExists.TryGetValue(out var exists) && exists && worktree.Head.TryGetValue(out var h) && h is not null
                        ? h
                        : null,
                };
            }

            case ItemKind.LocalBranch:
            {
                var branch = item.Branch!;
                var checkedOut = branch.CheckedOutIn.TryGetValue(out var p) ? p : null;
                var worktree = checkedOut is null ? null
                    : snapshot.Worktrees.TryGetValue(out var wts) ? wts!.FirstOrDefault(w => w.Path == checkedOut) : null;
                var rows = new List<AxisRowViewModel>
                {
                    worktree is null
                        ? new AxisRowViewModel("Fișiere", null, "nu este scos într-un worktree", "Branch-ul nu are arbore de lucru propriu.", Formatting.Provenance(branch.CheckedOutIn))
                        : WorkingTreeRow(worktree, evaluation.Worktrees.FirstOrDefault(w => w.Path == worktree.Path)),
                };
                rows.AddRange(BranchRows(branch, item.BranchEvaluation, detached: false));
                rows.Add(GitHubRow(state, branch.Name));
                rows.Add(freshnessRow);
                return new DetailViewModel(item, platform)
                {
                    Path = checkedOut,
                    BranchName = branch.Name,
                    HeadSha = branch.Head.TryGetValue(out var head) ? Formatting.ShortSha(head) : "—",
                    AxisRows = rows,
                    Flags = checkedOut is null ? [] : [$"Scos în worktree-ul {System.IO.Path.GetFileName(checkedOut)}"],
                    Hints = BranchHints(branch, now),
                    HistoryReference = "refs/heads/" + branch.Name,
                };
            }

            default:
            {
                var remote = item.Remote!;
                return new DetailViewModel(item, platform)
                {
                    BranchName = remote.Name,
                    HeadSha = Formatting.ShortSha(remote.Head),
                    AxisRows = [freshnessRow],
                    Hints = ["Starea ref-urilor remote-tracking este cea de la ultimul fetch făcut de tine; monitorul nu face fetch."],
                    HistoryReference = remote.RefName,
                };
            }
        }
    }

    private static AxisRowViewModel GitHubRow(RepositoryState state, string? branch)
    {
        var pill = GitHubViewModel.PillFor(state, branch);
        var match = state.GitHub is { } g && branch is not null ? GitHubViewModel.Find(g, branch) : null;
        var value = match is null ? "fără PR" : $"PR #{match.PullRequest.Info.Number} · {match.PullRequest.Info.State switch { Core.GitHub.PullRequestState.Merged => "integrat", Core.GitHub.PullRequestState.Closed => "închis", _ => match.PullRequest.Info.IsDraft ? "draft" : "ready" }}";
        var source = state.GitHub is not { } gh ? string.Empty
            : gh.FromCache ? $"GitHub · offline, snapshot de la {Formatting.Time(gh.Snapshot.ObservedAt)}"
            : gh.IsAvailable ? $"GitHub · citit {Formatting.Time(gh.Snapshot.ObservedAt)}"
            : $"Indisponibil: {gh.Error}";
        return new AxisRowViewModel("GitHub", pill.Level, value, pill.Tooltip, source);
    }

    private static BranchSnapshot? FindBranch(RepositoryState state, string name) =>
        state.Snapshot.Branches.TryGetValue(out var list) ? list!.FirstOrDefault(b => b.Name == name) : null;

    private static string FetchValue(Observed<FetchInfo> fetch) =>
        !fetch.TryGetValue(out var info) ? "necunoscut"
        : info!.LastFetch is { } last ? $"ultimul fetch {Formatting.DateTime(last)}"
        : "niciun fetch înregistrat";

    private static AxisRowViewModel WorkingTreeRow(WorktreeSnapshot worktree, WorktreeEvaluation? eval) =>
        new("Fișiere",
            eval?.WorkingTree.Level ?? StatusLevel.Necunoscut,
            worktree.Status.TryGetValue(out var status) ? Formatting.WorkingTreeValue(status!)
                : worktree.DirectoryExists.TryGetValue(out var e) && !e ? "director lipsă" : "necitit",
            eval is null ? "neevaluat" : string.Join("; ", eval.WorkingTree.Reasons),
            Formatting.Provenance(worktree.Status));

    private static IEnumerable<AxisRowViewModel> BranchRows(BranchSnapshot? branch, BranchEvaluation? eval, bool detached)
    {
        if (branch is null || eval is null)
        {
            var why = detached ? "HEAD detașat: nu există branch" : "branch necitit";
            yield return new AxisRowViewModel("Publicare", null, "—", why, string.Empty);
            yield return new AxisRowViewModel("Upstream", null, "—", why, string.Empty);
            yield break;
        }

        var publication = !branch.UnpublishedCount.TryGetValue(out var count) ? "necitit"
            : count == 0 ? "toate publicate"
            : branch.OldestUnpublishedCommitDate.TryGetValue(out var oldest) && oldest is { } o
                ? $"{count} nepublicate · cel mai vechi {Formatting.DateTime(o)}"
                : $"{count} nepublicate";
        yield return new AxisRowViewModel("Publicare", eval.Publication.Level, publication,
            string.Join("; ", eval.Publication.Reasons), Formatting.Provenance(branch.UnpublishedCount));

        string upstream;
        if (!branch.Upstream.TryGetValue(out var up))
        {
            upstream = "necitit";
        }
        else if (up is null)
        {
            upstream = "fără upstream";
        }
        else if (up.IsGone)
        {
            upstream = $"{up.ShortName} · dispărut";
        }
        else
        {
            upstream = branch.VsUpstream.TryGetValue(out var ab) && ab is not null
                ? $"{up.ShortName} · +{ab.Ahead} / −{ab.Behind}"
                : up.ShortName;
        }

        yield return new AxisRowViewModel("Upstream", eval.UpstreamSync.Level, upstream,
            string.Join("; ", eval.UpstreamSync.Reasons), Formatting.Provenance(branch.Upstream));
    }

    private static IReadOnlyList<string> WorktreeFlags(WorktreeSnapshot worktree)
    {
        var flags = new List<string>();
        if (worktree.IsLocked.TryGetValue(out var locked) && locked)
        {
            flags.Add("Blocat (locked)");
        }

        if (worktree.IsPrunable.TryGetValue(out var prunable) && prunable)
        {
            flags.Add("Poate fi curățat (prunable) — monitorul nu curăță nimic");
        }

        if (worktree.IsDetached.TryGetValue(out var detached) && detached)
        {
            flags.Add("HEAD detașat");
        }

        return flags;
    }

    private static IReadOnlyList<string> WorktreeHints(WorktreeSnapshot worktree, string? branchName, BranchSnapshot? branch, DateTimeOffset now)
    {
        var hints = new List<string>();
        var folder = System.IO.Path.GetFileName(worktree.Path);
        if (branchName is not null)
        {
            var lastSegment = branchName.Split('/')[^1];
            if (!folder.Contains(lastSegment, StringComparison.OrdinalIgnoreCase) &&
                !lastSegment.Contains(folder, StringComparison.OrdinalIgnoreCase))
            {
                hints.Add($"Numele folderului „{folder}” nu seamănă cu branch-ul „{branchName}”.");
            }
        }

        if (worktree.Lifecycle == Lifecycle.Unclassified)
        {
            hints.Add("Ciclu de viață neclasificat (se setează doar în monitor.json).");
        }

        if (branch is not null)
        {
            hints.AddRange(BranchHints(branch, now).Where(h => !h.StartsWith("Ciclu", StringComparison.Ordinal)));
        }

        return hints;
    }

    private static IReadOnlyList<string> BranchHints(BranchSnapshot branch, DateTimeOffset now)
    {
        var hints = new List<string>();
        if (branch.LastCommitDate.TryGetValue(out var last) && last is { } date && (now - date).TotalDays > 30)
        {
            hints.Add($"Ultimul commit {Formatting.Age(date, now)}; vechimea nu înseamnă abandon.");
        }

        if (branch.Lifecycle == Lifecycle.Unclassified)
        {
            hints.Add("Ciclu de viață neclasificat (se setează doar în monitor.json).");
        }
        else
        {
            hints.Add($"Ciclu de viață setat de tine: {branch.Lifecycle}.");
        }

        if (branch.VsDefaultBranch.TryGetValue(out var vsDefault) && vsDefault is { Behind: > 0 } ab)
        {
            hints.Add($"În urma ramurii implicite cu {ab.Behind} commit-uri (față de ultimul fetch).");
        }

        return hints;
    }
}
