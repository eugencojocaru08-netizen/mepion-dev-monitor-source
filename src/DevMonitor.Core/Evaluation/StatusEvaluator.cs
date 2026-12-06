using DevMonitor.Core.Configuration;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Evaluation;

/// <summary>Ordered from best to worst; the overall status is the maximum. Unknown ranks above Attention.</summary>
public enum StatusLevel
{
    Ok = 0,
    Atentie = 1,
    Necunoscut = 2,
    Problema = 3,
}

/// <summary>Independent axes. They are never merged into one another; only the overall level takes the worst.</summary>
public enum Axis
{
    WorkingTree,
    Publication,
    UpstreamSync,
    Freshness,

    /// <summary>GitHub pull request state. Kept out of the local axes dictionary; used for overview rows.</summary>
    GitHub,
}

public static class StatusLevelExtensions
{
    public static string ToLabel(this StatusLevel level) => level switch
    {
        StatusLevel.Ok => "OK",
        StatusLevel.Atentie => "Atenție",
        StatusLevel.Problema => "Problemă",
        _ => "Necunoscut",
    };

    public static StatusLevel Worst(this IEnumerable<StatusLevel> levels) =>
        levels.DefaultIfEmpty(StatusLevel.Ok).Max();
}

public sealed record AxisResult(Axis Axis, StatusLevel Level, IReadOnlyList<string> Reasons, IReadOnlyList<string> Flags)
{
    public string Label => Level.ToLabel();
}

public sealed record WorktreeEvaluation(string Path, AxisResult WorkingTree);

public sealed record BranchEvaluation(string Name, AxisResult Publication, AxisResult UpstreamSync);

public sealed record RepositoryEvaluation(
    string Name,
    AxisResult Freshness,
    IReadOnlyList<WorktreeEvaluation> Worktrees,
    IReadOnlyList<BranchEvaluation> Branches,
    IReadOnlyDictionary<Axis, StatusLevel> Axes,
    StatusLevel Overall)
{
    public string OverallLabel => Overall.ToLabel();
}

public sealed class StatusEvaluator(Thresholds thresholds)
{
    public const string StaleFlag = "vechi";

    public const string NotConfirmedFlag = "prospețime-neconfirmată";

    private readonly Thresholds _thresholds = thresholds;

    public RepositoryEvaluation Evaluate(LocalGitSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var freshness = EvaluateFreshness(snapshot.Fetch, now);

        IReadOnlyList<WorktreeEvaluation> worktrees = snapshot.Worktrees.TryGetValue(out var wts)
            ? wts!.Select(w => new WorktreeEvaluation(w.Path, EvaluateWorkingTree(w))).ToList()
            : [];
        var workingTreeLevel = snapshot.Worktrees.IsAvailable
            ? worktrees.Select(w => w.WorkingTree.Level).Worst()
            : StatusLevel.Necunoscut;

        IReadOnlyList<BranchEvaluation> branches = snapshot.Branches.TryGetValue(out var bs)
            ? bs!.Select(b => new BranchEvaluation(b.Name, EvaluatePublication(b, now), EvaluateUpstreamSync(b))).ToList()
            : [];
        var publicationLevel = snapshot.Branches.IsAvailable
            ? branches.Select(b => b.Publication.Level).Worst()
            : StatusLevel.Necunoscut;
        var upstreamLevel = snapshot.Branches.IsAvailable
            ? branches.Select(b => b.UpstreamSync.Level).Worst()
            : StatusLevel.Necunoscut;

        var axes = new Dictionary<Axis, StatusLevel>
        {
            [Axis.WorkingTree] = workingTreeLevel,
            [Axis.Publication] = publicationLevel,
            [Axis.UpstreamSync] = upstreamLevel,
            [Axis.Freshness] = freshness.Level,
        };

        return new RepositoryEvaluation(snapshot.Name, freshness, worktrees, branches, axes, axes.Values.Worst());
    }

