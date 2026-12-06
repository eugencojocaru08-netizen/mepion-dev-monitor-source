using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation;

/// <summary>
/// Concrete explanation of one "Necesită intervenție" row: what is wrong (cause), the values that show it
/// (evidence), why it matters (impact) and what the user could do (suggestion, text only; the app never acts).
/// </summary>
public sealed record AttentionExplanation(
    string Cause,
    IReadOnlyList<string> Evidence,
    string Impact,
    string Suggestion,
    string Source);

/// <summary>Builds <see cref="AttentionExplanation"/>s from the snapshot and evaluation data, not from message text.</summary>
public static class AttentionExplainer
{
    public static AttentionExplanation Explain(AttentionItem item, RepositoryState state, Thresholds thresholds, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(thresholds);
        var local = $"Git local · citit {Formatting.Time(state.Snapshot.ObservedAt)}";

        return item.Kind switch
        {
            EntityKind.Repository => Repository(item, state, thresholds, now, local),
            EntityKind.Worktree => Worktree(item, state, local),
            EntityKind.LocalBranch when item.IsGroup => Group(item, state, thresholds, now, local),
            EntityKind.LocalBranch => Branch(item, state, thresholds, now, local),
            EntityKind.PullRequest => PullRequest(item, state),
            _ => new AttentionExplanation(item.Title, [item.Detail], string.Empty, string.Empty, local),
        };
    }

    private static AttentionExplanation Repository(AttentionItem item, RepositoryState state, Thresholds thresholds, DateTimeOffset now, string source)
    {
        var snapshot = state.Snapshot;
        if (item.Axis == Axis.Freshness)
        {
            if (!snapshot.Fetch.TryGetValue(out var fetch))
            {
                return new AttentionExplanation("Data ultimului fetch nu poate fi citită", [snapshot.Fetch.Error ?? string.Empty],
                    "Nu se știe cât de vechi sunt datele despre remote.", "Verifică accesul la folderul .git al repository-ului.", source);
            }

            if (fetch!.LastFetch is not { } last)
            {
                return new AttentionExplanation("Niciun fetch înregistrat",
                    ["FETCH_HEAD lipsește: repository-ul nu a fost niciodată actualizat de pe remote pe acest calculator."],
                    "Publicarea și ahead/behind sunt calculate față de ref-uri remote care pot fi vechi.",
                    "Fă git fetch când vrei date actuale; monitorul nu face fetch.", source);
            }

            var hours = (now - last).TotalHours;
            return new AttentionExplanation($"Ultimul fetch {Formatting.Age(last, now)}",
                [$"Fetch la {Formatting.DateTime(last)} · prag Atenție {thresholds.FetchStaleHours} h, prag Problemă {thresholds.FetchProblemDays} zile",
                 $"Vechime: {(int)hours} h"],
                "Ce vezi despre remote (publicare, ahead/behind, PR local ≠ GitHub) poate fi depășit.",
                "Fă git fetch în repository când vrei date actuale; monitorul nu face fetch.", source);
        }

        return new AttentionExplanation(item.Title, [item.Detail],
            "Valorile care depind de această citire sunt afișate ca Necunoscut, nu ca 0 sau OK.",
            "Verifică dacă folderul repository-ului există și dacă Git poate fi rulat.", source);
    }

