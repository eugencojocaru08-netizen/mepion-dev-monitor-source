using DevMonitor.Core.Configuration;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Evaluation;

public enum EntityKind
{
    Repository,
    Worktree,
    LocalBranch,
    PullRequest,
}

/// <summary>One row of the "Necesită atenție" list: a single entity, or several branches with the same cause.</summary>
public sealed record AttentionItem(
    string Repository,
    EntityKind Kind,
    StatusLevel Level,
    Axis Axis,
    string Title,
    string Detail,
    IReadOnlyList<string> Members)
{
    public int Count => Members.Count;

    public bool IsGroup => Members.Count > 1;
}

/// <summary>Entity counts by worst level: every worktree, every local branch and each repository's freshness.</summary>
public sealed record StatusCounters(int Problems, int Attention, int Unknown, int WorktreesOk, int WorktreesTotal);

public sealed record RepositoryAssessment(LocalGitSnapshot Snapshot, RepositoryEvaluation Evaluation);

/// <summary>Builds the overview list and counters from evaluations. Pure; no I/O.</summary>
public static class AttentionBuilder
{
    /// <summary>Attention branches sharing a cause are grouped into one row from this many on.</summary>
    public const int GroupThreshold = 3;

    public static StatusCounters Count(IEnumerable<RepositoryAssessment> repositories)
    {
        int problems = 0, attention = 0, unknown = 0, worktreesOk = 0, worktreesTotal = 0;
        void Add(StatusLevel level)
        {
            switch (level)
            {
                case StatusLevel.Problema: problems++; break;
                case StatusLevel.Atentie: attention++; break;
                case StatusLevel.Necunoscut: unknown++; break;
            }
        }

        foreach (var (snapshot, evaluation) in repositories)
        {
            Add(evaluation.Freshness.Level);
            if (!snapshot.Worktrees.IsAvailable)
            {
                Add(StatusLevel.Necunoscut);
            }

            foreach (var worktree in evaluation.Worktrees)
            {
                worktreesTotal++;
                if (worktree.WorkingTree.Level == StatusLevel.Ok)
                {
                    worktreesOk++;
                }

                Add(worktree.WorkingTree.Level);
            }

            if (!snapshot.Branches.IsAvailable)
            {
                Add(StatusLevel.Necunoscut);
            }

            foreach (var branch in evaluation.Branches)
            {
                Add(new[] { branch.Publication.Level, branch.UpstreamSync.Level }.Worst());
            }
        }

        return new StatusCounters(problems, attention, unknown, worktreesOk, worktreesTotal);
    }

    public static IReadOnlyList<AttentionItem> Build(IEnumerable<RepositoryAssessment> repositories, Thresholds thresholds)
    {
        var items = new List<AttentionItem>();
        foreach (var (snapshot, evaluation) in repositories)
        {
            var repo = snapshot.Name;
            if (evaluation.Freshness.Level != StatusLevel.Ok)
            {
                items.Add(new AttentionItem(repo, EntityKind.Repository, evaluation.Freshness.Level, Axis.Freshness,
                    "Prospețimea datelor", string.Join("; ", evaluation.Freshness.Reasons), [repo]));
            }

            if (!snapshot.Worktrees.IsAvailable)
            {
                items.Add(new AttentionItem(repo, EntityKind.Repository, StatusLevel.Necunoscut, Axis.WorkingTree,
                    "Worktree-urile nu pot fi citite", snapshot.Worktrees.Error ?? string.Empty, [repo]));
            }

            if (!snapshot.Branches.IsAvailable)
            {
                items.Add(new AttentionItem(repo, EntityKind.Repository, StatusLevel.Necunoscut, Axis.Publication,
                    "Branch-urile nu pot fi citite", snapshot.Branches.Error ?? string.Empty, [repo]));
            }

            foreach (var worktree in evaluation.Worktrees.Where(w => w.WorkingTree.Level != StatusLevel.Ok))
            {
                items.Add(new AttentionItem(repo, EntityKind.Worktree, worktree.WorkingTree.Level, Axis.WorkingTree,
                    Path.GetFileName(worktree.Path), string.Join("; ", worktree.WorkingTree.Reasons), [worktree.Path]));
            }

            var branchData = snapshot.Branches.TryGetValue(out var list)
                ? list!.ToDictionary(b => b.Name, StringComparer.Ordinal)
                : new Dictionary<string, BranchSnapshot>(StringComparer.Ordinal);
            var buckets = new Dictionary<(Axis, string), List<(string Name, AxisResult Result)>>();
            foreach (var branch in evaluation.Branches)
            {
                branchData.TryGetValue(branch.Name, out var data);
                foreach (var result in new[] { branch.Publication, branch.UpstreamSync })
                {
                    if (result.Level == StatusLevel.Ok)
                    {
                        continue;
                    }

                    if (result.Level != StatusLevel.Atentie || data is null)
                    {
                        items.Add(Single(repo, branch.Name, result));
                        continue;
                    }

                    var key = (result.Axis, Cause(result, data));
                    if (!buckets.TryGetValue(key, out var bucket))
                    {
                        buckets[key] = bucket = [];
                    }

                    bucket.Add((branch.Name, result));
                }
            }

            foreach (var ((axis, cause), members) in buckets)
            {
                if (members.Count >= GroupThreshold)
                {
                    items.Add(new AttentionItem(repo, EntityKind.LocalBranch, StatusLevel.Atentie, axis,
                        $"{members.Count} branch-uri locale {Phrase(cause, thresholds)}",
                        string.Join(", ", members.Select(m => m.Name)),
                        members.Select(m => m.Name).ToList()));
                }
                else
                {
                    items.AddRange(members.Select(m => Single(repo, m.Name, m.Result)));
                }
            }
        }

        return items
            .OrderByDescending(i => i.Level)
            .ThenBy(i => i.Kind)
            .ThenBy(i => i.IsGroup)
            .ThenBy(i => i.Repository, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Structured cause of an Attention result, derived from the data rather than from message text.</summary>
    public static string Cause(AxisResult result, BranchSnapshot branch)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(branch);
        if (result.Axis == Axis.Publication)
        {
            return result.Flags.Contains(StatusEvaluator.StaleFlag) ? "unpublished-stale" : "unpublished";
        }

        if (!branch.Upstream.TryGetValue(out var upstream) || upstream is null)
        {
            return "no-upstream";
        }

        if (upstream.IsGone)
        {
            return "gone";
        }

        if (upstream.IsOtherBranch)
        {
            return "other-branch";
        }

        return branch.VsUpstream.TryGetValue(out var ab) && ab is not null
            ? ab.IsDiverged ? "diverged" : ab.Ahead > 0 ? "ahead" : "behind"
            : "unknown";
    }

    private static AttentionItem Single(string repo, string branch, AxisResult result) =>
        new(repo, EntityKind.LocalBranch, result.Level, result.Axis, branch, string.Join("; ", result.Reasons), [branch]);

    private static string Phrase(string cause, Thresholds thresholds) => cause switch
    {
        "unpublished" => "cu commit-uri nepublicate",
        "unpublished-stale" => $"cu commit-uri nepublicate mai vechi de {thresholds.StaleUnpublishedDays} zile",
        "no-upstream" => "fără upstream",
        "other-branch" => "care urmăresc altă ramură",
        "gone" => "cu upstream dispărut",
        "diverged" => "divergente față de upstream",
        "ahead" => "înaintea upstream-ului",
        "behind" => "în urma upstream-ului",
        _ => "cu aceeași cauză",
    };
}