    public AxisResult EvaluateWorkingTree(WorktreeSnapshot worktree)
    {
        ArgumentNullException.ThrowIfNull(worktree);
        const Axis axis = Axis.WorkingTree;

        if (worktree.DirectoryExists.TryGetValue(out var exists) && !exists)
        {
            return Result(axis, StatusLevel.Problema, "Directorul worktree-ului lipsește");
        }

        if (worktree.IsBare.TryGetValue(out var bare) && bare)
        {
            return Result(axis, StatusLevel.Ok, "Depozit bare, fără arbore de lucru");
        }

        var problems = new List<string>();
        var warnings = new List<string>();
        var unknown = new List<string>();

        if (worktree.Operation.TryGetValue(out var operation))
        {
            if (operation != OperationInProgress.None)
            {
                problems.Add($"Operație în curs: {operation}");
            }
        }
        else
        {
            unknown.Add($"Operația în curs nu poate fi citită: {worktree.Operation.Error}");
        }

        if (worktree.Status.TryGetValue(out var status))
        {
            if (status!.Conflicts > 0)
            {
                problems.Add($"{status.Conflicts} fișiere în conflict");
            }

            if (status.Staged > 0)
            {
                warnings.Add($"{status.Staged} modificări în index");
            }

            if (status.Modified > 0)
            {
                warnings.Add($"{status.Modified} fișiere modificate");
            }

            if (status.Untracked > 0)
            {
                warnings.Add($"{status.Untracked} fișiere neurmărite");
            }

            if (status.IsDetached)
            {
                warnings.Add("HEAD detașat");
            }
        }
        else
        {
            unknown.Add($"Starea nu poate fi citită: {worktree.Status.Error}");
        }

        if (problems.Count > 0)
        {
            return new AxisResult(axis, StatusLevel.Problema, [.. problems, .. unknown, .. warnings], []);
        }

        if (unknown.Count > 0)
        {
            return new AxisResult(axis, StatusLevel.Necunoscut, [.. unknown, .. warnings], []);
        }

        return warnings.Count > 0
            ? new AxisResult(axis, StatusLevel.Atentie, warnings, [])
            : Result(axis, StatusLevel.Ok, "Arbore de lucru curat");
    }

    public AxisResult EvaluatePublication(BranchSnapshot branch, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(branch);
        const Axis axis = Axis.Publication;

        if (!branch.UnpublishedCount.TryGetValue(out var count))
        {
            return Result(axis, StatusLevel.Necunoscut, $"Commit-urile nepublicate nu pot fi numărate: {branch.UnpublishedCount.Error}");
        }

        if (count == 0)
        {
            return Result(axis, StatusLevel.Ok, "Toate commit-urile sunt publicate pe un remote");
        }

        var flags = new List<string>();
        var reasons = new List<string> { $"{count} commit-uri nepublicate" };
        if (branch.OldestUnpublishedCommitDate.TryGetValue(out var oldest) && oldest is { } date)
        {
            var age = now - date;
            if (age > TimeSpan.FromDays(_thresholds.StaleUnpublishedDays))
            {
                flags.Add(StaleFlag);
                reasons.Add($"cel mai vechi are {(int)age.TotalDays} zile");
            }
        }

        // Age alone never makes this a Problem.
        return new AxisResult(axis, StatusLevel.Atentie, reasons, flags);
    }