    private static AttentionExplanation Worktree(AttentionItem item, RepositoryState state, string source)
    {
        var path = item.Members[0];
        var worktree = state.Snapshot.Worktrees.TryGetValue(out var list) ? list!.FirstOrDefault(w => w.Path == path) : null;
        var name = System.IO.Path.GetFileName(path);
        var branch = worktree is not null && worktree.Branch.TryGetValue(out var b) && b is not null ? b : null;
        var where = branch is null ? $"worktree-ul {name}" : $"worktree-ul {name} (branch {branch})";
        if (worktree is null)
        {
            return new AttentionExplanation(item.Detail, [path], string.Empty, string.Empty, source);
        }

        if (worktree.DirectoryExists.TryGetValue(out var exists) && !exists)
        {
            return new AttentionExplanation("Directorul worktree-ului lipsește", [path],
                "Git încă înregistrează worktree-ul, dar folderul nu mai există pe disc.",
                "Verifică dacă folderul a fost mutat; git worktree prune îl curăță (monitorul nu curăță nimic).", source);
        }

        if (worktree.Operation.TryGetValue(out var operation) && operation != OperationInProgress.None)
        {
            return new AttentionExplanation($"{OperationLabel(operation)} neterminat în {where}",
                [$"Operație în curs: {operation}", .. StatusEvidence(worktree)],
                "Arborele de lucru este într-o stare intermediară până termini sau anulezi operația.",
                $"Termină sau anulează operația în {name}.", source);
        }

        if (!worktree.Status.TryGetValue(out var status))
        {
            return new AttentionExplanation($"Starea nu poate fi citită pentru {where}", [worktree.Status.Error ?? string.Empty],
                "Modificările locale nu pot fi confirmate.", "Verifică folderul worktree-ului.", source);
        }

        if (status!.Conflicts > 0)
        {
            return new AttentionExplanation($"{status.Conflicts} fișiere în conflict în {where}", StatusEvidence(worktree),
                "Conflictele trebuie rezolvate înainte de commit.", $"Rezolvă conflictele în {name}.", source);
        }

        var evidence = StatusEvidence(worktree);
        if (status.IsDetached)
        {
            evidence = [.. evidence, "HEAD detașat: commit-urile noi nu aparțin niciunui branch"];
        }

        return new AttentionExplanation($"Modificări locale necomise în {where}", evidence,
            "Modificările există doar în acest folder și nu sunt în niciun commit.",
            $"Comite sau renunță la modificări în {name} când ai terminat.", source);
    }

    private static string[] StatusEvidence(WorktreeSnapshot worktree) =>
        worktree.Status.TryGetValue(out var status) && !status!.IsClean
            ? [Formatting.WorkingTreeValue(status)]
            : [];

    private static string OperationLabel(OperationInProgress operation) => operation switch
    {
        OperationInProgress.Merge => "Merge",
        OperationInProgress.Rebase => "Rebase",
        OperationInProgress.CherryPick => "Cherry-pick",
        OperationInProgress.Revert => "Revert",
        _ => "Operație",
    };

    private static AttentionExplanation Branch(AttentionItem item, RepositoryState state, Thresholds thresholds, DateTimeOffset now, string source)
    {
        var name = item.Members[0];
        var branch = state.Snapshot.Branches.TryGetValue(out var list) ? list!.FirstOrDefault(b => b.Name == name) : null;
        var evaluation = state.Evaluation.Branches.FirstOrDefault(b => b.Name == name);
        if (branch is null || evaluation is null)
        {
            return new AttentionExplanation(item.Detail, [], string.Empty, string.Empty, source);
        }

        var result = item.Axis == Axis.Publication ? evaluation.Publication : evaluation.UpstreamSync;
        if (result.Level == StatusLevel.Necunoscut)
        {
            return new AttentionExplanation(string.Join("; ", result.Reasons), [],
                "Valoarea lipsă nu este înlocuită cu 0 sau OK.", "Reîmprospătează; dacă persistă, verifică repository-ul.", source);
        }

        return item.Axis == Axis.Publication
            ? Unpublished(branch, thresholds, now, source)
            : Upstream(branch, result, source);
    }

    private static AttentionExplanation Unpublished(BranchSnapshot branch, Thresholds thresholds, DateTimeOffset now, string source)
    {
        var count = branch.UnpublishedCount.TryGetValue(out var c) ? c : 0;
        var evidence = new List<string> { $"{count} commit-uri pe {branch.Name} nu există în niciun ref remote" };
        var stale = false;
        if (branch.OldestUnpublishedCommitDate.TryGetValue(out var oldest) && oldest is { } date)
        {
            var days = (int)(now - date).TotalDays;
            stale = days > thresholds.StaleUnpublishedDays;
            evidence.Add($"Cel mai vechi: {Formatting.DateTime(date)} ({days} zile, prag {thresholds.StaleUnpublishedDays})");
        }

        if (branch.CheckedOutIn.TryGetValue(out var path) && path is not null)
        {
            evidence.Add($"Scos în worktree-ul {System.IO.Path.GetFileName(path)}");
        }

        return new AttentionExplanation(
            stale ? $"Commit-uri nepublicate de peste {thresholds.StaleUnpublishedDays} zile pe {branch.Name}" : $"Commit-uri nepublicate pe {branch.Name}",
            evidence,
            "Munca există doar pe acest calculator până la push.",
            "Publică branch-ul (push) când este gata; vechimea singură nu îl face Problemă.", source);
    }

