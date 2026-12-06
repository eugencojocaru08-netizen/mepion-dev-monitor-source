using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public enum ItemKind
{
    Worktree,
    LocalBranch,
    RemoteBranch,
}

/// <summary>One row of the Git Workspace list (a worktree, a local branch or a remote-tracking ref).</summary>
public sealed class WorkspaceItemViewModel
{
    private WorkspaceItemViewModel(RepositoryState repository, ItemKind kind, string name, StatusLevel? level, string reason)
    {
        Repository = repository;
        Kind = kind;
        Name = name;
        Level = level;
        Reason = reason;
    }

    public RepositoryState Repository { get; }

    public ItemKind Kind { get; }

    public string Name { get; }

    /// <summary>Null for remote-tracking refs, which are not evaluated.</summary>
    public StatusLevel? Level { get; }

    public string Reason { get; }

    public WorktreeSnapshot? Worktree { get; private init; }

    public WorktreeEvaluation? WorktreeEvaluation { get; private init; }

    public BranchSnapshot? Branch { get; private init; }

    public BranchEvaluation? BranchEvaluation { get; private init; }

    public RemoteBranchSnapshot? Remote { get; private init; }

    public string RepositoryName => Repository.Config.Name;

    public string Tooltip { get; private init; } = string.Empty;

    /// <summary>Stable identity used to keep the selection across refreshes.</summary>
    public string Key => $"{RepositoryName}|{Kind}|{Name}";

    public bool HasUnpublished => Branch is { } b && b.UnpublishedCount.TryGetValue(out var n) && n > 0;

    public bool HasNoUpstream => Branch is { } b && b.Upstream.TryGetValue(out var u) && u is null;

    public static IEnumerable<WorkspaceItemViewModel> FromRepository(RepositoryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var snapshot = state.Snapshot;
        var evaluation = state.Evaluation;

        if (snapshot.Worktrees.TryGetValue(out var worktrees))
        {
            foreach (var worktree in worktrees!)
            {
                var eval = evaluation.Worktrees.FirstOrDefault(w => w.Path == worktree.Path);
                var result = eval?.WorkingTree;
                yield return new WorkspaceItemViewModel(state, ItemKind.Worktree, System.IO.Path.GetFileName(worktree.Path),
                    result?.Level ?? StatusLevel.Necunoscut, result is null ? "neevaluat" : string.Join("; ", result.Reasons))
                {
                    Worktree = worktree,
                    WorktreeEvaluation = eval,
                    Tooltip = Formatting.Provenance(worktree.Status),
                };
            }
        }

        if (snapshot.Branches.TryGetValue(out var branches))
        {
            foreach (var branch in branches!.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase))
            {
                var eval = evaluation.Branches.FirstOrDefault(b => b.Name == branch.Name);
                var worst = eval is null ? StatusLevel.Necunoscut : new[] { eval.Publication.Level, eval.UpstreamSync.Level }.Worst();
                var reasons = eval is null
                    ? "neevaluat"
                    : string.Join("; ", new[] { eval.Publication, eval.UpstreamSync }
                        .Where(r => r.Level != StatusLevel.Ok).SelectMany(r => r.Reasons)
                        .DefaultIfEmpty("publicat și sincronizat"));
                yield return new WorkspaceItemViewModel(state, ItemKind.LocalBranch, branch.Name, worst, reasons)
                {
                    Branch = branch,
                    BranchEvaluation = eval,
                    Tooltip = Formatting.Provenance(branch.UnpublishedCount),
                };
            }
        }

        if (snapshot.RemoteBranches.TryGetValue(out var remotes))
        {
            foreach (var remote in remotes!.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            {
                yield return new WorkspaceItemViewModel(state, ItemKind.RemoteBranch, remote.Name, null,
                    remote.LastCommitDate is { } d ? $"ultimul commit {Formatting.DateTime(d)} · din fetch" : "din fetch")
                {
                    Remote = remote,
                    Tooltip = Formatting.Provenance(snapshot.RemoteBranches),
                };
            }
        }
    }
}