    public AxisResult EvaluateUpstreamSync(BranchSnapshot branch)
    {
        ArgumentNullException.ThrowIfNull(branch);
        const Axis axis = Axis.UpstreamSync;

        if (!branch.Upstream.TryGetValue(out var upstream))
        {
            return Result(axis, StatusLevel.Necunoscut, $"Upstream-ul nu poate fi citit: {branch.Upstream.Error}");
        }

        if (upstream is null)
        {
            return Result(axis, StatusLevel.Atentie, "Fără upstream");
        }

        var hasUnpublished = branch.UnpublishedCount.TryGetValue(out var unpublished) ? unpublished > 0 : (bool?)null;

        if (upstream.IsGone)
        {
            return hasUnpublished switch
            {
                true => Result(axis, StatusLevel.Problema, $"Upstream-ul {upstream.ShortName} a dispărut și există {unpublished} commit-uri nepublicate"),
                false => Result(axis, StatusLevel.Atentie, $"Upstream-ul {upstream.ShortName} a dispărut"),
                null => Result(axis, StatusLevel.Necunoscut, $"Upstream-ul {upstream.ShortName} a dispărut; commit-urile nepublicate nu pot fi numărate"),
            };
        }

        if (!branch.VsUpstream.TryGetValue(out var ab) || ab is null)
        {
            return Result(axis, StatusLevel.Necunoscut, $"Ahead/behind față de upstream nu poate fi citit: {branch.VsUpstream.Error}");
        }

        // Diverging from another branch's upstream (e.g. a work branch tracking origin/main) is expected
        // work-in-progress: Attention, even with unpublished commits (user decision, 2026-10-17).
        if (ab.IsDiverged && upstream.IsOtherBranch)
        {
            return Result(axis, StatusLevel.Atentie,
                $"Upstream-ul este altă ramură ({upstream.ShortName}), divergent +{ab.Ahead}/-{ab.Behind}");
        }

        if (ab.IsDiverged)
        {
            return hasUnpublished switch
            {
                true => Result(axis, StatusLevel.Problema, $"Divergent față de {upstream.ShortName} (+{ab.Ahead}/-{ab.Behind}) cu commit-uri nepublicate"),
                false => Result(axis, StatusLevel.Atentie, $"Divergent față de {upstream.ShortName} (+{ab.Ahead}/-{ab.Behind})"),
                null => Result(axis, StatusLevel.Necunoscut, $"Divergent față de {upstream.ShortName}; commit-urile nepublicate nu pot fi numărate"),
            };
        }

        var reasons = new List<string>();
        if (upstream.IsOtherBranch)
        {
            reasons.Add($"Upstream-ul este altă ramură: {upstream.ShortName}");
        }

        if (ab.Ahead > 0)
        {
            reasons.Add($"Înainte cu {ab.Ahead} față de {upstream.ShortName}");
        }

        if (ab.Behind > 0)
        {
            reasons.Add($"În urmă cu {ab.Behind} față de {upstream.ShortName}");
        }

        return reasons.Count > 0
            ? new AxisResult(axis, StatusLevel.Atentie, reasons, [])
            : Result(axis, StatusLevel.Ok, $"Sincronizat cu {upstream.ShortName}");
    }

    public AxisResult EvaluateFreshness(Observed<FetchInfo> fetch, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        const Axis axis = Axis.Freshness;

        if (!fetch.TryGetValue(out var info))
        {
            return Result(axis, StatusLevel.Necunoscut, $"Data ultimului fetch nu poate fi citită: {fetch.Error}");
        }

        if (info!.LastFetch is not { } last)
        {
            // No fetch is not an error by itself; it means the remote-side data cannot be trusted as current.
            return new AxisResult(axis, StatusLevel.Atentie,
                ["Prospețimea datelor nu poate fi confirmată: niciun fetch înregistrat (FETCH_HEAD lipsește)"],
                [NotConfirmedFlag]);
        }

        var age = now - last;
        if (age <= TimeSpan.FromHours(_thresholds.FetchStaleHours))
        {
            return Result(axis, StatusLevel.Ok, $"Ultimul fetch acum {FormatAge(age)}");
        }

        return age <= TimeSpan.FromDays(_thresholds.FetchProblemDays)
            ? Result(axis, StatusLevel.Atentie, $"Ultimul fetch acum {FormatAge(age)}")
            : Result(axis, StatusLevel.Problema, $"Ultimul fetch acum {FormatAge(age)}");
    }

    private static string FormatAge(TimeSpan age) =>
        age.TotalHours < 1 ? $"{Math.Max(0, (int)age.TotalMinutes)} min"
        : age.TotalHours < 48 ? $"{(int)age.TotalHours} ore"
        : $"{(int)age.TotalDays} zile";

    private static AxisResult Result(Axis axis, StatusLevel level, string reason) => new(axis, level, [reason], []);
}