    private static AttentionExplanation Upstream(BranchSnapshot branch, AxisResult result, string source)
    {
        var upstream = branch.Upstream.TryGetValue(out var u) ? u : null;
        var ab = branch.VsUpstream.TryGetValue(out var v) ? v : null;
        var unpublished = branch.UnpublishedCount.TryGetValue(out var n) ? n : 0;
        var cause = AttentionBuilder.Cause(result, branch);
        return cause switch
        {
            "no-upstream" => new AttentionExplanation($"{branch.Name} nu are upstream",
                [unpublished > 0 ? $"{unpublished} commit-uri nepublicate" : "Toate commit-urile există deja pe remote"],
                "Git nu poate compara branch-ul cu o ramură remote, deci ahead/behind lipsește.",
                "Setează un upstream la primul push (git push -u).", source),
            "gone" => new AttentionExplanation(unpublished > 0
                    ? $"Upstream-ul lui {branch.Name} a dispărut, cu {unpublished} commit-uri nepublicate"
                    : $"Upstream-ul lui {branch.Name} a dispărut",
                [$"{upstream?.ShortName} nu mai există în ultimul fetch"],
                unpublished > 0 ? "Commit-urile nepublicate nu mai au o ramură remote unde să ajungă." : "Ramura remote a fost ștearsă, probabil după merge.",
                unpublished > 0 ? "Verifică dacă munca a fost integrată; altfel publică pe o ramură nouă." : "Branch-ul local poate fi păstrat sau șters de tine.", source),
            "other-branch" => new AttentionExplanation($"{branch.Name} urmărește altă ramură ({upstream?.ShortName})",
                ab is null ? [] : [$"+{ab.Ahead} / −{ab.Behind} față de {upstream?.ShortName}"],
                "Ahead/behind arată distanța față de acea ramură, nu față de o copie remote a acestui branch.",
                "Normal pentru un branch de lucru pornit din main; publică-l pe ramura proprie când e gata.", source),
            "diverged" => new AttentionExplanation($"{branch.Name} a divergent de {upstream?.ShortName}",
                [$"+{ab?.Ahead} commit-uri doar local, −{ab?.Behind} doar pe remote", unpublished > 0 ? $"{unpublished} commit-uri nepublicate" : "Commit-urile locale există și pe alt ref remote"],
                "Un push simplu va fi refuzat până când istoricele sunt reconciliate.",
                "Reconciliază (rebase sau merge) înainte de push.", source),
            "ahead" => new AttentionExplanation($"{branch.Name} este înaintea lui {upstream?.ShortName} cu {ab?.Ahead}",
                [$"+{ab?.Ahead} commit-uri care nu sunt pe {upstream?.ShortName}"],
                "Remote-ul nu are încă ultimele commit-uri.", "Fă push când este gata.", source),
            "behind" => new AttentionExplanation($"{branch.Name} este în urma lui {upstream?.ShortName} cu {ab?.Behind}",
                [$"−{ab?.Behind} commit-uri pe {upstream?.ShortName} care nu sunt local"],
                "Copia locală nu are ultimele schimbări de pe remote (față de ultimul fetch).", "Actualizează branch-ul (pull) când ai nevoie.", source),
            _ => new AttentionExplanation(string.Join("; ", result.Reasons), [], string.Empty, string.Empty, source),
        };
    }

    private static AttentionExplanation Group(AttentionItem item, RepositoryState state, Thresholds thresholds, DateTimeOffset now, string source)
    {
        var branches = state.Snapshot.Branches.TryGetValue(out var list)
            ? list!.Where(b => item.Members.Contains(b.Name)).ToList()
            : [];
        var evidence = new List<string>();
        if (item.Axis == Axis.Publication)
        {
            foreach (var branch in branches.OrderByDescending(b => b.UnpublishedCount.TryGetValue(out var c) ? c : 0))
            {
                var count = branch.UnpublishedCount.TryGetValue(out var c) ? c : 0;
                var age = branch.OldestUnpublishedCommitDate.TryGetValue(out var o) && o is { } d ? $", cel mai vechi {Formatting.Age(d, now)}" : string.Empty;
                evidence.Add($"{branch.Name}: {count} nepublicate{age}");
            }

            return new AttentionExplanation(item.Title, evidence,
                "Munca din aceste branch-uri există doar pe acest calculator până la push.",
                "Publică branch-urile care sunt gata; vechimea singură nu le face Problemă.", source);
        }

        foreach (var branch in branches)
        {
            var upstream = branch.Upstream.TryGetValue(out var u) && u is not null ? u.ShortName : "fără upstream";
            var ab = branch.VsUpstream.TryGetValue(out var v) && v is not null ? $" (+{v.Ahead} / −{v.Behind})" : string.Empty;
            evidence.Add($"{branch.Name} → {upstream}{ab}");
        }

        return new AttentionExplanation(item.Title, evidence,
            "Aceeași cauză de sincronizare apare pe mai multe branch-uri.",
            "Deschide grupul în Git Workspace pentru a le vedea pe hartă.", source);
    }

    private static AttentionExplanation PullRequest(AttentionItem item, RepositoryState state)
    {
        var gitHub = state.GitHub;
        var source = gitHub is null ? "GitHub"
            : gitHub.FromCache ? $"GitHub · offline, snapshot de la {Formatting.Time(gitHub.Snapshot.ObservedAt)}"
            : $"GitHub · citit {Formatting.Time(gitHub.Snapshot.ObservedAt)}";
        var number = int.Parse(item.Members[0], System.Globalization.CultureInfo.InvariantCulture);
        var assessment = gitHub?.PullRequests.FirstOrDefault(a => a.PullRequest.Info.Number == number);
        if (assessment is null)
        {
            return new AttentionExplanation(item.Detail, [], string.Empty, string.Empty, source);
        }

        var pr = assessment.PullRequest;
        var reasons = assessment.Reasons.Where(r => r is not "Draft (informativ)" and not "Fără verificări CI").ToList();
        var evidence = new List<string>();
        if (pr.Checks.TryGetValue(out var checks) && checks!.Total > 0)
        {
            evidence.Add($"CI: {checks.Total} verificări, {checks.Failed} eșuate, {checks.Pending} în curs");
        }

        if (pr.Review.TryGetValue(out var review))
        {
            evidence.Add($"Review: {review switch { ReviewState.Approved => "aprobat", ReviewState.ChangesRequested => "modificări cerute", ReviewState.Commented => "comentarii", _ => "niciunul" }}");
        }

        if (pr.BehindBase.TryGetValue(out var behind))
        {
            evidence.Add($"În urma bazei {pr.Info.BaseRef} cu {behind}");
        }

        if (assessment.Local.LocalBranch is { } localBranch)
        {
            evidence.Add(assessment.Local.WorktreePath is { } wt
                ? $"Local: branch {localBranch} în worktree-ul {System.IO.Path.GetFileName(wt)}"
                : $"Local: branch {localBranch}");
        }

        var (impact, suggestion) = assessment.Reasons.FirstOrDefault() switch
        {
            { } r when r.StartsWith("Verificări eșuate", StringComparison.Ordinal) => ("PR-ul nu poate fi integrat cu încredere cât timp CI e roșu.", "Deschide PR-ul pe GitHub și vezi verificarea eșuată."),
            { } r when r.StartsWith("Verificări în curs", StringComparison.Ordinal) => ("Rezultatul CI nu este încă cunoscut.", "Așteaptă terminarea verificărilor."),
            { } r when r.StartsWith("Review: modificări cerute", StringComparison.Ordinal) => ("Reviewer-ul a cerut schimbări înainte de merge.", "Rezolvă comentariile din review."),
            { } r when r.StartsWith("În urma bazei", StringComparison.Ordinal) => ("Cu cât e mai în urmă, cu atât merge-ul poate aduce conflicte.", "Actualizează PR-ul cu baza."),
            _ => ("Starea locală diferă de GitHub sau nu poate fi confirmată.", "Fă git fetch pentru a compara cu GitHub; monitorul nu face fetch."),
        };
        return new AttentionExplanation(reasons.Count > 0 ? reasons[0] : item.Detail, [.. reasons.Skip(1), .. evidence], impact, suggestion, source);
    }
}
